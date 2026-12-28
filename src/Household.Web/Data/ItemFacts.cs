using System.Text.Json;
using Household.Web.Extraction;

namespace Household.Web.Data;

public sealed record ItemFacts(Guid SourceId, string? TypeName, string? TypeRejection, string? Title, string? Summary, string OtherFactsJson)
{
    public static ItemFacts From(Guid sourceId, ExtractedItem item) => new(sourceId, item.TypeName, item.TypeRejection,
        item.Title, item.Summary, JsonSerializer.Serialize(new OtherFacts(item.People, item.Dates, item.Amounts)));

    public OtherFacts ReadOtherFacts() => JsonSerializer.Deserialize<OtherFacts>(OtherFactsJson)
        ?? throw new InvalidOperationException("Stored item facts are missing.");
}

public sealed record OtherFacts(IReadOnlyList<string> People, IReadOnlyList<ExtractedDate> Dates, IReadOnlyList<ExtractedAmount> Amounts);

public sealed record Payment(Guid Id, Guid SourceId, string Title, DateOnly? Date, string? DateReason, decimal? Amount, string? Currency, string? AmountReason)
{
    public bool IsPaid { get; init; }
}
