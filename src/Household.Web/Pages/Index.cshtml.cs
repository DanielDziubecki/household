using Household.Web.Backups;
using Household.Web.Calendar;
using Household.Web.Data;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Household.Web.Pages;

public sealed class IndexModel(HouseholdDbContext database, TimeProvider clock, BackupStatus backupStatus) : PageModel
{
    internal const string RegionHeader = "X-Household-Region";

    public HomeCalendar Calendar { get; private set; } = new(default, null, null, [], null);
    /// <summary>Null for anyone but the owner, for a widget update and when the check is off.</summary>
    public BackupState? Backup { get; private set; }

    public async Task OnGetAsync(Guid? submitted, string? month, string? day, int? shown, string? shared, CancellationToken cancellationToken)
    {
        var sharedHidden = shared == HomeCalendar.HiddenValue;
        await LoadHomeAsync(cancellationToken, month, day, submitted, shown: shown, sharedHidden: sharedHidden);
    }

    private async Task LoadHomeAsync(CancellationToken cancellationToken, string? month = null, string? day = null, Guid? submitted = null,
        int? shown = null, bool sharedHidden = false)
    {
        // Read beside the database queries, so a slow answer adds as little waiting as possible.
        var showsBackup = database.IsOwner && (!Request.Headers.TryGetValue(RegionHeader, out var requested) || requested == "page");
        var backup = showsBackup ? backupStatus.FindAsync(cancellationToken) : null;

        var today = HomeCalendar.WarsawDay(clock.GetUtcNow());
        var items = await VisibleEvents.Ordered(database).ToListAsync(cancellationToken);
        var justAdded = submitted is { } id ? EventJump.Target(items, id, today) : null;
        if (justAdded is not null && month is null && day is null)
        {
            day = HomeCalendar.IsoDate(justAdded.Date);
            shown = Math.Max(shown.GetValueOrDefault(), HomeCalendar.PositionFromItsDay(items, justAdded, sharedHidden));
        }
        Calendar = new HomeCalendar(today, month, day, items, justAdded, shown, sharedHidden);
        Backup = backup is null ? null : await backup;
    }
}
