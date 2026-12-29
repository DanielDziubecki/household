using System.Net.Mail;
using System.Security.Claims;
using System.Text.Json;
using Household.Web.Data;
using Household.Web.Mail;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.Google;
using Microsoft.AspNetCore.Authentication.OAuth;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;

namespace Household.Web.Auth;

/// <summary>Google sign-in for allowlisted accounts. Every endpoint requires it unless it allows anonymous access itself.</summary>
public static partial class HouseholdAuth
{
    public const string SignInPath = "/sign-in";
    public const string Refused = "refused";
    public const string Failed = "failed";

    private const string ClientIdKey = "Authentication:Google:ClientId";
    private const string ClientSecretKey = "Authentication:Google:ClientSecret";
    private const string AllowedEmailsKey = "Authentication:AllowedEmails";
    private const string LegacyOwnerEmailKey = "Authentication:LegacyOwnerEmail";

    public static string? InvalidLegacyOwnerMessage(IConfiguration configuration)
    {
        var owner = LegacyOwnerEmail(configuration);
        return MailAddress.TryCreate(owner, out var address)
            && string.Equals(address.Address, owner, StringComparison.Ordinal)
            && AllowedEmails(configuration).Contains(address.Address, StringComparer.OrdinalIgnoreCase)
            ? null
            : $"Household requires {LegacyOwnerEmailKey} (HOUSEHOLD_AUTH_LEGACY_OWNER_EMAIL in .env) to be one email address on the sign-in allowlist.";
    }

    public static void AddHouseholdAuth(this IServiceCollection services)
    {
        // The key ring lives in the database, so a new app container can still read existing sessions.
        services.AddDataProtection().SetApplicationName("Household").PersistKeysToDbContext<HouseholdDbContext>();
        services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
            .AddCookie(options =>
            {
                options.Cookie.Name = "Household.Session";
                options.ExpireTimeSpan = TimeSpan.FromDays(30);
                options.SlidingExpiration = true;
                options.LoginPath = SignInPath;
                options.Events.OnValidatePrincipal = EndSessionOutsideAllowlistAsync;
                options.Events.OnRedirectToLogin = RedirectToSignIn;
                options.Events.OnRedirectToAccessDenied = RedirectToSignIn;
            })
            .AddGoogle(options =>
            {
                options.SignInScheme = CookieAuthenticationDefaults.AuthenticationScheme;
                options.Scope.Clear();
                options.Scope.Add("openid");
                options.Scope.Add("email");
                options.Scope.Add("profile");
                options.ClaimActions.Clear();
                // The defaults need HTTPS; the local app runs on plain HTTP and Google returns with a top-level GET.
                options.CorrelationCookie.SameSite = SameSiteMode.Lax;
                options.CorrelationCookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
                options.Events.OnCreatingTicket = AddVerifiedIdentity;
                options.Events.OnTicketReceived = RefuseOutsideAllowlist;
                options.Events.OnRemoteFailure = context =>
                {
                    // The message can hold Google's answer, so only the kind of failure is logged.
                    LogSignInFailed(context.HttpContext.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("Household.Web.Auth"),
                        context.Failure?.GetType().Name);
                    context.Response.Redirect($"{SignInPath}?result={Failed}");
                    context.HandleResponse();
                    return Task.CompletedTask;
                };
            });
        services.AddOptions<GoogleOptions>(GoogleDefaults.AuthenticationScheme).Configure<IConfiguration>((options, configuration) =>
        {
            options.ClientId = configuration[ClientIdKey] ?? "";
            options.ClientSecret = configuration[ClientSecretKey] ?? "";
        });
        services.AddAuthorizationBuilder().SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());
    }

    /// <summary>Names missing sign-in settings, never their values.</summary>
    public static string? MissingSettingsMessage(IConfiguration configuration)
    {
        var missing = new List<string>();
        if (string.IsNullOrWhiteSpace(configuration[ClientIdKey]))
        {
            missing.Add($"{ClientIdKey} (HOUSEHOLD_GOOGLE_CLIENT_ID in .env)");
        }
        if (string.IsNullOrWhiteSpace(configuration[ClientSecretKey]))
        {
            missing.Add($"{ClientSecretKey} (HOUSEHOLD_GOOGLE_CLIENT_SECRET in .env)");
        }
        if (AllowedEmails(configuration).Length == 0)
        {
            missing.Add($"{AllowedEmailsKey} (HOUSEHOLD_AUTH_ALLOWED_EMAILS in .env)");
        }
        return missing.Count == 0 ? null : $"Household cannot start without sign-in. Missing or empty settings: {string.Join(", ", missing)}.";
    }

    public static void MapSignOut(this IEndpointRouteBuilder endpoints) =>
        endpoints.MapPost("/sign-out", async (HttpContext context, IAntiforgery antiforgery) =>
        {
            if (!await antiforgery.IsRequestValidAsync(context))
            {
                return Results.BadRequest();
            }

            await context.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return Results.Redirect(SignInPath);
        });

    [LoggerMessage(LogLevel.Warning, "Google sign-in failed: {FailureType}.")]
    private static partial void LogSignInFailed(ILogger logger, string? failureType);

    internal static string[] AllowedEmails(IConfiguration configuration) =>
        [.. (configuration[AllowedEmailsKey] ?? "").Split(',', StringSplitOptions.TrimEntries).Where(email => email.Contains('@'))];

    internal static string? LegacyOwnerEmail(IConfiguration configuration) => configuration[LegacyOwnerEmailKey]?.Trim();

    internal static VerifiedAccount? RequestAccount(HttpContext? context) =>
        context?.User.Identity?.IsAuthenticated == true && IsAllowed(context, context.User)
            && context.User.FindFirstValue(ClaimTypes.NameIdentifier) is { Length: > 0 } subject
            && context.User.FindFirstValue(ClaimTypes.Email) is { } email
            ? new($"google:{subject}", email.ToLowerInvariant(), string.Equals(email,
                LegacyOwnerEmail(context.RequestServices.GetRequiredService<IConfiguration>()), StringComparison.OrdinalIgnoreCase))
            : null;

    private static bool IsAllowed(HttpContext context, ClaimsPrincipal? principal) =>
        principal?.FindFirstValue(ClaimTypes.NameIdentifier) is { Length: > 0 }
        && principal.FindFirstValue(ClaimTypes.Email) is { } email
        && AllowedEmails(context.RequestServices.GetRequiredService<IConfiguration>()).Contains(email, StringComparer.OrdinalIgnoreCase);

    private static Task AddVerifiedIdentity(OAuthCreatingTicketContext context)
    {
        // Without all three the identity stays empty, and RefuseOutsideAllowlist turns the account away.
        if (context.User.TryGetProperty("email_verified", out var verified) && verified.ValueKind == JsonValueKind.True
            && context.User.GetString("sub") is { Length: > 0 } subject
            && context.User.GetString("email") is { Length: > 0 } email)
        {
            context.Identity?.AddClaims([new Claim(ClaimTypes.NameIdentifier, subject), new Claim(ClaimTypes.Email, email),
                new Claim(GmailProof.SessionClaim, Guid.NewGuid().ToString("N"))]);
        }
        return Task.CompletedTask;
    }

    private static Task RefuseOutsideAllowlist(TicketReceivedContext context)
    {
        if (!IsAllowed(context.HttpContext, context.Principal))
        {
            context.Response.Redirect($"{SignInPath}?result={Refused}");
            context.HandleResponse();
        }
        return Task.CompletedTask;
    }

    private static async Task EndSessionOutsideAllowlistAsync(CookieValidatePrincipalContext context)
    {
        if (!IsAllowed(context.HttpContext, context.Principal))
        {
            context.RejectPrincipal();
            await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        }
    }

    internal static string? ItemDestination(string? path) =>
        path is { Length: 43 } && path.StartsWith("/items/", StringComparison.Ordinal)
            && Guid.TryParseExact(path.AsSpan(7), "D", out var id) ? $"/items/{id:D}" : null;

    private static Task RedirectToSignIn(RedirectContext<CookieAuthenticationOptions> context)
    {
        var destination = HttpMethods.IsGet(context.Request.Method) ? ItemDestination(context.Request.Path.Value) : null;
        context.Response.Redirect(destination is null ? SignInPath : $"{SignInPath}{QueryString.Create("destination", destination)}");
        return Task.CompletedTask;
    }
}

internal sealed record VerifiedAccount(string Key, string Email, bool IsOwner)
{
    public override string ToString() => nameof(VerifiedAccount);
}
