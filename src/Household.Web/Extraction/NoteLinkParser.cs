using System.Text;
using System.Text.RegularExpressions;

namespace Household.Web.Extraction;

/// <param name="Original">The note exactly as typed.</param>
/// <param name="Link">The first explicit HTTP(S) link; selecting it does not authorize fetching it.</param>
/// <param name="Prose">The note without any web link; unchanged when it has none.</param>
public sealed record ParsedNote(string Original, Uri? Link, string Prose);

public static partial class NoteLinkParser
{
    private const string TrailingPunctuation = ".,;:!?)]}'…”’»*";
    private static readonly string[] Wrappers = ["()", "[]", "{}", "<>", "\"\"", "''", "„”", "“”", "«»", "**"];

    public static ParsedNote Parse(string note)
    {
        var prose = RemoveLinks(note, out var link);
        return new ParsedNote(note, link, prose);
    }

    /// <summary>Removes every explicit web link with the punctuation that only wrapped it.</summary>
    internal static string RemoveLinks(string text, out Uri? first)
    {
        first = null;
        var kept = new StringBuilder(text.Length);
        var position = 0;
        foreach (Match match in LinkToken().Matches(text))
        {
            var address = TrimPunctuation(match.Value);
            if (!Uri.TryCreate(address, UriKind.Absolute, out var link) || link.Host.Length == 0)
            {
                continue;
            }

            first ??= link;
            kept.Append(text, position, match.Index - position);
            position = match.Index + address.Length;
            while (kept.Length > 0 && position < text.Length && Wrappers.Any(pair => pair[0] == kept[^1] && pair[1] == text[position]))
            {
                kept.Length--;
                position++;
            }

            var end = kept.Length;
            while (kept.Length > 0 && kept[^1] is ' ' or '\t')
            {
                kept.Length--;
            }

            if (kept.Length < end && position < text.Length && char.IsLetterOrDigit(text[position]))
            {
                kept.Append(' ');
            }
        }

        if (first is null)
        {
            return text;
        }

        var prose = kept.Append(text, position, text.Length - position).ToString().Trim();
        return prose.Any(char.IsLetterOrDigit) ? prose : "";
    }

    private static string TrimPunctuation(string address)
    {
        // A closing bracket that the address itself opened belongs to it, as in /wiki/Rejs_(film).
        var unopened = address.Count(character => character == ')') - address.Count(character => character == '(');
        var length = address.Length;
        while (length > 0 && TrailingPunctuation.Contains(address[length - 1]) && (address[length - 1] != ')' || unopened-- > 0))
        {
            length--;
        }

        return address[..length];
    }

    // "](" ends a Markdown link's text, so its label and target are two links.
    [GeneratedRegex("""https?://(?:(?!\]\()[^\s<>"])+""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LinkToken();
}
