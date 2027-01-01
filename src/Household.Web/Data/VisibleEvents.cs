using Household.Web.Calendar;

namespace Household.Web.Data;

internal static class VisibleEvents
{
    /// <summary>Every dated event the account may see, in the order of the calendar's list.</summary>
    public static IQueryable<EventView> Ordered(HouseholdDbContext database) =>
        from item in database.Events
        join source in database.Sources on item.SourceId equals source.Id
        where item.Date.HasValue
        orderby item.Date, item.Time, source.IntakeAt, item.Id
        select new EventView(item.SourceId, item.Title, item.Date.GetValueOrDefault(), item.Time)
        {
            Id = item.Id,
            EndDate = item.EndDate,
            HasUncertainDate = item.DateReason != null,
            Sharing = !source.IsShared ? EventSharing.Private
                : database.OwnedSources.Any(owned => owned.Id == source.Id) ? EventSharing.ByViewer : EventSharing.ByOther,
        };
}
