using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;

namespace Household.Web.Extraction;

public enum PageUnreadableReason
{
    NoUsableContent,
    SignInRequired,
}

/// <param name="UnreadableReason">Why there is no text, or null for a readable page.</param>
/// <param name="PageText">The page's own text and labeled facts, without links or markup.</param>
/// <param name="ExtractionText">The note's prose followed by <paramref name="PageText"/>.</param>
public sealed record PageReading(PageUnreadableReason? UnreadableReason, string? PageText, string? ExtractionText);

/// <summary>Turns supplied HTML into inert text: nothing is loaded, followed, submitted or executed.</summary>
public static partial class HtmlPageReader
{
    /// <summary>A page with a password field and no more words than this around it is a sign-in gate.</summary>
    private const int MaxSignInGateWords = 30;

    private static readonly HashSet<string> Unread = new(StringComparer.Ordinal)
    {
        "style", "noscript", "template", "iframe", "object", "embed", "svg", "canvas", "audio", "video",
    };

    private static readonly HashSet<string> Inline = new(StringComparer.Ordinal)
    {
        "a", "abbr", "b", "bdi", "bdo", "cite", "code", "data", "del", "dfn", "em", "font", "i", "img", "ins", "kbd", "label", "mark",
        "q", "s", "samp", "small", "span", "strong", "sub", "sup", "time", "u", "var", "wbr",
    };

    private static readonly string[] MetaFacts =
    [
        "title", "description", "site_name", "date", "time", "price", "currency", "amount", "availability", "location", "address", "locality",
    ];

    private static readonly HashSet<string> ResourceKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "image", "logo", "photo", "thumbnail", "sameAs", "hasMap", "target", "urlTemplate", "potentialAction", "mainEntityOfPage", "identifier",
    };

    /// <param name="html">Already decoded and bounded HTML.</param>
    /// <param name="noteProse">The prose from <see cref="NoteLinkParser.Parse"/>.</param>
    public static PageReading Read(string html, string noteProse)
    {
        var content = Walk(html, withFacts: true);
        if (content.AsksForPassword && content.MainWords <= MaxSignInGateWords)
        {
            return new PageReading(PageUnreadableReason.SignInRequired, null, null);
        }

        var lines = content.Facts.Distinct().Concat(content.Lines()).ToList();
        if (lines.Count == 0)
        {
            return new PageReading(PageUnreadableReason.NoUsableContent, null, null);
        }

        var pageText = string.Join('\n', lines);
        return new PageReading(null, pageText, string.IsNullOrWhiteSpace(noteProse) ? pageText : $"{noteProse}\n\n{pageText}");
    }

    // Walks without recursion, so a deeply nested page cannot exhaust the stack.
    private static PageContent Walk(string html, bool withFacts)
    {
        // The parser alone has no browsing context: no resource loader and no script engine.
        using var document = new HtmlParser().ParseDocument(html);
        var content = new PageContent();
        INode? node = document.DocumentElement;
        while (node is not null)
        {
            if (Enter(node, content, withFacts) && node.FirstChild is { } child)
            {
                node = child;
                continue;
            }

            while (node is not null && node.NextSibling is null)
            {
                node = node.Parent;
                Leave(node, content);
            }

            node = node?.NextSibling;
        }

        return content;
    }

    /// <summary>Returns whether to read the node's children; only then is <see cref="Leave"/> called for it.</summary>
    private static bool Enter(INode node, PageContent content, bool withFacts)
    {
        if (node is IText text)
        {
            content.AddText(text.Data);
            return false;
        }

        if (node is not IElement element || Unread.Contains(element.LocalName))
        {
            return false;
        }

        switch (element.LocalName)
        {
            case "title" when withFacts:
                content.AddFact("title", element.TextContent);
                return false;
            case "meta" when withFacts:
                AddMeta(element, content);
                return false;
            case "script" when withFacts && IsJsonLd(element):
                AddJsonLd(element.TextContent, content);
                return false;
            case "title" or "meta" or "script":
                return false;
            case "input":
                content.AsksForPassword |= content is { Hidden: 0, Chrome: 0 } && !element.HasAttribute("hidden") &&
                    string.Equals(element.GetAttribute("type"), "password", StringComparison.OrdinalIgnoreCase);
                return false;
        }

        if (!element.HasChildNodes)
        {
            content.AddBreak(element);
            return false;
        }

        content.Move(element, 1);
        return true;
    }

    private static void Leave(INode? node, PageContent content)
    {
        if (node is IElement element)
        {
            content.Move(element, -1);
        }
    }

    private static void AddMeta(IElement element, PageContent content)
    {
        var name = element.GetAttribute("property") ?? element.GetAttribute("itemprop");
        if (name is null && element.GetAttribute("name") is { } plain &&
            (plain.Equals("description", StringComparison.OrdinalIgnoreCase) || plain.StartsWith("og:", StringComparison.OrdinalIgnoreCase)))
        {
            name = plain;
        }

        if (name is not null && element.GetAttribute("content") is { } value &&
            MetaFacts.Any(fact => name.Contains(fact, StringComparison.OrdinalIgnoreCase)))
        {
            content.AddFact(name.Trim(), value);
        }
    }

    private static bool IsJsonLd(IElement script) =>
        script.GetAttribute("type")?.Trim().StartsWith("application/ld+json", StringComparison.OrdinalIgnoreCase) == true;

    private static void AddJsonLd(string json, PageContent content)
    {
        var facts = new List<(string Label, string Value)>();
        try
        {
            using var document = JsonDocument.Parse(json);
            CollectFacts(document.RootElement, "", facts);
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            // Malformed JSON, or a string with invalid Unicode: the whole block is unusable, the rest of the page is not.
            return;
        }

        foreach (var (label, value) in facts)
        {
            content.AddFact(label, value);
        }
    }

    // JsonDocument refuses nesting deeper than 64, which bounds this recursion.
    private static void CollectFacts(JsonElement element, string label, List<(string Label, string Value)> facts)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    if (property.Name is "@graph" or "@value" or "@list" or "@set")
                    {
                        CollectFacts(property.Value, label, facts);
                    }
                    else if (!property.Name.StartsWith('@') && !ResourceKeys.Contains(property.Name) &&
                        !property.Name.EndsWith("url", StringComparison.OrdinalIgnoreCase))
                    {
                        // An expanded name such as http://schema.org/price is labeled by its last part.
                        var name = property.Name[(property.Name.LastIndexOfAny(['/', '#', ':']) + 1)..];
                        CollectFacts(property.Value, label.Length == 0 ? name : $"{label}.{name}", facts);
                    }
                }

                break;
            case JsonValueKind.Array:
                foreach (var entry in element.EnumerateArray())
                {
                    CollectFacts(entry, label, facts);
                }

                break;
            case JsonValueKind.String:
                var value = element.GetString() ?? "";
                // A schema.org address is a term, such as EventCancelled; any other address is removed as a link.
                facts.Add((label, SchemaTerm().Match(value) is { Success: true } term ? term.Groups[1].Value : value));
                break;
            case JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False:
                facts.Add((label, element.GetRawText()));
                break;
        }
    }

    [GeneratedRegex(@"^\s*https?://(?:www\.)?schema\.org/([A-Za-z0-9]+)/?\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SchemaTerm();

    private sealed class PageContent
    {
        private readonly StringBuilder _text = new();
        private int _controls;

        public List<string> Facts { get; } = [];
        public bool AsksForPassword { get; set; }
        public int MainWords { get; private set; }
        public int Hidden { get; private set; }
        public int Chrome { get; private set; }

        public void AddText(string text)
        {
            if (Hidden > 0)
            {
                return;
            }

            foreach (var character in text)
            {
                _text.Append(char.IsWhiteSpace(character) ? ' ' : character);
            }

            if (Chrome == 0 && _controls == 0)
            {
                MainWords += text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Count(word => word.Any(char.IsLetterOrDigit));
            }
        }

        public void AddFact(string label, string value)
        {
            // Publishers put HTML inside metadata and JSON-LD strings; keep only its text.
            var text = value.AsSpan().ContainsAny('<', '&') ? string.Join(' ', Walk(value, withFacts: false).Lines()) : CleanLine(value);
            // A lone path or fragment is a resource target, not a fact.
            if (text.Any(char.IsLetterOrDigit) && !(text[0] is '/' or '#' && !text.Contains(' ')))
            {
                Facts.Add(label.Length == 0 ? text : $"{label}: {text}");
            }
        }

        public void AddBreak(IElement element)
        {
            if (!Inline.Contains(element.LocalName))
            {
                _text.Append(element.LocalName is "td" or "th" ? ' ' : '\n');
            }
        }

        /// <summary>Enters (1) or leaves (-1) an element, keeping count of the open ones that change how text is read.</summary>
        public void Move(IElement element, int step)
        {
            AddBreak(element);
            Hidden += element.HasAttribute("hidden") || (element.LocalName == "dialog" && !element.HasAttribute("open")) ? step : 0;
            Chrome += element.LocalName is "header" or "nav" or "footer" or "aside" ? step : 0;
            _controls += element.LocalName is "label" or "button" ? step : 0;
        }

        public IEnumerable<string> Lines() => _text.ToString().Split('\n').Select(CleanLine).Where(line => line.Any(char.IsLetterOrDigit));

        private static string CleanLine(string line) =>
            string.Join(' ', NoteLinkParser.RemoveLinks(line, out _).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }
}
