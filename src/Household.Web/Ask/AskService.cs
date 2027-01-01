using System.Globalization;
using Household.Web.Calendar;
using Household.Web.Data;
using Microsoft.EntityFrameworkCore;
using static Household.Web.Ask.AskEvidence;

namespace Household.Web.Ask;

public enum AskOutcome { Empty, Blank, TooLong, Unknown, Unconfigured, Limit, Failed, Answered }

public sealed record AskCitation(Guid SourceId, EvidenceField Field, string Title, DateTimeOffset Added)
{
    public bool CurrentFields { get; init; }
    public string Url => CurrentFields || Field == EvidenceField.File
        ? $"/items/{SourceId:D}" : $"/notes/{SourceId:D}{(Field == EvidenceField.Page ? "#page-label" : "")}";

    public string Kind => Field switch
    {
        EvidenceField.Page => "Zapisana strona",
        EvidenceField.File => "Plik",
        _ => "Notatka",
    };

    internal static AskCitation ForSource(Guid id, EvidenceField field, string? title, DateTimeOffset added) =>
        new(id, field, string.IsNullOrWhiteSpace(title) ? "Bez tytułu" : title, added);
}

public sealed record AskResult(AskOutcome Outcome = AskOutcome.Empty, string Question = "", string? Answer = null)
{
    public const int QuestionLimit = 300;

    public IReadOnlyList<AskCitation> Citations { get; init; } = [];
    public CalculatedAnswer? Calculation { get; init; }
    public string? SavePayload { get; init; }
    public bool FileReadingPaused { get; init; }
    public bool QuestionsAtLimit { get; init; }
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
            var content = await AnswerFromContentAsync(route, question, candidates, calculated, RecordCall, cancellationToken);
            // An unmatched saved title cannot rule out facts in a visible file we couldn't read.
            if (ReferenceEquals(content, calculated)
                && await database.AskFileTexts.AnyAsync(file => file.Outcome == FileTextOutcome.Unreadable
                    || file.Outcome == FileTextOutcome.Invalid || file.Outcome == FileTextOutcome.Interrupted, cancellationToken))
            {
                return new(AskOutcome.Unknown, question);
            }
            return content;
        }
        finally
        {
            await usage.RecordCostAsync(id.Value, cost, CancellationToken.None);
        }
    }

    private async Task<AskResult> AnswerFromContentAsync(OpenRouterAnswerReader.Route route, string question, IReadOnlyList<Candidate> candidates,
        AskResult? calculated, Action<AskProviderCall> recordCall, CancellationToken cancellationToken)
    {
        var unknown = new AskResult(AskOutcome.Unknown, question);
        // If there is no evidence, retain the receipt for an unmatched calculation. Revoked evidence is treated separately.
        var noEvidence = calculated ?? unknown;
        if (candidates.Count == 0)
        {
            return noEvidence;
        }
        // The calls before this one take time. Re-read from the visibility-filtered source set
        // immediately before sending, not from tracked entities or a cached index.
        var live = await Evidence.ReadLiveAsync(candidates, cancellationToken);
        var selected = candidates.Where(candidate => FindLive(candidate, live) is not null).ToArray();
        // A question can match only the original words of a corrected source, so its current fields always go along.
        var currentFields = selected.Select(candidate => candidate.SourceId).Distinct()
            .SelectMany(source => Candidates(live[source])).Where(candidate => candidate.CurrentFields);
        var sent = selected.Union(currentFields)
            .Select(candidate => (Candidate: candidate, Text: FileAnswerEvidence.WithoutObsoleteValues(candidate, live[candidate.SourceId])))
            .Where(passage => passage.Text is not null)
            .Select((passage, index) => (Reference: (index + 1).ToString(CultureInfo.InvariantCulture), Passage: passage))
            .ToDictionary(entry => entry.Reference, entry => entry.Passage);
        if (sent.Count == 0)
        {
            return noEvidence;
        }
        var sourceAliases = sent.Values.Select(passage => passage.Candidate.SourceId).Distinct()
            .Select((source, index) => (source, alias: (index + 1).ToString(CultureInfo.InvariantCulture)))
            .ToDictionary(pair => pair.source, pair => pair.alias);
        if (Observation is { } observation)
        {
            observation.Sent = [.. sent.Values.Select(passage => passage.Candidate with { Text = passage.Text ?? "" })];
        }
        var reading = await reader.ReadAsync(route, question,
            [.. sent.Select(passage => new OpenRouterAnswerReader.Passage(passage.Key, passage.Value.Text ?? "",
                sourceAliases[passage.Value.Candidate.SourceId], passage.Value.Candidate.CurrentFields ? "current" : "original"))], cancellationToken);
        recordCall(new(reading.Failed, reading.Cost));
        // Even an uncited passage could have influenced the answer. Check visibility and the live correction projection.
        var current = await Evidence.ReadLiveAsync(sent.Values.Select(passage => passage.Candidate), cancellationToken);
        if (sent.Values.Any(passage => FindLive(passage.Candidate, current) is not { } source
            || FileAnswerEvidence.WithoutObsoleteValues(passage.Candidate, source) != passage.Text))
        {
            return unknown;
        }
        if (reading.Failed)
        {
            return new(AskOutcome.Failed, question);
        }
        if (reading.Answer?.Trim() is not { Length: > 0 } answer
            || !QuoteCheck.Supports(answer, reading.Quotes, reference => sent.GetValueOrDefault(reference).Text))
        {
            return sent.Values.Any(passage => passage.Candidate.Field == EvidenceField.File) ? unknown : noEvidence;
        }

        var citations = new List<AskCitation>();
        foreach (var candidate in reading.Quotes.Select(quote => sent[quote.Reference].Candidate).Distinct())
        {
            var source = current[candidate.SourceId];
            citations.Add(AskCitation.ForSource(source.Id, candidate.Field, source.Item?.Title, source.Added) with
            {
                CurrentFields = candidate.Field != EvidenceField.File && candidate.CurrentFields,
            });
        }
        return new(AskOutcome.Answered, question, answer) { Citations = [.. citations.Distinct()] };
    }
}
