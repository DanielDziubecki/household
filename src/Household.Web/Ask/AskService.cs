using System.Globalization;
using System.Text;
using Household.Web.Calendar;
using Household.Web.Data;
using Microsoft.EntityFrameworkCore;

namespace Household.Web.Ask;

public enum AskOutcome { Empty, Blank, TooLong, Unknown, Unconfigured, Limit, Failed, Answered }

public sealed record AskCitation(Guid SourceId, EvidenceField Field, string Title, DateTimeOffset Added)
{
    public string Url => $"/notes/{SourceId:D}{(Field == EvidenceField.Page ? "#page-label" : "")}";
}

public sealed record AskResult(AskOutcome Outcome = AskOutcome.Empty, string Question = "", string? Answer = null)
{
    public const int QuestionLimit = 300;

    public IReadOnlyList<AskCitation> Citations { get; init; } = [];
    public CalculatedAnswer? Calculation { get; init; }
}

public sealed class AskService(HouseholdDbContext database, AskUsageStore usage, OpenRouterAnswerReader reader,
    SavedRowAnswers calculations, TimeProvider clock)
{
    private const int PassageLimit = 8;
    private const int PassageChars = 1200;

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
        var candidates = await SearchAsync(new AskWords(question), cancellationToken);
        var id = await usage.TryClaimAsync(AskOperation.Question, cancellationToken);
        if (id is null)
        {
            return new(AskOutcome.Limit, question);
        }
        decimal? cost = null;
        try
        {
            var classification = await reader.ClassifyAsync(route, question, today, cancellationToken);
            cost = classification.Cost;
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
            var content = await AnswerFromContentAsync(route, question, candidates, charge => cost = (cost ?? 0) + charge, cancellationToken);
            // When the notes don't know either, the empty calculation at least says what was searched.
            return content.Outcome == AskOutcome.Unknown && calculated is not null ? calculated : content;
        }
        finally
        {
            await usage.RecordCostAsync(id.Value, cost, CancellationToken.None);
        }
    }

    private async Task<AskResult> AnswerFromContentAsync(OpenRouterAnswerReader.Route route, string question,
        IReadOnlyList<Candidate> candidates, Action<decimal> recordCharge, CancellationToken cancellationToken)
    {
        var unknown = new AskResult(AskOutcome.Unknown, question);
        if (candidates.Count == 0)
        {
            return unknown;
        }
        // Re-read from the visibility-filtered source set immediately before sending, not from tracked entities or a cached index.
        var live = await ReadLiveAsync(candidates, cancellationToken);
        var sent = candidates.Where(candidate => FindLive(candidate, live) is not null)
            .Select((candidate, index) => (Reference: (index + 1).ToString(CultureInfo.InvariantCulture), Candidate: candidate))
            .ToDictionary(passage => passage.Reference, passage => passage.Candidate);
        if (sent.Count == 0)
        {
            return unknown;
        }
        var reading = await reader.ReadAsync(route, question,
            [.. sent.Select(passage => new OpenRouterAnswerReader.Passage(passage.Key, passage.Value.Text))], cancellationToken);
        if (reading.Cost is { } charge)
        {
            recordCharge(charge);
        }
        if (reading.Failed)
        {
            return new(AskOutcome.Failed, question);
        }
        if (reading.Answer?.Trim() is not { Length: > 0 } answer
            || !QuoteCheck.Supports(answer, reading.Quotes, reference => sent.GetValueOrDefault(reference)?.Text))
        {
            return unknown;
        }

        var cited = reading.Quotes.Select(quote => sent[quote.Reference]).Distinct().ToArray();
        var current = await ReadLiveAsync(cited, cancellationToken);
        var citations = new List<AskCitation>();
        foreach (var candidate in cited)
        {
            if (FindLive(candidate, current) is not { } source)
            {
                return unknown;
            }
            citations.Add(new(source.Id, candidate.Field, string.IsNullOrWhiteSpace(source.Title) ? "Bez tytułu" : source.Title, source.Added));
        }
        return new(AskOutcome.Answered, question, answer) { Citations = [.. citations.Distinct()] };
    }

    /// <summary>The passages that share most words with the question; between equals, longer shared words and then newer sources win.</summary>
    private async Task<IReadOnlyList<Candidate>> SearchAsync(AskWords words, CancellationToken cancellationToken)
    {
        var best = new List<(Candidate Candidate, (int Words, int Letters) Score)>();
        if (words.IsEmpty)
        {
            return [];
        }
        // Streamed, so only the best passages stay in memory. The words are compared here because the database can't ignore accents.
        await foreach (var row in Project(database.Sources.AsNoTracking().Where(source => source.Note != null || source.PageText != null)
            .OrderByDescending(source => source.IntakeAt).ThenBy(source => source.Id)).AsAsyncEnumerable().WithCancellation(cancellationToken))
        {
            var matches = Candidates(row).Select(candidate => (Candidate: candidate, Score: words.Score(candidate.Text))).Where(match => match.Score.Words > 0);
            best = [.. best.Concat(matches).OrderByDescending(match => match.Score).Take(PassageLimit)];
        }
        return [.. best.Select(match => match.Candidate)];
    }

    private IQueryable<SourceText> Project(IQueryable<StoredSource> sources) => sources.Select(source => new SourceText(
        source.Id, source.IntakeAt, source.Note, source.PageText, source.PageOutcome,
        database.Items.Where(item => item.SourceId == source.Id).Select(item => item.Title).FirstOrDefault()));

    private Task<Dictionary<Guid, SourceText>> ReadLiveAsync(IEnumerable<Candidate> candidates, CancellationToken cancellationToken)
    {
        var wanted = candidates.Select(candidate => candidate.SourceId).Distinct().ToArray();
        return Project(database.Sources.AsNoTracking().Where(source => wanted.Contains(source.Id)))
            .ToDictionaryAsync(source => source.Id, cancellationToken);
    }

    private static SourceText? FindLive(Candidate candidate, Dictionary<Guid, SourceText> live) =>
        live.TryGetValue(candidate.SourceId, out var source) && Candidates(source).Contains(candidate) ? source : null;

    private static IEnumerable<Candidate> Candidates(SourceText row) =>
        from field in new[] { EvidenceField.Note, EvidenceField.Page }
        let text = field == EvidenceField.Note ? row.Note : row.Page
        // This release has no persisted saved-answer provenance; the saving caller supplies it when introduced.
        where EvidenceEligibility.Allows(field, text, row.Outcome, isSavedAnswer: false)
        from passage in Passages(text)
        select new Candidate(row.Id, field, passage);

    /// <summary>A short text is one passage; a longer one is cut between lines, so what belongs together mostly stays together.</summary>
    private static IEnumerable<string> Passages(string text)
    {
        if (text.Trim() is { Length: <= PassageChars } whole)
        {
            yield return whole;
            yield break;
        }
        var passage = new StringBuilder();
        foreach (var line in text.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).SelectMany(Pieces))
        {
            if (passage.Length > 0 && passage.Length + 1 + line.Length > PassageChars)
            {
                yield return passage.ToString();
                passage.Clear();
            }
            passage.Append(passage.Length > 0 ? "\n" : "").Append(line);
        }
        yield return passage.ToString();
    }

    private static IEnumerable<string> Pieces(string line)
    {
        while (line.Length > PassageChars)
        {
            var sentence = line.LastIndexOf(". ", PassageChars - 1, StringComparison.Ordinal);
            var end = sentence > 0 ? sentence + 1 : line.LastIndexOf(' ', PassageChars - 1);
            end = end > 0 ? end : PassageChars;
            yield return line[..end];
            line = line[end..].TrimStart();
        }
        yield return line;
    }

    private sealed record SourceText(Guid Id, DateTimeOffset Added, string? Note, string? Page, PageOutcome? Outcome, string? Title);
    private sealed record Candidate(Guid SourceId, EvidenceField Field, string Text);
}
