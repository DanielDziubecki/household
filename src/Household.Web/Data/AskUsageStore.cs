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
    private const int QuestionLimit = 100;
    private const int TranscriptionLimit = 50;

    public async Task<Guid?> TryClaimAsync(AskOperation operation, CancellationToken cancellationToken)
    {
        var limit = operation switch
        {
            AskOperation.Question => QuestionLimit,
            AskOperation.Transcription => TranscriptionLimit,
            _ => throw new ArgumentOutOfRangeException(nameof(operation)),
        };
        await using var transaction = await database.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
        await LockAsync(operation, cancellationToken);
        var day = HomeCalendar.WarsawDay(clock.GetUtcNow());
        if (await CountAsync(operation, day, cancellationToken) >= limit)
        {
            return null;
        }
        var id = Guid.NewGuid();
        database.AskUsage.Add(new(id, day, operation));
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return id;
    }

    internal async Task<AskUsageClaim?> TryClaimTranscriptionAsync(Guid sourceId, CancellationToken cancellationToken)
    {
        const AskOperation operation = AskOperation.Transcription;
        await using var transaction = await database.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
        await LockAsync(operation, cancellationToken);
        var day = HomeCalendar.WarsawDay(clock.GetUtcNow());
        // Only the background worker calls this path. The row is also the unique, durable per-file attempt marker.
        var eligible = database.AskFileTexts.IgnoreQueryFilters().Where(file => file.SourceId == sourceId && file.ClaimId == null
            && (file.Outcome == FileTextOutcome.NeedsTranscription || (file.Outcome == FileTextOutcome.Deferred && file.DeferredDay < day)));
        if (await CountAsync(operation, day, cancellationToken) >= TranscriptionLimit)
        {
            await eligible.ExecuteUpdateAsync(set => set.SetProperty(file => file.Outcome, FileTextOutcome.Deferred)
                .SetProperty(file => file.DeferredDay, day), cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return null;
        }
        var id = Guid.NewGuid();
        if (await eligible.ExecuteUpdateAsync(set => set.SetProperty(file => file.Outcome, FileTextOutcome.Reading)
            .SetProperty(file => file.DeferredDay, (DateOnly?)null).SetProperty(file => file.ClaimId, id), cancellationToken) != 1)
        {
            return null;
        }
        var claim = new AskUsageClaim(id, day, operation);
        database.AskUsage.Add(claim);
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return claim;
    }

    internal async Task<bool> QuestionsAtLimitAsync(DateOnly day, CancellationToken cancellationToken) =>
        await CountAsync(AskOperation.Question, day, cancellationToken) >= QuestionLimit;

    internal async Task<bool> TranscriptionsAtLimitAsync(DateOnly day, CancellationToken cancellationToken) =>
        await CountAsync(AskOperation.Transcription, day, cancellationToken) >= TranscriptionLimit;

    // Transaction-scoped across all app instances. Each statement after the lock sees prior committed claims.
    private Task<int> LockAsync(AskOperation operation, CancellationToken cancellationToken) =>
        database.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(157001, {(int)operation})", cancellationToken);

    private Task<int> CountAsync(AskOperation operation, DateOnly day, CancellationToken cancellationToken) =>
        database.AskUsage.CountAsync(row => row.Operation == operation && row.Day == day, cancellationToken);

    public async Task RecordCostAsync(Guid claimId, decimal? cost, CancellationToken cancellationToken)
    {
        if (cost is >= 0)
        {
            await database.AskUsage.Where(row => row.Id == claimId && row.ReportedCost == null)
                .ExecuteUpdateAsync(set => set.SetProperty(row => row.ReportedCost, cost), cancellationToken);
        }
    }
}
