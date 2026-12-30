using Household.Web.Extraction;
using Microsoft.EntityFrameworkCore;

namespace Household.Web.Data;

public sealed class SourceStore(HouseholdDbContext database)
{
    public Task<StoredSource> SaveAsync(byte[]? bytes, string? mediaType, string? note, DateTimeOffset intakeAt, CancellationToken cancellationToken) =>
        SaveAsync(bytes, mediaType, note, null, intakeAt, cancellationToken);

    /// <summary>Saves a note whose linked page is still to be read by <see cref="LinkNoteWorker"/>.</summary>
    public Task<StoredSource> SaveLinkNoteAsync(string note, Uri link, DateTimeOffset intakeAt, CancellationToken cancellationToken) =>
        SaveAsync(null, null, note, link.OriginalString, intakeAt, cancellationToken);

    private async Task<StoredSource> SaveAsync(byte[]? bytes, string? mediaType, string? note, string? linkAddress, DateTimeOffset intakeAt, CancellationToken cancellationToken)
    {
        var isFile = bytes is not null && !string.IsNullOrWhiteSpace(mediaType) && note is null;
        var isNote = bytes is null && mediaType is null && note is not null;
        if (!isFile && !isNote)
        {
            throw new ArgumentException("Supply either file bytes with a media type or literal note text.");
        }

        var source = new StoredSource
        {
            Id = Guid.NewGuid(),
            Bytes = bytes,
            MediaType = mediaType,
            Note = note,
            IntakeAt = intakeAt.ToUniversalTime(),
            OwnerKey = database.AccountKey ?? throw new InvalidOperationException("Saving a source requires a verified account."),
            IsShared = false,
            LinkAddress = linkAddress,
            PageOutcome = linkAddress is null ? null : PageOutcome.Pending,
        };
        database.Sources.Add(source);
        await database.SaveChangesAsync(cancellationToken);
        return source;
    }

    public Task<StoredSource?> FindAsync(Guid id, CancellationToken cancellationToken) =>
        database.Sources.AsNoTracking().SingleOrDefaultAsync(source => source.Id == id, cancellationToken);

    public async Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken) =>
        await database.OwnedSources.Where(source => source.Id == id).ExecuteDeleteAsync(cancellationToken) == 1;

    public async Task<bool> SetSharedAsync(Guid id, bool shared, CancellationToken cancellationToken) =>
        await database.OwnedSources.Where(source => source.Id == id)
            .ExecuteUpdateAsync(update => update.SetProperty(source => source.IsShared, shared), cancellationToken) == 1;

    /// <summary>Saves the reading's status and facts together. Returns false when the source is gone.</summary>
    public Task<bool> SaveReadingAsync(Guid id, ExtractionResult result, CancellationToken cancellationToken) =>
        SaveReadingAsync(database.Sources.Where(source => source.Id == id), id, result, cancellationToken);

    /// <summary>Saves the worker's result only while reading is still pending for this owner.</summary>
    internal Task<bool> SaveReadingAsync(LinkNoteJob job, ExtractionResult result, CancellationToken cancellationToken) =>
        SaveReadingAsync(PendingLinkReading(job), job.SourceId, result, cancellationToken);

    internal Task<List<LinkNoteJob>> UnfinishedLinkNotesAsync(CancellationToken cancellationToken) =>
        UnfinishedLinks().OrderBy(source => source.IntakeAt).Select(source => new LinkNoteJob(source.Id, source.OwnerKey)).ToListAsync(cancellationToken);

    internal Task<StoredSource?> FindUnfinishedLinkNoteAsync(LinkNoteJob job, CancellationToken cancellationToken) =>
        UnfinishedLink(job).AsNoTracking().SingleOrDefaultAsync(cancellationToken);

    internal Task MarkLinkReadingFailedAsync(LinkNoteJob job, CancellationToken cancellationToken) =>
        PendingLinkReading(job).ExecuteUpdateAsync(update => update
                .SetProperty(source => source.Status, SourceStatus.InvalidOutput)
                .SetProperty(source => source.PageOutcome, source => source.PageOutcome == PageOutcome.Pending ? PageOutcome.Failed : source.PageOutcome)
                .SetProperty(source => source.PageFailure, source => source.PageOutcome == PageOutcome.Pending ? LinkNoteWorker.Unexpected : source.PageFailure), cancellationToken);

    private IQueryable<StoredSource> PendingLinkReading(LinkNoteJob job) =>
        UnfinishedLink(job).Where(source => source.Status == SourceStatus.Pending);

    // Sharing does not grant writes. A job must match the source's actual owner.
    private IQueryable<StoredSource> UnfinishedLink(LinkNoteJob job) =>
        UnfinishedLinks().Where(source => source.Id == job.SourceId && source.OwnerKey == job.OwnerKey);

    // The request filter hides every row without an account. Exclude ordinary notes/files from recovery.
    private IQueryable<StoredSource> UnfinishedLinks() => database.Sources.IgnoreQueryFilters()
        .Where(source => source.PageOutcome != null && (source.PageOutcome == PageOutcome.Pending || source.Status == SourceStatus.Pending));

    /// <summary>Keeps the page's text or failure only while the page outcome is pending.</summary>
    internal async Task<bool> SavePageAsync(LinkNoteJob job, string? pageText, string? failure, string? finalAddress, CancellationToken cancellationToken)
    {
        var outcome = failure is null ? PageOutcome.Read : PageOutcome.Failed;
        return await UnfinishedLink(job).Where(source => source.PageOutcome == PageOutcome.Pending)
            .ExecuteUpdateAsync(update => update
                .SetProperty(source => source.PageOutcome, outcome)
                .SetProperty(source => source.PageText, pageText)
                .SetProperty(source => source.PageFailure, failure)
                .SetProperty(source => source.LinkAddress, source => finalAddress ?? source.LinkAddress), cancellationToken) == 1;
    }

    private async Task<bool> SaveReadingAsync(IQueryable<StoredSource> claim, Guid id, ExtractionResult result, CancellationToken cancellationToken)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        // Claim the still-existing source before inserting facts. This row lock also orders a concurrent deletion.
        if (await claim.ExecuteUpdateAsync(update => update.SetProperty(row => row.Status, result.Status), cancellationToken) == 0)
        {
            return false;
        }
        if (result.Item is { } item)
        {
            database.Items.Add(ItemFacts.From(id, item));
            if (item.TypeSuggestion is { } suggestion)
            {
                database.TypeSuggestions.Add(new(id, suggestion.Name, suggestion.Description));
            }
            database.Events.AddRange(item.Events.Select(fact => new CalendarEvent(Guid.NewGuid(), id,
                fact.Label, fact.Date, fact.Time, fact.DateReason)
            { EndDate = fact.EndDate }));
            database.Payments.AddRange(item.Payments.Select(fact => new Payment(Guid.NewGuid(), id,
                fact.Label, fact.Date, fact.DateReason, fact.Amount, fact.Currency, fact.AmountReason)));
        }
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }
}
