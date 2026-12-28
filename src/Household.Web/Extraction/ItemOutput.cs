using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Household.Web.Extraction;

internal static partial class ItemOutput
{
    public const string MissingDate = "Nie odczytano daty.";
    public const string MissingAmount = "Nie odczytano kwoty lub waluty.";

    public static bool CanBeKeepsake(bool isImage, int events, int payments) => isImage && events == 0 && payments == 0;

    public static bool TryDate(string value, string format, out DateOnly date) =>
        DateOnly.TryParseExact(value, format, CultureInfo.InvariantCulture, DateTimeStyles.None, out date);

    public static bool TryTime(string value, out TimeOnly time) =>
        TimeOnly.TryParseExact(value, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out time);

    public static bool IsCurrency(string currency) => currency.Length == 3 && currency.All(char.IsAsciiLetterUpper);

    public static string? Label(string? value) => Text(value) is { Length: <= 300 } label && !label.Any(char.IsControl) ? label : null;

    public static ExtractedItem Read(string json, bool isPhotoCandidate, TypeCatalog catalog, JsonSerializerOptions options)
    {
        var item = JsonSerializer.Deserialize<ModelItem>(json, options) ?? throw Invalid();
        var (type, rejection) = Classify(item.TypeMatches, catalog);
        if (type == BuiltInItemTypes.Keepsake && (!isPhotoCandidate || item.IsKeepsakePhoto.ValueKind != JsonValueKind.True ||
            !CanBeKeepsake(isPhotoCandidate, item.Events.Length, item.Payments.Length)))
        {
            type = null;
        }
        var people = item.People.Select(name => ReadLabel(name, "Nieustalona osoba", "Model podał nieprawidłowe imię lub nazwisko.")).ToArray();
        return new(type, rejection, Text(item.Title), Text(item.Summary), people.Select(person => person.Value).ToArray(),
            item.Dates.Select(fact => ToDate(fact, "Data bez nazwy")).ToArray(), item.Amounts.Select(ToAmount).ToArray(),
            item.Events.Select(fact => ToDate(fact, "Wydarzenie bez nazwy")).ToArray(), item.Payments.Select(ToPayment).ToArray(),
            people.Select(person => person.Reason).ToArray(),
            type is null && rejection is null ? ReadSuggestion(item.TypeSuggestion) : null);
    }

    // Keep a supplied name even without a description so Home can check it against the current catalog.
    private static ItemType? ReadSuggestion(JsonElement suggestion)
    {
        var name = TypeCatalog.CleanName(Property("name"));
        var description = TypeCatalog.CleanDescription(Property("description"));
        return name.Length > 0 ? new(name, description) : null;

        string? Property(string property) => suggestion.ValueKind == JsonValueKind.Object &&
            suggestion.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    }

    private static (string? Type, string? Rejection) Classify(JsonElement matches, TypeCatalog catalog)
    {
        if (matches.ValueKind != JsonValueKind.Array)
        {
            return (null, "Model nie podał listy dopasowań typu.");
        }
        var names = matches.EnumerateArray().Select(value => value.ValueKind == JsonValueKind.String ? value.GetString() : null).ToArray();
        if (names.Length > 1)
        {
            var listed = string.Join(", ", names.Select(name => name is null ? "(nieprawidłowa nazwa)" : $"„{name}”"));
            return (null, FormattableString.Invariant($"Model podał więcej niż jeden typ ({names.Length}): {listed}."));
        }
        return names switch
        {
            [] => (null, null),
            [string name] when catalog.Contains(name) => (name, null),
            [string name] => (null, $"Model podał typ „{name}”, którego nie ma na liście."),
            _ => (null, "Model nie podał prawidłowej nazwy typu."),
        };
    }

    private static ExtractedDate ToDate(ModelDate? fact, string placeholder)
    {
        if (fact is null)
        {
            throw Invalid();
        }
        var (label, labelReason) = ReadLabel(fact.Label, placeholder);
        var (date, dateReason) = ReadDate(fact.Date, fact.DateReason);
        var (time, timeReason) = date.HasValue ? ReadTime(fact.Time) : (null, null);
        return new(label, date, time, Join(labelReason, dateReason, timeReason));
    }

    private static ExtractedAmount ToAmount(ModelAmount? fact)
    {
        if (fact is null)
        {
            throw Invalid();
        }
        var (label, labelReason) = ReadLabel(fact.Label, "Kwota bez nazwy");
        var (amount, currency, amountReason) = ReadAmount(fact.Amount, fact.Currency, fact.AmountReason);
        return new(label, amount, currency, Join(labelReason, amountReason));
    }

    private static ExtractedPayment ToPayment(ModelPayment? fact)
    {
        if (fact is null)
        {
            throw Invalid();
        }
        var (label, labelReason) = ReadLabel(fact.Label, "Płatność bez nazwy");
        var (date, dateReason) = ReadDate(fact.Date, fact.DateReason);
        var (amount, currency, amountReason) = ReadAmount(fact.Amount, fact.Currency, fact.AmountReason);
        return new(label, date, Join(labelReason, dateReason), amount, currency, amountReason);
    }

    private static (DateOnly? Value, string? Reason) ReadDate(string? value, string? reason)
    {
        if (Text(reason) is { } uncertainty)
        {
            return (null, uncertainty);
        }
        if (value is null)
        {
            return (null, MissingDate);
        }
        return TryDate(value, "yyyy-MM-dd", out var date)
            ? (date, null) : (null, "Model podał nieprawidłową datę.");
    }

    private static (TimeOnly? Value, string? Reason) ReadTime(string? value)
    {
        if (value is null)
        {
            return (null, null);
        }
        return TryTime(value, out var time)
            ? (time, null) : (null, "Model podał nieprawidłową godzinę.");
    }

    private static (decimal? Value, string? Currency, string? Reason) ReadAmount(JsonElement value, string? currency, string? reason)
    {
        if (Text(reason) is { } uncertainty)
        {
            return (null, null, uncertainty);
        }
        var amount = Number(value);
        var amountReason = amount is null && value.ValueKind != JsonValueKind.Null ? "Model podał nieprawidłową kwotę." : null;
        var currencyReason = currency is null || IsCurrency(currency)
            ? null : "Model podał nieprawidłową walutę.";
        if (Join(amountReason, currencyReason) is { } invalid)
        {
            return (null, null, invalid);
        }
        return amount is null || currency is null ? (null, null, MissingAmount) : (amount, currency, null);
    }

    /// <summary>Reads a JSON number, also inside a string. Anything else, such as "12,50", is not guessed.</summary>
    private static decimal? Number(JsonElement value)
    {
        var raw = value.GetRawText();
        var text = value.ValueKind == JsonValueKind.String ? raw[1..^1] : raw;
        return JsonNumber().IsMatch(text) && decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
            ? number : null;
    }

    private static (string Value, string? Reason) ReadLabel(string? value, string placeholder, string reason = "Model podał nieprawidłową nazwę.") =>
        Label(value) is { } label ? (label, null) : (placeholder, reason);

    private static string? Join(params string?[] reasons) => Text(string.Join(' ', reasons.Where(reason => reason is not null)));

    public static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static FormatException Invalid() => new("Invalid extracted facts.");

    [GeneratedRegex(@"\A-?(0|[1-9][0-9]*)(\.[0-9]+)?([eE][+-]?[0-9]+)?\z")]
    private static partial Regex JsonNumber();

    private sealed record ModelItem(string? Title, string? Summary, string[] People, ModelDate[] Dates, ModelAmount[] Amounts,
        ModelDate[] Events, ModelPayment[] Payments, JsonElement TypeMatches = default, JsonElement IsKeepsakePhoto = default,
        JsonElement TypeSuggestion = default);
    private sealed record ModelDate(string Label, string? Date, string? Time, string? DateReason);
    private sealed record ModelAmount(string Label, JsonElement Amount, string? Currency, string? AmountReason);
    private sealed record ModelPayment(string Label, string? Date, string? DateReason, JsonElement Amount, string? Currency, string? AmountReason);
}
