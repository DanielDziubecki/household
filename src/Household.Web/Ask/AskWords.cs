using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Household.Web.Ask;

/// <summary>
/// The words of a question or a title filter, without those that say nothing about the subject.
/// PostgreSQL text search takes them exact and as optional Polish word beginnings; a title is compared here by the beginnings.
/// </summary>
internal sealed partial class AskWords(string question)
{
    // Words that say nothing about the subject and stand in almost every note. Written the way Fold writes them.
    private static readonly HashSet<string> Common = new(StringComparer.Ordinal)
    {
        "kiedy", "gdzie", "kto", "kogo", "komu", "kim", "czyj", "czyja", "czyje", "co", "czego", "czemu", "czym", "czy", "ile", "ilu", "jak", "dlaczego",
        "jaki", "jaka", "jakie", "jakim", "jakiej", "jakiego", "ktory", "ktora", "ktore", "ktorej", "ktorego", "ktorym",
        "jest", "sa", "byl", "byla", "bylo", "byly", "bedzie", "beda", "byc", "ma", "mam", "mamy", "maja", "moge", "mozna", "trzeba",
        "sie", "nie", "tak", "to", "ta", "te", "ten", "tego", "tej", "tym", "ja", "ty", "my", "on", "ona", "ono", "oni", "go", "je", "jej", "jego", "ich", "mi", "mnie", "nas", "nam",
        "na", "do", "od", "po", "za", "ze", "we", "dla", "bez", "pod", "nad", "przy", "przez", "przed", "oraz", "albo", "lub", "ale", "juz", "tu", "tam",
    };

    public string[] Exact { get; } = [.. Word().Matches(Fold(question)).Select(match => match.Value)
        .Where(word => (word.Length > 1 || char.IsDigit(word[0])) && !Common.Contains(word)).Distinct()];

    public string[] Prefixes => [.. Exact.Select(word => word.Length > 2 && word.All(char.IsLetter)
        ? word[..Math.Clamp(word.Length - 2, 3, 5)] : "")];

    private readonly string[] _beginnings = [.. Split(question).Where(word => word.Length > 1 && !Common.Contains(word)).Select(Beginning).Distinct()];

    /// <summary>Whether a title has every word, whatever its Polish ending, case and accents; no words at all match nothing.</summary>
    public bool AllIn(string title)
    {
        var words = Split(title);
        // A two-letter word ("OC") is only itself, never the beginning of another one.
        return _beginnings.Length > 0 && _beginnings.All(beginning => beginning.Length < 3 ? words.Contains(beginning)
            : words.Any(word => word.StartsWith(beginning, StringComparison.Ordinal)));
    }

    private static string Beginning(string word) => word[..Math.Min(word.Length, Math.Clamp(word.Length - 2, 3, 5))];

    // Unlike an exact search word, a title's number is split at its punctuation: "2026" finds "12/2026".
    private static HashSet<string> Split(string text) => [.. PlainWord().Matches(Fold(text)).Select(match => match.Value)];

    public static string Fold(string text)
    {
        var folded = new StringBuilder(text.Length);
        foreach (var character in text.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark)
            {
                // Unlike the other Polish letters, ł has no decomposition into a letter and an accent.
                folded.Append(char.ToLowerInvariant(character) is var lower && lower == 'ł' ? 'l' : lower);
            }
        }
        var ungrouped = GroupedDecimal().Replace(folded.ToString(), match =>
            match.Value.Replace(" ", "", StringComparison.Ordinal).Replace("\u00a0", "", StringComparison.Ordinal).Replace("\u202f", "", StringComparison.Ordinal));
        return DecimalComma().Replace(ungrouped, ".");
    }

    /// <summary>Folded text without the punctuation PostgreSQL would read as part of a path, an address or a negative number.</summary>
    public static string Searchable(string text) => Punctuation().Replace(Fold(text), " ");

    /// <summary>Searchable text of a passage, plus the parts of its dotted numbers, so "12.05" finds "12.05.2026" and "129" finds "129,75".</summary>
    public static string Document(string text)
    {
        var searchable = Searchable(text);
        var parts = DottedNumber().Matches(searchable).Select(match => match.Value.Split('.'))
            .SelectMany(number => number.Concat(number.Zip(number.Skip(1), (left, right) => $"{left}.{right}")));
        return string.Join(' ', parts.Prepend(searchable));
    }

    [GeneratedRegex(@"\p{Nd}+(?:\.\p{Nd}+)+")]
    private static partial Regex DottedNumber();

    // A dot between digits stays: it belongs to an amount or a date.
    [GeneratedRegex(@"[^\p{L}\p{Nd}.]|(?<!\p{Nd})\.|\.(?!\p{Nd})")]
    private static partial Regex Punctuation();

    [GeneratedRegex(@"[\p{L}\p{Nd}]+")]
    private static partial Regex PlainWord();

    [GeneratedRegex(@"[\p{L}\p{Nd}]+(?:[-./]\p{Nd}[\p{L}\p{Nd}]*)*")]
    private static partial Regex Word();

    [GeneratedRegex(@"(?<![\p{L}\p{Nd}])\p{Nd}{1,3}(?:[ \u00a0\u202f]\p{Nd}{3})+(?=[,.]\p{Nd})")]
    private static partial Regex GroupedDecimal();

    [GeneratedRegex(@"(?<=\p{Nd}),(?=\p{Nd})")]
    private static partial Regex DecimalComma();
}
