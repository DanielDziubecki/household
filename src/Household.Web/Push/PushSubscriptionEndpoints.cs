using System.Buffers.Text;
using System.Text;
using Household.Web.Auth;
using Household.Web.Data;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.EntityFrameworkCore;

namespace Household.Web.Push;

/// <summary>Lets the signed-in account register, check and remove its own browsers, and choose their reminders. It never contacts the submitted address.</summary>
public static class PushSubscriptionEndpoints
{
    public const int MaxEndpointLength = 2048;

    // An uncompressed P-256 point, which starts with byte 4, and a secret.
    private const int P256dhBytes = 65;
    private const int AuthBytes = 16;

    public static void MapPushSubscriptions(this IEndpointRouteBuilder endpoints) =>
        endpoints.MapPost("/push/subscriptions", async (HttpContext context, IAntiforgery antiforgery, HouseholdDbContext database, CancellationToken cancellationToken) =>
        {
            if (!context.Request.HasFormContentType || !await antiforgery.IsRequestValidAsync(context))
            {
                return Results.BadRequest();
            }
            if (HouseholdAuth.RequestAccount(context) is not { } account)
            {
                return Results.Unauthorized();
            }

            var form = await context.Request.ReadFormAsync(cancellationToken);
            var endpoint = form["endpoint"].ToString();
            if (!IsEndpoint(endpoint))
            {
                return Results.BadRequest();
            }

            // Another account's registration looks the same as a missing one.
            var own = database.PushSubscriptions.Where(row => row.Endpoint == endpoint && row.AccountKey == account.Key);
            switch (form["operation"].ToString())
            {
                case "status":
                    // Existing opted-in browsers acquire a verified email on their next signed-in status check.
                    var existing = await own.Select(row => new { row.VerifiedEmail, row.RemindersEnabled }).SingleOrDefaultAsync(cancellationToken);
                    return existing is not null && (existing.VerifiedEmail == account.Email
                        || await own.ExecuteUpdateAsync(set => set.SetProperty(row => row.VerifiedEmail, account.Email), cancellationToken) == 1)
                        ? Registered(existing.RemindersEnabled) : NotRegistered();
                case "reminders":
                    var choice = form["reminders"].ToString();
                    if (choice is not ("true" or "false"))
                    {
                        return Results.BadRequest();
                    }
                    var reminders = choice == "true";
                    return await own.ExecuteUpdateAsync(set => set.SetProperty(row => row.RemindersEnabled, reminders), cancellationToken) == 1
                        ? Registered(reminders) : NotRegistered();
                case "disable":
                    await own.ExecuteDeleteAsync(cancellationToken);
                    return NotRegistered();
                case "enable":
                    var p256dh = form["p256dh"].ToString();
                    var auth = form["auth"].ToString();
                    if (Decode(p256dh) is not { Length: P256dhBytes } point || point[0] != 4 || Decode(auth) is not { Length: AuthBytes })
                    {
                        return Results.BadRequest();
                    }
                    var saved = await database.Database.ExecuteSqlAsync($"""
                        INSERT INTO push_subscriptions ("Endpoint", "AccountKey", "P256dh", "Auth", "VerifiedEmail")
                        VALUES ({endpoint}, {account.Key}, {p256dh}, {auth}, {account.Email})
                        ON CONFLICT ("Endpoint") DO UPDATE SET "P256dh" = excluded."P256dh", "Auth" = excluded."Auth", "VerifiedEmail" = excluded."VerifiedEmail"
                        WHERE push_subscriptions."AccountKey" = excluded."AccountKey"
                        """, cancellationToken);
                    // Enabling again keeps the stored reminder choice.
                    return saved == 1 ? Registered(await own.Select(row => row.RemindersEnabled).SingleAsync(cancellationToken)) : Results.Conflict();
                default:
                    return Results.BadRequest();
            }
        });

    private static IResult Registered(bool reminders) => Results.Json(new { registered = true, reminders });

    private static IResult NotRegistered() => Results.Json(new { registered = false });

    private static bool IsEndpoint(string value) => value.Length <= MaxEndpointLength && Ascii.IsValid(value)
        && Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps;

    /// <summary>Accepts only the exact form browsers send: base64url without padding or the white space the decoder would skip.</summary>
    private static byte[]? Decode(string value) =>
        Base64Url.IsValid(value) && Base64Url.DecodeFromChars(value) is var bytes && Base64Url.EncodeToString(bytes) == value ? bytes : null;
}
