using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Household.Web.Data;
using Household.Web.Extraction;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.Google;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;

namespace Household.Tests;

public sealed partial class AuthTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private const string Subject = "invented-google-subject";
    private const string AllowlistKey = "Authentication:AllowedEmails";
    private const string SecondEmail = "jan@example.test";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task SignInAsksGoogleOnlyForBasicIdentityAndLetsTheUserChooseAnAccount()
    {
        using var app = CreateHost(new FakeGoogle());
        using var browser = new Browser(app);

        var page = await browser.ReadAsync("/sign-in");
        Assert.Contains("Zaloguj się przez Google", page, StringComparison.Ordinal);
        using var challenge = await browser.StartSignInAsync();

        var google = Assert.IsType<Uri>(challenge.Headers.Location);
        Assert.Equal("accounts.google.com", google.Host);
        var query = QueryHelpers.ParseQuery(google.Query);
        Assert.Equal(["email", "openid", "profile"], query["scope"].ToString().Split(' ').Order(StringComparer.Ordinal));
        Assert.Equal("select_account", query["prompt"].ToString());
        Assert.Equal("http://localhost/signin-google", query["redirect_uri"].ToString());
        Assert.DoesNotContain("access_type", query.Keys);
    }

    [Fact]
    public async Task AllowlistedAccountOpensHomeAndIsIdentifiedByItsGoogleSubject()
    {
        var google = new FakeGoogle();
        using var app = CreateHost(google, $" OLA@example.test , {SecondEmail}");
        foreach (var email in new[] { IntakeHost.AllowedEmail, "Jan@Example.test" })
        {
            google.Answer(Subject, email, true);
            using var browser = new Browser(app);

            using var signedIn = await browser.SignInAsync();

            Assert.Equal("/", signedIn.Headers.Location?.OriginalString);
            Assert.Contains("<h1>Kalendarz</h1>", await browser.ReadAsync("/"), StringComparison.Ordinal);
            var ticket = app.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>()
                .Get(CookieAuthenticationDefaults.AuthenticationScheme).TicketDataFormat.Unprotect(browser.Session);
            Assert.Equal(Subject, ticket?.Principal.FindFirstValue(ClaimTypes.NameIdentifier));
            Assert.DoesNotContain(FakeGoogle.AccessToken, ticket?.Properties.Items.Values ?? [], StringComparer.Ordinal);
        }
    }

    [Theory]
    [InlineData("""{"sub":"invented-google-subject","email":"obca@example.test","email_verified":true}""")]
    [InlineData("""{"sub":"invented-google-subject","email":"ola@example.test","email_verified":false}""")]
    [InlineData("""{"sub":"invented-google-subject","email":"ola@example.test"}""")]
    [InlineData("""{"sub":"invented-google-subject","email_verified":true}""")]
    [InlineData("""{"email":"ola@example.test","email_verified":true}""")]
    public async Task UnlistedUnverifiedOrIncompleteAccountGetsOneRefusalAndNoSession(string userInfo)
    {
        var google = new FakeGoogle { UserInfo = userInfo };
        using var app = CreateHost(google);
        using var browser = new Browser(app);

        using var refused = await browser.SignInAsync();

        var page = await browser.ReadAsync(LocationOf(refused));
        Assert.Contains("<h1>Brak dostępu</h1>", page, StringComparison.Ordinal);
        Assert.Contains("Wybierz inne konto Google", page, StringComparison.Ordinal);
        Assert.DoesNotContain("example.test", LocationOf(refused) + page, StringComparison.Ordinal);
        Assert.DoesNotContain(Subject, LocationOf(refused) + page, StringComparison.Ordinal);
        Assert.Null(browser.Session);
        await AssertSignInRequiredAsync(browser);
    }

    [Theory]
    [InlineData("cancelled")]
    [InlineData("token exchange")]
    [InlineData("forged state")]
    public async Task FailedGoogleFlowGetsAPolishExplanationWithoutProviderDiagnostics(string failure)
    {
        var google = new FakeGoogle { FailTokenExchange = failure == "token exchange" };
        using var app = CreateHost(google);
        using var browser = new Browser(app);

        using var failed = await browser.SignInAsync(state => failure switch
        {
            "cancelled" => $"error=access_denied&error_description=provider-diagnostic&state={state}",
            "forged state" => "code=invented&state=forged",
            _ => $"code=invented&state={state}",
        });

        var page = await browser.ReadAsync(LocationOf(failed));
        Assert.Contains("<h1>Nie udało się zalogować</h1>", page, StringComparison.Ordinal);
        Assert.Contains("Spróbuj ponownie", page, StringComparison.Ordinal);
        Assert.DoesNotContain("provider-diagnostic", LocationOf(failed) + page, StringComparison.Ordinal);
        Assert.Null(browser.Session);
        await AssertSignInRequiredAsync(browser);
    }

    [Fact]
    public async Task FailedGoogleFlowLeavesOneWarningWithoutProviderDiagnostics()
    {
        var logs = new RecordedLogs();
        using var app = CreateHost(new FakeGoogle { FailTokenExchange = true }, services: services => services.AddSingleton<ILoggerProvider>(logs));
        using var browser = new Browser(app);

        using var failed = await browser.SignInAsync();

        var warning = Assert.Single(logs.Entries, entry => entry.Contains("Google sign-in failed", StringComparison.Ordinal));
        Assert.StartsWith("Warning Household.Web.Auth", warning, StringComparison.Ordinal);
        Assert.Contains("Exception", warning, StringComparison.Ordinal);
        Assert.All(logs.Entries, entry => Assert.DoesNotContain("provider-diagnostic", entry, StringComparison.Ordinal));
    }

    [Fact]
    public async Task AnonymousRequestsCannotReadOrChangeHouseholdData()
    {
        var extractor = new CountingExtractor();
        using var app = CreateHost(new FakeGoogle(), services: services => services.AddSingleton<IEventExtractor>(extractor));
        using var browser = new Browser(app);
        const string note = "Wymyślona wizyta u dentysty";
        using var scope = app.Services.CreateScope();
        var saved = new StoredSource { Id = Guid.NewGuid(), Note = note, IntakeAt = DateTimeOffset.UtcNow };
        var database = scope.ServiceProvider.GetRequiredService<HouseholdDbContext>();
        database.Sources.Add(saved);
        await database.SaveChangesAsync(Ct);
        var sourcesBefore = await database.Sources.IgnoreQueryFilters().CountAsync(Ct);

        foreach (var path in new[] { "/", "/add", $"/add?submitted={saved.Id}", "/ask", "/payments", "/items", $"/items/{saved.Id}", $"/items/{saved.Id}/edit", $"/items/{saved.Id}/delete", $"/notes/{saved.Id}", saved.Link, "/unknown" })
        {
            using var response = await browser.GetAsync(path);
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            Assert.Equal(path == $"/items/{saved.Id}" ? $"/sign-in?destination=%2Fitems%2F{saved.Id}" : "/sign-in", LocationOf(response));
            Assert.Empty(await response.Content.ReadAsStringAsync(Ct));
        }
        foreach (var path in new[] { "/", "/add", "/ask?handler=Ask", "/ask?handler=SaveAnswer", "/payments?handler=Paid", "/payments?handler=UndoPaid", $"/items?handler=Accept&id={saved.Id}", $"/items?handler=Approve&id={saved.Id}", $"/items?handler=Pick&id={saved.Id}", $"/items/{saved.Id}", $"/items/{saved.Id}/edit", $"/items/{saved.Id}/delete", "/sign-out" })
        {
            using var response = await browser.PostAsync(path, new() { ["note"] = "Nieproszona notatka" });
            Assert.Equal("/sign-in", LocationOf(response));
        }

        Assert.Equal(0, extractor.Calls);
        Assert.Equal(sourcesBefore, await database.Sources.IgnoreQueryFilters().CountAsync(Ct));
        Assert.Equal(note, await database.Sources.IgnoreQueryFilters().Where(source => source.Id == saved.Id).Select(source => source.Note).SingleAsync(Ct));
    }

    [Fact]
    public async Task AProtectedItemOpensAfterGoogleSignInAndDirectlyWithASession()
    {
        using var app = CreateHost(new FakeGoogle());
        using var browser = new Browser(app);
        var id = Guid.NewGuid();
        using var scope = app.Services.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<HouseholdDbContext>();
        database.Sources.Add(new StoredSource { Id = id, Note = "Invented item", IntakeAt = DateTimeOffset.UtcNow });
        await database.SaveChangesAsync(Ct);

        var itemPath = $"/items/{id:D}";
        using var refused = await browser.GetAsync(itemPath);
        using var signedIn = await browser.SignInAsync(signInPath: LocationOf(refused));

        Assert.Equal(itemPath, LocationOf(signedIn));
        Assert.Contains("Bez tytułu", await browser.ReadAsync(itemPath), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("https://example.test/items/576cf492-1db2-41bb-858e-eb1163b01fec")]
    [InlineData("//example.test")]
    [InlineData("\\\\example.test")]
    [InlineData("%2f%2fexample.test")]
    [InlineData("%2fitems%2f576cf492-1db2-41bb-858e-eb1163b01fec")]
    [InlineData("/items/576cf492-1db2-41bb-858e-eb1163b01fec\\\\edit")]
    [InlineData("/items/576cf492-1db2-41bb-858e-eb1163b01fec/edit")]
    [InlineData("/items/576cf492-1db2-41bb-858e-eb1163b01fec?handler=Share")]
    [InlineData("/sources/576cf492-1db2-41bb-858e-eb1163b01fec")]
    public async Task AnInvalidQueryOrPostedDestinationFallsBackToHome(string destination)
    {
        using var app = CreateHost(new FakeGoogle());
        using var queryBrowser = new Browser(app);
        var signInPath = QueryHelpers.AddQueryString("/sign-in", "destination", destination);
        Assert.DoesNotContain("name=\"destination\"", await queryBrowser.ReadAsync(signInPath), StringComparison.Ordinal);
        using var fromQuery = await queryBrowser.SignInAsync(signInPath: signInPath);
        Assert.Equal("/", LocationOf(fromQuery));

        using var formBrowser = new Browser(app);
        using var fromForm = await formBrowser.SignInAsync(postedDestination: destination);
        Assert.Equal("/", LocationOf(fromForm));
    }

    [Fact]
    public async Task SignInStaticAssetsAndTheFixedHealthResponseArePublic()
    {
        using var app = CreateHost(new FakeGoogle());
        using var browser = new Browser(app);

        var page = await browser.ReadAsync("/sign-in");
        Assert.Contains("<h1>Zaloguj się</h1>", page, StringComparison.Ordinal);
        Assert.Contains("<meta name=\"theme-color\" content=\"#070b16\">", page, StringComparison.Ordinal);
        Assert.DoesNotContain("household-theme", page, StringComparison.Ordinal);
        foreach (var asset in new[] { "/tokens.css", "/home.css", "/sign-in.css", "/home.js", "/google-g.svg",
            "/notify.css", "/notification-worker.js", "/household-192.png", "/household-512.png" })
        {
            Assert.NotEmpty(await browser.ReadAsync(asset));
        }
        Assert.Equal("OK", await browser.ReadAsync("/health"));
    }

    [Fact]
    public async Task AnonymousManifestNamesHouseholdItsIconsAndHome()
    {
        using var app = CreateHost(new FakeGoogle());
        using var browser = new Browser(app);

        using var manifest = JsonDocument.Parse(await browser.ReadAsync("/manifest.webmanifest"));

        Assert.Equal("Household", manifest.RootElement.GetProperty("name").GetString());
        Assert.Equal("Household", manifest.RootElement.GetProperty("short_name").GetString());
        Assert.Equal("/", manifest.RootElement.GetProperty("start_url").GetString());
        Assert.Equal("standalone", manifest.RootElement.GetProperty("display").GetString());
        Assert.Equal("/", manifest.RootElement.GetProperty("scope").GetString());
        Assert.Equal("#070b16", manifest.RootElement.GetProperty("theme_color").GetString());
        Assert.Equal("#070b16", manifest.RootElement.GetProperty("background_color").GetString());
        Assert.Equal(["/household-192.png", "/household-512.png"],
            manifest.RootElement.GetProperty("icons").EnumerateArray().Select(icon => icon.GetProperty("src").GetString()));
        await AssertSignInRequiredAsync(browser);
    }

    [Fact]
    public async Task HomeRendersOnlyThePublicPushKey()
    {
        const string publicValue = "invented-public-value";
        const string privateValue = "invented-private-value";
        using var app = CreateHost(new FakeGoogle(), settings: new() { ["Push:PublicKey"] = publicValue, ["Push:PrivateKey"] = privateValue });
        using var browser = new Browser(app);
        using var signedIn = await browser.SignInAsync();

        var home = await browser.ReadAsync("/");

        Assert.Contains($"data-public-key=\"{publicValue}\"", home, StringComparison.Ordinal);
        Assert.DoesNotContain(privateValue, home, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SignedInAccountRegistersEachBrowserOnceAndRemovesOnlyTheChosenOne()
    {
        using var app = CreateHost(new FakeGoogle());
        using var browser = new Browser(app);
        using var signedIn = await browser.SignInAsync();
        var token = await PushTokenAsync(browser);
        var phone = PushEndpoint();
        var laptop = PushEndpoint();

        Assert.Equal((HttpStatusCode.OK, """{"registered":false}"""), await PushAsync(browser, token, "status", phone));
        foreach (var endpoint in new[] { phone, laptop, phone })
        {
            Assert.Equal((HttpStatusCode.OK, """{"registered":true,"reminders":true}"""), await PushAsync(browser, token, "enable", endpoint));
        }
        Assert.Single(await RegistrationsAsync(phone));
        Assert.Equal((HttpStatusCode.OK, """{"registered":true,"reminders":true}"""), await PushAsync(browser, token, "status", phone));
        var home = await browser.ReadAsync("/");
        foreach (var stored in new[] { phone, laptop, P256dh, AuthValue })
        {
            Assert.DoesNotContain(stored, home, StringComparison.Ordinal);
        }

        Assert.Equal((HttpStatusCode.OK, """{"registered":false}"""), await PushAsync(browser, token, "disable", phone));

        Assert.Empty(await RegistrationsAsync(phone));
        Assert.Equal((HttpStatusCode.OK, """{"registered":false}"""), await PushAsync(browser, token, "status", phone));
        Assert.Equal((HttpStatusCode.OK, """{"registered":true,"reminders":true}"""), await PushAsync(browser, token, "status", laptop));
    }

    [Fact]
    public async Task EachBrowserKeepsItsOwnReminderChoiceUntilItIsTurnedOff()
    {
        const string on = """{"registered":true,"reminders":true}""";
        const string off = """{"registered":true,"reminders":false}""";
        using var app = CreateHost(new FakeGoogle());
        using var browser = new Browser(app);
        using var signedIn = await browser.SignInAsync();
        var token = await PushTokenAsync(browser);
        var phone = PushEndpoint();
        var laptop = PushEndpoint();
        await PushAsync(browser, token, "enable", phone);
        await PushAsync(browser, token, "enable", laptop);

        Assert.Equal((HttpStatusCode.OK, off), await PushAsync(browser, token, "reminders", phone, new() { ["reminders"] = "false" }));

        Assert.Equal((HttpStatusCode.OK, off), await PushAsync(browser, token, "status", phone));
        Assert.Equal((HttpStatusCode.OK, on), await PushAsync(browser, token, "status", laptop));
        Assert.Equal((HttpStatusCode.OK, off), await PushAsync(browser, token, "enable", phone));
        Assert.Equal((HttpStatusCode.OK, on), await PushAsync(browser, token, "reminders", phone, new() { ["reminders"] = "true" }));
        await PushAsync(browser, token, "reminders", phone, new() { ["reminders"] = "false" });
        await PushAsync(browser, token, "disable", phone);
        Assert.Equal((HttpStatusCode.OK, on), await PushAsync(browser, token, "enable", phone));
    }

    [Fact]
    public async Task SubscriptionRequestWithoutASessionTokenOrValidDataChangesNothing()
    {
        using var app = CreateHost(new FakeGoogle());
        using var anonymous = new Browser(app);
        var endpoint = PushEndpoint();
        using var redirected = await anonymous.PostAsync("/push/subscriptions", PushFields("unused", "enable", endpoint));
        Assert.Equal(HttpStatusCode.Redirect, redirected.StatusCode);
        Assert.Equal("/sign-in", LocationOf(redirected));
        Assert.Empty(await redirected.Content.ReadAsStringAsync(Ct));

        using var browser = new Browser(app);
        using var signedIn = await browser.SignInAsync();
        var token = await PushTokenAsync(browser);
        var kept = PushEndpoint();
        await PushAsync(browser, token, "enable", kept);
        var before = Assert.Single(await RegistrationsAsync(kept));

        foreach (var changes in new Dictionary<string, string?>[]
        {
            new() { ["__RequestVerificationToken"] = null },
            new() { ["__RequestVerificationToken"] = "forged" },
            new() { ["operation"] = null },
            new() { ["operation"] = "transfer" },
            new() { ["endpoint"] = null },
            new() { ["endpoint"] = "not-an-address" },
            new() { ["endpoint"] = endpoint.Replace("https:", "http:", StringComparison.Ordinal) },
            new() { ["endpoint"] = endpoint + new string('a', 2048) },
            new() { ["p256dh"] = null },
            new() { ["p256dh"] = AuthValue },
            new() { ["auth"] = null },
            new() { ["auth"] = "*not base64*" },
            // The right number of characters, but not 65 and 16 bytes of unpadded base64url.
            new() { ["p256dh"] = P256dh[..^4] + "    " },
            new() { ["p256dh"] = P256dh[..^1] + "=" },
            new() { ["auth"] = AuthValue[..^4] + "    " },
            new() { ["auth"] = AuthValue[..^2] + "==" },
            // The right length, but not an uncompressed point.
            new() { ["p256dh"] = Base64Url(65, 7, first: 5) },
        })
        {
            var fields = PushFields(token, "enable", endpoint);
            foreach (var (name, value) in changes)
            {
                fields.Remove(name);
                if (value is not null)
                {
                    fields[name] = value;
                }
            }
            using var refused = await browser.PostAsync("/push/subscriptions", fields);
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
            Assert.Empty(await refused.Content.ReadAsStringAsync(Ct));
        }
        foreach (var forged in new[] { "", "forged" })
        {
            Assert.Equal((HttpStatusCode.BadRequest, ""), await PushAsync(browser, forged, "disable", kept));
            Assert.Equal((HttpStatusCode.BadRequest, ""), await PushAsync(browser, forged, "reminders", kept, new() { ["reminders"] = "false" }));
        }
        Assert.Equal((HttpStatusCode.BadRequest, ""), await PushAsync(browser, token, "reminders", kept));
        foreach (var invalid in new[] { "", "off", "0", " false" })
        {
            Assert.Equal((HttpStatusCode.BadRequest, ""), await PushAsync(browser, token, "reminders", kept, new() { ["reminders"] = invalid }));
        }

        Assert.Empty(await RegistrationsAsync(endpoint));
        Assert.Equal(before, Assert.Single(await RegistrationsAsync(kept)));
    }

    [Fact]
    public async Task AnotherAccountCannotSeeTakeOverOrRemoveARegistration()
    {
        var google = new FakeGoogle();
        using var app = CreateHost(google, $"{IntakeHost.AllowedEmail},{SecondEmail}");
        using var owner = new Browser(app);
        using var second = new Browser(app);
        google.Answer("push-owner-subject", IntakeHost.AllowedEmail, true);
        using var ownerIn = await owner.SignInAsync();
        google.Answer("push-second-subject", SecondEmail, true);
        using var secondIn = await second.SignInAsync();
        var owned = PushEndpoint();
        await PushAsync(owner, await PushTokenAsync(owner), "enable", owned);
        var before = Assert.Single(await RegistrationsAsync(owned));
        Assert.Equal("google:push-owner-subject", before.AccountKey);
        var token = await PushTokenAsync(second);
        var claimed = new Dictionary<string, string> { ["accountKey"] = before.AccountKey, ["AccountKey"] = before.AccountKey, ["reminders"] = "false" };

        foreach (var operation in new[] { "status", "reminders", "disable" })
        {
            var foreign = await PushAsync(second, token, operation, owned, claimed);
            Assert.Equal(await PushAsync(second, token, operation, PushEndpoint(), claimed), foreign);
            Assert.Equal((HttpStatusCode.OK, """{"registered":false}"""), foreign);
        }
        var otherKey = Base64Url(65, 9, first: 4);
        Assert.Equal((HttpStatusCode.Conflict, ""), await PushAsync(second, token, "enable", owned, new(claimed) { ["p256dh"] = otherKey }));
        Assert.Equal(before, Assert.Single(await RegistrationsAsync(owned)));

        var own = PushEndpoint();
        Assert.Equal((HttpStatusCode.OK, """{"registered":true,"reminders":true}"""), await PushAsync(second, token, "enable", own, claimed));
        Assert.Equal("google:push-second-subject", Assert.Single(await RegistrationsAsync(own)).AccountKey);
        Assert.Equal((HttpStatusCode.OK, """{"registered":true,"reminders":true}"""), await PushAsync(owner, await PushTokenAsync(owner), "status", owned));
    }

    [Fact]
    public async Task RenewedSessionSurvivesARestartAndOutlivesItsOriginalExpiry()
    {
        var clock = new MovableClock();
        string? renewed;
        using (var app = CreateHost(new FakeGoogle(), services: services => services.AddSingleton<TimeProvider>(clock)))
        {
            using var browser = new Browser(app);
            using var signedIn = await browser.SignInAsync();
            var original = browser.Session;
            clock.Now += TimeSpan.FromDays(16);
            await browser.ReadAsync("/items");
            renewed = browser.Session;
            Assert.NotNull(renewed);
            Assert.NotEqual(original, renewed);
            Assert.Equal(clock.Now.AddDays(30), browser.SessionExpires);
            // Both hosts run on one machine, so key files in the user profile would also survive this restart, but not a new container.
            using var scope = app.Services.CreateScope();
            Assert.NotEmpty(await scope.ServiceProvider.GetRequiredService<HouseholdDbContext>().DataProtectionKeys.ToListAsync(Ct));
        }

        clock.Now += TimeSpan.FromDays(20);
        using var restarted = CreateHost(new FakeGoogle(), services: services => services.AddSingleton<TimeProvider>(clock));
        using var returning = new Browser(restarted) { Session = renewed };

        Assert.Contains("<h1>Dokumenty</h1>", await returning.ReadAsync("/items"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task SessionUnusedForThirtyDaysRequiresSignInAgain()
    {
        var clock = new MovableClock();
        using var app = CreateHost(new FakeGoogle(), services: services => services.AddSingleton<TimeProvider>(clock));
        using var browser = new Browser(app);
        using var signedIn = await browser.SignInAsync();
        Assert.NotNull(browser.Session);

        clock.Now += TimeSpan.FromDays(30) + TimeSpan.FromMinutes(1);

        await AssertSignInRequiredAsync(browser);
    }

    [Fact]
    public async Task OnlyASignOutFormWithAValidTokenEndsTheSession()
    {
        using var app = CreateHost(new FakeGoogle());
        using var browser = new Browser(app);
        using var signedIn = await browser.SignInAsync();
        var account = Regex.Match(await browser.ReadAsync("/"), "<details class=\"pop account\".*?</details>", RegexOptions.Singleline, TimeSpan.FromSeconds(1));
        var form = SignOutForm().Match(account.Value);
        Assert.Contains("Wyloguj się", form.Value, StringComparison.Ordinal);

        using var get = await browser.GetAsync("/sign-out");
        using var withoutToken = await browser.PostAsync("/sign-out");
        using var forged = await browser.PostAsync("/sign-out", new() { ["__RequestVerificationToken"] = "forged" });
        Assert.Equal(HttpStatusCode.BadRequest, withoutToken.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, forged.StatusCode);
        Assert.Contains("<h1>Kalendarz</h1>", await browser.ReadAsync("/"), StringComparison.Ordinal);

        using var signedOut = await browser.PostAsync("/sign-out", new() { ["__RequestVerificationToken"] = form.Groups[1].Value });

        Assert.Equal("/sign-in", LocationOf(signedOut));
        Assert.Null(browser.Session);
        await AssertSignInRequiredAsync(browser);
    }

    [Fact]
    public async Task RemovalFromTheAllowlistEndsTheSessionOnTheNextRequest()
    {
        using var app = CreateHost(new FakeGoogle(), $"{IntakeHost.AllowedEmail},{SecondEmail}");
        using var browser = new Browser(app);
        using var signedIn = await browser.SignInAsync();
        await browser.ReadAsync("/");

        app.Services.GetRequiredService<IConfiguration>()[AllowlistKey] = SecondEmail;

        await AssertSignInRequiredAsync(browser);
        Assert.Null(browser.Session);
    }

    [Theory]
    [InlineData("Authentication__Google__ClientId", null, "Authentication:Google:ClientId", "HOUSEHOLD_GOOGLE_CLIENT_ID")]
    [InlineData("Authentication__Google__ClientId", " ", "Authentication:Google:ClientId", "HOUSEHOLD_GOOGLE_CLIENT_ID")]
    [InlineData("Authentication__Google__ClientSecret", null, "Authentication:Google:ClientSecret", "HOUSEHOLD_GOOGLE_CLIENT_SECRET")]
    [InlineData("Authentication__Google__ClientSecret", " ", "Authentication:Google:ClientSecret", "HOUSEHOLD_GOOGLE_CLIENT_SECRET")]
    [InlineData("Authentication__LegacyOwnerEmail", null, "Authentication:LegacyOwnerEmail", "HOUSEHOLD_AUTH_LEGACY_OWNER_EMAIL")]
    [InlineData("Authentication__AllowedEmails", null, AllowlistKey, "HOUSEHOLD_AUTH_ALLOWED_EMAILS")]
    [InlineData("Authentication__AllowedEmails", " ", AllowlistKey, "HOUSEHOLD_AUTH_ALLOWED_EMAILS")]
    [InlineData("Authentication__AllowedEmails", " , sentinel-not-an-address,", AllowlistKey, "HOUSEHOLD_AUTH_ALLOWED_EMAILS")]
    public async Task ShippedAppRefusesToStartAndNamesTheMissingSetting(string variable, string? value, string key, string envName)
    {
        using var process = StartShippedApp(postgres.ConnectionString, new() { [variable] = value });
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            timeout.CancelAfter(TimeSpan.FromMinutes(1));
            var errors = process.StandardError.ReadToEndAsync(timeout.Token);
            var output = await process.StandardOutput.ReadToEndAsync(timeout.Token) + await errors;
            await process.WaitForExitAsync(timeout.Token);

            Assert.NotEqual(0, process.ExitCode);
            Assert.Contains($"{key} ({envName} in .env)", output, StringComparison.Ordinal);
            Assert.Single(EnvName().Matches(output));
            Assert.DoesNotContain("sentinel", output, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Now listening", output, StringComparison.Ordinal);
        }
        finally
        {
            Stop(process);
        }
    }

    [Fact]
    public async Task ShippedAppInDevelopmentWithReviewArgumentsStillRequiresSignIn()
    {
        using var process = StartShippedApp(postgres.ConnectionString, [], "--browser-review", "success");
        try
        {
            var errors = process.StandardError.ReadToEndAsync(Ct);
            Uri? address = null;
            while (address is null && await process.StandardOutput.ReadLineAsync(Ct) is { } line)
            {
                if (ListeningAddress().Match(line) is { Success: true } match)
                {
                    address = new Uri(match.Value);
                }
            }
            Assert.True(address is not null, address is null ? await errors : null);
            using var handler = new HttpClientHandler { AllowAutoRedirect = false };
            using var client = new HttpClient(handler) { BaseAddress = address };

            using var home = await client.GetAsync(new Uri("/", UriKind.Relative), Ct);

            Assert.Equal(HttpStatusCode.Redirect, home.StatusCode);
            Assert.Equal("/sign-in", LocationOf(home));
        }
        finally
        {
            Stop(process);
        }
    }

    internal static Process StartShippedApp(string connectionString, Dictionary<string, string?> changes, params string[] arguments)
    {
        var start = new ProcessStartInfo("dotnet", [typeof(Program).Assembly.Location, .. arguments])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = AppContext.BaseDirectory,
        };
        var settings = new Dictionary<string, string?>
        {
            ["ASPNETCORE_ENVIRONMENT"] = "Development",
            ["ASPNETCORE_URLS"] = "http://127.0.0.1:0",
            ["ConnectionStrings__Household"] = connectionString,
            ["Logging__LogLevel__Microsoft.Hosting.Lifetime"] = "Information",
            ["Authentication__Google__ClientId"] = "sentinel-client",
            ["Authentication__Google__ClientSecret"] = $"sentinel-{Guid.NewGuid():N}",
            ["Authentication__AllowedEmails"] = "sentinel@example.test",
            ["Authentication__LegacyOwnerEmail"] = "sentinel@example.test",
        };
        foreach (var (name, value) in settings.Concat(changes))
        {
            start.Environment[name] = value;
            if (value is null)
            {
                start.Environment.Remove(name);
            }
        }
        return Process.Start(start) ?? throw new InvalidOperationException("The app process did not start.");
    }

    internal static void Stop(Process process)
    {
        if (!process.HasExited)
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit();
        }
    }

    private IntakeHost CreateHost(FakeGoogle google, string allowedEmails = IntakeHost.AllowedEmail, Action<IServiceCollection>? services = null,
        Dictionary<string, string?>? settings = null) =>
        new(postgres.ConnectionString, collection =>
        {
            collection.Configure<GoogleOptions>(GoogleDefaults.AuthenticationScheme, options => options.BackchannelHttpHandler = google);
            services?.Invoke(collection);
        }, new Dictionary<string, string?>(settings ?? []) { [AllowlistKey] = allowedEmails }, realSignIn: true);

    private static string P256dh => Base64Url(65, 7, first: 4);

    private static string AuthValue => Base64Url(16, 5);

    private static string Base64Url(int length, byte fill, byte? first = null)
    {
        var bytes = Enumerable.Repeat(fill, length).ToArray();
        bytes[0] = first ?? fill;
        return WebEncoders.Base64UrlEncode(bytes);
    }

    private static string PushEndpoint() => $"https://push.example.test/{Guid.NewGuid():N}";

    private static Dictionary<string, string> PushFields(string token, string operation, string endpoint) => new()
    {
        ["__RequestVerificationToken"] = token,
        ["operation"] = operation,
        ["endpoint"] = endpoint,
        ["p256dh"] = P256dh,
        ["auth"] = AuthValue,
    };

    private static async Task<string> PushTokenAsync(Browser browser) =>
        SignOutForm().Match(await browser.ReadAsync("/")).Groups[1].Value;

    private static async Task<(HttpStatusCode Status, string Body)> PushAsync(Browser browser, string token, string operation, string endpoint,
        Dictionary<string, string>? changes = null)
    {
        var fields = PushFields(token, operation, endpoint);
        foreach (var (name, value) in changes ?? [])
        {
            fields[name] = value;
        }
        using var response = await browser.PostAsync("/push/subscriptions", fields);
        return (response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
    }

    private async Task<PushSubscription[]> RegistrationsAsync(string endpoint)
    {
        await using var database = new HouseholdDbContext(new DbContextOptionsBuilder<HouseholdDbContext>().UseNpgsql(postgres.ConnectionString).Options);
        return await database.PushSubscriptions.AsNoTracking().Where(row => row.Endpoint == endpoint).ToArrayAsync(Ct);
    }

    private static async Task AssertSignInRequiredAsync(Browser browser)
    {
        using var response = await browser.GetAsync("/");
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/sign-in", LocationOf(response));
        Assert.Empty(await response.Content.ReadAsStringAsync(Ct));
    }

    private static string LocationOf(HttpResponseMessage response) => Assert.IsType<Uri>(response.Headers.Location).OriginalString;

    [GeneratedRegex("<form class=\"sign-out\".*?name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\".*?</form>", RegexOptions.Singleline)]
    private static partial Regex SignOutForm();

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex RequestToken();

    [GeneratedRegex("HOUSEHOLD_[A-Z_]+")]
    private static partial Regex EnvName();

    [GeneratedRegex(@"http://127\.0\.0\.1:\d+")]
    internal static partial Regex ListeningAddress();

    /// <summary>Keeps cookies like a browser, but on the test's clock instead of the real one.</summary>
    internal sealed class Browser(IntakeHost app, bool forwardedHttps = false, string host = "localhost") : IDisposable
    {
        private const string SessionCookie = "Household.Session";
        private readonly HttpClient _client = app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });
        private readonly Dictionary<string, string> _cookies = [];

        internal string? PaymentConfirmationCookie
        {
            get => _cookies.GetValueOrDefault(".AspNetCore.Mvc.CookieTempDataProvider");
            set => _cookies[".AspNetCore.Mvc.CookieTempDataProvider"] = value ?? throw new ArgumentNullException(nameof(value));
        }

        public string? Session
        {
            get => _cookies.GetValueOrDefault(SessionCookie);
            init => _cookies[SessionCookie] = value ?? throw new ArgumentNullException(nameof(value));
        }

        public DateTimeOffset? SessionExpires { get; private set; }

        /// <summary>Every request sent to the app, including those inside the helpers.</summary>
        public int RequestsSent { get; private set; }

        public Task<HttpResponseMessage> GetAsync(string path) => SendAsync(new HttpRequestMessage(HttpMethod.Get, path));

        public Task<HttpResponseMessage> PostAsync(string path, Dictionary<string, string>? fields = null) =>
            SendAsync(new HttpRequestMessage(HttpMethod.Post, path) { Content = new FormUrlEncodedContent(fields ?? []) });

        public async Task<string> ReadAsync(string path)
        {
            using var response = await GetAsync(path);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync(Ct));
        }

        public async Task<HttpResponseMessage> StartSignInAsync(string path = "/sign-in", string? postedDestination = null)
        {
            var page = await ReadAsync(path);
            var form = new Dictionary<string, string> { ["__RequestVerificationToken"] = RequestToken().Match(page).Groups[1].Value };
            var field = Regex.Match(page, "name=\"destination\" value=\"([^\"]+)\"");
            if ((postedDestination ?? (field.Success ? field.Groups[1].Value : null)) is { } destination)
            {
                form.Add("destination", destination);
            }
            return await PostAsync("/sign-in", form);
        }

        /// <summary>Starts sign-in and returns the app's answer to Google's redirect back.</summary>
        public async Task<HttpResponseMessage> SignInAsync(Func<string, string>? callback = null, string signInPath = "/sign-in", string? postedDestination = null)
        {
            using var challenge = await StartSignInAsync(signInPath, postedDestination);
            var state = Uri.EscapeDataString(QueryHelpers.ParseQuery(new Uri(LocationOf(challenge)).Query)["state"].ToString());
            return await GetAsync("/signin-google?" + (callback?.Invoke(state) ?? $"code=invented&state={state}"));
        }

        internal async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request)
        {
            using (request)
            {
                request.Headers.Host = host;
                if (forwardedHttps)
                {
                    request.Headers.Add("X-Forwarded-Proto", "https");
                }
                if (_cookies.Count > 0)
                {
                    request.Headers.Add("Cookie", string.Join("; ", _cookies.Select(cookie => $"{cookie.Key}={cookie.Value}")));
                }
                RequestsSent++;
                var response = await _client.SendAsync(request, Ct);
                foreach (var header in response.Headers.TryGetValues("Set-Cookie", out var values) ? values : [])
                {
                    var cookie = Microsoft.Net.Http.Headers.SetCookieHeaderValue.Parse(header);
                    var name = cookie.Name.ToString();
                    if (cookie.Expires == DateTimeOffset.UnixEpoch)
                    {
                        _cookies.Remove(name);
                        continue;
                    }
                    _cookies[name] = cookie.Value.ToString();
                    if (name == SessionCookie)
                    {
                        SessionExpires = cookie.Expires;
                    }
                }
                return response;
            }
        }

        public void Dispose() => _client.Dispose();
    }

    internal sealed class FakeGoogle : HttpMessageHandler
    {
        public const string AccessToken = "invented-access";

        public string UserInfo { get; set; } = """{"sub":"invented-google-subject","email":"ola@example.test","email_verified":true}""";
        public bool FailTokenExchange { get; init; }

        public void Answer(string subject, string email, bool verified) =>
            UserInfo = JsonSerializer.Serialize(new { sub = subject, email, email_verified = verified });

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var isTokenExchange = request.RequestUri?.AbsolutePath == "/token";
            var failed = isTokenExchange && FailTokenExchange;
            var body = failed ? """{"error":"provider-diagnostic"}"""
                : isTokenExchange ? JsonSerializer.Serialize(new { access_token = AccessToken, token_type = "Bearer", expires_in = 3600 })
                : UserInfo;
            return Task.FromResult(new HttpResponseMessage(failed ? HttpStatusCode.BadRequest : HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            });
        }
    }

    private sealed class RecordedLogs : ILoggerProvider
    {
        public ConcurrentQueue<string> Entries { get; } = [];

        public ILogger CreateLogger(string categoryName) => new Logger(categoryName, Entries);

        public void Dispose()
        {
        }

        private sealed class Logger(string category, ConcurrentQueue<string> entries) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
                entries.Enqueue($"{logLevel} {category} {formatter(state, exception)} {exception}");
        }
    }

    private sealed class CountingExtractor : IEventExtractor
    {
        public int Calls { get; private set; }

        public Task<ExtractionResult> ExtractAsync(byte[] bytes, string mediaType, DateOnly intakeDay, TypeCatalog catalog, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(new ExtractionResult(SourceStatus.MissingKey));
        }
    }

    private sealed class MovableClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 3, 1, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
