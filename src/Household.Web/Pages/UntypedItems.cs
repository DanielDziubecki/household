using Household.Web.Extraction;

namespace Household.Web.Pages;

/// <summary>Home's "Wybierz typ" card: every item that has no type yet, newest first.</summary>
public sealed record UntypedItems(IReadOnlyList<UntypedItem> Items, TypeCatalog Catalog, Guid? NewId, RefusedType? Refused, bool CanApprove)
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

public sealed record TypeRegion(UntypedItems List, AssignedTypeNotice? Assigned = null);

public sealed record AssignedTypeNotice(Guid SourceId, string TypeName, string Title, bool IsNewType);
