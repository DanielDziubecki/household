using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Household.Web.Ask;

/// <summary>The words of a question or a title filter, compared with a text by their beginnings, so Polish endings, case and accents don't matter.</summary>
internal sealed partial class AskWords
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

    private readonly string[] _beginnings;

    public AskWords(string question) => _beginnings = [.. Split(question).Where(word => word.Length > 1 && !Common.Contains(word)).Select(Beginning).Distinct()];

    public bool IsEmpty => _beginnings.Length == 0;

    public (int Words, int Letters) Score(string text)
    {
        var words = Split(text);
        // A two-letter word ("OC") is only itself, never the beginning of another one.
        var found = _beginnings.Where(beginning => beginning.Length < 3 ? words.Contains(beginning)
            : words.Any(word => word.StartsWith(beginning, StringComparison.Ordinal))).ToArray();
        return (found.Length, found.Sum(beginning => beginning.Length));
    }

    /// <summary>Whether the text has every word; no words at all match nothing.</summary>
    public bool AllIn(string text) => !IsEmpty && Score(text).Words == _beginnings.Length;

    private static string Beginning(string word) => word[..Math.Min(word.Length, Math.Clamp(word.Length - 2, 3, 5))];

    private static HashSet<string> Split(string text) => [.. Word().Matches(Fold(text)).Select(match => match.Value)];

    private static string Fold(string text)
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
        return folded.ToString();
    }

    [GeneratedRegex(@"[\p{L}\p{Nd}]+")]
    private static partial Regex Word();
}
