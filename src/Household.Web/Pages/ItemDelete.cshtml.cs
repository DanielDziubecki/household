using Household.Web.Calendar;
using Household.Web.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Household.Web.Pages;

public sealed class ItemDeleteModel(HouseholdDbContext database, SourceStore sources) : PageModel
{
    public Guid SourceId { get; private set; }
    public string ItemTitle { get; private set; } = "Bez tytułu";
    public bool IsNote { get; private set; }
    public bool IsMissing { get; private set; }
    public DateTimeOffset IntakeAt { get; private set; }
    public string IntakeLabel => HomeCalendar.IntakeLabel(IntakeAt);

    public async Task<IActionResult> OnGetAsync([FromRoute] Guid id, CancellationToken cancellationToken)
    {
        var saved = await (from source in database.OwnedSources.AsNoTracking()
                           where source.Id == id
                           join item in database.Items on source.Id equals item.SourceId into items
                           from item in items.DefaultIfEmpty()
                           select new { item.Title, source.IntakeAt, IsNote = source.Note != null })
            .SingleOrDefaultAsync(cancellationToken);
        if (saved is null)
        {
            return Missing();
        }

        SourceId = id;
        ItemTitle = saved.Title ?? "Bez tytułu";
        IsNote = saved.IsNote;
        IntakeAt = saved.IntakeAt;
        return Page();
    }

    public async Task<IActionResult> OnPostAsync([FromRoute] Guid id, CancellationToken cancellationToken) =>
        await sources.DeleteAsync(id, cancellationToken) ? Redirect("/items") : Missing();

    private PageResult Missing()
    {
        IsMissing = true;
        Response.StatusCode = StatusCodes.Status404NotFound;
        return Page();
    }
}
