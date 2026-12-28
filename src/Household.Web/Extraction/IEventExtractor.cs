using Household.Web.Data;

namespace Household.Web.Extraction;

public interface IEventExtractor
{
    Task<ExtractionResult> ExtractAsync(byte[] bytes, string mediaType, DateOnly intakeDay, CancellationToken cancellationToken);
}

public sealed record ExtractedItem(
    string? TypeName, string? TypeRejection, string? Title, string? Summary, IReadOnlyList<string> People,
    IReadOnlyList<ExtractedDate> Dates, IReadOnlyList<ExtractedAmount> Amounts,
    IReadOnlyList<ExtractedDate> Events, IReadOnlyList<ExtractedPayment> Payments);

public sealed record ExtractedDate(string Label, DateOnly? Date, TimeOnly? Time, string? DateReason);
public sealed record ExtractedAmount(string Label, decimal? Amount, string? Currency, string? AmountReason);
public sealed record ExtractedPayment(string Label, DateOnly? Date, string? DateReason, decimal? Amount, string? Currency, string? AmountReason);

public sealed record ExtractionResult(SourceStatus Status, ExtractedItem? Item = null);
