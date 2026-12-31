using System.Globalization;
using System.Text.RegularExpressions;
using Household.Web.Data;
using Household.Web.Extraction;
using Microsoft.EntityFrameworkCore;
using static Household.Web.Ask.AskEvidence;

namespace Household.Web.Ask;

/// <summary>Projects original file excerpts against the current typed values of that same item.</summary>
internal static partial class FileAnswerEvidence
{
    /// <summary>Qualifier is a date's year or an amount's currency; null in a file that leaves it out.</summary>
    private sealed record Value(FileFactKind Kind, string Text, string? Qualifier = null)
    {
        public bool IsStatedBy(Value original) => Kind == original.Kind && Text == original.Text
            && (original.Qualifier is null || original.Qualifier == Qualifier);
    }

    public static async Task RememberReplacedAsync(HouseholdDbContext database, Guid id, IEnumerable<CalendarEvent> events,
        IEnumerable<Payment> payments, OtherFacts facts, ExtractedItem corrected, CancellationToken cancellationToken)
    {
        var before = SavedValues(events, payments, facts);
        var after = Values(corrected.Events.Select(row => (row.Date, row.Time, row.EndDate))
                .Concat(corrected.Dates.Select(row => (row.Date, row.Time, (DateOnly?)null)))
                .Concat(corrected.Payments.Select(row => (row.Date, (TimeOnly?)null, (DateOnly?)null))),
            corrected.Payments.Select(row => (row.Amount, row.Currency)).Concat(corrected.Amounts.Select(row => (row.Amount, row.Currency))));
        var retired = before.Except(after).Select(value => new AskFileReplacedValue(id, value.Kind, value.Text, value.Qualifier ?? "")).ToArray();
        if (retired.Length > 0)
        {
            var known = await database.AskFileReplacedValues.AsNoTracking().Where(value => value.SourceId == id).ToArrayAsync(cancellationToken);
            database.AskFileReplacedValues.AddRange(retired.Except(known));
        }
    }

    /// <summary>Withhold only recorded replaced values that are no longer current on this item.</summary>
    public static string? WithoutObsoleteValues(Candidate candidate, SourceText source)
    {
        if (candidate.Field != EvidenceField.File || candidate.CurrentFields || source.Replaced.Length == 0)
        {
            return candidate.Text;
        }
        var saved = SavedValues(source.Events, source.Payments, source.Item?.ReadOtherFacts()).ToArray();
        var replaced = source.Replaced.Select(row => new Value(row.Kind, row.Text, row.Qualifier.Length == 0 ? null : row.Qualifier)).ToArray();
        var withheld = Occurrences(candidate.Text)
            .Where(entry => replaced.Any(old => old.IsStatedBy(entry.Value)) && !saved.Any(current => current.IsStatedBy(entry.Value)))
            .Select(entry => (entry.Start, entry.End)).Distinct().OrderBy(span => span.Start).ToArray();
        if (withheld.Length == 0)
        {
            return candidate.Text;
        }
        var filtered = new System.Text.StringBuilder();
        var start = 0;
        foreach (var span in withheld)
        {
            if (span.Start >= start)
            {
                filtered.Append(candidate.Text.AsSpan(start, span.Start - start)).Append('…');
            }
            start = Math.Max(start, span.End);
        }
        filtered.Append(candidate.Text.AsSpan(start));
        return filtered.ToString();
    }

    private static IEnumerable<(int Start, int End, Value Value)> Occurrences(string text)
    {
        var found = Find(text).ToArray();
        foreach (var entry in found)
        {
            // A short dotted date can also match a time. An explicit time marker takes precedence.
            if (entry.Value.Kind != FileFactKind.Date || !found.Any(other => other.Value.Kind == FileFactKind.Time
                && other.Start <= entry.Start && other.End == entry.End))
            {
                yield return entry;
            }
        }
    }

    private static IEnumerable<Value> SavedValues(IEnumerable<CalendarEvent> events, IEnumerable<Payment> payments, OtherFacts? facts) =>
        Values(events.Select(row => (row.Date, row.Time, row.EndDate))
                .Concat(facts?.Dates.Select(row => (row.Date, row.Time, (DateOnly?)null)) ?? [])
                .Concat(payments.Select(row => (row.Date, (TimeOnly?)null, (DateOnly?)null))),
            payments.Select(row => (row.Amount, row.Currency)).Concat(facts?.Amounts.Select(row => (row.Amount, row.Currency)) ?? []));

    private static IEnumerable<Value> Values(IEnumerable<(DateOnly? Date, TimeOnly? Time, DateOnly? EndDate)> dates,
        IEnumerable<(decimal? Amount, string? Currency)> amounts)
    {
        foreach (var (date, time, endDate) in dates)
        {
            if (date is { } day)
            {
                yield return DateValue(day.Day, day.Month, day.Year);
            }
            if (time is { } hour)
            {
                yield return TimeValue(hour.Hour, hour.Minute);
            }
            if (endDate is { } end)
            {
                yield return DateValue(end.Day, end.Month, end.Year);
            }
        }
        foreach (var (amount, currency) in amounts)
        {
            if (amount is { } known)
            {
                yield return AmountValue(known, currency);
            }
        }
    }

    private static IEnumerable<(int Start, int End, Value Value)> Find(string text)
    {
        foreach (Match match in Time().Matches(text))
        {
            yield return Found(match, TimeValue(Number(match, "hour"), match.Groups["minute"].Success ? Number(match, "minute") : 0));
        }
        foreach (Match match in Date().Matches(text))
        {
            var month = match.Groups["name"].Success ? Month(match.Groups["name"].Value) : Number(match, "month");
            int? year = match.Groups["year"].Success ? Number(match, "year") : null;
            yield return Found(match, DateValue(Number(match, "day"), month, year));
            if (match.Groups["last"].Success)
            {
                yield return Found(match, DateValue(Number(match, "last"), month, year));
            }
        }
        foreach (Match match in Money().Matches(text))
        {
            var whole = string.Concat(match.Groups["whole"].Value.Where(char.IsAsciiDigit));
            if (decimal.TryParse($"{whole}.{match.Groups["part"].Value}0", NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var amount))
            {
                yield return Found(match, AmountValue(amount, match.Groups["currency"] is { Success: true } currency ? currency.Value : null));
            }
        }

        static (int, int, Value) Found(Match match, Value value) => (match.Index, match.Index + match.Length, value);
        static int Number(Match match, string group) => int.Parse(match.Groups[group].Value, CultureInfo.InvariantCulture);
    }

    private static int Month(string name) => 1 + Array.IndexOf(
        ["st", "lu", "mar", "kw", "maj", "cz", "lip", "si", "wr", "pa", "lis", "gr"],
        name.ToLowerInvariant()[..(name[0] is 'm' or 'M' or 'l' or 'L' && !name.StartsWith("lu", StringComparison.OrdinalIgnoreCase) ? 3 : 2)]);

    private static Value TimeValue(int hour, int minute) => new(FileFactKind.Time, string.Create(CultureInfo.InvariantCulture, $"{hour}:{minute:00}"));

    private static Value DateValue(int day, int month, int? year) => new(FileFactKind.Date, string.Create(CultureInfo.InvariantCulture, $"{day}.{month}"),
        year?.ToString(CultureInfo.InvariantCulture));

    private static Value AmountValue(decimal amount, string? currency) => new(FileFactKind.Amount, amount.ToString("G29", CultureInfo.InvariantCulture),
        currency?.ToUpperInvariant() switch
        {
            "ZŁ" => "PLN",
            "€" => "EUR",
            "$" => "USD",
            var code => code,
        });

    // A dotted time can look like a date or an amount and a bare hour like any number, so those need a word before them;
    // only minutes that can't be a month stand for themselves.
    [GeneratedRegex("""
        (?<![0-9:.,])(?<hour>[01]?[0-9]|2[0-3])(?: : (?<minute>[0-5][0-9]) | \. (?<minute>00|1[3-9]|[2-5][0-9]))(?![:.,]?[0-9])(?!\s*(?:zł|PLN|EUR|USD|GBP|CHF|CZK|[€$]))
        | (?<![\p{L}0-9])(?:o|godz(?:\.|in\p{L}*)?)\s*(?<hour>[01]?[0-9]|2[0-3])(?:[.:](?<minute>[0-5][0-9]))?(?![:.,]?[0-9])(?!\s*(?:zł|PLN|EUR|USD|GBP|CHF|CZK|[€$%]|min|dni|gr))
        | (?<![\p{L}0-9])na\s+(?<hour>[01]?[0-9]|2[0-3])\.(?<minute>[0-5][0-9])(?![:.,]?[0-9])(?!\s*(?:zł|PLN|EUR|USD|GBP|CHF|CZK|[€$%]))
        """, RegexOptions.IgnoreCase | RegexOptions.IgnorePatternWhitespace | RegexOptions.CultureInvariant)]
    private static partial Regex Time();

    [GeneratedRegex("""
        (?<![0-9])(?<year>[0-9]{4})-(?<month>0[1-9]|1[0-2])-(?<day>[0-9]{2})(?![0-9])
        | (?<![0-9.,:/])(?<day>[0-3]?[0-9])-(?<month>0[1-9]|1[0-2])-(?<year>[0-9]{4})(?![0-9])
        | (?<![0-9.,:/])(?<day>[0-3]?[0-9])(?:\s*[-–]\s*(?<last>[0-3]?[0-9]))?[./](?:(?<month>0?[1-9]|1[0-2])[./](?<year>[0-9]{4})|(?<month>0[1-9]|1[0-2]))(?![./]?[0-9])(?!\s*(?:zł|PLN|EUR|USD|GBP|CHF|CZK|[€$]))
        | (?<![0-9.,:/])(?<day>[0-3]?[0-9])(?:\s*(?:[-–]|do|i)\s*(?<last>[0-3]?[0-9]))?\s+(?<name>stycznia|lutego|marca|kwietnia|maja|czerwca|lipca|sierpnia|wrze[śs]nia|pa[źz]dziernika|listopada|grudnia)(?:\s+(?<year>[0-9]{4}))?(?![\p{L}0-9])
        """, RegexOptions.IgnoreCase | RegexOptions.IgnorePatternWhitespace | RegexOptions.CultureInvariant)]
    private static partial Regex Date();

    // Bills often leave out the currency: grosze after a comma, or a word such as "Razem:", then show that a number is an amount.
    [GeneratedRegex("""
        (?<![0-9.,])(?<whole>[0-9]{1,3}(?:[ \u00a0\u202f.][0-9]{3})+|[0-9]+)(?:[.,](?<part>[0-9]{1,2}))?(?![.,]?[0-9])[ \u00a0\u202f]*(?<currency>(?:PLN|zł|EUR|USD|GBP|CHF|CZK)(?!\p{L})|[€$])
        | (?<![0-9.,])(?<whole>[0-9]{1,3}(?:[ \u00a0\u202f.][0-9]{3})+|[0-9]+),(?<part>[0-9]{2})(?![.,]?[0-9])
        | (?<=(?<!\p{L})(?:kwot\p{L}*|zapłaty|razem|sum[ay]|cen[ay]|koszt|opłat[ay])[ \u00a0\u202f]*:?[ \u00a0\u202f]*)(?<whole>[0-9]{1,3}(?:[ \u00a0\u202f.][0-9]{3})+|[0-9]+)(?:[.,](?<part>[0-9]{1,2}))?(?![.,:/-]?[0-9])
        """, RegexOptions.IgnoreCase | RegexOptions.IgnorePatternWhitespace | RegexOptions.CultureInvariant)]
    private static partial Regex Money();
}
