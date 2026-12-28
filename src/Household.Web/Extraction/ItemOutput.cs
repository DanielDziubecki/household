using System.Globalization;
using System.Text.Json;

namespace Household.Web.Extraction;

internal static class ItemOutput
{
    public static ExtractedItem Read(string json, bool isPhotoCandidate, JsonSerializerOptions options)
    {
        var item = JsonSerializer.Deserialize<ModelItem>(json, options) ?? throw Invalid();
        var (type, rejection) = Classify(item.TypeMatches);
        if (type == BuiltInItemTypes.Keepsake && (!isPhotoCandidate || item.IsKeepsakePhoto.ValueKind != JsonValueKind.True ||
            item.Events.Length > 0 || item.Payments.Length > 0))
        {
            type = null;
        }
        return new(type, rejection, Text(item.Title), Text(item.Summary), item.People.Select(Label).ToArray(),
            item.Dates.Select(ToDate).ToArray(), item.Amounts.Select(ToAmount).ToArray(),
            item.Events.Select(ToDate).ToArray(), item.Payments.Select(ToPayment).ToArray());
    }

    private static (string? Type, string? Rejection) Classify(JsonElement matches)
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
            [string name] when BuiltInItemTypes.Contains(name) => (name, null),
            [string name] => (null, $"Model podał typ „{name}”, którego nie ma na liście."),
            _ => (null, "Model nie podał prawidłowej nazwy typu."),
        };
    }

    private static ExtractedDate ToDate(ModelDate? fact)
    {
        if (fact is null)
        {
            throw Invalid();
        }
        var (date, reason) = ReadDate(fact.Date, fact.DateReason);
        return new(Label(fact.Label), date, date.HasValue ? Time(fact.Time) : null, reason);
    }

    private static ExtractedAmount ToAmount(ModelAmount? fact)
    {
        if (fact is null)
        {
            throw Invalid();
        }
        var (amount, currency, reason) = ReadAmount(fact.Amount, fact.Currency, fact.AmountReason);
        return new(Label(fact.Label), amount, currency, reason);
    }

    private static ExtractedPayment ToPayment(ModelPayment? fact)
    {
        if (fact is null)
        {
            throw Invalid();
        }
        var (date, dateReason) = ReadDate(fact.Date, fact.DateReason);
        var (amount, currency, amountReason) = ReadAmount(fact.Amount, fact.Currency, fact.AmountReason);
        return new(Label(fact.Label), date, dateReason, amount, currency, amountReason);
    }

    private static (DateOnly? Value, string? Reason) ReadDate(string? value, string? reason)
    {
        if (Text(reason) is { } uncertainty)
        {
            return (null, uncertainty);
        }
        if (value is null)
        {
            return (null, "Nie odczytano daty.");
        }
        return DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? (date, null) : throw Invalid();
    }

    private static (decimal? Value, string? Currency, string? Reason) ReadAmount(decimal? value, string? currency, string? reason)
    {
        if (Text(reason) is { } uncertainty)
        {
            return (null, null, uncertainty);
        }
        if (value is null || currency is null)
        {
            return (null, null, "Nie odczytano kwoty lub waluty.");
        }
        return currency.Length == 3 && currency.All(char.IsAsciiLetterUpper) ? (value, currency, null) : throw Invalid();
    }

    private static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string Label(string? value) => Text(value) is { Length: <= 300 } label && !label.Any(char.IsControl)
        ? label : throw Invalid();

    private static TimeOnly? Time(string? value) => value is null ? null :
        TimeOnly.TryParseExact(value, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time) ? time : throw Invalid();

    private static FormatException Invalid() => new("Invalid extracted facts.");

    private sealed record ModelItem(string? Title, string? Summary, string[] People, ModelDate[] Dates, ModelAmount[] Amounts,
        ModelDate[] Events, ModelPayment[] Payments, JsonElement TypeMatches = default, JsonElement IsKeepsakePhoto = default);
    private sealed record ModelDate(string Label, string? Date, string? Time, string? DateReason);
    private sealed record ModelAmount(string Label, decimal? Amount, string? Currency, string? AmountReason);
    private sealed record ModelPayment(string Label, string? Date, string? DateReason, decimal? Amount, string? Currency, string? AmountReason);
}
