using System.Globalization;

namespace Household.Web.Calendar;

public sealed class HomeCalendar
{
    private static readonly CultureInfo Polish = CultureInfo.GetCultureInfo("pl-PL");
    private static readonly TimeZoneInfo Warsaw = TimeZoneInfo.FindSystemTimeZoneById("Europe/Warsaw");

    public const string NewEventAnchor = "event-new";
    /// <summary>The value of `shared` in the URL that hides shared events. Any other value shows them.</summary>
    public const string HiddenValue = "hidden";
    private const int BatchSize = 10;

    public HomeCalendar(DateOnly today, string? requestedMonth, string? requestedDay, IReadOnlyList<EventView> events, EventView? justAdded, int? requestedShown = null, bool sharedHidden = false)
    {
        Today = today;
        JustAdded = justAdded;
        HasEvents = events.Count > 0;
        SharedHidden = sharedHidden;
        SelectedDay = DateOnly.TryParseExact(requestedDay, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? day : null;
        var fallback = SelectedDay ?? today;
        Month = DateOnly.TryParseExact(requestedMonth + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var month)
            ? month : new DateOnly(fallback.Year, fallback.Month, 1);
        var visible = sharedHidden ? [.. events.Where(item => item.Sharing == EventSharing.Private)] : events;
        var lastOfMonth = Month.AddDays(DaysInMonth - 1);
        MonthEvents = visible.Where(item => item.Date <= lastOfMonth && item.LastDay >= Month).ToArray();
        Shown = Math.Max(BatchSize, requestedShown.GetValueOrDefault());
        var timeline = From(visible, TimelineStart).ToArray();
        OnlySharedLeft = timeline.Length == 0 && From(events, TimelineStart).Any();
        ListedEvents = timeline.Take(Shown).ToArray();
        if (timeline.Length > Shown)
        {
            var nextShown = Shown + Math.Min(BatchSize, int.MaxValue - Shown);
            MoreLink = $"/?month={MonthQuery(Month)}{DayQuery}&shown={nextShown}{SharedQuery}{SubmittedQuery}#month";
        }
    }

    public bool HasEvents { get; }
    /// <summary>Events shared by either person are left out of the month and the list.</summary>
    public bool SharedHidden { get; }
    /// <summary>The list is empty only because shared events are hidden.</summary>
    public bool OnlySharedLeft { get; }
    public DateOnly Today { get; }
    public EventView? JustAdded { get; }
    public DateOnly Month { get; }
    /// <summary>The day in the URL. It stays selected while another month is shown.</summary>
    public DateOnly? SelectedDay { get; }
    /// <summary>Every event that covers a day of the month, for the day markers.</summary>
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

    /// <summary>The target's one-based row in the list that starts on its first day. Events must be in the order of the list.</summary>
    public static int PositionFromItsDay(IReadOnlyList<EventView> events, EventView target, bool sharedHidden) =>
        From(events, target.Date).TakeWhile(item => item.Id != target.Id)
            .Count(item => !sharedHidden || item.Sharing == EventSharing.Private) + 1;

    /// <summary>The events a list from the given day shows: an ongoing one stays until its last day.</summary>
    private static IEnumerable<EventView> From(IEnumerable<EventView> events, DateOnly day) => events.Where(item => item.LastDay >= day);

    public string TodayLabel => Today.ToString("dddd, d MMMM yyyy", Polish);
    public string DateLabel(EventView item) => item.Date.ToString(item.Date.Year == Today.Year ? "dddd, d MMMM" : "dddd, d MMMM yyyy", Polish);
    public bool IsNew(EventView item) => item.SourceId == JustAdded?.SourceId;
    public string RowAnchor(EventView item) => item == JustAdded ? NewEventAnchor : $"event-{item.Id:D}";

    private string DayQuery => SelectedDay is { } day ? $"&day={IsoDate(day)}" : "";
    private string SharedQuery => SharedHidden ? $"&shared={HiddenValue}" : "";
    private string SubmittedQuery => JustAdded is { } added ? $"&submitted={added.SourceId:D}" : "";
    public string SharedToggleLink => $"/?month={MonthQuery(Month)}{DayQuery}{(SharedHidden ? "" : $"&shared={HiddenValue}")}{SubmittedQuery}#month";
    public string MonthLink(DateOnly month) => $"/?month={MonthQuery(month)}{DayQuery}{(Shown > BatchSize ? $"&shown={Shown}" : "")}{SharedQuery}#month";
    public string DayLink(DateOnly day) => $"/?month={MonthQuery(day)}&day={IsoDate(day)}{SharedQuery}#month";

    public static string MonthName(DateOnly month) => Polish.DateTimeFormat.GetMonthName(month.Month);
    public static string MonthLabel(DateOnly month) => $"{MonthName(month)} {month.Year}";
    public static string MonthQuery(DateOnly month) => month.ToString("yyyy-MM", CultureInfo.InvariantCulture);
    public static string DayLabel(DateOnly date) => date.ToString("d MMMM", Polish);
    public static string IsoDate(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    public static string Weekday(EventView item) => item.Date.ToString("dddd", Polish);
    public static string TimeLabel(EventView item) => item.Time?.ToString("HH:mm", CultureInfo.InvariantCulture) ?? "bez podanej godziny";
    public static string DateTimeAttribute(EventView item) => IsoDate(item.Date) + (item.Time is null ? "" : "T" + TimeLabel(item));
    public static string SharingLabel(EventView item) => item.Sharing switch
    {
        EventSharing.ByViewer => "Udostępnione przez Ciebie",
        EventSharing.ByOther => "Udostępnione przez drugą osobę",
        _ => "Prywatne",
    };
    public static string IntakeLabel(DateTimeOffset intakeAt) => TimeZoneInfo.ConvertTime(intakeAt, Warsaw).ToString("d MMMM, H:mm", Polish);

    public static DateTimeOffset WarsawTime(DateTimeOffset instant) => TimeZoneInfo.ConvertTime(instant, Warsaw);
    public static DateOnly WarsawDay(DateTimeOffset instant) => DateOnly.FromDateTime(WarsawTime(instant).DateTime);
}

/// <summary>Whose event it is for the signed-in person.</summary>
public enum EventSharing
{
    Private,
    ByViewer,
    ByOther,
}

public sealed record EventView(Guid SourceId, string Title, DateOnly Date, TimeOnly? Time, DateTimeOffset IntakeAt, bool IsNote)
{
    public Guid Id { get; init; }
    /// <summary>The saved optional last day.</summary>
    public DateOnly? EndDate { get; init; }
    public bool IsRange => EventDateRange.IsRange(Date, EndDate);
    /// <summary>The last day the event covers: its only day when it isn't a range.</summary>
    public DateOnly LastDay => EndDate is { } end && IsRange ? end : Date;
    public bool Covers(DateOnly day) => Date <= day && day <= LastDay;
    public bool HasDetails { get; init; }
    public EventSharing Sharing { get; init; }
    public string SourceLink => IsNote ? $"/notes/{SourceId:D}" : $"/sources/{SourceId:D}";
}
