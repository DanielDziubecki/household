using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Household.Web.Calendar;
using Household.Web.Data;

namespace Household.Web.Push;

public static partial class SharedEventAlertText
{
    private static readonly CultureInfo Polish = CultureInfo.GetCultureInfo("pl-PL");
    // Upper case only: in lower case many codes are ordinary words, such as "nad" (NAD) or "top" (TOP).
    private static readonly HashSet<string> CurrencyCodes = CultureInfo.GetCultures(CultureTypes.SpecificCultures)
        .Select(culture => new RegionInfo(culture.Name).ISOCurrencySymbol).ToHashSet(StringComparer.Ordinal);

    public static string? Compose(Guid itemId, IEnumerable<CalendarEvent> events, DateTimeOffset now)
    {
        var today = HomeCalendar.WarsawDay(now);
        var next = events.Where(row => row.Date.HasValue).OrderByDescending(row => row.Date >= today)
            .ThenBy(row => row.Date).ThenBy(row => row.Time ?? TimeOnly.MaxValue).ThenBy(row => row.Id).FirstOrDefault();
        if (next?.Date is not { } date)
        {
            return null;
        }

        return JsonSerializer.Serialize(new
        {
            title = IsSafeName(next.Title) ? next.Title : "Nowe wspólne wydarzenie",
            body = date.ToString("d MMMM yyyy", Polish),
            itemUrl = $"/items/{itemId:D}",
        });
    }

    /// <summary>False for a name that may hold an amount or copied text; a push then shows a generic name.</summary>
    internal static bool IsSafeName(string name)
    {
        var characters = 0;
        foreach (var rune in name.EnumerateRunes())
        {
            if (++characters > 60 || Rune.IsNumber(rune) || Rune.GetUnicodeCategory(rune) == UnicodeCategory.CurrencySymbol)
            {
                return false;
            }
        }
        return !string.IsNullOrWhiteSpace(name) && !CurrencyWord().IsMatch(name)
            && !Words().Matches(name).Any(word => CurrencyCodes.Contains(word.Value));
    }

    [GeneratedRegex(@"\b(?:zł|złot(?:y|e|ych|ego|emu|ym|ymi)|złotów\w+|grosz\w*|euro|cent(?:s|a|y|ów|em|ami|ach)?|dolar\w*|dollars?|funt\w*|pounds?|francs?|koron(?:a|y|ę|ie|ą|ami|ach)?|jen(?:y|a|ów|em|ami|ach)?|yen|yuan|juan\w*|rubel|rubl\w*|rupe\w*|pln|eur|usd|gbp|chf|czk|sek|nok|dkk|huf|uah|jpy|cny|cad|aud"
        // A capital letter alone is the first name: "Urodziny Franka".
        + @"|(?-i:frank(?:i|a|ów|owi|om|iem|ach|ami|u)?|FRANK(?:I|A|ÓW|OWI|OM|IEM|ACH|AMI|U)?))\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CurrencyWord();

    [GeneratedRegex(@"\b[A-Za-z]{3}\b", RegexOptions.CultureInvariant)]
    private static partial Regex Words();
}
