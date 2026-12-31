namespace Household.Web.Data;

public enum FileTextOutcome { Read, NeedsTranscription, Deferred, Reading, Unreadable, Invalid, Interrupted }

public sealed record AskFileText(Guid SourceId, FileTextOutcome Outcome)
{
    public string? Text { get; init; }
    public DateOnly? DeferredDay { get; init; }
    public Guid? ClaimId { get; init; }
}
