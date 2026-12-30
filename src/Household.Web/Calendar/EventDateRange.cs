using System.Globalization;

namespace Household.Web.Calendar;

/// <summary>Names an event's days in Polish, always with the year.</summary>
public static class EventDateRange
{
    private static readonly CultureInfo Polish = CultureInfo.GetCultureInfo("pl-PL");

    /// <summary>Whether the event covers more than its first day.</summary>
    public static bool IsRange(DateOnly first, DateOnly? last) => last > first;

    public static string Label(DateOnly first, DateOnly? last)
    {
        if (last is not { } end || !IsRange(first, end))
        {
            return first.ToString("d MMMM yyyy", Polish);
        }
        var start = first.Year != end.Year ? first.ToString("d MMMM yyyy", Polish) + " – "
            : first.Month != end.Month ? first.ToString("d MMMM", Polish) + " – "
            : first.Day.ToString(CultureInfo.InvariantCulture) + "–";
        return start + end.ToString("d MMMM yyyy", Polish);
    }
}
