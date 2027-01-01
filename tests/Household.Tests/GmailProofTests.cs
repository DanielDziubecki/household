using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Household.Web.Mail;
using Microsoft.AspNetCore.Authentication.Google;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Xunit;

namespace Household.Tests;

public sealed partial class GmailProofTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    internal const string Mailbox = "invented-proof-mailbox@example.test";
    internal const string Scope = "https://www.googleapis.com/auth/gmail.readonly";
    internal const string Connect = "/gmail-proof/connect";
    internal const string Read = "/gmail-proof/read";
    internal const string Disconnect = "/gmail-proof/disconnect";
    internal const string Callback = "/gmail-proof/callback";

    [Theory]
    [InlineData("MailboxEmail", null)]
    [InlineData("ClientId", null)]
    [InlineData("ClientSecret", null)]
    [InlineData("EncryptionKey", null)]
    [InlineData("EncryptionKey", "not a usable key")]
    public async Task IncompleteSettingsLeaveBasicSignInAndNoProofCardOrRoutes(string setting, string? value)
    {
        var settings = ProofSettings();
        settings[$"GmailProof:{setting}"] = value;
        using var app = Host(postgres.NewDatabase(), settings);
        using var browser = new AuthTests.Browser(app, forwardedHttps: true);

        using var challenge = await browser.StartSignInAsync();
        var query = QueryHelpers.ParseQuery(Assert.IsType<Uri>(challenge.Headers.Location).Query);
        Assert.Equal(["email", "openid", "profile"], query["scope"].ToString().Split(' ').Order(StringComparer.Ordinal));
        Assert.DoesNotContain("access_type", query.Keys);
        using var signedIn = await browser.SignInAsync();
        var home = await browser.ReadAsync("/");
        Assert.DoesNotContain("gmail-proof", home, StringComparison.Ordinal);
        Assert.Contains("Wyloguj się", AccountMenu(home), StringComparison.Ordinal);
        using var connect = await browser.PostAsync(Connect);
        using var callback = await browser.GetAsync(Callback);
        Assert.Contains(connect.StatusCode, new[] { HttpStatusCode.NotFound, HttpStatusCode.MethodNotAllowed });
        Assert.Equal(HttpStatusCode.NotFound, callback.StatusCode);
    }

    [Fact]
    public async Task ProofHasItsOwnReadOnlyOfflineConsentAndReturnsToTheSameHouseholdSession()
    {
        var proofGoogle = new FakeProofGoogle();
        using var app = Host(postgres.NewDatabase(), ProofSettings(), services => UseFake(services, proofGoogle));
        using var browser = new AuthTests.Browser(app, forwardedHttps: true, host: "household.example.test");
        using var signedIn = await browser.SignInAsync();
        var session = browser.Session;

        using var challenge = await PostFromHomeAsync(browser, Connect);
        var google = Assert.IsType<Uri>(challenge.Headers.Location);
        var query = QueryHelpers.ParseQuery(google.Query);
        Assert.Equal("accounts.google.com", google.Host);
        Assert.Equal("https://household.example.test/gmail-proof/callback", query["redirect_uri"].ToString());
        Assert.Equal("offline", query["access_type"].ToString());
        Assert.Equal("S256", query["code_challenge_method"].ToString());
        Assert.Equal(new[] { "email", Scope, "openid", "profile" }, query["scope"].ToString().Split(' ').Order(StringComparer.Ordinal));
        using var returned = await browser.GetAsync(CallbackPath(query["state"].ToString()));
        Assert.Equal("/#gmail-proof", returned.Headers.Location?.OriginalString);
        Assert.Equal(session, browser.Session);
        var home = await browser.ReadAsync("/");
        Assert.Contains("Połączono", AccountMenu(home), StringComparison.Ordinal);
        Assert.True(IsAccountOpen(home));
        Assert.DoesNotContain("gmail-proof", home[home.IndexOf("<main", StringComparison.Ordinal)..], StringComparison.Ordinal);
        Assert.False(IsAccountOpen(await browser.ReadAsync("/")));
        Assert.Equal(1, proofGoogle.Exchanges);
    }

    [Theory]
    [InlineData("wrong mailbox")]
    [InlineData("unverified mailbox")]
    [InlineData("identity only")]
    [InlineData("no refresh")]
    [InlineData("forged state")]
    [InlineData("other session")]
    [InlineData("replay")]
    public async Task RejectedConsentKeepsTheOriginalConnectionAndDoesNotReadMail(string reason)
    {
        var google = new FakeProofGoogle();
        var signIn = new AuthTests.FakeGoogle();
        signIn.Answer(Guid.NewGuid().ToString("N"), IntakeHost.AllowedEmail, true);
        using var app = Host(postgres.NewDatabase(), ProofSettings(), services => UseFake(services, google), signIn);
        using var browser = new AuthTests.Browser(app, forwardedHttps: true);
        using var signedIn = await browser.SignInAsync();
        var originalState = await StartProofAsync(browser);
        using var connected = await browser.GetAsync(CallbackPath(originalState));
        Assert.Equal("/#gmail-proof", connected.Headers.Location?.OriginalString);

        var state = reason == "replay" ? originalState : await StartProofAsync(browser);
        google.MailboxEmail = reason == "wrong mailbox" ? IntakeHost.AllowedEmail : Mailbox;
        google.Verified = reason != "unverified mailbox";
        google.GrantedScope = reason == "identity only" ? "openid email profile" : Scope;
        google.IssueRefresh = reason != "no refresh";
        google.Grant = "replacement-invented-grant";
        using var changedSession = reason == "other session" ? await browser.SignInAsync() : null;
        using var rejected = await browser.GetAsync(CallbackPath(reason == "forged state" ? "invalid" : state));

        Assert.Equal("/#gmail-proof", rejected.Headers.Location?.OriginalString);
        foreach (var (path, region) in new[] { ("/", "month"), ("/items", "results"), ("/items", "pending"), ("/items", "types") })
        {
            using var unrelated = await OwnerPrivacyTests.GetAsync(browser, path, region);
            Assert.DoesNotContain("Nie udało się połączyć", WebUtility.HtmlDecode(await unrelated.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)), StringComparison.Ordinal);
        }
        var page = await browser.ReadAsync("/");
        Assert.True(IsAccountOpen(page));
        Assert.Contains("Nie udało się połączyć", AccountMenu(page), StringComparison.Ordinal);
        Assert.Contains("Połączono", page, StringComparison.Ordinal);
        Assert.Equal(0, google.Reads);
        Assert.Equal(0, google.Refreshes);
        Assert.DoesNotContain("Nie udało się połączyć", await browser.ReadAsync("/"), StringComparison.Ordinal);

        using var read = await PostFromHomeAsync(browser, Read);
        Assert.Equal(["original-invented-grant"], google.RefreshedGrants);
    }

    [Fact]
    public async Task ConsentReturningToAnAccountNoLongerOnTheAllowlistIsNotExchanged()
    {
        var google = new FakeProofGoogle();
        using var app = Host(postgres.NewDatabase(), ProofSettings(), services => UseFake(services, google));
        using var browser = new AuthTests.Browser(app, forwardedHttps: true);
        using var signedIn = await browser.SignInAsync();
        var state = await StartProofAsync(browser);
        app.Services.GetRequiredService<IConfiguration>()["Authentication:AllowedEmails"] = "someone-else@example.test";

        using var returned = await browser.GetAsync(CallbackPath(state));

        Assert.Equal("/sign-in", returned.Headers.Location?.OriginalString);
        Assert.Equal(0, google.Exchanges);
    }

    [Fact]
    public async Task AnotherOwnerCannotSeeReadOrDisconnectTheProof()
    {
        var google = new FakeProofGoogle();
        var signIn = new AuthTests.FakeGoogle();
        using var app = Host(postgres.NewDatabase(), ProofSettings(), services => UseFake(services, google), signIn);
        using var owner = await ConnectedAsync(app);
        signIn.Answer("another-owner-subject", IntakeHost.AllowedEmail, true);
        using var other = new AuthTests.Browser(app, forwardedHttps: true);
        using var signedIn = await other.SignInAsync();

        Assert.Contains("Skrzynka testowa nie jest połączona.", await other.ReadAsync("/"), StringComparison.Ordinal);
        using var read = await PostFromHomeAsync(other, Read);
        using var disconnect = await PostFromHomeAsync(other, Disconnect);

        Assert.Equal(0, google.Refreshes);
        Assert.Contains("Połączono", await owner.ReadAsync("/"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(Read, "0 wiadomości w tym odczycie")]
    [InlineData(Disconnect, "Skrzynka testowa nie jest połączona.")]
    public async Task ReadAndDisconnectShowTheirOutcomeInTheAccountMenuNativelyAndInPlace(string action, string outcome)
    {
        foreach (var enhanced in new[] { false, true })
        {
            using var app = Host(postgres.NewDatabase(), ProofSettings(), services => UseFake(services, new FakeProofGoogle { MessageIds = [] }));
            using var browser = await ConnectedAsync(app);
            var region = enhanced ? "gmail-proof" : null;

            using var changed = await OwnerPrivacyTests.PostAsync(browser, action, region);
            Assert.Equal("/#gmail-proof", changed.Headers.Location?.OriginalString);
            using var shown = await OwnerPrivacyTests.GetAsync(browser, "/", region);
            var page = WebUtility.HtmlDecode(await shown.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));

            Assert.True(IsAccountOpen(page));
            var proof = Assert.Single(Regex.Matches(AccountMenu(page), "<section class=\"gmail-proof\" id=\"gmail-proof\".*?</section>", RegexOptions.Singleline, TimeSpan.FromSeconds(1)));
            Assert.Contains(outcome, proof.Value, StringComparison.Ordinal);
            Assert.False(IsAccountOpen(await browser.ReadAsync("/")));
        }
    }

    [Theory]
    [InlineData(Read)]
    [InlineData(Disconnect)]
    public async Task ReadAndDisconnectRequireAntiforgeryAndSignIn(string action)
    {
        var google = new FakeProofGoogle();
        using var app = Host(postgres.NewDatabase(), ProofSettings(), services => UseFake(services, google));
        using var owner = await ConnectedAsync(app);
        using var anonymous = new AuthTests.Browser(app, forwardedHttps: true);

        using var unprotected = await owner.PostAsync(action);
        using var unsigned = await anonymous.PostAsync(action);

        Assert.Equal(HttpStatusCode.BadRequest, unprotected.StatusCode);
        Assert.Equal("/sign-in", unsigned.Headers.Location?.OriginalString);
        Assert.Equal(0, google.Refreshes);
        Assert.Contains("Połączono", await owner.ReadAsync("/"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReadNowRefreshesFirstAndShowsOnlyTimesAndCount()
    {
        var google = new FakeProofGoogle { MessageIds = ["message-id-1", "message-id-2", "message-id-3"] };
        var clock = new ProofClock();
        using var app = Host(postgres.NewDatabase(), ProofSettings(), services => UseFake(services, google, clock));
        using var browser = await ConnectedAsync(app);
        Assert.Contains("Jeszcze nie było odczytu", await browser.ReadAsync("/"), StringComparison.Ordinal);
        clock.Now += TimeSpan.FromHours(2);

        using var read = await PostFromHomeAsync(browser, Read);

        Assert.Equal("/#gmail-proof", read.Headers.Location?.OriginalString);
        Assert.Equal(["refresh", "list", "message", "message", "message"], google.MailCalls);
        var page = await browser.ReadAsync("/");
        Assert.Contains("1 marca, <span>15:00</span>", page, StringComparison.Ordinal);
        Assert.Contains("3 wiadomości w tym odczycie", page, StringComparison.Ordinal);
        Assert.Contains("1 marca 2026, 13:00", page, StringComparison.Ordinal);
        Assert.DoesNotContain("message-id", page, StringComparison.Ordinal);
        Assert.DoesNotContain(Mailbox, page, StringComparison.Ordinal);

        google.MessageIds = [];
        using var empty = await PostFromHomeAsync(browser, Read);
        Assert.Contains("0 wiadomości w tym odczycie", await browser.ReadAsync("/"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("refresh")]
    [InlineData("list")]
    [InlineData("message")]
    public async Task TemporaryFailureKeepsThePreviousResultAndTheConnection(string failingCall)
    {
        var google = new FakeProofGoogle { MessageIds = ["message-id-1"] };
        var clock = new ProofClock();
        using var app = Host(postgres.NewDatabase(), ProofSettings(), services => UseFake(services, google, clock));
        using var browser = await ConnectedAsync(app);
        using var first = await PostFromHomeAsync(browser, Read);
        clock.Now += TimeSpan.FromHours(1);
        google.Fail(failingCall, HttpStatusCode.ServiceUnavailable, """{"error":"provider-diagnostic"}""");

        using var failed = await PostFromHomeAsync(browser, Read);

        var page = await browser.ReadAsync("/");
        Assert.Contains("Ostatnia próba się nie udała", page, StringComparison.Ordinal);
        Assert.Contains("1 marca, <span>13:00</span>", page, StringComparison.Ordinal);
        Assert.Contains("1 wiadomość w tym odczycie", page, StringComparison.Ordinal);
        Assert.Contains("Odczytaj teraz", page, StringComparison.Ordinal);
        Assert.DoesNotContain("provider-diagnostic", page, StringComparison.Ordinal);

        google.Fail(null);
        using var recovered = await PostFromHomeAsync(browser, Read);
        page = await browser.ReadAsync("/");
        Assert.DoesNotContain("Ostatnia próba się nie udała", page, StringComparison.Ordinal);
        Assert.Contains("1 marca, <span>14:00</span>", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RevokedConsentStopsDailyReadsAndOffersToConnectAgain()
    {
        var google = new FakeProofGoogle { MessageIds = ["message-id-1"] };
        var clock = new ProofClock();
        using var app = Host(postgres.NewDatabase(), ProofSettings(), services => UseFake(services, google, clock));
        using var browser = await ConnectedAsync(app);
        google.Fail("refresh", HttpStatusCode.BadRequest, """{"error":"invalid_grant","error_description":"provider-diagnostic"}""");

        using var failed = await PostFromHomeAsync(browser, Read);

        var page = await browser.ReadAsync("/");
        Assert.Contains("Dostęp do skrzynki wygasł", page, StringComparison.Ordinal);
        Assert.Contains("Połącz ponownie", page, StringComparison.Ordinal);
        Assert.DoesNotContain("Odczytaj teraz", page, StringComparison.Ordinal);
        Assert.DoesNotContain("provider-diagnostic", page, StringComparison.Ordinal);
        clock.Now += TimeSpan.FromDays(2);
        await clock.WaitForPollsAsync();
        Assert.Equal(1, google.Refreshes);

        google.Fail(null);
        using var again = await browser.GetAsync(CallbackPath(await StartProofAsync(browser)));
        page = await browser.ReadAsync("/");
        Assert.DoesNotContain("Dostęp do skrzynki wygasł", page, StringComparison.Ordinal);
        Assert.Contains("mniej niż dobę temu", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DailyReadsKeepTheirTimeAcrossRestartsAndReadNowWithoutAVisit()
    {
        var google = new FakeProofGoogle { MessageIds = ["message-id-1"] };
        var clock = new ProofClock();
        var connectedAt = clock.Now;
        var database = postgres.NewDatabase();
        var settings = ProofSettings();
        using (var first = Host(database, settings, services => UseFake(services, google, clock)))
        {
            using var browser = await ConnectedAsync(first);
        }
        clock.Now = connectedAt + TimeSpan.FromHours(23);
        using (var beforeDue = Host(database, settings, services => UseFake(services, google, clock)))
        {
            using var browser = new AuthTests.Browser(beforeDue, forwardedHttps: true);
            using var signedIn = await browser.SignInAsync();
            using var readNow = await PostFromHomeAsync(browser, Read);
            await clock.WaitForPollsAsync();
            Assert.Equal(1, google.Refreshes);
            clock.Now = connectedAt + TimeSpan.FromDays(1);
            await WaitUntilAsync(() => google.Refreshes == 2);
            await clock.WaitForPollsAsync();
            Assert.Equal(2, google.Refreshes);
        }

        clock.Now = connectedAt + TimeSpan.FromDays(8) + TimeSpan.FromHours(1);
        using var redeployed = Host(database, settings, services => UseFake(services, google, clock));
        redeployed.StartServer();
        await WaitUntilAsync(() => google.Refreshes == 3);
        await clock.WaitForPollsAsync();

        Assert.Equal(3, google.Refreshes);
        using var visitor = new AuthTests.Browser(redeployed, forwardedHttps: true);
        using var visit = await visitor.SignInAsync();
        var page = await visitor.ReadAsync("/");
        Assert.Contains("9 marca, <span>14:00</span>", page, StringComparison.Ordinal);
        Assert.Contains("8 dni temu", page, StringComparison.Ordinal);
        Assert.Equal(1, google.Exchanges);
    }

    [Fact]
    public async Task OnlyTheDedicatedKeyReadsTheGrantAndABackupHoldsNoPlaintext()
    {
        var google = new FakeProofGoogle { MessageIds = ["message-id-1"] };
        var database = postgres.NewDatabase();
        var settings = ProofSettings();
        using (var first = Host(database, settings, services => UseFake(services, google)))
        {
            using var browser = await ConnectedAsync(first);
            using var read = await PostFromHomeAsync(browser, Read);
        }

        var dump = await postgres.DumpAsync(database);
        Assert.Contains("mailbox_connections", dump, StringComparison.Ordinal);
        foreach (var secret in new[] { google.Grant, "invented-consent-access", "invented-refreshed-access", "invented-proof-callback-code", Mailbox,
            "message-id-1", settings["GmailProof:ClientSecret"] ?? "", settings["GmailProof:EncryptionKey"] ?? "" })
        {
            Assert.DoesNotContain(secret, dump, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(Convert.ToHexString(Encoding.UTF8.GetBytes(secret)), dump, StringComparison.OrdinalIgnoreCase);
        }
        Assert.DoesNotContain(Convert.ToHexString(Convert.FromBase64String(settings["GmailProof:EncryptionKey"] ?? "")), dump, StringComparison.OrdinalIgnoreCase);

        var otherKey = new Dictionary<string, string?>(settings) { ["GmailProof:EncryptionKey"] = ProofSettings()["GmailProof:EncryptionKey"] };
        using (var wrongKey = Host(database, otherKey, services => UseFake(services, google)))
        {
            using var browser = new AuthTests.Browser(wrongKey, forwardedHttps: true);
            using var signedIn = await browser.SignInAsync();
            using var read = await PostFromHomeAsync(browser, Read);
            Assert.Contains("Ostatnia próba się nie udała", await browser.ReadAsync("/"), StringComparison.Ordinal);
            Assert.Equal(1, google.Refreshes);
        }

        using var restarted = Host(database, settings, services => UseFake(services, google));
        using var again = new AuthTests.Browser(restarted, forwardedHttps: true);
        using var signedInAgain = await again.SignInAsync();
        using var readAgain = await PostFromHomeAsync(again, Read);
        Assert.Equal([google.Grant, google.Grant], google.RefreshedGrants);
        Assert.DoesNotContain("Ostatnia próba się nie udała", await again.ReadAsync("/"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task DisconnectDuringAReadErasesTheProofAndTheReadCannotRestoreIt()
    {
        var google = new FakeProofGoogle { MessageIds = ["message-id-1"] };
        var clock = new ProofClock();
        var database = postgres.NewDatabase();
        using var app = Host(database, ProofSettings(), services => UseFake(services, google, clock));
        using var reader = await ConnectedAsync(app);
        using var other = new AuthTests.Browser(app, forwardedHttps: true);
        using var signedIn = await other.SignInAsync();
        var hold = google.HoldNextList();
        var reading = PostFromHomeAsync(reader, Read);
        await hold.Started.Task.WaitAsync(TestContext.Current.CancellationToken);

        using var disconnected = await PostFromHomeAsync(other, Disconnect);
        hold.Release.SetResult();
        using var finished = await reading;

        Assert.Equal("/#gmail-proof", disconnected.Headers.Location?.OriginalString);
        Assert.Contains("Skrzynka testowa nie jest połączona.", await other.ReadAsync("/"), StringComparison.Ordinal);
        clock.Now += TimeSpan.FromDays(2);
        await clock.WaitForPollsAsync();
        Assert.Equal(1, google.Refreshes);
        var dump = await postgres.DumpAsync(database);
        Assert.Matches(@"COPY public\.mailbox_connections [^\n]+\n\\\.", dump);
        Assert.Matches(@"COPY public\.gmail_proof_checks [^\n]+\n\\\.", dump);
    }

    [Fact]
    public async Task ConnectionInterfaceKeepsOwnersApartAndRecordsOnlyPermanentLoss()
    {
        // Only the key: the store also serves a connector that isn't the proof.
        using var app = Host(postgres.NewDatabase(), new() { ["GmailProof:EncryptionKey"] = ProofSettings()["GmailProof:EncryptionKey"] });
        using var scope = app.Services.CreateScope();
        var connections = scope.ServiceProvider.GetRequiredService<IMailboxConnections>();
        var ct = TestContext.Current.CancellationToken;
        var mine = await connections.SaveAsync("owner-one", "imap", "invented-imap-credential", ct);
        var theirs = await connections.SaveAsync("owner-two", "imap", "another-imap-credential", ct);

        Assert.Equal("invented-imap-credential", await connections.ReadCredentialAsync("owner-one", mine.Id, ct));
        Assert.Null(await connections.ReadCredentialAsync("owner-two", mine.Id, ct));
        Assert.Null(await connections.FindAsync("owner-one", "gmail-proof", ct));
        await connections.ReportFailureAsync("owner-one", mine.Id, MailboxFailure.Transient, ct);
        await connections.ReportFailureAsync("owner-two", mine.Id, MailboxFailure.Permanent, ct);
        Assert.Null(Assert.IsType<MailboxConnection>(await connections.FindAsync("owner-one", "imap", ct)).AccessLostAt);

        await connections.ReportFailureAsync("owner-one", mine.Id, MailboxFailure.Permanent, ct);

        Assert.NotNull(Assert.IsType<MailboxConnection>(await connections.FindAsync("owner-one", "imap", ct)).AccessLostAt);
        await connections.DisconnectAsync("owner-one", "imap", ct);
        Assert.Null(await connections.FindAsync("owner-one", "imap", ct));
        Assert.Equal(theirs.Id, (await connections.FindAsync("owner-two", "imap", ct))?.Id);
        Assert.Null(Assert.IsType<MailboxConnection>(await connections.FindAsync("owner-two", "imap", ct)).AccessLostAt);
    }

    [Fact]
    public async Task ProofMailboxCannotSignInAndConnectRequiresAntiforgery()
    {
        var signIn = new AuthTests.FakeGoogle();
        using var app = Host(postgres.NewDatabase(), ProofSettings(), signIn: signIn);
        using var owner = new AuthTests.Browser(app, forwardedHttps: true);
        using var signedIn = await owner.SignInAsync();
        using var denied = await owner.PostAsync(Connect);
        Assert.Equal(HttpStatusCode.BadRequest, denied.StatusCode);

        signIn.Answer("invented-mailbox-subject", Mailbox, true);
        using var mailbox = new AuthTests.Browser(app, forwardedHttps: true);
        using var refused = await mailbox.SignInAsync();
        Assert.Equal("/sign-in?result=refused", refused.Headers.Location?.OriginalString);
        Assert.Null(mailbox.Session);
        using var anonymous = await mailbox.GetAsync(CallbackPath("invented-state"));
        Assert.Equal("/sign-in", anonymous.Headers.Location?.OriginalString);
    }

    /// <summary>From the account button to the end of the shared header's controls.</summary>
    private static string AccountMenu(string page)
    {
        var start = page.IndexOf("<details class=\"pop account\"", StringComparison.Ordinal);
        return page[start..page.IndexOf("</header>", start, StringComparison.Ordinal)];
    }

    private static bool IsAccountOpen(string page) =>
        Regex.IsMatch(page, "<details class=\"pop account\"[^>]* open[ =>]", RegexOptions.None, TimeSpan.FromSeconds(1));

    internal static string CallbackPath(string state) => $"{Callback}?code=invented-proof-callback-code&state={Uri.EscapeDataString(state)}";

    internal static async Task<string> StartProofAsync(AuthTests.Browser browser)
    {
        using var challenge = await PostFromHomeAsync(browser, Connect);
        return QueryHelpers.ParseQuery(Assert.IsType<Uri>(challenge.Headers.Location).Query)["state"].ToString();
    }

    private static async Task<AuthTests.Browser> ConnectedAsync(IntakeHost app)
    {
        var browser = new AuthTests.Browser(app, forwardedHttps: true);
        using var signedIn = await browser.SignInAsync();
        using var connected = await browser.GetAsync(CallbackPath(await StartProofAsync(browser)));
        Assert.Contains("Połączono", await browser.ReadAsync("/"), StringComparison.Ordinal);
        return browser;
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(20));
        while (!condition())
        {
            await Task.Delay(10, limit.Token);
        }
    }

    private static void UseFake(IServiceCollection services, HttpMessageHandler fake, TimeProvider? clock = null)
    {
        services.Configure<HttpClientFactoryOptions>("GmailProof", options =>
        {
            options.HandlerLifetime = Timeout.InfiniteTimeSpan;
            options.HttpMessageHandlerBuilderActions.Add(builder => builder.PrimaryHandler = fake);
        });
        if (clock is not null)
        {
            services.AddSingleton(clock);
        }
    }

    /// <summary>The test sets the time; the app's waits last a moment, so its daily check notices the new time at once.</summary>
    private sealed class ProofClock : TimeProvider
    {
        private int _waits;

        public DateTimeOffset Now { get; set; } = new(2026, 3, 1, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            if (dueTime == TimeSpan.FromMinutes(1))
            {
                Interlocked.Increment(ref _waits);
                dueTime = TimeSpan.FromMilliseconds(20);
            }
            return base.CreateTimer(callback, state, dueTime, period);
        }

        /// <summary>Two more waits: at least one whole check ran at the current time.</summary>
        public async Task WaitForPollsAsync()
        {
            var seen = Volatile.Read(ref _waits);
            await WaitUntilAsync(() => Volatile.Read(ref _waits) >= seen + 2);
        }
    }

    private sealed class FakeProofGoogle : HttpMessageHandler
    {
        private readonly ConcurrentQueue<string> _calls = [];
        private (string Call, HttpStatusCode Status, string Body)? _failure;
        private Hold? _hold;

        public string MailboxEmail { get; set; } = Mailbox;
        public bool Verified { get; set; } = true;
        public bool IssueRefresh { get; set; } = true;
        public string GrantedScope { get; set; } = $"openid {Scope}";
        public string Grant { get; set; } = "original-invented-grant";
        public IReadOnlyList<string> MessageIds { get; set; } = [];
        public ConcurrentQueue<string> RefreshedGrants { get; } = [];
        public int Exchanges => _calls.Count(call => call == "exchange");
        public int Refreshes => _calls.Count(call => call == "refresh");
        public int Reads => _calls.Count(call => call is "list" or "message");
        public string[] MailCalls => [.. _calls.Where(call => call is "refresh" or "list" or "message")];

        public void Fail(string? call, HttpStatusCode status = default, string body = "") => _failure = call is null ? null : (call, status, body);

        public Hold HoldNextList() => _hold = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = Assert.IsType<Uri>(request.RequestUri);
            var form = request.Content is null ? [] : QueryHelpers.ParseQuery(await request.Content.ReadAsStringAsync(cancellationToken));
            var call = url.AbsoluteUri switch
            {
                "https://oauth2.googleapis.com/token" => form["grant_type"] == "refresh_token" ? "refresh" : "exchange",
                "https://openidconnect.googleapis.com/v1/userinfo" => "user",
                var address when address.StartsWith("https://gmail.googleapis.com/gmail/v1/users/me/messages?", StringComparison.Ordinal) => "list",
                var address when address.StartsWith("https://gmail.googleapis.com/gmail/v1/users/me/messages/", StringComparison.Ordinal) => "message",
                _ => throw new InvalidOperationException("Unexpected Google address."),
            };
            _calls.Enqueue(call);
            if (call is "list" or "message")
            {
                Assert.Equal(HttpMethod.Get, request.Method);
                Assert.Equal("Bearer invented-refreshed-access", request.Headers.Authorization?.ToString());
            }
            if (call == "refresh")
            {
                RefreshedGrants.Enqueue(form["refresh_token"].ToString());
            }
            if (call == "list" && Interlocked.Exchange(ref _hold, null) is { } hold)
            {
                hold.Started.SetResult();
                await hold.Release.Task.WaitAsync(cancellationToken);
            }
            if (_failure is { } failure && failure.Call == call)
            {
                return new(failure.Status) { Content = new StringContent(failure.Body) };
            }
            switch (call)
            {
                case "exchange":
                    Assert.NotEmpty(form["code_verifier"].ToString());
                    return Reply(new { access_token = "invented-consent-access", refresh_token = IssueRefresh ? Grant : null, scope = GrantedScope });
                case "refresh":
                    return Reply(new { access_token = "invented-refreshed-access" });
                case "user":
                    return Reply(new { sub = "mailbox-google-subject", email = MailboxEmail, email_verified = Verified });
                case "list":
                    // Google leaves the list out when nothing matches.
                    return MessageIds.Count == 0 ? Reply(new { }) : Reply(new { messages = MessageIds.Select(id => new { id }) });
                default:
                    return Reply(new { id = url.Segments[^1] });
            }
        }

        private static HttpResponseMessage Reply(object value) => new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(value)) };

        internal sealed class Hold
        {
            public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
            public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }

    internal static Dictionary<string, string?> ProofSettings() => new()
    {
        ["Hosting:BehindHttpsProxy"] = "true",
        ["AllowedHosts"] = "household.example.test;localhost",
        ["GmailProof:MailboxEmail"] = Mailbox,
        ["GmailProof:ClientId"] = "invented-proof-client",
        ["GmailProof:ClientSecret"] = Guid.NewGuid().ToString("N"),
        ["GmailProof:EncryptionKey"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
    };

    internal static IntakeHost Host(string database, Dictionary<string, string?> settings, Action<IServiceCollection>? services = null,
        AuthTests.FakeGoogle? signIn = null) => new(database, collection =>
    {
        collection.Configure<GoogleOptions>(GoogleDefaults.AuthenticationScheme, options => options.BackchannelHttpHandler = signIn ?? new AuthTests.FakeGoogle());
        services?.Invoke(collection);
    }, settings, realSignIn: true);

    internal static async Task<HttpResponseMessage> PostFromHomeAsync(AuthTests.Browser browser, string path)
    {
        var html = await browser.ReadAsync("/");
        return await browser.PostAsync(path, new() { ["__RequestVerificationToken"] = RequestToken().Match(html).Groups[1].Value });
    }

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex RequestToken();
}
