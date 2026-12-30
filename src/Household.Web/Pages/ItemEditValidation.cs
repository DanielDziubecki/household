using System.Globalization;
using System.Text.RegularExpressions;
using Household.Web.Data;
using Household.Web.Extraction;

namespace Household.Web.Pages;

public sealed partial class ItemEditModel
{
    private ExtractedItem ReadCorrection(SourceInfo source)
    {
        var events = Events.Index().Where(pair => !pair.Item.Removed).Select(pair => ReadEvent(pair.Item, pair.Index)).ToArray();
        var payments = Payments.Index().Where(pair => !pair.Item.Removed).Select(pair => ReadPayment(pair.Item, pair.Index)).ToArray();
        if (Item is not { } item)
        {
            return new(null, null, null, null, [], [], [], events, payments);
        }

        var type = Value("type") is { Length: > 0 } selected ? selected : null;
        string? rejection = null;
        if (type == KeepRejected && item.TypeRejection is not null)
        {
            type = item.TypeName;
            rejection = item.TypeRejection;
        }
        else if (type is not null && !Catalog.Contains(type))
        {
            Error("type", "Typ", "Tego typu nie ma na liście. Wybierz inny.");
        }
        else if (type == BuiltInItemTypes.Keepsake &&
            !ItemOutput.CanBeKeepsake(source.MediaType?.StartsWith("image/", StringComparison.Ordinal) == true, events.Length, payments.Length))
        {
            Error("type", "Typ", "Typ „Zdjęcia i pamiątki” jest tylko dla zdjęć bez wydarzeń i płatności. Wybierz inny.");
        }

        var title = ItemOutput.Text(Value("title").ReplaceLineEndings(" "));
        var summary = ItemOutput.Text(Value("summary").ReplaceLineEndings("\n"));
        var people = Value("people").ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (people.Any(person => ItemOutput.Label(person) is null))
        {
            Error("people", "Osoby", "Imię i nazwisko może mieć najwyżej 300 znaków i nie może zawierać znaków sterujących.");
        }
        var peopleReasons = people.SequenceEqual(Facts.People) ? Facts.PeopleReasons : null;

        var dates = Facts.Dates.Select((fact, index) =>
        {
            var key = Entry("date", index);
            var (date, time) = ReadDateAndTime(key, key + "-time", fact.Label);
            return new ExtractedDate(fact.Label, date, time, DateReason(date, fact.Date, fact.DateReason, time == fact.Time));
        }).ToArray();
        var amounts = Facts.Amounts.Select((fact, index) =>
        {
            var key = Entry("amount", index);
            var (amount, currency) = ReadAmount(key, key + "-currency", fact.Label, fact.Amount);
            return new ExtractedAmount(fact.Label, amount, currency, AmountReason(amount, currency, fact.Amount, fact.Currency, fact.AmountReason));
        }).ToArray();
        return new(type, rejection, title, summary, people, dates, amounts, events, payments, peopleReasons);
    }

    private ExtractedEvent ReadEvent(DraftRow<CalendarEvent> draft, int index)
    {
        var (key, row, _) = draft;
        var label = FormattableString.Invariant($"Wydarzenie {index + 1}");
        var name = ReadName(key, label);
        var (date, time) = ReadDateAndTime(key + "-date", key + "-time", label);
        var lastDay = ReadLastDay(key, date, label + ": ostatni dzień");
        var (reasons, lastDayReason) = ItemOutput.SplitReasons(row?.DateReason);
        reasons = DateReason(date, row?.Date, reasons, time == row?.Time && name == row?.Title);
        // An empty field can't be told from one nobody looked at, so only a given last day settles the doubt about it.
        return new(name, date, time, ItemOutput.JoinReasons(reasons, lastDay is null ? lastDayReason : null), lastDay);
    }

    private ExtractedPayment ReadPayment(DraftRow<Payment> draft, int index)
    {
        var (key, row, _) = draft;
        var label = FormattableString.Invariant($"Płatność {index + 1}");
        var name = ReadName(key, label);
        var date = ReadDate(key + "-date", label + ": termin");
        var (amount, currency) = ReadAmount(key + "-amount", key + "-currency", label, row?.Amount);
        return new(name, date, DateReason(date, row?.Date, row?.DateReason, name == row?.Title), amount, currency,
            AmountReason(amount, currency, row?.Amount, row?.Currency, row?.AmountReason));
    }

    private string ReadName(string key, string label)
    {
        key += "-name";
        var raw = Value(key).Trim();
        if (ItemOutput.Label(raw) is { } name)
        {
            return name;
        }
        Error(key, label + ": nazwa", raw.Length switch
        {
            0 => "Wpisz nazwę.",
            > 300 => "Nazwa może mieć najwyżej 300 znaków.",
            _ => "Nazwa nie może zawierać znaków sterujących.",
        });
        return "";
    }

    private DateOnly? ReadDate(string key, string label)
    {
        var value = Value(key).Trim();
        if (value.Length == 0)
        {
            return null;
        }
        if (ItemOutput.TryDate(value, "dd.MM.yyyy", out var date))
        {
            return date;
        }
        Error(key, label, $"Data „{value}” nie istnieje. Wpisz dzień, miesiąc i rok, na przykład 19.01.2027.");
        return null;
    }

    private DateOnly? ReadLastDay(string key, DateOnly? firstDay, string label)
    {
        var lastDay = ReadDate(key + "-end-date", label);
        // A wrong first day has its own error, and there is nothing to compare with until it is fixed.
        if (lastDay is null || Errors.ContainsKey(key + "-date"))
        {
            return lastDay;
        }
        if (firstDay is null)
        {
            Error(key + "-end-date", label, "Wpisz datę wydarzenia albo usuń ostatni dzień.");
        }
        else if (lastDay < firstDay)
        {
            Error(key + "-end-date", label, $"Ostatni dzień nie może być przed datą wydarzenia ({DateText(firstDay)}). Wpisz późniejszy dzień albo zostaw to pole puste.");
        }
        return lastDay;
    }

    private (DateOnly? Date, TimeOnly? Time) ReadDateAndTime(string dateKey, string timeKey, string label)
    {
        var date = ReadDate(dateKey, label + ": data");
        var value = Value(timeKey).Trim();
        if (value.Length == 0 || Errors.ContainsKey(dateKey))
        {
            return (date, null);
        }
        if (date is null)
        {
            Error(timeKey, label + ": godzina", "Wpisz datę albo usuń godzinę.");
        }
        else if (ItemOutput.TryTime(value, out var time))
        {
            return (date, time);
        }
        else
        {
            Error(timeKey, label + ": godzina", "Wpisz godzinę jak 10:30.");
        }
        return (date, null);
    }

    private (decimal? Amount, string? Currency) ReadAmount(string amountKey, string currencyKey, string label, decimal? previous)
    {
        var raw = Value(amountKey);
        var value = raw.Trim();
        var currency = ItemOutput.Text(Value(currencyKey));
        decimal? amount = null;
        if (value.Length > 0)
        {
            if (previous is not null && raw == AmountText(previous))
            {
                amount = previous;
            }
            else if (TypedAmount().IsMatch(value) && decimal.TryParse(value.Replace(" ", "", StringComparison.Ordinal)
                .Replace("\u00a0", "", StringComparison.Ordinal).Replace("\u202f", "", StringComparison.Ordinal).Replace(',', '.'),
                NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var parsed))
            {
                amount = parsed;
            }
            else
            {
                Error(amountKey, label + ": kwota", $"Nie można odczytać kwoty „{value}”. Tysiące oddziel spacją, a grosze przecinkiem lub kropką, na przykład 1 284,50.");
            }
        }
        else if (currency is not null)
        {
            Error(amountKey, label + ": kwota", "Wpisz kwotę albo usuń walutę.");
        }
        if (value.Length > 0 && currency is null)
        {
            Error(currencyKey, label + ": waluta", "Wpisz walutę, na przykład PLN.");
        }
        else if (currency is not null && !ItemOutput.IsCurrency(currency))
        {
            Error(currencyKey, label + ": waluta", "Waluta to trzy wielkie litery, na przykład PLN.");
        }
        return (amount, currency);
    }

    private static string? DateReason(DateOnly? date, DateOnly? previous, string? reason, bool otherwiseUnchanged) =>
        date is null ? (previous is null ? reason : null) ?? ItemOutput.MissingDate : date == previous && otherwiseUnchanged ? reason : null;

    private static string? AmountReason(decimal? amount, string? currency, decimal? previous, string? previousCurrency, string? reason) =>
        amount is null ? (previous is null ? reason : null) ?? ItemOutput.MissingAmount :
        amount == previous && currency == previousCurrency ? reason : null;

    private void Error(string key, string label, string message) => Errors.Add(key, new(label, message));

    [GeneratedRegex(@"\A-?(?:[0-9]+|[0-9]{1,3}(?:[ \u00a0\u202f][0-9]{3})+)(?:[,.][0-9]{1,2})?\z")]
    private static partial Regex TypedAmount();
}
