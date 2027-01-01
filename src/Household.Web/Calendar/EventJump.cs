namespace Household.Web.Calendar;

/// <summary>A link from an intake receipt to the saved event on Kalendarz.</summary>
public sealed record EventJump(EventView Event, int Position)
{
    public string Href => $"/?month={HomeCalendar.MonthQuery(Event.Date)}&day={HomeCalendar.IsoDate(Event.Date)}&shown={Position}&submitted={Event.SourceId:D}#{HomeCalendar.NewEventAnchor}";

    /// <summary>The source's first event from today on, or its earliest one when all are past.</summary>
    public static EventView? Target(IReadOnlyList<EventView> items, Guid sourceId, DateOnly today) =>
        items.FirstOrDefault(item => item.SourceId == sourceId && item.Date >= today) ?? items.FirstOrDefault(item => item.SourceId == sourceId);

    /// <summary>The link opens a list that shows shared events, whatever the current view hides.</summary>
    public static EventJump? To(IReadOnlyList<EventView> items, Guid sourceId, DateOnly today) =>
        Target(items, sourceId, today) is { } target ? new(target, HomeCalendar.PositionFromItsDay(items, target, sharedHidden: false)) : null;
}
