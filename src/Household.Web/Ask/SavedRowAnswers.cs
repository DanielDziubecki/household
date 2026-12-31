using System.Globalization;
using Household.Web.Calendar;
using Household.Web.Data;
using Household.Web.Pages;
using Microsoft.EntityFrameworkCore;

namespace Household.Web.Ask;

internal sealed record CalculationIntent(string Operation, DateOnly? From = null, DateOnly? Through = null, string? Title = null, string? Status = null)
{
    public bool IsValid => (From is null ? Through is null : Through >= From)
        && (Title is null || (!string.IsNullOrWhiteSpace(Title) && Title.Length <= AskResult.QuestionLimit && !Title.Any(char.IsControl)))
        && Operation switch
        {
            "count_events" or "event_dates" => Status is null,
            "total_payments" => Status is null or "paid" or "unpaid" or "overdue",
            "due_payments" => Status is null or "unpaid" or "overdue",
            _ => false,
        };
}

public sealed record CalculatedAnswer(string Scope, IReadOnlyList<string> Figures, IReadOnlyList<CalculatedRow> Rows,
    string RowLabel = "Z czego to wynika", bool Words = false, CalculatedStart? Start = null, string? Note = null, bool Partial = false)
{
    /// <summary>The title filter fits no visible row, whatever its period or status, so a note may still know the answer.</summary>
    public bool TitleNotFound { get; init; }
}

public sealed record CalculatedStart(string Iso, string Label, bool IsRange)
{
    public string Prefix => IsRange ? "Początek: " : "";
}

public sealed record CalculatedRow(Guid SourceId, string Title, IReadOnlyList<string> Details,
    string? Amount = null, string? Badge = null, string? DueIso = null)
{
    public string Url => $"/items/{SourceId:D}";
    public const string UnknownAmount = "Nie ustalono";
}

public sealed class SavedRowAnswers(HouseholdDbContext database)
{
    internal Task<CalculatedAnswer> AnswerAsync(CalculationIntent intent, DateOnly today, CancellationToken cancellationToken) =>
        intent.Operation is "count_events" or "event_dates"
            ? EventsAsync(intent, today, cancellationToken) : PaymentsAsync(intent, today, cancellationToken);

    private async Task<CalculatedAnswer> EventsAsync(CalculationIntent intent, DateOnly today, CancellationToken cancellationToken)
    {
        var words = TitleWords(intent);
        var events = database.Events.AsNoTracking().Where(row => row.Date.HasValue);
        if (intent.From is { } from && intent.Through is { } through)
        {
            // An event's last day belongs to the event, just as on the Home calendar.
            events = events.Where(row => row.Date <= through && (row.EndDate ?? row.Date) >= from);
        }
        var matches = await (from row in events
                             join source in database.Sources on row.SourceId equals source.Id
                             orderby row.Date, row.Time, source.IntakeAt, row.Id
                             select new
                             {
                                 Row = row,
                                 ItemTitle = database.Items.Where(item => item.SourceId == source.Id).Select(item => item.Title).FirstOrDefault(),
                             }).ToListAsync(cancellationToken);
        if (words is not null)
        {
            matches.RemoveAll(match => !words.AllIn(match.Row.Title));
        }
        var scope = "Wydarzenia" + TitleScope(intent) + (intent.From is { } first ? " w dniach " + EventDateRange.Label(first, intent.Through)
            : intent.Title is null ? " z zapisaną datą" : "");
        var rows = matches.GroupBy(match => match.Row.SourceId).Select(group =>
        {
            var only = group.Count() == 1;
            return new CalculatedRow(group.Key, only ? group.First().Row.Title : ItemTitle(group.First().ItemTitle, group.First().Row.Title),
                [.. group.Select(match => (only ? "" : match.Row.Title + ": ") + EventDetail(match.Row, today))]);
        }).ToArray();
        if (matches.Count == 0)
        {
            var dates = intent.Operation == "event_dates";
            return new(scope, [dates ? "Nie ma zapisanej daty" : Plural(0, "wydarzenie", "wydarzenia", "wydarzeń")], [], Words: dates)
            {
                TitleNotFound = words is not null && !(await database.Events.Where(row => row.Date.HasValue)
                    .Select(row => row.Title).ToListAsync(cancellationToken)).Any(words.AllIn),
            };
        }
        if (intent.Operation == "event_dates" && matches.Count == 1)
        {
            var row = matches[0].Row;
            var date = row.Date.GetValueOrDefault();
            return new(scope, [EventDateRange.Label(date, row.EndDate)], [new(row.SourceId, row.Title, [])],
                Start: new(ItemModel.DateTimeAttribute(date, row.Time), $"{ItemModel.Weekday(date)}, {TimeLabel(row.Time)}",
                    EventDateRange.IsRange(date, row.EndDate)));
        }
        return new(scope, [Plural(matches.Count, "wydarzenie", "wydarzenia", "wydarzeń")], rows,
            intent.Operation == "event_dates" ? "Terminy" : "Z czego to wynika");
    }

    private async Task<CalculatedAnswer> PaymentsAsync(CalculationIntent intent, DateOnly today, CancellationToken cancellationToken)
    {
        var words = TitleWords(intent);
        var due = intent.Operation == "due_payments";
        var payments = VisiblePayments.Ordered(database, due);
        payments = intent.Status switch
        {
            "paid" => payments.Where(match => match.Payment.IsPaid),
            "unpaid" => payments.Where(match => !match.Payment.IsPaid),
            "overdue" => payments.Where(match => !match.Payment.IsPaid && match.Payment.Date < today),
            _ => payments,
        };
        if (intent.From is { } from && intent.Through is { } through)
        {
            payments = payments.Where(match => match.Payment.Date >= from && match.Payment.Date <= through);
        }
        var matches = await payments.Select(match => new
        {
            match.Payment,
            ItemTitle = database.Items.Where(item => item.SourceId == match.Payment.SourceId).Select(item => item.Title).FirstOrDefault(),
        }).ToListAsync(cancellationToken);
        if (words is not null)
        {
            matches.RemoveAll(match => !words.AllIn(match.Payment.Title));
        }
        var status = due ? intent.Status ?? "unpaid" : intent.Status;
        var scope = (status switch
        {
            "paid" => "Zapłacone rachunki",
            "unpaid" or "overdue" => "Niezapłacone rachunki",
            _ => "Wszystkie rachunki",
        }) + TitleScope(intent);
        if (intent.From is { } start)
        {
            scope += " z terminem " + EventDateRange.Label(start, intent.Through);
        }
        else if (due && status != "overdue")
        {
            scope += " z zapisanym terminem";
        }
        else if (status is null && intent.Title is null)
        {
            scope += ", zapłacone i niezapłacone, także bez terminu";
        }
        if (status == "overdue")
        {
            scope += (intent.From is null ? " z terminem przed " : ", po terminie na dzień ") + EventDateRange.Label(today, null);
        }
        if (matches.Count == 0)
        {
            return new(scope, ["Nie ma takich rachunków"], [], Words: true)
            {
                TitleNotFound = words is not null
                    && !(await database.Payments.Select(row => row.Title).ToListAsync(cancellationToken)).Any(words.AllIn),
            };
        }
        if (due)
        {
            return new(scope, [Plural(matches.Count, "rachunek", "rachunki", "rachunków")],
                [.. matches.Select(match => PaymentRow(match.Payment, today))], "Rachunki według terminu");
        }

        var known = matches.Select(match => match.Payment).Where(KnownAmount).ToArray();
        var totals = known.GroupBy(row => row.Currency, StringComparer.Ordinal)
            .Select(currency => ItemModel.Amount(currency.Sum(row => row.Amount.GetValueOrDefault()), currency.Key)).ToArray();
        var missing = matches.Count - known.Length;
        var note = string.Join(' ', new[]
        {
            totals.Length > 1 ? "Każda waluta jest policzona osobno." : "",
            missing > 0 ? $"Nie doliczono rachunków bez kwoty lub waluty: {missing}." : "",
        }.Where(text => text.Length > 0));
        var rows = matches.GroupBy(match => match.Payment.SourceId).Select(group =>
        {
            var first = group.First();
            return group.Count() == 1 ? PaymentRow(first.Payment, today)
                : new CalculatedRow(group.Key, ItemTitle(first.ItemTitle, first.Payment.Title),
                    [.. group.Select(match => $"{match.Payment.Title}: {PaymentDetail(match.Payment, today)}, {Amount(match.Payment)}")]);
        }).ToArray();
        return new(scope, totals.Length > 0 ? totals : ["Nie da się policzyć sumy"], rows,
            totals.Length == 0 ? "Rachunki bez kwoty lub waluty" : "Z czego to wynika",
            Words: totals.Length == 0, Note: note, Partial: missing > 0 && totals.Length > 0);
    }

    private static string TitleScope(CalculationIntent intent) => intent.Title?.Trim() is { } title ? $" z „{title}” w tytule" : "";
    // Compared in memory by the same rule as notes, because the database can't ignore accents or Polish endings.
    private static AskWords? TitleWords(CalculationIntent intent) => intent.Title is { } title ? new(title) : null;
    private static string ItemTitle(string? title, string fallback) => string.IsNullOrWhiteSpace(title) ? fallback : title;
    private static string Day(DateOnly date, DateOnly today) => date.Year == today.Year ? HomeCalendar.DayLabel(date) : EventDateRange.Label(date, null);
    private static string TimeLabel(TimeOnly? time) => time is { } known ? ItemModel.TimeLabel(known) : "bez podanej godziny";

    private static string EventDetail(CalendarEvent row, DateOnly today)
    {
        var date = row.Date.GetValueOrDefault();
        return EventDateRange.IsRange(date, row.EndDate)
            ? $"{EventDateRange.Label(date, row.EndDate)}, początek {TimeLabel(row.Time)}"
            : $"{Day(date, today)}, {TimeLabel(row.Time)}";
    }

    private static bool KnownAmount(Payment row) => row.Amount.HasValue && !string.IsNullOrWhiteSpace(row.Currency);
    private static string Amount(Payment row) => KnownAmount(row)
        ? ItemModel.Amount(row.Amount.GetValueOrDefault(), row.Currency) : CalculatedRow.UnknownAmount;

    private static string PaymentDetail(Payment row, DateOnly today)
    {
        var date = row.Date is { } due ? Day(due, today) : "bez terminu";
        return row.IsPaid ? date + ", zapłacone" : row.Date > today ? date + ", " + ItemModel.Weekday(row.Date.GetValueOrDefault()) : date;
    }

    private static CalculatedRow PaymentRow(Payment row, DateOnly today) => new(row.SourceId, row.Title, [PaymentDetail(row, today)], Amount(row),
        row.IsPaid ? null : row.Date == today ? "dzisiaj" : row.Date < today ? "po terminie" : null,
        row.Date is { } date ? HomeCalendar.IsoDate(date) : null);

    private static string Plural(int count, string one, string few, string many) =>
        count.ToString(CultureInfo.InvariantCulture) + " " + (count == 1 ? one : count % 10 is >= 2 and <= 4 && count % 100 is not (>= 12 and <= 14) ? few : many);
}
