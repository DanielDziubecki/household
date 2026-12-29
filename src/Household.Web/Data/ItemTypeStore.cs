using Household.Web.Extraction;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Household.Web.Data;

public sealed record StoredTypeSuggestion(Guid SourceId, string Name, string Description);

public sealed record ApprovedType(string NameKey, string Name, string Description);

public sealed class ItemTypeStore(HouseholdDbContext database)
{
    public async Task<TypeCatalog> LoadCatalogAsync(CancellationToken cancellationToken) => new(
        await database.ApprovedTypes.OrderBy(type => type.Name)
            .Select(type => new ItemType(type.Name, type.Description)).ToListAsync(cancellationToken));

    /// <summary>Assigns a type to an item that has none. Returns false when the item already got one.</summary>
    public async Task<bool> AssignAsync(Guid sourceId, string typeName, CancellationToken cancellationToken) =>
        await database.Items.Where(item => item.SourceId == sourceId && item.TypeName == null && item.TypeRejection == null)
            .ExecuteUpdateAsync(update => update.SetProperty(item => item.TypeName, typeName), cancellationToken) == 1;

    /// <summary>Adds the type and assigns it, or does neither when the name or the item was taken in the meantime.</summary>
    public async Task<bool> ApproveAsync(Guid sourceId, ItemType type, CancellationToken cancellationToken)
    {
        if (!database.IsOwner)
        {
            return false;
        }
        var name = TypeCatalog.CleanName(type.Name);
        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        database.ApprovedTypes.Add(new ApprovedType(TypeCatalog.NameKey(name), name, TypeCatalog.CleanDescription(type.Description)));
        try
        {
            await database.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            database.ChangeTracker.Clear();
            return false;
        }
        if (!await AssignAsync(sourceId, name, cancellationToken))
        {
            database.ChangeTracker.Clear();
            return false;
        }
        await transaction.CommitAsync(cancellationToken);
        return true;
    }
}
