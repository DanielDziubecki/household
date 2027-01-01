using System.Globalization;
using Household.Web.Calendar;
using Household.Web.Data;
using Household.Web.Extraction;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Household.Web.Pages;

public sealed class ItemsModel(HouseholdDbContext database, ItemTypeStore types) : PageModel
{
    private static readonly CultureInfo Polish = CultureInfo.GetCultureInfo("pl-PL");

    private const string OwnerOnlyTypeProblem = "Nie dodano typu. Wybierz jeden z listy.";
    private bool IsTypeRegionRequest => Request.Headers[IndexModel.RegionHeader] == "types";

    public const string NoType = "Bez typu";
    public const string SavedAnswer = "Zapisana odpowiedź";
    public IReadOnlyList<SavedRow> Rows { get; private set; } = [];
    public IReadOnlyList<string> StoredTypes { get; private set; } = [];
    public bool HasSources { get; private set; }
    public string SearchText { get; private set; } = "";
    public string SelectedType { get; private set; } = "";
    public TypeRegion Types { get; private set; } = TypeRegion.Empty;
    public bool HasFilters => SelectedType.Length > 0 || !string.IsNullOrWhiteSpace(SearchText);

    public async Task OnGetAsync(string? q, string? type, Guid? assigned, bool added, Guid? submitted, CancellationToken cancellationToken) =>
        await LoadAsync(q, type, assigned is { } id ? await ReadAssignmentAsync(id, added, cancellationToken) : null, refused: null, cancellationToken, submitted);

    public async Task<IActionResult> OnPostAcceptAsync(Guid id, [FromQuery] string? q, [FromQuery] string? type, CancellationToken cancellationToken)
    {
        if (!database.IsOwner)
        {
            return await RefuseTypeAsync(new(id, AcceptProblem: OwnerOnlyTypeProblem), q, type, cancellationToken);
        }
        var suggestion = await database.TypeSuggestions.AsNoTracking().SingleOrDefaultAsync(item => item.SourceId == id, cancellationToken);
        var catalog = await types.LoadCatalogAsync(cancellationToken);
        return suggestion is not null && catalog.NameProblem(suggestion.Name, "") is null && TypeCatalog.DescriptionProblem(suggestion.Description) is null &&
            await types.ApproveAsync(id, new(suggestion.Name, suggestion.Description), cancellationToken)
            ? await RespondToAssignmentAsync(id, added: true, q, type, cancellationToken)
            : await RefuseTypeAsync(new(id, AcceptProblem: "Nie można zaakceptować tej propozycji. Wpisz typ albo wybierz go z listy."), q, type, cancellationToken);
    }

    public async Task<IActionResult> OnPostApproveAsync(Guid id, [FromForm] string? name, [FromForm] string? description, [FromQuery] string? q, [FromQuery] string? type, CancellationToken cancellationToken)
    {
        if (!database.IsOwner)
        {
            return await RefuseTypeAsync(new(id, AcceptProblem: OwnerOnlyTypeProblem), q, type, cancellationToken);
        }
        const string advice = "Zmień nazwę albo wybierz ten typ z listy.";
        var refused = new RefusedType(id, name ?? "", description ?? "",
            (await types.LoadCatalogAsync(cancellationToken)).NameProblem(name, advice), TypeCatalog.DescriptionProblem(description));
        if (refused is { NameProblem: null, DescriptionProblem: null })
        {
            if (await types.ApproveAsync(id, new(refused.Name ?? "", refused.Description ?? ""), cancellationToken))
            {
                return await RespondToAssignmentAsync(id, added: true, q, type, cancellationToken);
            }
            // Another approval may have taken the name between the check and the save.
            refused = refused with
            {
                NameProblem = (await types.LoadCatalogAsync(cancellationToken)).NameProblem(name, advice)
                    ?? "Nie można dodać typu dla tego elementu.",
            };
        }
        return await RefuseTypeAsync(refused, q, type, cancellationToken);
    }

    public async Task<IActionResult> OnPostPickAsync(Guid id, [FromForm] string? chosenType, [FromQuery] string? q, [FromQuery] string? type, CancellationToken cancellationToken) =>
        chosenType is not null && (await types.LoadCatalogAsync(cancellationToken)).Contains(chosenType) && await types.AssignAsync(id, chosenType, cancellationToken)
            ? await RespondToAssignmentAsync(id, added: false, q, type, cancellationToken)
            : await RefuseTypeAsync(new(id, ChoiceProblem: "Tego typu nie ma na liście. Wybierz inny.", Choice: chosenType ?? ""), q, type, cancellationToken);

    /// <summary>The list as it was filtered, with the confirmation of a saved type.</summary>
    private RedirectToPageResult Assigned(Guid id, bool added, string? q, string? type) =>
        RedirectToPage(pageName: "/Items", pageHandler: null, routeValues: new { q, type, assigned = id, added = added ? "true" : null }, fragment: "assigned");

    private Task<AssignedTypeNotice?> ReadAssignmentAsync(Guid id, bool added, CancellationToken cancellationToken) =>
        database.Items.Where(item => item.SourceId == id && item.TypeName != null)
            .Select(item => new AssignedTypeNotice(id, item.TypeName ?? "", item.Title ?? "Bez tytułu", added)).SingleOrDefaultAsync(cancellationToken);

    // An enhanced request gets the whole page too: the rows, the results and the navigation count then come from one read.
    private async Task<IActionResult> RespondToAssignmentAsync(Guid id, bool added, string? q, string? type, CancellationToken cancellationToken)
    {
        if (!IsTypeRegionRequest)
        {
            return Assigned(id, added, q, type);
        }
        if (await ReadAssignmentAsync(id, added, cancellationToken) is not { } assigned)
        {
            return NotFound();
        }
        await LoadAsync(q, type, assigned, refused: null, cancellationToken);
        return Page();
    }

    private async Task<IActionResult> RefuseTypeAsync(RefusedType refused, string? q, string? type, CancellationToken cancellationToken)
    {
        await LoadAsync(q, type, assigned: null, refused, cancellationToken);
        // An item that already has a type (a second click, an old tab) has nothing left to decide: show the type it has.
        return IsTypeRegionRequest || Types.List.Items.Any(item => item.SourceId == refused.SourceId)
            ? Page() : Assigned(refused.SourceId, added: false, q, type);
    }

    private async Task<UntypedItems> LoadUntypedAsync(RefusedType? refused, Guid? submitted, CancellationToken cancellationToken)
    {
        var untyped = await (from item in database.AwaitingType()
                             join source in database.Sources on item.SourceId equals source.Id
                             orderby source.IntakeAt descending, source.Id
                             select new UntypedItem(item.SourceId, item.Title, source.IntakeAt, source.Note != null,
                                 database.Events.Count(e => e.SourceId == item.SourceId && e.Date != null),
                                 database.Payments.Count(p => p.SourceId == item.SourceId && p.Date != null && p.Amount != null),
                                 database.TypeSuggestions.Where(suggestion => suggestion.SourceId == item.SourceId)
                                     .Select(suggestion => new ItemType(suggestion.Name, suggestion.Description)).SingleOrDefault())).ToListAsync(cancellationToken);
        return new(untyped, await types.LoadCatalogAsync(cancellationToken), refused, database.IsOwner, SearchText, SelectedType, submitted);
    }

    private async Task LoadAsync(string? q, string? type, AssignedTypeNotice? assigned, RefusedType? refused, CancellationToken cancellationToken, Guid? submitted = null)
    {
        var saved = await (from source in database.Sources.AsNoTracking()
                           join item in database.Items on source.Id equals item.SourceId into items
                           from item in items.DefaultIfEmpty()
                           orderby source.IntakeAt descending, source.Id
                           select new { source.Id, source.IntakeAt, source.Note, source.Status, source.MediaType, source.PageOutcome, IsSavedAnswer = source.SavedAnswerCitations.Any(), Item = item })
            .ToListAsync(cancellationToken);
        HasSources = saved.Count > 0;
        StoredTypes = saved.Select(row => StoredType(row.Item)).OfType<string>().Distinct()
            .Order(StringComparer.Create(Polish, ignoreCase: true)).ToList();
        SearchText = q ?? "";
        SelectedType = type ?? "";
        var phrase = SearchText.Trim();
        Rows = saved.Where(row => SelectedType.Length == 0 || (StoredType(row.Item) ?? NoType) == SelectedType)
            .Where(row => phrase.Length == 0 || Contains(row.Item?.Title, phrase) || Contains(row.Item?.Summary, phrase)
                || Contains(row.Note, phrase) || row.Item?.ReadOtherFacts().People.Any(person => Contains(person, phrase)) == true)
            .Select(row => new SavedRow(row.Id, row.IntakeAt, row.Note is not null, row.IsSavedAnswer, row.Item,
                ReadingStatus.ForSavedSource(row.Status, row.MediaType, row.Item is not null, row.PageOutcome))).ToList();
        Types = new(await LoadUntypedAsync(refused, submitted, cancellationToken), assigned, Announce: !IsTypeRegionRequest);
    }

    private static string? StoredType(ItemFacts? item) => item?.TypeRejection is null ? item?.TypeName : null;

    private static bool Contains(string? field, string phrase) => field?.Contains(phrase, StringComparison.OrdinalIgnoreCase) == true;

    public static string MonthName(DateOnly month) => month.ToString("MMMM", Polish);

    public sealed record SavedRow(Guid Id, DateTimeOffset IntakeAt, bool IsNote, bool IsSavedAnswer, ItemFacts? Item, ReadingStatus? Status)
    {
        public string Title => Item?.Title ?? "Bez tytułu";
        public string TypeLabel => SavedItemNotice.LabelFor(Item, IsSavedAnswer);
        public bool LacksType => StoredType(Item) is null && !IsSavedAnswer;
        public DateOnly Month
        {
            get
            {
                var day = HomeCalendar.WarsawDay(IntakeAt);
                return new DateOnly(day.Year, day.Month, 1);
            }
        }
    }
}
