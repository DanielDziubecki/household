using System.Globalization;
using Household.Web.Calendar;
using Household.Web.Data;
using static Household.Web.Ask.AskEvidence;

namespace Household.Web.Ask;

public enum AskOutcome { Empty, Blank, TooLong, Unknown, Unconfigured, Limit, Failed, Answered }

public sealed record AskCitation(Guid SourceId, EvidenceField Field, string Title, DateTimeOffset Added)
{
    public bool CurrentFields { get; init; }
    public string Url => CurrentFields ? $"/items/{SourceId:D}" : $"/notes/{SourceId:D}{(Field == EvidenceField.Page ? "#page-label" : "")}";

    internal static AskCitation ForSource(Guid id, EvidenceField field, string? title, DateTimeOffset added) =>
        new(id, field, string.IsNullOrWhiteSpace(title) ? "Bez tytułu" : title, added);
}

public sealed record AskResult(AskOutcome Outcome = AskOutcome.Empty, string Question = "", string? Answer = null)
{
    public const int QuestionLimit = 300;

    public IReadOnlyList<AskCitation> Citations { get; init; } = [];
    public CalculatedAnswer? Calculation { get; init; }
    public string? SavePayload { get; init; }
}

public sealed class AskService(HouseholdDbContext database, AskUsageStore usage, OpenRouterAnswerReader reader,
    SavedRowAnswers calculations, AskEmbeddingClient embeddings, TimeProvider clock)
{
    private AskEvidence Evidence => new(database);

    internal AskObservation? Observation { get; set; }

    internal async Task<AskResult> AnswerAsync(string? submitted, CancellationToken cancellationToken)
    {
        if (submitted?.Length > AskResult.QuestionLimit)
        {
            // Keep the draft editable, but do not reflect arbitrarily long submissions.
            return new(AskOutcome.TooLong, submitted[..(AskResult.QuestionLimit + 1)]);
        }
        var question = submitted?.Trim() ?? "";
        if (question.Length == 0)
        {
            return new(AskOutcome.Blank);
        }
        var today = HomeCalendar.WarsawDay(clock.GetUtcNow());
        if (reader.ConfiguredRoute() is not { } route)
        {
            return new(AskOutcome.Unconfigured, question);
        }

        // Take candidates at submission, but never send them to the intent classifier.
        var search = new AskSearch(database, Evidence);
        var candidates = await search.SearchAsync(question, cancellationToken);
        var id = await usage.TryClaimAsync(AskOperation.Question, cancellationToken);
        if (id is null)
        {
            return new(AskOutcome.Limit, question);
        }
        decimal? cost = null;
        void RecordCall(AskProviderCall call)
        {
            cost = call.Cost is { } charge ? (cost ?? 0) + charge : cost;
            Observation?.Calls.Add(call);
        }
        try
        {
            var classification = await reader.ClassifyAsync(route, question, today, cancellationToken);
            RecordCall(new(classification.Failed, classification.Cost));
            if (classification.Failed)
            {
                return new(AskOutcome.Failed, question);
            }
            var calculated = classification.Intent is { IsValid: true } intent
                ? new AskResult(AskOutcome.Answered, question) { Calculation = await calculations.AnswerAsync(intent, today, cancellationToken) }
                : null;
            if (calculated is { Calculation.TitleNotFound: false })
            {
                return calculated;
            }
            // Only a question that needs the notes is embedded.
            if (embeddings.ConfiguredRoute() is { } embeddingRoute)
            {
                var embedded = await embeddings.ReadAsync(embeddingRoute, [question], AskEmbeddingUse.Question, cancellationToken);
                RecordCall(new(embedded.Vectors is null, embedded.Cost));
                if (embedded.Vectors is [var vector])
                {
                    candidates = AskSearch.Combine(candidates, await search.SemanticAsync(embeddingRoute.Model, vector, cancellationToken));
                }
            }
            if (Observation is { } observation)
            {
                observation.Selected = candidates;
            }
            var content = await AnswerFromContentAsync(route, question, candidates, RecordCall, cancellationToken);
            // When the notes don't know either, the empty calculation at least says what was searched.
            return content.Outcome == AskOutcome.Unknown && calculated is not null ? calculated : content;
        }
        finally
        {
            await usage.RecordCostAsync(id.Value, cost, CancellationToken.None);
        }
    }

    private async Task<AskResult> AnswerFromContentAsync(OpenRouterAnswerReader.Route route, string question, IReadOnlyList<Candidate> candidates,
        Action<AskProviderCall> recordCall, CancellationToken cancellationToken)
    {
        var unknown = new AskResult(AskOutcome.Unknown, question);
        if (candidates.Count == 0)
        {
            return unknown;
        }
        // The calls before this one take time. Re-read from the visibility-filtered source set
        // immediately before sending, not from tracked entities or a cached index.
        var live = await Evidence.ReadLiveAsync(candidates, cancellationToken);
        var selected = candidates.Where(candidate => FindLive(candidate, live) is not null).ToArray();
        // A question can match only the original words of a corrected source, so its current fields always go along.
        var currentFields = selected.Select(candidate => candidate.SourceId).Distinct()
            .SelectMany(source => Candidates(live[source])).Where(candidate => candidate.CurrentFields);
        var sent = selected.Union(currentFields)
            .Select((candidate, index) => (Reference: (index + 1).ToString(CultureInfo.InvariantCulture), Candidate: candidate))
            .ToDictionary(passage => passage.Reference, passage => passage.Candidate);
        if (sent.Count == 0)
        {
            return unknown;
        }
        var sourceAliases = sent.Values.Select(candidate => candidate.SourceId).Distinct()
            .Select((source, index) => (source, alias: (index + 1).ToString(CultureInfo.InvariantCulture)))
            .ToDictionary(pair => pair.source, pair => pair.alias);
        if (Observation is { } observation)
        {
            observation.Sent = [.. sent.Values];
        }
        var reading = await reader.ReadAsync(route, question,
            [.. sent.Select(passage => new OpenRouterAnswerReader.Passage(passage.Key, passage.Value.Text, sourceAliases[passage.Value.SourceId],
                passage.Value.CurrentFields ? "current" : "original"))], cancellationToken);
        recordCall(new(reading.Failed, reading.Cost));
        if (reading.Failed)
        {
            return new(AskOutcome.Failed, question);
        }
        if (reading.Answer?.Trim() is not { Length: > 0 } answer
            || !QuoteCheck.Supports(answer, reading.Quotes, reference => sent.GetValueOrDefault(reference)?.Text))
        {
            return unknown;
        }

        // Even an uncited passage could have influenced the answer. Reject the generated text if any sent evidence was revoked.
        var current = await Evidence.ReadLiveAsync(sent.Values, cancellationToken);
        if (sent.Values.Any(candidate => FindLive(candidate, current) is null))
        {
            return unknown;
        }
        var citations = new List<AskCitation>();
        foreach (var candidate in reading.Quotes.Select(quote => sent[quote.Reference]).Distinct())
        {
            var source = current[candidate.SourceId];
            citations.Add(AskCitation.ForSource(source.Id, candidate.Field, source.Item?.Title, source.Added) with
            {
                CurrentFields = candidate.CurrentFields,
            });
        }
        return new(AskOutcome.Answered, question, answer) { Citations = [.. citations.Distinct()] };
    }
}
