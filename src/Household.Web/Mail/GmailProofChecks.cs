using System.Security.Cryptography;
using Household.Web.Data;
using Microsoft.EntityFrameworkCore;

namespace Household.Web.Mail;

/// <summary>When the proof mailbox is read next, and how the last read went. Holds nothing about the messages but their number.</summary>
public sealed class GmailProofCheck
{
    public Guid ConnectionId { get; init; }
    public DateTimeOffset NextCheckAt { get; init; }
    public DateTimeOffset? LastReadAt { get; init; }
    public int? LastReadCount { get; init; }
    /// <summary>Set by a failed read and cleared by the next successful one.</summary>
    public DateTimeOffset? LastFailedAt { get; init; }
}

public sealed partial class GmailProofChecks(HouseholdDbContext database, IMailboxConnections connections, GmailProofClient google,
    TimeProvider clock, ILogger<GmailProofChecks> logger)
{
    private const string Purpose = "gmail-proof";
    private static readonly TimeSpan Interval = TimeSpan.FromDays(1);
    private static readonly TimeSpan ReadLimit = TimeSpan.FromMinutes(1);

    public async Task ConnectAsync(string owner, string refreshToken, CancellationToken cancellationToken)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        var connection = await connections.SaveAsync(owner, Purpose, refreshToken, cancellationToken);
        database.GmailProofChecks.Add(new() { ConnectionId = connection.Id, NextCheckAt = connection.ConnectedAt + Interval });
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public Task DisconnectAsync(string owner, CancellationToken cancellationToken) => connections.DisconnectAsync(owner, Purpose, cancellationToken);

    public async Task<GmailProofStatus?> FindAsync(string owner, CancellationToken cancellationToken) =>
        await connections.FindAsync(owner, Purpose, cancellationToken) is { } connection
        && await database.GmailProofChecks.AsNoTracking().SingleOrDefaultAsync(item => item.ConnectionId == connection.Id, cancellationToken) is { } check
            ? new(connection, check) : null;

    public async Task ReadNowAsync(string owner, CancellationToken cancellationToken)
    {
        if (await connections.FindAsync(owner, Purpose, cancellationToken) is { AccessLostAt: null } connection)
        {
            await ReadAsync(owner, connection.Id, cancellationToken);
        }
    }

    public async Task ReadDueAsync(CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var due = await (from check in database.GmailProofChecks
                         join connection in database.MailboxConnections on check.ConnectionId equals connection.Id
                         where check.NextCheckAt <= now && connection.AccessLostAt == null
                         select new { connection.Id, connection.Owner, check.NextCheckAt }).ToListAsync(cancellationToken);
        foreach (var item in due)
        {
            // Keeps the time of day of the consent, also after days without a running app.
            var next = item.NextCheckAt + (Math.Floor((now - item.NextCheckAt) / Interval) + 1) * Interval;
            // Claimed before the read: during a deploy the old and the new app both run.
            if (await database.GmailProofChecks.Where(check => check.ConnectionId == item.Id && check.NextCheckAt == item.NextCheckAt)
                .ExecuteUpdateAsync(update => update.SetProperty(check => check.NextCheckAt, next), cancellationToken) == 1)
            {
                await ReadAsync(item.Owner, item.Id, cancellationToken);
            }
        }
    }

    // Results go to this connection's own row, so a read that ends after a disconnect or a new consent writes nothing.
    private async Task ReadAsync(string owner, Guid id, CancellationToken cancellationToken)
    {
        GmailProofFailure failure;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(ReadLimit);
        try
        {
            if (await connections.ReadCredentialAsync(owner, id, limit.Token) is not { } refreshToken)
            {
                return;
            }
            int? count = await google.CountReadableMessagesAsync(await google.RefreshAsync(refreshToken, limit.Token), limit.Token);
            DateTimeOffset? readAt = clock.GetUtcNow();
            await database.GmailProofChecks.Where(check => check.ConnectionId == id).ExecuteUpdateAsync(update => update
                .SetProperty(check => check.LastReadAt, readAt)
                .SetProperty(check => check.LastReadCount, count)
                .SetProperty(check => check.LastFailedAt, (DateTimeOffset?)null), cancellationToken);
            return;
        }
        catch (GmailProofException exception)
        {
            failure = exception.Failure;
        }
        catch (CryptographicException)
        {
            // The right key makes the grant usable again, so access isn't lost.
            failure = GmailProofFailure.CredentialUnreadable;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            failure = GmailProofFailure.GoogleUnavailable;
        }

        LogReadFailed(logger, failure);
        await connections.ReportFailureAsync(owner, id, failure == GmailProofFailure.AccessLost ? MailboxFailure.Permanent : MailboxFailure.Transient, cancellationToken);
        DateTimeOffset? failedAt = clock.GetUtcNow();
        await database.GmailProofChecks.Where(check => check.ConnectionId == id)
            .ExecuteUpdateAsync(update => update.SetProperty(check => check.LastFailedAt, failedAt), cancellationToken);
    }

    [LoggerMessage(LogLevel.Warning, "Gmail proof read failed: {Failure}.")]
    private static partial void LogReadFailed(ILogger logger, GmailProofFailure failure);
}

public sealed record GmailProofStatus(MailboxConnection Connection, GmailProofCheck Check);

/// <summary>Reads the proof mailbox once a day. The time of the next read is in the database, so a redeploy doesn't change it.</summary>
public sealed partial class GmailProofDailyCheck(IServiceScopeFactory scopes, GmailProofSettings settings, TimeProvider clock,
    ILogger<GmailProofDailyCheck> logger) : BackgroundService
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (settings.Enabled is not null)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<GmailProofChecks>().ReadDueAsync(stoppingToken);
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                // An unhandled exception here would stop the whole app.
                LogCheckFailed(logger, exception.GetType().Name);
            }
            await Task.Delay(PollInterval, clock, stoppingToken);
        }
    }

    [LoggerMessage(LogLevel.Warning, "Gmail proof daily check failed: {FailureType}.")]
    private static partial void LogCheckFailed(ILogger logger, string failureType);
}
