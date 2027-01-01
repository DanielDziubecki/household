using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Household.Web.Auth;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.WebUtilities;

namespace Household.Web.Mail;

public sealed class GmailProofSettings
{
    private const int KeySize = 32;

    public GmailProofSettings(IConfiguration configuration)
    {
        var section = configuration.GetSection("GmailProof");
        var key = new byte[KeySize];
        if (Convert.TryFromBase64String(section["EncryptionKey"] ?? "", key, out var length) && length == KeySize)
        {
            EncryptionKey = key;
        }
        var mailbox = section["MailboxEmail"]?.Trim();
        var client = section["ClientId"]?.Trim();
        var secret = section["ClientSecret"]?.Trim();
        if (EncryptionKey is not null && mailbox?.Contains('@') == true && !string.IsNullOrEmpty(client) && !string.IsNullOrEmpty(secret))
        {
            Enabled = new(mailbox, client, secret);
        }
    }

    /// <summary>Null unless every proof setting is usable; the proof then has no card, endpoints or background reads.</summary>
    public GmailProofOptions? Enabled { get; }

    /// <summary>Encrypts every mailbox credential, also of a connector that outlives the proof.</summary>
    internal byte[]? EncryptionKey { get; }
}

// Not a record: its text would contain the secrets.
public sealed class GmailProofOptions(string mailbox, string clientId, string clientSecret)
{
    public string Mailbox { get; } = mailbox;
    public string ClientId { get; } = clientId;
    public string ClientSecret { get; } = clientSecret;
}

/// <summary>Consents waiting for Google's answer, each usable once by the sign-in and browser that started it. A restart forgets them.</summary>
internal sealed class GmailProofConsent(TimeProvider clock)
{
    private const string CorrelationCookie = "Household.GmailProof";
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);
    private readonly Dictionary<string, Pending> _pending = [];

    public IResult Start(HttpContext context, GmailProofOptions options, string owner, string session)
    {
        var state = NewValue();
        var correlation = NewValue();
        var verifier = NewValue();
        var redirect = $"{context.Request.Scheme}://{context.Request.Host}{GmailProof.CallbackPath}";
        lock (_pending)
        {
            var now = clock.GetUtcNow();
            foreach (var expired in _pending.Where(item => item.Value.Expires <= now).Select(item => item.Key).ToArray())
            {
                _pending.Remove(expired);
            }
            // One outstanding consent per session; a new Connect invalidates the previous attempt.
            foreach (var previous in _pending.Where(item => item.Value.Session == session).Select(item => item.Key).ToArray())
            {
                _pending.Remove(previous);
            }
            _pending.Add(state, new Pending(owner, session, correlation, verifier, redirect, now + Lifetime));
        }
        context.Response.Cookies.Append(CorrelationCookie, correlation, CookieOptions(context, Lifetime));
        return Results.Redirect(QueryHelpers.AddQueryString("https://accounts.google.com/o/oauth2/v2/auth", new Dictionary<string, string?>
        {
            ["client_id"] = options.ClientId,
            ["redirect_uri"] = redirect,
            ["response_type"] = "code",
            ["scope"] = $"openid email profile {GmailProof.ReadOnlyScope}",
            ["access_type"] = "offline",
            ["prompt"] = "consent select_account",
            ["state"] = state,
            ["code_challenge"] = WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))),
            ["code_challenge_method"] = "S256",
        }));
    }

    public Pending? Consume(HttpContext context, string state, string owner, string session)
    {
        var correlation = context.Request.Cookies[CorrelationCookie];
        lock (_pending)
        {
            if (!_pending.TryGetValue(state, out var pending) || pending.Expires <= clock.GetUtcNow()
                || pending.Owner != owner || pending.Session != session || pending.Correlation != correlation)
            {
                return null;
            }
            _pending.Remove(state);
            context.Response.Cookies.Delete(CorrelationCookie, CookieOptions(context));
            return pending;
        }
    }

    private static string NewValue() => WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));

    private static CookieOptions CookieOptions(HttpContext context, TimeSpan? maxAge = null) => new()
    {
        Path = GmailProof.CallbackPath,
        HttpOnly = true,
        Secure = context.Request.IsHttps,
        SameSite = SameSiteMode.Lax,
        MaxAge = maxAge,
        IsEssential = true,
    };

    internal sealed record Pending(string Owner, string Session, string Correlation, string Verifier, string Redirect, DateTimeOffset Expires);
}

internal static partial class GmailProof
{
    internal const string CallbackPath = "/gmail-proof/callback";
    internal const string ReadOnlyScope = "https://www.googleapis.com/auth/gmail.readonly";
    internal const string SessionClaim = "household:sign-in-session";
    /// <summary>The action that has just ended, for one render: it opens the account menu at the proof.</summary>
    internal const string OutcomeKey = "GmailProofOutcome";
    internal const string ConsentRejected = "consent-rejected";
    internal const string ReadFinished = "read-finished";
    private const string Connected = "connected";
    private const string Disconnected = "disconnected";

    private const string Home = "/#gmail-proof";

    public static void AddGmailProof(this IServiceCollection services)
    {
        services.AddSingleton<GmailProofSettings>();
        services.AddSingleton<GmailProofConsent>();
        services.AddScoped<IMailboxConnections, MailboxConnections>();
        services.AddScoped<GmailProofClient>();
        services.AddScoped<GmailProofChecks>();
        services.AddHostedService<GmailProofDailyCheck>();
        services.AddHttpClient(GmailProofClient.Name, client => client.Timeout = TimeSpan.FromSeconds(30))
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false })
            .RemoveAllLoggers();
    }

    public static void MapGmailProof(this WebApplication app)
    {
        if (app.Services.GetRequiredService<GmailProofSettings>().Enabled is not { } options)
        {
            return;
        }

        app.MapPost("/gmail-proof/connect", async (HttpContext context, IAntiforgery antiforgery, GmailProofConsent consent) =>
        {
            if (!await antiforgery.IsRequestValidAsync(context))
            {
                return Results.BadRequest();
            }
            // A session from before this claim existed goes to sign-in first.
            return Owner(context) is { } owner && context.User.FindFirstValue(SessionClaim) is { } session
                ? consent.Start(context, options, owner, session) : Results.Forbid();
        });
        app.MapGet(CallbackPath, async (HttpContext context, GmailProofConsent consent, GmailProofClient google, GmailProofChecks checks,
            ITempDataDictionaryFactory tempData, ILoggerFactory loggers) =>
        {
            if (await AcceptAsync(context, consent, google, checks) is { } rejection)
            {
                LogConsentRejected(loggers.CreateLogger("Household.Web.Mail"), rejection);
                Remember(context, tempData, ConsentRejected);
            }
            else
            {
                Remember(context, tempData, Connected);
            }
            return Results.Redirect(Home);
        });
        app.MapPost("/gmail-proof/read", async (HttpContext context, IAntiforgery antiforgery, GmailProofChecks checks, ITempDataDictionaryFactory tempData) =>
        {
            if (!await antiforgery.IsRequestValidAsync(context) || Owner(context) is not { } owner)
            {
                return Results.BadRequest();
            }
            await checks.ReadNowAsync(owner, context.RequestAborted);
            Remember(context, tempData, ReadFinished);
            return Results.Redirect(Home);
        });
        app.MapPost("/gmail-proof/disconnect", async (HttpContext context, IAntiforgery antiforgery, GmailProofChecks checks, ITempDataDictionaryFactory tempData) =>
        {
            if (!await antiforgery.IsRequestValidAsync(context) || Owner(context) is not { } owner)
            {
                return Results.BadRequest();
            }
            await checks.DisconnectAsync(owner, context.RequestAborted);
            Remember(context, tempData, Disconnected);
            return Results.Redirect(Home);
        });
    }

    internal static string? Owner(HttpContext context) => HouseholdAuth.RequestAccount(context)?.Key;

    /// <summary>Saves the grant, or returns why not. Only after every check, so a working grant survives a rejected consent.</summary>
    private static async Task<Rejection?> AcceptAsync(HttpContext context, GmailProofConsent consent, GmailProofClient google, GmailProofChecks checks)
    {
        if (Owner(context) is not { } owner || context.User.FindFirstValue(SessionClaim) is not { } session
            || consent.Consume(context, context.Request.Query["state"].ToString(), owner, session) is not { } pending)
        {
            return Rejection.UnknownAttempt;
        }
        if (context.Request.Query["code"].ToString() is not { Length: > 0 } code)
        {
            return Rejection.ConsentDenied;
        }
        try
        {
            var token = await google.ExchangeAsync(code, pending.Verifier, pending.Redirect, context.RequestAborted);
            // The scopes Google granted, not the ones requested: the person can clear the Gmail checkbox.
            if (token.Scope?.Split(' ').Contains(ReadOnlyScope, StringComparer.Ordinal) != true)
            {
                return Rejection.NoMailScope;
            }
            if (token is not { AccessToken: { Length: > 0 } accessToken, RefreshToken: { Length: > 0 } refreshToken })
            {
                return Rejection.NoRefreshToken;
            }
            if (!await google.IsProofMailboxAsync(accessToken, context.RequestAborted))
            {
                return Rejection.OtherMailbox;
            }
            await checks.ConnectAsync(owner, refreshToken, context.RequestAborted);
            return null;
        }
        catch (GmailProofException)
        {
            return Rejection.GoogleFailed;
        }
        catch (OperationCanceledException) when (!context.RequestAborted.IsCancellationRequested)
        {
            return Rejection.GoogleFailed;
        }
    }

    private static void Remember(HttpContext context, ITempDataDictionaryFactory factory, string outcome)
    {
        var tempData = factory.GetTempData(context);
        tempData[OutcomeKey] = outcome;
        tempData.Save();
    }

    private enum Rejection
    {
        UnknownAttempt,
        ConsentDenied,
        NoMailScope,
        NoRefreshToken,
        OtherMailbox,
        GoogleFailed,
    }

    [LoggerMessage(LogLevel.Warning, "Gmail proof consent rejected: {Rejection}.")]
    private static partial void LogConsentRejected(ILogger logger, Rejection rejection);
}
