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

    /// <summary>The same save for <see cref="LinkNoteWorker"/>, which has no signed-in account.</summary>
    internal Task<bool> SaveReadingAsync(LinkNoteJob job, ExtractionResult result, CancellationToken cancellationToken) =>
        SaveReadingAsync(SubmittedSource(job), job.SourceId, result, cancellationToken);

    internal Task<StoredSource?> FindUnreadLinkNoteAsync(LinkNoteJob job, CancellationToken cancellationToken) =>
        SubmittedSource(job).AsNoTracking().SingleOrDefaultAsync(source => source.PageOutcome == PageOutcome.Pending, cancellationToken);

    /// <summary>Keeps the page's text, or why there is none. Returns false when the source is gone.</summary>
    internal async Task<bool> SavePageAsync(LinkNoteJob job, string? pageText, string? failure, CancellationToken cancellationToken)
    {
        var outcome = failure is null ? PageOutcome.Read : PageOutcome.Failed;
        return await SubmittedSource(job).ExecuteUpdateAsync(update => update
            .SetProperty(source => source.PageOutcome, outcome)
            .SetProperty(source => source.PageText, pageText)
            .SetProperty(source => source.PageFailure, failure), cancellationToken) == 1;
    }

    // The request filter hides every row without a signed-in account. The job names one source and its owner; sharing grants nothing here.
    private IQueryable<StoredSource> SubmittedSource(LinkNoteJob job) => database.Sources.IgnoreQueryFilters()
        .Where(source => source.Id == job.SourceId && source.OwnerKey == job.OwnerKey);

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
