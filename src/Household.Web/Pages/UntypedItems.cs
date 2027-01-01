using Household.Web.Data;
using Household.Web.Extraction;

namespace Household.Web.Pages;

internal static class PendingTypes
{
    /// <summary>The visible items that wait for a type: the rows in Dokumenty and the count in the navigation.</summary>
    public static IQueryable<ItemFacts> AwaitingType(this HouseholdDbContext database) => database.Items.Where(item =>
        item.TypeName == null && item.TypeRejection == null &&
        database.Sources.Any(source => source.Id == item.SourceId && !source.SavedAnswerCitations.Any()));
}

/// <summary>
/// The "Wybierz typ" card in Dokumenty: every item that has no type yet, newest first, whatever the list's filters are.
/// The applied filters go with each decision, so the list stays as it was.
/// </summary>
public sealed record UntypedItems(IReadOnlyList<UntypedItem> Items, TypeCatalog Catalog, RefusedType? Refused, bool CanApprove, string SearchText, string SelectedType, Guid? NewId = null)
{
    public const int VisibleCount = 2;
}

public sealed record UntypedItem(Guid SourceId, string? SavedTitle, DateTimeOffset IntakeAt, bool IsNote, int EventCount, int PaymentCount, ItemType? Suggestion)
{
    public string Title => SavedTitle ?? "Bez tytułu";
    public string SourceLink => IsNote ? $"/notes/{SourceId:D}" : $"/sources/{SourceId:D}";
}

/// <summary>What Daniel sent and why it was refused, so the same form reopens with it.</summary>
public sealed record RefusedType(Guid SourceId, string? Name = null, string? Description = null,
    string? NameProblem = null, string? DescriptionProblem = null, string? ChoiceProblem = null, string? Choice = null, string? AcceptProblem = null);

/// <param name="Announce">False when region-fetch.js announces the outcome itself.</param>
public sealed record TypeRegion(UntypedItems List, AssignedTypeNotice? Assigned, bool Announce)
{
    public static TypeRegion Empty { get; } = new(new([], new([]), null, false, "", ""), null, false);
}

public sealed record AssignedTypeNotice(Guid SourceId, string TypeName, string Title, bool IsNewType);
