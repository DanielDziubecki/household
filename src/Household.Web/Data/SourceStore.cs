using Microsoft.EntityFrameworkCore;

namespace Household.Web.Data;

public sealed class SourceStore(HouseholdDbContext database)
{
    public async Task<StoredSource> SaveAsync(byte[]? bytes, string? mediaType, string? note, DateTimeOffset intakeAt, CancellationToken cancellationToken)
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
}
