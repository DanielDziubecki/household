using System.Globalization;

namespace Household.Web.Calendar;

public sealed class HomeCalendar
{
    private static readonly CultureInfo Polish = CultureInfo.GetCultureInfo("pl-PL");
    private static readonly TimeZoneInfo Warsaw = TimeZoneInfo.FindSystemTimeZoneById("Europe/Warsaw");

    public const string NewEventAnchor = "event-new";
    private const int BatchSize = 10;

    public HomeCalendar(DateOnly today, string? requestedMonth, string? requestedDay, IReadOnlyList<EventView> events, EventView? justAdded, int? requestedShown = null)
    {
        Today = today;
        WeekEnd = today.AddDays(Math.Min(6, DateOnly.MaxValue.DayNumber - today.DayNumber));
        JustAdded = justAdded;
        HasEvents = events.Count > 0;
        WeekEvents = events.Where(item => InWeek(item.Date)).ToArray();
        SelectedDay = DateOnly.TryParseExact(requestedDay, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? day : null;
        var fallback = SelectedDay ?? today;
        Month = DateOnly.TryParseExact(requestedMonth + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var month)
            ? month : new DateOnly(fallback.Year, fallback.Month, 1);
        MonthEvents = events.Where(item => item.Date.Year == Month.Year && item.Date.Month == Month.Month).ToArray();
        Shown = Math.Max(BatchSize, requestedShown.GetValueOrDefault());
        var timeline = events.Where(item => item.Date >= TimelineStart).ToArray();
        ListedEvents = timeline.Take(Shown).ToArray();
        if (timeline.Length > Shown)
        {
            var nextShown = Shown + Math.Min(BatchSize, int.MaxValue - Shown);
            MoreLink = $"/?month={MonthQuery(Month)}{DayQuery}&shown={nextShown}{(JustAdded is { } added ? $"&submitted={added.SourceId:D}" : "")}#month";
        }
    }

    public bool HasEvents { get; }
    public DateOnly Today { get; }
    public DateOnly WeekEnd { get; }
    public EventView? JustAdded { get; }
    public IReadOnlyList<EventView> WeekEvents { get; }
    public DateOnly Month { get; }
    /// <summary>The day in the URL. It stays selected while another month is shown.</summary>
    public DateOnly? SelectedDay { get; }
    /// <summary>Every event of the month, for the day markers.</summary>
    public IReadOnlyList<EventView> MonthEvents { get; }
    public DateOnly TimelineStart => SelectedDay ?? Today;
    public string TimelineLabel => TimelineStart == Today ? "Wydarzenia od dzisiaj" :
        $"Wydarzenia od {TimelineStart.ToString(TimelineStart.Year == Today.Year ? "d MMMM" : "d MMMM yyyy", Polish)}";
    public IReadOnlyList<EventView> ListedEvents { get; }
    public int Shown { get; }
    public string? MoreLink { get; }
    public DateOnly? PreviousMonth => Month == DateOnly.MinValue ? null : Month.AddMonths(-1);
    public DateOnly? NextMonth => Month.Year == 9999 && Month.Month == 12 ? null : Month.AddMonths(1);
    public int DaysInMonth => DateTime.DaysInMonth(Month.Year, Month.Month);
    public int LeadingBlanks => ((int)Month.DayOfWeek + 6) % 7;

    public string TodayLabel => Today.ToString("dddd, d MMMM yyyy", Polish);
    public string WeekRange => $"{DayLabel(Today)} – {DayLabel(WeekEnd)}";
    public bool MonthOverlapsWeek => Month <= WeekEnd && Month.AddDays(DaysInMonth - 1) >= Today;
    public bool InWeek(DateOnly date) => date >= Today && date <= WeekEnd;
    public string DateLabel(EventView item) => item.Date.ToString(item.Date.Year == Today.Year ? "dddd, d MMMM" : "dddd, d MMMM yyyy", Polish);
    public bool IsNew(EventView item) => item.SourceId == JustAdded?.SourceId;
    public string RowAnchor(EventView item, bool isMonth) => item == JustAdded && isMonth != InWeek(item.Date)
        ? NewEventAnchor : $"{(isMonth ? "event" : "week-event")}-{item.Id:D}";

    private string DayQuery => SelectedDay is { } day ? $"&day={IsoDate(day)}" : "";
    public string MonthLink(DateOnly month) => $"/?month={MonthQuery(month)}{DayQuery}{(Shown > BatchSize ? $"&shown={Shown}" : "")}#month";
    public static string DayLink(DateOnly day) => $"/?month={MonthQuery(day)}&day={IsoDate(day)}#month";

    public static string MonthName(DateOnly month) => Polish.DateTimeFormat.GetMonthName(month.Month);
    public static string MonthLabel(DateOnly month) => $"{MonthName(month)} {month.Year}";
    public static string MonthQuery(DateOnly month) => month.ToString("yyyy-MM", CultureInfo.InvariantCulture);
    public static string DayLabel(DateOnly date) => date.ToString("d MMMM", Polish);
    public static string IsoDate(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    public static string Weekday(EventView item) => item.Date.ToString("dddd", Polish);
    public static string TimeLabel(EventView item) => item.Time?.ToString("HH:mm", CultureInfo.InvariantCulture) ?? "bez podanej godziny";
    public static string DateTimeAttribute(EventView item) => IsoDate(item.Date) + (item.Time is null ? "" : "T" + TimeLabel(item));
    public static string IntakeLabel(DateTimeOffset intakeAt) => TimeZoneInfo.ConvertTime(intakeAt, Warsaw).ToString("d MMMM, H:mm", Polish);

    public static DateTimeOffset WarsawTime(DateTimeOffset instant) => TimeZoneInfo.ConvertTime(instant, Warsaw);
    public static DateOnly WarsawDay(DateTimeOffset instant) => DateOnly.FromDateTime(WarsawTime(instant).DateTime);
}

public sealed record EventView(Guid SourceId, string Title, DateOnly Date, TimeOnly? Time, DateTimeOffset IntakeAt, bool IsNote)
{
    public Guid Id { get; init; }
    public bool HasDetails { get; init; }
    public string SourceLink => IsNote ? $"/notes/{SourceId:D}" : $"/sources/{SourceId:D}";
}
