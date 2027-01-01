using System.Net;
using System.Text.RegularExpressions;
using Household.Web.Data;
using Household.Web.Extraction;
using Microsoft.AspNetCore.Authentication.Google;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Net.Http.Headers;
using Xunit;

namespace Household.Tests;

public sealed partial class HostingTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private const string RailwayHost = "household-example.up.railway.app";
    private const string HostingEmail = "hosting-account@example.com";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task HealthAnswersAnonymouslyWithoutAppDetails()
    {
        using var app = Host(railway: true);
        using var browser = new AuthTests.Browser(app, host: "healthcheck.railway.app");

        Assert.Equal("OK", await browser.ReadAsync("/health"));
    }

    [Fact]
    public async Task AnonymousHomeAndExistingSourceRedirectWithoutRevealingData()
    {
        using var app = Host(railway: true);
        using var signedIn = new AuthTests.Browser(app, forwardedHttps: true, host: RailwayHost);
        using var signedInResponse = await signedIn.SignInAsync();
        const string note = "invented-private-hosting-note";
        var source = await SaveNoteAsync(signedIn, note);
        using var anonymous = new AuthTests.Browser(app, forwardedHttps: true, host: RailwayHost);

        foreach (var path in new[] { "/", source })
        {
            using var response = await anonymous.GetAsync(path);
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            Assert.Equal("/sign-in", response.Headers.Location?.OriginalString);
            Assert.Empty(await response.Content.ReadAsStringAsync(Ct));
            Assert.DoesNotContain(note, response.Headers.ToString(), StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OnlyTheRailwayProxyChangesTheCallbackSchemeAndSecuresAllCookies(bool railway)
    {
        using var app = Host(railway, extractPayment: true);
        using var browser = new AuthTests.Browser(app, forwardedHttps: true, host: railway ? RailwayHost : "127.0.0.1:8080");
        using var signInPage = await browser.GetAsync("/sign-in");
        using var challenge = await browser.StartSignInAsync();
        var google = Assert.IsType<Uri>(challenge.Headers.Location);
        var query = QueryHelpers.ParseQuery(google.Query);
        Assert.Equal(railway ? $"https://{RailwayHost}/signin-google" : "http://127.0.0.1:8080/signin-google", query["redirect_uri"].ToString());
        AssertCookie(signInPage, "Antiforgery", railway);
        AssertCookie(challenge, "Correlation", railway);

        using var signedIn = await browser.GetAsync($"/signin-google?code=invented&state={Uri.EscapeDataString(query["state"].ToString())}");
        Assert.Equal("/", signedIn.Headers.Location?.OriginalString);
        AssertCookie(signedIn, "Household.Session", railway);
        await SaveNoteAsync(browser, "invented form note");
        var payments = await browser.ReadAsync("/payments");
        var payment = PaymentId().Match(payments).Groups[1].Value;
        Assert.NotEmpty(payment);
        using var form = await browser.PostAsync("/payments?handler=Paid", new() { ["id"] = payment, ["__RequestVerificationToken"] = RequestToken().Match(payments).Groups[1].Value });
        Assert.Equal("/payments", form.Headers.Location?.OriginalString);
        AssertCookie(form, "TempData", railway);
    }

    [Fact]
    public async Task EveryResponseKindDisallowsIndexingIncludingErrors()
    {
        using var app = Host(railway: true, throwOnRequest: true);
        using var browser = new AuthTests.Browser(app, forwardedHttps: true, host: RailwayHost);
        using var redirect = await browser.GetAsync("/");
        Assert.Equal(HttpStatusCode.Redirect, redirect.StatusCode);
        AssertNoIndex(redirect);
        using var signedIn = await browser.SignInAsync();
        var source = await SaveNoteAsync(browser, "invented source");

        foreach (var (path, status) in new[] { ("/", HttpStatusCode.OK), ("/home.css", HttpStatusCode.OK), (source, HttpStatusCode.OK),
            ("/unknown", HttpStatusCode.NotFound), ("/items?throw=1", HttpStatusCode.InternalServerError) })
        {
            using var response = await browser.GetAsync(path);
            Assert.Equal(status, response.StatusCode);
            AssertNoIndex(response);
        }
    }

    [Fact]
    public async Task SessionFromOneRailwayInstanceOpensHomeOnTheNext()
    {
        string? session;
        using (var app = Host(railway: true))
        using (var browser = new AuthTests.Browser(app, forwardedHttps: true, host: RailwayHost))
        {
            using var signedIn = await browser.SignInAsync();
            session = browser.Session;
            Assert.NotNull(session);
        }

        // A separate process with a clean home cannot fall back to the first instance's local key files.
        var cleanHome = Directory.CreateTempSubdirectory("household-session-");
        try
        {
            using var replacement = AuthTests.StartShippedApp(postgres.ConnectionString, new()
            {
                ["ASPNETCORE_ENVIRONMENT"] = "Production",
                ["DOTNET_ENVIRONMENT"] = "Production",
                ["HOME"] = cleanHome.FullName,
                ["USERPROFILE"] = cleanHome.FullName,
                ["LOCALAPPDATA"] = cleanHome.FullName,
                ["Authentication__AllowedEmails"] = HostingEmail,
                ["Authentication__LegacyOwnerEmail"] = HostingEmail,
                ["Database__MigrateOnStartup"] = "false",
                ["Hosting__BehindHttpsProxy"] = "true",
                ["AllowedHosts"] = RailwayHost,
            });
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(30));
                Uri? address = null;
                while (address is null && await replacement.StandardOutput.ReadLineAsync(timeout.Token) is { } line)
                {
                    if (AuthTests.ListeningAddress().Match(line) is { Success: true } match)
                    {
                        address = new Uri(match.Value);
                    }
                }
                Assert.NotNull(address);
                using var handler = new HttpClientHandler { AllowAutoRedirect = false };
                using var browser = new HttpClient(handler) { BaseAddress = address };
                using var request = new HttpRequestMessage(HttpMethod.Get, "/");
                request.Headers.Host = RailwayHost;
                request.Headers.Add("X-Forwarded-Proto", "https");
                request.Headers.Add("Cookie", $"Household.Session={session}");

                using var home = await browser.SendAsync(request, timeout.Token);

                Assert.Equal(HttpStatusCode.OK, home.StatusCode);
                Assert.Contains("<h1>Kalendarz</h1>", await home.Content.ReadAsStringAsync(timeout.Token), StringComparison.Ordinal);
            }
            finally
            {
                AuthTests.Stop(replacement);
            }
        }
        finally
        {
            cleanHome.Delete(recursive: true);
        }
    }

    private IntakeHost Host(bool railway, bool throwOnRequest = false, bool extractPayment = false) => new(postgres.ConnectionString, services =>
    {
        services.Configure<GoogleOptions>(GoogleDefaults.AuthenticationScheme, options =>
        {
            var google = new AuthTests.FakeGoogle();
            google.Answer("invented-hosting-subject", HostingEmail, true);
            options.BackchannelHttpHandler = google;
        });
        services.AddSingleton<IStartupFilter, ProxyAddress>();
        if (extractPayment)
        {
            services.AddSingleton<IEventExtractor, PaymentExtractor>();
        }
        if (throwOnRequest)
        {
            services.AddRazorPages(options => options.Conventions.ConfigureFilter(new ThrowOnItemsRequest()));
        }
    }, new Dictionary<string, string?>
    {
        ["Authentication:AllowedEmails"] = HostingEmail,
        ["Authentication:LegacyOwnerEmail"] = HostingEmail,
        ["Hosting:BehindHttpsProxy"] = railway ? "true" : "false",
        ["AllowedHosts"] = railway ? $"{RailwayHost};healthcheck.railway.app" : "localhost;127.0.0.1;[::1]",
    }, realSignIn: true);

    private static async Task<string> SaveNoteAsync(AuthTests.Browser browser, string note)
    {
        var token = RequestToken().Match(await browser.ReadAsync("/add")).Groups[1].Value;
        using var result = await browser.PostAsync("/add", new() { ["note"] = note, ["__RequestVerificationToken"] = token });
        Assert.Equal(HttpStatusCode.Redirect, result.StatusCode);
        var redirect = new Uri(new Uri("http://localhost"), Assert.IsType<Uri>(result.Headers.Location));
        var id = QueryHelpers.ParseQuery(redirect.Query)["submitted"].ToString();
        Assert.True(Guid.TryParse(id, out _));
        var source = $"/sources/{id}";
        Assert.Equal(note, await browser.ReadAsync(source));
        return source;
    }

    private static void AssertNoIndex(HttpResponseMessage response) =>
        Assert.Equal("noindex, nofollow", Assert.Single(response.Headers.GetValues("X-Robots-Tag")));

    private static void AssertCookie(HttpResponseMessage response, string name, bool secure)
    {
        var cookies = response.Headers.GetValues("Set-Cookie").Select(value => SetCookieHeaderValue.Parse(value)).ToArray();
        Assert.Contains(cookies, cookie => cookie.Name.ToString().Contains(name, StringComparison.Ordinal));
        Assert.All(cookies, cookie => Assert.Equal(secure, cookie.Secure));
    }

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex RequestToken();

    [GeneratedRegex("id=\"pay-([a-f0-9-]+)\"")]
    private static partial Regex PaymentId();

    private sealed class PaymentExtractor : IEventExtractor
    {
        public Task<ExtractionResult> ExtractAsync(byte[] bytes, string mediaType, DateOnly intakeDay, TypeCatalog catalog, CancellationToken cancellationToken) =>
            Task.FromResult(new ExtractionResult(SourceStatus.Succeeded, new(null, null, null, null, [], [], [], [],
                [new("Invented bill", intakeDay, null, 12m, "PLN", null)])));
    }

    private sealed class ProxyAddress : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, continuation) =>
            {
                context.Connection.RemoteIpAddress = IPAddress.Parse("192.0.2.10");
                return continuation(context);
            });
            next(app);
        };
    }

    internal sealed class ThrowOnItemsRequest : Microsoft.AspNetCore.Mvc.Filters.IPageFilter
    {
        public const string Error = "invented-handler-exception-marker";

        public void OnPageHandlerSelected(Microsoft.AspNetCore.Mvc.Filters.PageHandlerSelectedContext context)
        {
            if (context.HttpContext.Request.Path == "/items" && context.HttpContext.Request.Query.ContainsKey("throw"))
            {
                throw new InvalidOperationException(Error);
            }
        }

        public void OnPageHandlerExecuting(Microsoft.AspNetCore.Mvc.Filters.PageHandlerExecutingContext context) { }
        public void OnPageHandlerExecuted(Microsoft.AspNetCore.Mvc.Filters.PageHandlerExecutedContext context) { }
    }
}
