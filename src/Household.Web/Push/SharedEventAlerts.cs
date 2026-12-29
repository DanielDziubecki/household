using System.Net;
using Household.Web.Auth;
using Household.Web.Data;
using Lib.Net.Http.WebPush;
using Lib.Net.Http.WebPush.Authentication;
using Microsoft.EntityFrameworkCore;
using Subscription = Household.Web.Data.PushSubscription;

namespace Household.Web.Push;

/// <summary>Claims and attempts the first alert only after the item change has committed.</summary>
public sealed partial class SharedEventAlerts(HouseholdDbContext database, IConfiguration configuration, TimeProvider clock,
    IHttpClientFactory clients, ILogger<SharedEventAlerts> logger)
{
    internal const string ClientName = "SharedEventPush";
    internal static readonly HttpRequestOptionsKey<bool> RedactAddress = new("Household.Push.RedactAddress");

    internal async Task TrySendAsync(Guid item, HttpContext context)
    {
        if (HouseholdAuth.RequestAccount(context) is not { } actor)
        {
            return;
        }

        // The item's save is complete. A browser going away must not cancel the attempt.
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var ct = limit.Token;
        try
        {
            var now = clock.GetUtcNow();
            // Every caller tests committed state, not the state it loaded before its save.
            var claimed = await database.Sources.Where(source => source.Id == item && source.IsShared && source.SharedEventAlertClaimedAt == null
                    && database.Events.Any(row => row.SourceId == item && row.Date != null))
                .ExecuteUpdateAsync(set => set.SetProperty(source => source.SharedEventAlertClaimedAt, now), ct);
            if (claimed == 0 || !HasValue("Push:PublicKey", out var publicValue) || !HasValue("Push:PrivateKey", out var privateValue)
                || !HasValue("Push:Subject", out var subject))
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
            using var http = clients.CreateClient(ClientName);
            using var network = CancellationTokenSource.CreateLinkedTokenSource(ct);
            // Leave time to remove expired subscriptions even if another provider stalls.
            network.CancelAfter(TimeSpan.FromSeconds(9));
            var client = new PushServiceClient(http) { AutoRetryAfter = false, DefaultAuthenticationScheme = VapidAuthenticationScheme.Vapid };
            var expired = await Task.WhenAll(subscriptions.Where(row => Supported(row.Endpoint))
                .Select(row => SendAsync(client, row, text, publicValue, privateValue, subject, network.Token)));
            foreach (var row in expired.OfType<Subscription>())
            {
                // Do not remove a registration that was replaced while the request was in flight.
                await database.PushSubscriptions.Where(current => current.Endpoint == row.Endpoint && current.AccountKey == row.AccountKey
                    && current.P256dh == row.P256dh && current.Auth == row.Auth).ExecuteDeleteAsync(ct);
            }
        }
        catch (Exception)
        {
            // Delivery (including the claim and cleanup) is best-effort; do not fail a committed item change.
            LogFailed(logger);
        }
    }

    private async Task<Subscription?> SendAsync(PushServiceClient client, Subscription row, string text,
        string publicValue, string privateValue, string subject, CancellationToken ct)
    {
        try
        {
            using var authentication = new VapidAuthentication(publicValue, privateValue) { Subject = subject };
            var subscription = new Lib.Net.Http.WebPush.PushSubscription { Endpoint = row.Endpoint };
            subscription.SetKey(PushEncryptionKeyName.P256DH, row.P256dh);
            subscription.SetKey(PushEncryptionKeyName.Auth, row.Auth);
            await client.RequestPushMessageDeliveryAsync(subscription, new PushMessage(text), authentication, ct);
        }
        catch (PushServiceClientException exception) when (exception.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
        {
            return row;
        }
        catch (Exception)
        {
            // The library exception can hold the address, keys and response body. Never log it.
            LogFailed(logger);
        }
        return null;
    }

    private bool HasValue(string key, out string value)
    {
        value = configuration[key] ?? "";
        return !string.IsNullOrWhiteSpace(value);
    }

    private static bool Supported(string endpoint) => Uri.TryCreate(endpoint, UriKind.Absolute, out var address)
        && address.Scheme == Uri.UriSchemeHttps && address.IsDefaultPort && address.UserInfo.Length == 0 && address.Fragment.Length == 0
        && (address.IdnHost is "fcm.googleapis.com" or "updates.push.services.mozilla.com"
            || address.IdnHost.EndsWith(".push.apple.com", StringComparison.Ordinal)
            || address.IdnHost.EndsWith(".notify.windows.com", StringComparison.Ordinal));

    [LoggerMessage(LogLevel.Warning, "Shared event alert delivery did not complete.")]
    private static partial void LogFailed(ILogger logger);

    internal sealed class RedactAddressHandler : DelegatingHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            request.Options.Set(RedactAddress, true);
            return base.SendAsync(request, cancellationToken);
        }
    }
}
