using Household.Web.Auth;
using Household.Web.Data;
using Microsoft.EntityFrameworkCore;

namespace Household.Web.Push;

/// <summary>Claims and attempts the first alert only after the item change has committed.</summary>
public sealed partial class SharedEventAlerts(HouseholdDbContext database, IConfiguration configuration, TimeProvider clock,
    PushSender push, ILogger<SharedEventAlerts> logger)
{
    internal async Task TrySendAsync(Guid item, HttpContext context)
    {
        if (HouseholdAuth.RequestAccount(context) is not { } actor)
        {
            return;
        }

        // The item's save is complete. A browser going away must not cancel the attempt.
        using var limit = new CancellationTokenSource(PushSender.TimeLimit);
        var ct = limit.Token;
        try
        {
            var now = clock.GetUtcNow();
            // Every caller tests committed state, not the state it loaded before its save.
            var claimed = await database.Sources.Where(source => source.Id == item && source.IsShared && source.SharedEventAlertClaimedAt == null
                    && database.Events.Any(row => row.SourceId == item && row.Date != null))
                .ExecuteUpdateAsync(set => set.SetProperty(source => source.SharedEventAlertClaimedAt, now), ct);
            if (claimed == 0 || !PushSender.IsConfigured(configuration))
            {
                return;
            }

            var recipients = HouseholdAuth.AllowedEmails(configuration).Where(email => !string.Equals(email, actor.Email, StringComparison.OrdinalIgnoreCase))
                .Select(email => email.ToLowerInvariant()).ToArray();
            if (recipients.Length == 0)
            {
                return;
            }
            // Push registrations are deliberately read across accounts, but only for the current allowlist.
            var subscriptions = await database.PushSubscriptions.AsNoTracking()
                .Where(row => row.AccountKey != actor.Key && row.VerifiedEmail != null && recipients.Contains(row.VerifiedEmail)).ToArrayAsync(ct);
            if (subscriptions.Length == 0)
            {
                return;
            }

            var events = await database.Events.AsNoTracking().Where(row => row.SourceId == item && row.Date != null).ToArrayAsync(ct);
            if (SharedEventAlertText.Compose(item, events, now) is not { } text)
            {
                return;
            }
            await push.SendAsync(subscriptions, text, null, () => LogFailed(logger), ct);
        }
        catch (Exception)
        {
            // Delivery (including the claim and cleanup) is best-effort; do not fail a committed item change.
            LogFailed(logger);
        }
    }

    [LoggerMessage(LogLevel.Warning, "Shared event alert delivery did not complete.")]
    private static partial void LogFailed(ILogger logger);
}
