using System.Globalization;
using System.Text.Json;

namespace Household.Web.Push;

/// <summary>An event or unpaid payment that a member is reminded of.</summary>
public sealed record ReminderEntry(Guid Id, Guid SourceId, string Title, TimeOnly? Time, bool IsPayment, DateTimeOffset IntakeAt);

public static class DayBeforeReminderText
{
    private static readonly CultureInfo Polish = CultureInfo.GetCultureInfo("pl-PL");

    /// <summary>One notification for all entries of <paramref name="day"/>, or null when there are none.</summary>
    public static string? Compose(DateOnly day, IReadOnlyCollection<ReminderEntry> entries)
    {
        var first = entries.OrderBy(entry => entry.IsPayment).ThenBy(entry => entry.Time ?? TimeOnly.MaxValue)
            .ThenBy(entry => entry.IntakeAt).ThenBy(entry => entry.Id).FirstOrDefault();
        if (first is null)
        {
            return null;
        }

        var date = day.ToString("d MMMM yyyy", Polish);
        return JsonSerializer.Serialize(new
        {
            title = SharedEventAlertText.IsSafeName(first.Title) ? first.Title : first.IsPayment ? "Płatność" : "Wydarzenie",
            body = entries.Count == 1 ? date : $"{date} · jeszcze {entries.Count - 1} tego dnia",
            itemUrl = entries.Count == 1 ? $"/items/{first.SourceId:D}" : "/",
        });
    }
}
