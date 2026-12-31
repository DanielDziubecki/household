using Household.Web.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Household.Tests;

[Trait("Category", "Integration")]
public sealed class AskUsageTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(AskOperation.Question, 100)]
    [InlineData(AskOperation.Transcription, 50)]
    public async Task LastSlotIsCommittedOnceAcrossHostsAndCostSettlesOnTheOriginalDay(AskOperation operation, int limit)
    {
        var database = postgres.NewDatabase();
        var clock = new UsageClock(new DateTimeOffset(2026, 7, 8, 21, 59, 0, TimeSpan.Zero));
        await using var first = new IntakeHost(database, services => services.AddSingleton<TimeProvider>(clock));
        await using var scope = first.Services.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<AskUsageStore>();
        for (var i = 1; i < limit; i++)
        {
            Assert.NotNull(await store.TryClaimAsync(operation, Ct));
        }

        await using var second = new IntakeHost(database, services => services.AddSingleton<TimeProvider>(clock));
        var claims = await Task.WhenAll(Enumerable.Range(0, 6).Select(async i =>
        {
            await using var contender = (i % 2 == 0 ? first : second).Services.CreateAsyncScope();
            return await contender.ServiceProvider.GetRequiredService<AskUsageStore>().TryClaimAsync(operation, Ct);
        }));
        var last = Assert.Single(claims.OfType<Guid>());
        await using var restarted = new IntakeHost(database, services => services.AddSingleton<TimeProvider>(clock));
        await using var reopened = restarted.Services.CreateAsyncScope();
        var observer = reopened.ServiceProvider.GetRequiredService<HouseholdDbContext>();
        // A paid operation, immediately after admission, can already see its claim from another connection.
        var committed = await observer.AskUsage.AsNoTracking().SingleAsync(row => row.Id == last, Ct);
        Assert.Equal(new DateOnly(2026, 7, 8), committed.Day);
        Assert.Null(committed.ReportedCost);
        var reopenedStore = reopened.ServiceProvider.GetRequiredService<AskUsageStore>();
        Assert.Null(await reopenedStore.TryClaimAsync(operation, Ct));
        var other = operation == AskOperation.Question ? AskOperation.Transcription : AskOperation.Question;
        Assert.NotNull(await reopenedStore.TryClaimAsync(other, Ct));

        clock.Now = clock.Now.AddMinutes(1);
        var next = Assert.IsType<Guid>(await reopenedStore.TryClaimAsync(operation, Ct));
        await reopenedStore.RecordCostAsync(last, 0.00321m, Ct);
        await reopenedStore.RecordCostAsync(next, -1m, Ct);
        var settled = await observer.AskUsage.AsNoTracking().SingleAsync(row => row.Id == last, Ct);
        Assert.Equal(new DateOnly(2026, 7, 8), settled.Day);
        Assert.Equal(0.00321m, settled.ReportedCost);
        var nextDay = await observer.AskUsage.AsNoTracking().SingleAsync(row => row.Id == next, Ct);
        Assert.Equal(new DateOnly(2026, 7, 9), nextDay.Day);
        Assert.Null(nextDay.ReportedCost);
    }

    private sealed class UsageClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
