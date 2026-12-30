using System.Text.RegularExpressions;

namespace Household.Web.Ask;

/// <summary>Checks what the model wrote against the passages it was given.</summary>
internal static partial class QuoteCheck
{
    /// <summary>Every quote stands in the passage it names, and every number in the answer stands in a quote.</summary>
    public static bool Supports(string answer, IReadOnlyList<OpenRouterAnswerReader.Quote> quotes, Func<string, string?> passage) =>
        quotes.Count > 0
        && quotes.All(quote => quote.Text.Any(char.IsLetterOrDigit) && passage(quote.Reference) is { } text && Contains(text, quote.Text))
        && Number().Matches(answer).All(number => quotes.Any(quote => Contains(quote.Text, number.Value)));

    // Never cuts a number: "50" is not in "500 zł", and "10" is not in "10:30".
    private static bool Contains(string text, string part) => Regex.IsMatch(Flatten(text),
        $@"(?<!\p{{Nd}}(?=\p{{Nd}})|\p{{Nd}}[.,:](?=\p{{Nd}})){Regex.Escape(Flatten(part))}(?<!\p{{Nd}}(?=[.,:]?\p{{Nd}}))", RegexOptions.CultureInvariant);

    private static string Flatten(string text) => Space().Replace(text, " ").Trim();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Space();

    [GeneratedRegex(@"\p{Nd}+(?:[.,:]\p{Nd}+)*")]
    private static partial Regex Number();
}
