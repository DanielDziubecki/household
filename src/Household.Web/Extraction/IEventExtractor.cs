using Household.Web.Data;

namespace Household.Web.Extraction;

public interface IEventExtractor
{
    Task<ExtractionResult> ExtractAsync(byte[] bytes, string mediaType, DateOnly intakeDay, CancellationToken cancellationToken);
}

public sealed record ExtractedEvent(string Title, DateOnly Date, TimeOnly? Time);

public sealed record ExtractionResult(SourceStatus Status, ExtractedEvent? Event = null);
