using System.Net;
using Household.Web.Data;
using Lib.Net.Http.WebPush;
using Lib.Net.Http.WebPush.Authentication;
using Microsoft.EntityFrameworkCore;
using Subscription = Household.Web.Data.PushSubscription;

namespace Household.Web.Push;

/// <summary>Sends one text to a set of registered browsers and removes the registrations that have expired.</summary>
public sealed class PushSender(HouseholdDbContext database, IConfiguration configuration, IHttpClientFactory clients)
{
    internal const string ClientName = "SharedEventPush";
    internal static readonly HttpRequestOptionsKey<bool> RedactAddress = new("Household.Push.RedactAddress");
    internal static readonly TimeSpan TimeLimit = TimeSpan.FromSeconds(10);

    internal static bool IsConfigured(IConfiguration configuration) => !string.IsNullOrWhiteSpace(configuration["Push:PublicKey"])
        && !string.IsNullOrWhiteSpace(configuration["Push:PrivateKey"]) && !string.IsNullOrWhiteSpace(configuration["Push:Subject"]);

    /// <param name="subscriptions">The browsers to contact.</param>
    /// <param name="text">The payload for the notification worker.</param>
    /// <param name="timeToLive">Seconds the provider may keep the message for an offline browser; null leaves the library's default.</param>
    /// <param name="logFailed">Called for each failed attempt, without its exception: that can hold the address, keys and response body.</param>
    /// <param name="ct">Ends the whole attempt; the caller limits it to <see cref="TimeLimit"/>.</param>
    internal async Task SendAsync(IEnumerable<Subscription> subscriptions, string text, int? timeToLive, Action logFailed, CancellationToken ct)
    {
        using var http = clients.CreateClient(ClientName);
        using var network = CancellationTokenSource.CreateLinkedTokenSource(ct);
        // Leave time to remove expired subscriptions even if another provider stalls.
        network.CancelAfter(TimeLimit - TimeSpan.FromSeconds(1));
        var client = new PushServiceClient(http) { AutoRetryAfter = false, DefaultAuthenticationScheme = VapidAuthenticationScheme.Vapid };
        var expired = await Task.WhenAll(subscriptions.Where(row => Supported(row.Endpoint))
            .Select(row => SendAsync(client, row, text, timeToLive, logFailed, network.Token)));
        foreach (var row in expired.OfType<Subscription>())
        {
            // Do not remove a registration that was replaced while the request was in flight.
            await database.PushSubscriptions.Where(current => current.Endpoint == row.Endpoint && current.AccountKey == row.AccountKey
                && current.P256dh == row.P256dh && current.Auth == row.Auth).ExecuteDeleteAsync(ct);
        }
    }

    private async Task<Subscription?> SendAsync(PushServiceClient client, Subscription row, string text, int? timeToLive, Action logFailed, CancellationToken ct)
    {
        try
        {
            using var authentication = new VapidAuthentication(configuration["Push:PublicKey"], configuration["Push:PrivateKey"])
            {
                Subject = configuration["Push:Subject"],
            };
            var subscription = new Lib.Net.Http.WebPush.PushSubscription { Endpoint = row.Endpoint };
            subscription.SetKey(PushEncryptionKeyName.P256DH, row.P256dh);
            subscription.SetKey(PushEncryptionKeyName.Auth, row.Auth);
            await client.RequestPushMessageDeliveryAsync(subscription, new PushMessage(text) { TimeToLive = timeToLive }, authentication, ct);
        }
        catch (PushServiceClientException exception) when (exception.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
        {
            return row;
        }
        catch (Exception)
        {
            // The library exception can hold the address, keys and response body. Never log it.
            logFailed();
        }
        return null;
    }

    private static bool Supported(string endpoint) => Uri.TryCreate(endpoint, UriKind.Absolute, out var address)
        && address.Scheme == Uri.UriSchemeHttps && address.IsDefaultPort && address.UserInfo.Length == 0 && address.Fragment.Length == 0
        && (address.IdnHost is "fcm.googleapis.com" or "updates.push.services.mozilla.com"
            || address.IdnHost.EndsWith(".push.apple.com", StringComparison.Ordinal)
            || address.IdnHost.EndsWith(".notify.windows.com", StringComparison.Ordinal));

    internal sealed class RedactAddressHandler : DelegatingHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            request.Options.Set(RedactAddress, true);
            return base.SendAsync(request, cancellationToken);
        }
    }
}
