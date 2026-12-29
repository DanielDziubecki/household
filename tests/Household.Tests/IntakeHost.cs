using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Google;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Household.Tests;

/// <summary>
/// Runs the app for tests and browser review. Every request has an invented identity, unless
/// <paramref name="realSignIn"/> leaves the app's own sign-in in place.
/// </summary>
internal sealed class IntakeHost(string connectionString, Action<IServiceCollection>? replaceServices = null, IReadOnlyDictionary<string, string?>? settings = null,
    bool realSignIn = false) : WebApplicationFactory<Program>
{
    public const string AllowedEmail = "ola@example.test";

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

    private sealed class InventedIdentityHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public new const string Scheme = "Invented";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var identity = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "invented-subject")], Scheme);
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme)));
        }
    }
}
