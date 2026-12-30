using Household.Web.Data;

namespace Household.Web.Extraction;

public interface IEventExtractor
{
    Task<ExtractionResult> ExtractAsync(byte[] bytes, string mediaType, DateOnly intakeDay, TypeCatalog catalog, CancellationToken cancellationToken);

    /// <summary>Extracts from a note's own prose followed by the text of the web page it links to, both as UTF-8 plain text.</summary>
    Task<ExtractionResult> ExtractPageAsync(byte[] text, DateOnly intakeDay, TypeCatalog catalog, CancellationToken cancellationToken) =>
        ExtractAsync(text, "text/plain", intakeDay, catalog, cancellationToken);
}

/// <param name="PeopleReasons">For each person, why the name is uncertain, or null for a valid name.</param>
public sealed record ExtractedItem(
    string? TypeName, string? TypeRejection, string? Title, string? Summary, IReadOnlyList<string> People,
    IReadOnlyList<ExtractedDate> Dates, IReadOnlyList<ExtractedAmount> Amounts,
    IReadOnlyList<ExtractedEvent> Events, IReadOnlyList<ExtractedPayment> Payments,
    IReadOnlyList<string?>? PeopleReasons = null, ItemType? TypeSuggestion = null)
{
    internal SourceStatus Status => Events.Any(fact => fact.DateReason is not null) || Dates.Any(fact => fact.DateReason is not null) ||
        Payments.Any(fact => fact.DateReason is not null || fact.AmountReason is not null) || Amounts.Any(fact => fact.AmountReason is not null) ||
        PeopleReasons?.Any(reason => reason is not null) == true ? SourceStatus.Uncertain : SourceStatus.Succeeded;
}

public sealed record ExtractedDate(string Label, DateOnly? Date, TimeOnly? Time, string? DateReason);
/// <param name="DateReason">Every reason for this event, with the last day's own reason apart: see <see cref="ItemOutput.SplitReasons"/>.</param>
/// <param name="EndDate">The last day, only when it is stated and later than the first.</param>
public sealed record ExtractedEvent(string Label, DateOnly? Date, TimeOnly? Time, string? DateReason, DateOnly? EndDate = null);
public sealed record ExtractedAmount(string Label, decimal? Amount, string? Currency, string? AmountReason);
public sealed record ExtractedPayment(string Label, DateOnly? Date, string? DateReason, decimal? Amount, string? Currency, string? AmountReason);

public sealed record ExtractionResult(SourceStatus Status, ExtractedItem? Item = null);
