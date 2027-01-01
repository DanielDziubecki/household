using Household.Web.Backups;
using Household.Web.Calendar;
using Household.Web.Data;
using Household.Web.Extraction;
using Household.Web.Mail;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Household.Web.Pages;

public sealed class IndexModel(HouseholdDbContext database, ItemTypeStore types, TimeProvider clock,
    GmailProofSettings gmailProofSettings, GmailProofChecks gmailProofChecks, BackupStatus backupStatus) : PageModel
{
    internal const string RegionHeader = "X-Household-Region";
    private const string OwnerOnlyTypeProblem = "Nie dodano typu. Wybierz jeden z listy.";

    private bool IsTypeRegionRequest => Request.Headers[RegionHeader] == "types";

    public HomeCalendar Calendar { get; private set; } = new(default, null, null, [], null);
    public AssignedTypeNotice? AssignedType { get; private set; }
    public UntypedItems? Untyped { get; private set; }
    /// <summary>Null when the proof isn't configured.</summary>
    public GmailProofCard? GmailProof { get; private set; }
    /// <summary>Null for anyone but the owner, for a widget update and when the check is off.</summary>
    public BackupState? Backup { get; private set; }

    public async Task OnGetAsync(Guid? submitted, string? month, string? day, int? shown, string? shared, Guid? assigned, bool added, CancellationToken cancellationToken)
    {
        var sharedHidden = shared == HomeCalendar.HiddenValue;
        if (assigned is { } id)
        {
            AssignedType = await ReadAssignmentAsync(id, added, cancellationToken);
        }
        await LoadHomeAsync(cancellationToken, month, day, submitted, shown: shown, sharedHidden: sharedHidden);
    }

    public async Task<IActionResult> OnPostAcceptAsync(Guid id, CancellationToken cancellationToken)
    {
        if (!database.IsOwner)
        {
            return await RefuseTypeAsync(new(id, AcceptProblem: OwnerOnlyTypeProblem), cancellationToken);
        }
        var suggestion = await database.TypeSuggestions.AsNoTracking().SingleOrDefaultAsync(item => item.SourceId == id, cancellationToken);
        var catalog = await types.LoadCatalogAsync(cancellationToken);
        return suggestion is not null && catalog.NameProblem(suggestion.Name, "") is null && TypeCatalog.DescriptionProblem(suggestion.Description) is null &&
            await types.ApproveAsync(id, new(suggestion.Name, suggestion.Description), cancellationToken)
            ? await RespondToAssignmentAsync(id, added: true, cancellationToken)
            : await RefuseTypeAsync(new(id, AcceptProblem: "Nie można zaakceptować tej propozycji. Wpisz typ albo wybierz go z listy."), cancellationToken);
    }

    public async Task<IActionResult> OnPostApproveAsync(Guid id, string? name, string? description, CancellationToken cancellationToken)
    {
        if (!database.IsOwner)
        {
            return await RefuseTypeAsync(new(id, AcceptProblem: OwnerOnlyTypeProblem), cancellationToken);
        }
        const string advice = "Zmień nazwę albo wybierz ten typ z listy.";
        var refused = new RefusedType(id, name ?? "", description ?? "",
            (await types.LoadCatalogAsync(cancellationToken)).NameProblem(name, advice), TypeCatalog.DescriptionProblem(description));
        if (refused is { NameProblem: null, DescriptionProblem: null })
        {
            if (await types.ApproveAsync(id, new(refused.Name ?? "", refused.Description ?? ""), cancellationToken))
            {
                return await RespondToAssignmentAsync(id, added: true, cancellationToken);
            }
            // Another approval may have taken the name between the check and the save.
            refused = refused with
            {
                NameProblem = (await types.LoadCatalogAsync(cancellationToken)).NameProblem(name, advice)
                    ?? "Nie można dodać typu dla tego elementu.",
            };
        }
        return await RefuseTypeAsync(refused, cancellationToken);
    }

    public async Task<IActionResult> OnPostPickAsync(Guid id, string? type, CancellationToken cancellationToken) =>
        type is not null && (await types.LoadCatalogAsync(cancellationToken)).Contains(type) && await types.AssignAsync(id, type, cancellationToken)
            ? await RespondToAssignmentAsync(id, added: false, cancellationToken)
            : await RefuseTypeAsync(new(id, ChoiceProblem: "Tego typu nie ma na liście. Wybierz inny.", Choice: type ?? ""), cancellationToken);

    private RedirectToPageResult Assigned(Guid id, bool added) =>
        RedirectToPage(pageName: "/Index", pageHandler: null, routeValues: new { assigned = id, added = added ? "true" : null }, fragment: "assigned");

    private Task<AssignedTypeNotice?> ReadAssignmentAsync(Guid id, bool added, CancellationToken cancellationToken) =>
        database.Items.Where(item => item.SourceId == id && item.TypeName != null)
            .Select(item => new AssignedTypeNotice(id, item.TypeName ?? "", item.Title ?? "Bez tytułu", added)).SingleOrDefaultAsync(cancellationToken);

    private async Task<IActionResult> RespondToAssignmentAsync(Guid id, bool added, CancellationToken cancellationToken)
    {
        if (!IsTypeRegionRequest)
        {
            return Assigned(id, added);
        }
        var assigned = await ReadAssignmentAsync(id, added, cancellationToken);
        return assigned is null ? NotFound() : Partial("_TypeRegion", new TypeRegion(await LoadUntypedAsync(cancellationToken), assigned));
    }

    private async Task<IActionResult> RefuseTypeAsync(RefusedType refused, CancellationToken cancellationToken)
    {
        if (IsTypeRegionRequest)
        {
            return Partial("_TypeRegion", new TypeRegion(await LoadUntypedAsync(cancellationToken, refused: refused)));
        }
        await LoadHomeAsync(cancellationToken, refused: refused);
        // An item that already has a type (a second click, an old tab) has nothing left to decide: show the type it has.
        return Untyped?.Items.Any(item => item.SourceId == refused.SourceId) == true ? Page() : Assigned(refused.SourceId, added: false);
    }

    private async Task<UntypedItems> LoadUntypedAsync(CancellationToken cancellationToken, Guid? submitted = null, RefusedType? refused = null)
    {
        var untyped = await (from item in database.Items
                             join source in database.Sources on item.SourceId equals source.Id
                             where item.TypeName == null && item.TypeRejection == null && !source.SavedAnswerCitations.Any()
                             orderby source.IntakeAt descending, source.Id
                             select new UntypedItem(item.SourceId, item.Title, source.IntakeAt, source.Note != null,
                                 database.Events.Count(e => e.SourceId == item.SourceId && e.Date != null),
                                 database.Payments.Count(p => p.SourceId == item.SourceId && p.Date != null && p.Amount != null),
                                 database.TypeSuggestions.Where(suggestion => suggestion.SourceId == item.SourceId)
                                     .Select(suggestion => new ItemType(suggestion.Name, suggestion.Description)).SingleOrDefault())).ToListAsync(cancellationToken);
        return new(untyped, await types.LoadCatalogAsync(cancellationToken), submitted, refused, database.IsOwner);
    }

    private async Task LoadHomeAsync(CancellationToken cancellationToken, string? month = null, string? day = null, Guid? submitted = null,
        RefusedType? refused = null, int? shown = null, bool sharedHidden = false)
    {
        // Read beside the database queries, so a slow answer adds as little waiting as possible.
        var showsBackup = database.IsOwner && (!Request.Headers.TryGetValue(RegionHeader, out var requested) || requested == "page");
        var backup = showsBackup ? backupStatus.FindAsync(cancellationToken) : null;

        Untyped = await LoadUntypedAsync(cancellationToken, submitted, refused);
        if (gmailProofSettings.Enabled is not null && Mail.GmailProof.Owner(HttpContext) is { } owner)
        {
            // Another card's request must not use up the outcome.
            var showsProof = !Request.Headers.TryGetValue(RegionHeader, out var region) || region == "gmail-proof" || region == "page";
            GmailProof = new(await gmailProofChecks.FindAsync(owner, cancellationToken), clock.GetUtcNow(),
                showsProof ? TempData[Mail.GmailProof.OutcomeKey] as string : null);
        }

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
