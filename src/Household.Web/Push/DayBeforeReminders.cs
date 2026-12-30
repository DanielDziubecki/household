using Household.Web.Auth;
using Household.Web.Calendar;
using Household.Web.Data;
using Microsoft.EntityFrameworkCore;
using Subscription = Household.Web.Data.PushSubscription;

namespace Household.Web.Push;

/// <summary>Sends each member one reminder of tomorrow's events and unpaid payments, from 18:00 until midnight in Warsaw.</summary>
public sealed partial class DayBeforeReminders(HouseholdDbContext database, PushSender push, IConfiguration configuration, TimeProvider clock,
    ILogger<DayBeforeReminders> logger)
{
    private const int SendHour = 18;

    internal async Task SendDueAsync(CancellationToken stoppingToken)
    {
        if (HomeCalendar.WarsawTime(clock.GetUtcNow()).Hour < SendHour)
        {
            return;
        }

        var allowed = HouseholdAuth.AllowedEmails(configuration).Select(email => email.ToLowerInvariant()).ToArray();
        var subscriptions = await database.PushSubscriptions.AsNoTracking()
            .Where(row => row.RemindersEnabled && row.VerifiedEmail != null && allowed.Contains(row.VerifiedEmail)).ToArrayAsync(stoppingToken);
        foreach (var member in subscriptions.GroupBy(row => row.AccountKey))
        {
            stoppingToken.ThrowIfCancellationRequested();
            // A stopping app finishes the member it has claimed; the claim is never retried.
            using var limit = new CancellationTokenSource(PushSender.TimeLimit);
            try
            {
                await SendAsync(member.Key, [.. member], limit.Token);
            }
            catch (Exception)
            {
                // One member's failure must not cost the others their reminder.
                LogFailed(logger);
            }
        }
    }

    private async Task SendAsync(string account, Subscription[] browsers, CancellationToken ct)
    {
        var now = HomeCalendar.WarsawTime(clock.GetUtcNow());
        var today = DateOnly.FromDateTime(now.DateTime);
        if (now.Hour < SendHour || await database.ReminderClaims.AnyAsync(claim => claim.AccountKey == account && claim.SendDate == today, ct))
        {
            return;
        }

        var ownsLegacyItems = browsers.Any(row => string.Equals(row.VerifiedEmail, HouseholdAuth.LegacyOwnerEmail(configuration), StringComparison.OrdinalIgnoreCase));
        var tomorrow = today.AddDays(1);
        if (DayBeforeReminderText.Compose(tomorrow, await EntriesAsync(account, ownsLegacyItems, tomorrow, ct)) is not { } text)
        {
            return;
        }
        // Claimed before the send: during a deploy the old and the new app both run.
        if (await database.Database.ExecuteSqlAsync($"""
            INSERT INTO reminder_claims ("AccountKey", "SendDate") VALUES ({account}, {today}) ON CONFLICT DO NOTHING
            """, ct) == 1)
        {
            var untilMidnight = (int)Math.Ceiling((TimeSpan.FromDays(1) - now.TimeOfDay).TotalSeconds);
            await push.SendAsync(browsers, text, untilMidnight, () => LogFailed(logger), ct);
        }
    }

    // No request, so no signed-in account: the filters of the context would hide every row. The same access rule is applied here.
    private async Task<ReminderEntry[]> EntriesAsync(string account, bool ownsLegacyItems, DateOnly day, CancellationToken ct)
    {
        var visible = database.Sources.IgnoreQueryFilters().Where(source => source.IsShared || source.OwnerKey == account
            || (ownsLegacyItems && source.OwnerKey == HouseholdDbContext.LegacyOwnerKey));
        var events = await (from row in database.Events.IgnoreQueryFilters()
                            join source in visible on row.SourceId equals source.Id
                            where row.Date == day
                            select new ReminderEntry(row.Id, row.SourceId, row.Title, row.Time, false, source.IntakeAt, row.EndDate)).ToArrayAsync(ct);
        var payments = await (from row in database.Payments.IgnoreQueryFilters()
                              join source in visible on row.SourceId equals source.Id
                              where row.Date == day && !row.IsPaid
                              select new ReminderEntry(row.Id, row.SourceId, row.Title, null, true, source.IntakeAt, null)).ToArrayAsync(ct);
        return [.. events, .. payments];
    }

    [LoggerMessage(LogLevel.Warning, "Day-before reminder delivery did not complete.")]
    private static partial void LogFailed(ILogger logger);
}

/// <summary>Checks every minute whether reminders are due. What was sent is in the database, so a restart doesn't repeat it.</summary>
public sealed partial class DayBeforeReminderJob(IServiceScopeFactory scopes, IConfiguration configuration, TimeProvider clock,
    ILogger<DayBeforeReminderJob> logger) : BackgroundService
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (PushSender.IsConfigured(configuration))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<DayBeforeReminders>().SendDueAsync(stoppingToken);
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                // An unhandled exception here would stop the whole app.
                LogCheckFailed(logger, exception.GetType().Name);
            }
            await Task.Delay(PollInterval, clock, stoppingToken);
        }
    }

    [LoggerMessage(LogLevel.Warning, "Day-before reminder check failed: {FailureType}.")]
    private static partial void LogCheckFailed(ILogger logger, string failureType);
}
