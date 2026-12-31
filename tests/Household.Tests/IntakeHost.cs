using System.Security.Claims;
using System.Text.Encodings.Web;
using Household.Web.Data;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Google;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Household.Tests;

/// <summary>
/// Runs the app for tests and browser review. Every request has an invented identity, unless
/// <paramref name="realSignIn"/> leaves the app's own sign-in in place.
/// </summary>
internal sealed class IntakeHost(string connectionString, Action<IServiceCollection>? replaceServices = null, IReadOnlyDictionary<string, string?>? settings = null,
    bool realSignIn = false, bool fileIndexing = false) : WebApplicationFactory<Program>
{
    public const string AllowedEmail = "ola@example.test";
    internal const string InventedSubject = "invented-subject";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Household.slnx")))
        {
            root = root.Parent;
        }
        if (root is null)
        {
            throw new DirectoryNotFoundException("Run the intake host from a Household checkout.");
        }
        builder.UseContentRoot(Path.Combine(root.FullName, "src", "Household.Web"));
        builder.ConfigureAppConfiguration((_, configuration) =>
        {
            configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Household"] = connectionString,
                ["OpenRouter:ApiKey"] = "",
                ["Authentication:Google:ClientId"] = "invented-client",
                ["Authentication:Google:ClientSecret"] = Guid.NewGuid().ToString("N"),
                ["Authentication:AllowedEmails"] = AllowedEmail,
                ["Authentication:LegacyOwnerEmail"] = AllowedEmail,
            });
            if (settings is not null)
            {
                configuration.AddInMemoryCollection(settings);
            }
        });
        if (!realSignIn)
        {
            builder.ConfigureTestServices(UseInventedIdentity);
        }
        if (!fileIndexing)
        {
            // Intake-focused tests share the reading transport but are not testing background Ask traffic.
            builder.ConfigureTestServices(services => services.Remove(services.Single(descriptor =>
                descriptor.ServiceType == typeof(IHostedService) && descriptor.ImplementationType?.Name == "FileTextWorker")));
        }
        if (replaceServices is not null)
        {
            builder.ConfigureTestServices(replaceServices);
        }
    }

    private static void UseInventedIdentity(IServiceCollection services)
    {
        services.AddAuthentication(InventedIdentityHandler.Scheme)
            .AddScheme<AuthenticationSchemeOptions, InventedIdentityHandler>(InventedIdentityHandler.Scheme, null);
        // The sign-in button returns to Home instead of leaving for Google.
        services.Configure<GoogleOptions>(GoogleDefaults.AuthenticationScheme, options =>
            options.Events.OnRedirectToAuthorizationEndpoint = context =>
            {
                context.Response.Redirect("/");
                return Task.CompletedTask;
            });
    }

    internal static HouseholdDbContext OpenDatabaseAsInventedAccount(IServiceProvider services) => new(
        services.GetRequiredService<DbContextOptions<HouseholdDbContext>>(),
        new FixtureRequest { HttpContext = InventedRequest(services) });

    internal static DefaultHttpContext InventedRequest(IServiceProvider services) => new() { User = InventedPrincipal(), RequestServices = services };

    private static ClaimsPrincipal InventedPrincipal() => new(new ClaimsIdentity(
        [new Claim(ClaimTypes.NameIdentifier, InventedSubject), new Claim(ClaimTypes.Email, AllowedEmail)], InventedIdentityHandler.Scheme));

    private sealed class FixtureRequest : IHttpContextAccessor
    {
        public HttpContext? HttpContext { get; set; }
    }

    private sealed class InventedIdentityHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public new const string Scheme = "Invented";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(InventedPrincipal(), Scheme)));
        }
    }
}
