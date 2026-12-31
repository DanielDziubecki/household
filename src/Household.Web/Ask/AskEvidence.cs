using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Household.Web.Data;
using Microsoft.EntityFrameworkCore;

namespace Household.Web.Ask;

internal sealed class AskEvidence(HouseholdDbContext database)
{
    private const int PassageChars = 1200;

    public Task<SourceText[]> BatchAsync(Guid? after, int size, bool forIndexing, CancellationToken cancellationToken)
    {
        var sources = forIndexing ? database.Sources.IgnoreQueryFilters() : database.Sources;
        var files = FileTexts(forIndexing);
        return Project(sources.AsNoTracking().Where(source => (source.Note != null || source.PageText != null
                || files.Any(file => file.SourceId == source.Id && file.Outcome == FileTextOutcome.Read))
                && (!after.HasValue || source.Id.CompareTo(after.Value) > 0)).OrderBy(source => source.Id).Take(size), forIndexing)
            .ToArrayAsync(cancellationToken);
    }

    public Task<Dictionary<Guid, SourceText>> ReadLiveAsync(IEnumerable<Candidate> candidates, CancellationToken cancellationToken)
    {
        var wanted = candidates.Select(candidate => candidate.SourceId).Distinct().ToArray();
        return Project(database.Sources.AsNoTracking().Where(source => wanted.Contains(source.Id)), forIndexing: false)
            .ToDictionaryAsync(source => source.Id, cancellationToken);
    }

    private IQueryable<AskFileText> FileTexts(bool forIndexing) =>
        forIndexing ? database.AskFileTexts.IgnoreQueryFilters() : database.AskFileTexts;

    private IQueryable<SourceText> Project(IQueryable<StoredSource> sources, bool forIndexing)
    {
        var items = forIndexing ? database.Items.IgnoreQueryFilters() : database.Items;
        var events = forIndexing ? database.Events.IgnoreQueryFilters() : database.Events;
        var payments = forIndexing ? database.Payments.IgnoreQueryFilters() : database.Payments;
        var files = FileTexts(forIndexing);
        var replacements = forIndexing ? database.AskFileReplacedValues.Where(_ => false) : database.AskFileReplacedValues;
        return sources.Select(source => new SourceText(source.Id, source.IntakeAt, source.Note, source.PageText, source.PageOutcome, source.SavedAnswerCitations.Any(),
            files.FirstOrDefault(file => file.SourceId == source.Id && file.Outcome == FileTextOutcome.Read),
            items.FirstOrDefault(item => item.SourceId == source.Id),
            events.Where(row => row.SourceId == source.Id).OrderBy(row => row.Id).ToArray(),
            payments.Where(row => row.SourceId == source.Id).OrderBy(row => row.Id).ToArray(),
            replacements.Where(row => row.SourceId == source.Id).ToArray()));
    }

    public static SourceText? FindLive(Candidate candidate, Dictionary<Guid, SourceText> live) =>
        live.TryGetValue(candidate.SourceId, out var source) && Candidates(source).Contains(candidate) ? source : null;

    public static IEnumerable<Candidate> Candidates(SourceText row)
    {
        // File evidence uses saved typed facts, not an intake summary that may still repeat the original.
        var current = string.Join('\n', CurrentFields(row, includeSummary: row.File is null));
        // A correction to related rows can change how even an unchanged original should be read.
        var version = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(current)));
        foreach (var (field, text) in new[] { (EvidenceField.Note, row.Note), (EvidenceField.Page, row.Page), (EvidenceField.File, row.File?.Text) })
        {
            if (!EvidenceEligibility.Allows(field, text, row.Outcome, row.IsSavedAnswer, row.File?.Outcome) || text is null)
            {
                continue;
            }
            var label = current.Length == 0 ? "" : field switch
            {
                EvidenceField.Note => "Oryginalna notatka:\n",
                EvidenceField.Page => "Zapisana kopia strony:\n",
                _ => "",
            };
            foreach (var (ordinal, passage) in Passages(text, PassageChars - label.Length).Index())
            {
                yield return new(row.Id, field, ordinal, label + passage, row.Added, version);
            }
            if (field is EvidenceField.Note or EvidenceField.File && current.Length > 0)
            {
                const string heading = "Aktualne zapisane dane:\n";
                foreach (var (ordinal, passage) in Passages(current, PassageChars - heading.Length).Index())
                {
                    yield return new(row.Id, field, -1 - ordinal, heading + passage, row.Added, version);
                }
            }
        }
    }

    private static IEnumerable<string> CurrentFields(SourceText row, bool includeSummary)
    {
        if (row.Item is { } item)
        {
            foreach (var (label, text) in includeSummary ? new[] { ("Tytuł", item.Title), ("Typ", item.TypeName), ("Opis", item.Summary) } : [])
            {
                if (!string.IsNullOrWhiteSpace(text))
                {
                    yield return $"{label}: {text}";
                }
            }
            var facts = item.ReadOtherFacts();
            foreach (var (index, person) in facts.People.Index())
            {
                yield return $"Osoba: {person}{Uncertainty(facts.PeopleReasons?.ElementAtOrDefault(index))}";
            }
            foreach (var date in facts.Dates)
            {
                yield return $"{date.Label}: {DateTimeText(date.Date, date.Time)}{Uncertainty(date.DateReason)}";
            }
            foreach (var amount in facts.Amounts)
            {
                yield return $"{amount.Label}: {AmountText(amount.Amount, amount.Currency)}{Uncertainty(amount.AmountReason)}";
            }
        }
        foreach (var rowEvent in row.Events)
        {
            var end = rowEvent.EndDate is null ? "" : $" do {DateTimeText(rowEvent.EndDate, null)}";
            yield return $"Wydarzenie {rowEvent.Title}: {DateTimeText(rowEvent.Date, rowEvent.Time)}{end}{Uncertainty(rowEvent.DateReason)}";
        }
        foreach (var payment in row.Payments)
        {
            var date = payment.Date is null ? "" : $"; termin {DateTimeText(payment.Date, null)}";
            yield return $"Płatność {payment.Title}: {AmountText(payment.Amount, payment.Currency)}{Uncertainty(payment.AmountReason)}{date}{Uncertainty(payment.DateReason)}";
        }
    }

    private static string DateTimeText(DateOnly? date, TimeOnly? time) => string.Join(' ',
        new[] { date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), time?.ToString("HH:mm", CultureInfo.InvariantCulture) }.OfType<string>());

    private static string AmountText(decimal? amount, string? currency) =>
        amount is null ? "" : $"{amount.Value.ToString("0.00##", CultureInfo.GetCultureInfo("pl-PL"))} {currency}".TrimEnd();

    private static string Uncertainty(string? reason) => string.IsNullOrWhiteSpace(reason) ? "" : $" (niepewne: {reason})";

    /// <summary>A short text is one passage; a longer one is cut between lines, so what belongs together mostly stays together.</summary>
    private static IEnumerable<string> Passages(string text, int limit)
    {
        if (text.Trim() is var whole && whole.Length <= limit)
        {
            yield return whole;
            yield break;
        }
        var passage = new StringBuilder();
        foreach (var line in text.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).SelectMany(line => Pieces(line, limit)))
        {
            if (passage.Length > 0 && passage.Length + 1 + line.Length > limit)
            {
                yield return passage.ToString();
                passage.Clear();
            }
            passage.Append(passage.Length > 0 ? "\n" : "").Append(line);
        }
        yield return passage.ToString();
    }

    private static IEnumerable<string> Pieces(string line, int limit)
    {
        while (line.Length > limit)
        {
            var sentence = line.LastIndexOf(". ", limit - 1, StringComparison.Ordinal);
            var end = sentence > 0 ? sentence + 1 : line.LastIndexOf(' ', limit - 1);
            end = end > 0 ? end : char.IsHighSurrogate(line[limit - 1]) ? limit - 1 : limit;
            yield return line[..end];
            line = line[end..].TrimStart();
        }
        yield return line;
    }

    internal sealed record SourceText(Guid Id, DateTimeOffset Added, string? Note, string? Page, PageOutcome? Outcome, bool IsSavedAnswer,
        AskFileText? File, ItemFacts? Item, CalendarEvent[] Events, Payment[] Payments, AskFileReplacedValue[] Replaced);

    internal sealed record Candidate(Guid SourceId, EvidenceField Field, int Ordinal, string Text, DateTimeOffset Added, string CurrentVersion)
    {
        public bool CurrentFields => Ordinal < 0;
        public byte[] Freshness() => SHA256.HashData(Encoding.UTF8.GetBytes(CurrentVersion + Text));
    }
}
