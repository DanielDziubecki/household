using System.Data;
using Household.Web.Calendar;
using Microsoft.EntityFrameworkCore;

namespace Household.Web.Data;

public enum AskOperation { Question = 1, Transcription = 2 }

public sealed record AskUsageClaim(Guid Id, DateOnly Day, AskOperation Operation)
{
    public decimal? ReportedCost { get; init; }
}

public sealed class AskUsageStore(HouseholdDbContext database, TimeProvider clock)
{
    public async Task<Guid?> TryClaimAsync(AskOperation operation, CancellationToken cancellationToken)
    {
        var limit = operation switch
        {
            AskOperation.Question => 100,
            AskOperation.Transcription => 50,
            _ => throw new ArgumentOutOfRangeException(nameof(operation)),
        };
        await using var transaction = await database.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
        // Transaction-scoped across all app instances. Each statement after the lock sees prior committed claims.
        await database.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(157001, {(int)operation})", cancellationToken);
        var day = HomeCalendar.WarsawDay(clock.GetUtcNow());
        if (await database.AskUsage.CountAsync(row => row.Operation == operation && row.Day == day, cancellationToken) >= limit)
        {
            return null;
        }
        var id = Guid.NewGuid();
        database.AskUsage.Add(new(id, day, operation));
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return id;
    }

    public async Task RecordCostAsync(Guid claimId, decimal? cost, CancellationToken cancellationToken)
    {
        if (cost is >= 0)
        {
            await database.AskUsage.Where(row => row.Id == claimId && row.ReportedCost == null)
                .ExecuteUpdateAsync(set => set.SetProperty(row => row.ReportedCost, cost), cancellationToken);
        }
    }
}
