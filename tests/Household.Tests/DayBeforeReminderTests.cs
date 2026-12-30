using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Household.Web.Data;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Household.Tests.OwnerPrivacyTests;

namespace Household.Tests;

/// <summary>The reminder job in the running app, against PostgreSQL, with push providers that decrypt what a browser would show.</summary>
public sealed class DayBeforeReminderTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private const string OwnerPhone = SharedEventAlertTests.OwnerPhone;
    private const string SecondPhone = SharedEventAlertTests.RecipientPhone;
    private const string SecondLaptop = SharedEventAlertTests.RecipientLaptop;
    private const string OwnerKey = $"google:{OwnerSubject}";
    private const string SecondKey = $"google:{SecondSubject}";
    // 18 January 2027 in Warsaw, one hour ahead of UTC.
    private static readonly DateTimeOffset Noon = new(2027, 1, 18, 11, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset SixPm = new(2027, 1, 18, 17, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Tomorrow = new(2027, 1, 19);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EachOptedInBrowserGetsOnePushFromSixInTheEvening(bool payment)
    {
        using var home = await StartAsync(SecondPhone, SecondLaptop);
        var item = await AddAsync(home.Database, SecondKey, false, payment ? [] : [("Dentysta Oli", Tomorrow)], payment ? [("Dentysta Oli", Tomorrow)] : []);

        await home.PollAtAsync(SixPm.AddMinutes(-1));
        Assert.Empty(home.Push.Received);
        await home.PollAtAsync(SixPm);
        await home.PollAtAsync(SixPm.AddMinutes(1));

        Assert.Equal([new(SecondPhone, "Dentysta Oli", "19 stycznia 2027", $"/items/{item:D}"),
            new(SecondLaptop, "Dentysta Oli", "19 stycznia 2027", $"/items/{item:D}")], home.Push.Sorted);
        // An offline device must not show it after the day it is about has begun.
        Assert.All(home.Push.TimesToLive, seconds => Assert.Equal(6 * 60 * 60, seconds));
    }

    [Fact]
    public async Task AnAppStartedLaterThatEveningSendsTheDigestOnceAndStaysSilentAfterARestart()
    {
        using var home = await StartAsync(SecondPhone);
        await AddAsync(home.Database, SecondKey, false, [("Dentysta Oli", Tomorrow)]);
        home.Stop();

        using var recovered = Resume(home, SixPm.AddHours(5.5));
        await recovered.PollAsync();
        Assert.Equal("Dentysta Oli", Assert.Single(recovered.Push.Received).Title);
        recovered.Stop();

        using var restarted = Resume(home, SixPm.AddHours(5.75));
        await restarted.PollAsync();
        Assert.Empty(restarted.Push.Received);
    }

    [Fact]
    public async Task AnAppStartedAfterMidnightSkipsTheMissedDayAndWaitsForTheNextEvening()
    {
        using var home = await StartAsync(SecondPhone);
        await AddAsync(home.Database, SecondKey, false, [("Dentysta Oli", Tomorrow), ("Koncert", Tomorrow.AddDays(1))]);
        home.Stop();

        using var late = Resume(home, SixPm.AddHours(6));
        await late.PollAsync();
        await late.PollAtAsync(SixPm.AddDays(1).AddMinutes(-1));
        Assert.Empty(late.Push.Received);
        await late.PollAtAsync(SixPm.AddDays(1));

        var sent = Assert.Single(late.Push.Received);
        Assert.Equal(("Koncert", "20 stycznia 2027"), (sent.Title, sent.Body));
    }

    [Fact]
    public async Task DeletedPaidMovedAndUndatedEntriesAreNeitherNamedNorCounted()
    {
        using var home = await StartAsync(SecondPhone);
        var kept = await AddAsync(home.Database, SecondKey, false, [], [("Zostaje", Tomorrow)]);
        var deleted = await AddAsync(home.Database, SecondKey, false, [("Usunięte", Tomorrow)]);
        var moved = await AddAsync(home.Database, SecondKey, false, [("Przesunięte", Tomorrow)]);
        var undated = await AddAsync(home.Database, SecondKey, false, [("Bez daty", Tomorrow)]);
        var paid = await AddAsync(home.Database, SecondKey, false, [], [("Zapłacone", Tomorrow)]);
        await using (var store = Open(home.Database))
        {
            await store.Sources.IgnoreQueryFilters().Where(row => row.Id == deleted).ExecuteDeleteAsync(Ct);
            await store.Events.IgnoreQueryFilters().Where(row => row.SourceId == moved).ExecuteUpdateAsync(set => set.SetProperty(row => row.Date, Tomorrow.AddDays(1)), Ct);
            await store.Events.IgnoreQueryFilters().Where(row => row.SourceId == undated).ExecuteUpdateAsync(set => set.SetProperty(row => row.Date, (DateOnly?)null), Ct);
            await store.Payments.IgnoreQueryFilters().Where(row => row.SourceId == paid).ExecuteUpdateAsync(set => set.SetProperty(row => row.IsPaid, true), Ct);
        }

        await home.PollAtAsync(SixPm);

        Assert.Equal([new(SecondPhone, "Zostaje", "19 stycznia 2027", $"/items/{kept:D}")], home.Push.Received);
    }

    [Fact]
    public async Task WithNothingLeftForTomorrowNothingIsClaimedSoAnEntryAddedThatEveningStillGetsTheOneDigest()
    {
        using var home = await StartAsync(SecondPhone);
        await AddAsync(home.Database, SecondKey, false, [("Dzisiejsze", Tomorrow.AddDays(-1)), ("Późniejsze", Tomorrow.AddDays(1))]);
        await home.PollAtAsync(SixPm);
        Assert.Empty(home.Push.Received);
        Assert.Empty(await ClaimsAsync(home.Database));

        await AddAsync(home.Database, SecondKey, false, [("Pierwsze", Tomorrow)]);
        await home.PollAtAsync(SixPm.AddHours(2));
        await AddAsync(home.Database, SecondKey, false, [("Drugie", Tomorrow)]);
        await home.PollAtAsync(SixPm.AddHours(3));

        Assert.Equal("Pierwsze", Assert.Single(home.Push.Received).Title);
        Assert.Equal([new ReminderClaim(SecondKey, new DateOnly(2027, 1, 18))], await ClaimsAsync(home.Database));
    }

    [Fact]
    public async Task EachMemberIsRemindedOfTheirOwnPrivateEntryAndTheSharedOneOnly()
    {
        using var home = await StartAsync(OwnerPhone, SecondPhone);
        await AddAsync(home.Database, OwnerKey, false, [("Prywatne Oli", Tomorrow)], intakeAt: Noon.AddDays(-3));
        await AddAsync(home.Database, SecondKey, false, [("Prywatne Jana", Tomorrow)], intakeAt: Noon.AddDays(-2));
        await AddAsync(home.Database, OwnerKey, true, [("Wspólne", Tomorrow)], intakeAt: Noon.AddDays(-1));

        await home.PollAtAsync(SixPm);

        Assert.Equal([new(SecondPhone, "Prywatne Jana", "19 stycznia 2027 · jeszcze 1 tego dnia", "/"),
            new(OwnerPhone, "Prywatne Oli", "19 stycznia 2027 · jeszcze 1 tego dnia", "/")], home.Push.Sorted);
    }

    [Fact]
    public async Task ASharedEntryAloneRemindsBothItsOwnerAndTheOtherMember()
    {
        using var home = await StartAsync(OwnerPhone, SecondPhone);
        var item = await AddAsync(home.Database, OwnerKey, true, [("Wspólne", Tomorrow)]);

        await home.PollAtAsync(SixPm);

        Assert.Equal([new(SecondPhone, "Wspólne", "19 stycznia 2027", $"/items/{item:D}"),
            new(OwnerPhone, "Wspólne", "19 stycznia 2027", $"/items/{item:D}")], home.Push.Sorted);
    }

    [Fact]
    public async Task APrivateItemFromBeforeAccountsRemindsOnlyTheHouseholdOwner()
    {
        using var home = await StartAsync(OwnerPhone, SecondPhone);
        var item = await AddAsync(home.Database, "legacy-owner", false, [("Dawna wizyta", Tomorrow)]);

        await home.PollAtAsync(SixPm);

        Assert.Equal([new(OwnerPhone, "Dawna wizyta", "19 stycznia 2027", $"/items/{item:D}")], home.Push.Received);
    }

    [Fact]
    public async Task TwoRunningAppsSendEachDigestExactlyOncePerBrowser()
    {
        using var first = await StartAsync(SecondPhone, SecondLaptop);
        using var second = Resume(first, Noon);
        for (var day = 0; day < 5; day++)
        {
            await AddAsync(first.Database, SecondKey, false, [("Dentysta Oli", Tomorrow.AddDays(day))]);

            await Task.WhenAll(first.PollAtAsync(SixPm.AddDays(day)), second.PollAtAsync(SixPm.AddDays(day)));

            Assert.Equal([SecondPhone, SecondLaptop], first.Push.Sorted.Concat(second.Push.Sorted).Select(sent => sent.Endpoint).Order(StringComparer.Ordinal));
            first.Push.Received.Clear();
            second.Push.Received.Clear();
        }
    }

    [Fact]
    public async Task AnEventOfSeveralDaysIsRemindedOfWithItsRangeOnlyTheEveningBeforeItsFirstDay()
    {
        using var home = await StartAsync(SecondPhone, SecondLaptop);
        var item = await AddAsync(home.Database, SecondKey, false, [("Wyjazd nad morze", Tomorrow)], lastDay: Tomorrow.AddDays(3));

        await home.PollAtAsync(SixPm.AddMinutes(-1));
        Assert.Empty(home.Push.Received);
        await home.PollAtAsync(SixPm);
        await home.PollAtAsync(SixPm.AddHours(1));
        for (var day = 1; day <= 4; day++)
        {
            await home.PollAtAsync(SixPm.AddDays(day));
        }

        Assert.Equal([new(SecondPhone, "Wyjazd nad morze", "19–22 stycznia 2027", $"/items/{item:D}"),
            new(SecondLaptop, "Wyjazd nad morze", "19–22 stycznia 2027", $"/items/{item:D}")], home.Push.Sorted);
        Assert.Equal([new ReminderClaim(SecondKey, new DateOnly(2027, 1, 18))], await ClaimsAsync(home.Database));
    }

    [Fact]
    public async Task AnOngoingEventIsNeitherNamedNorCountedInTheReminderOfAnotherEvent()
    {
        using var home = await StartAsync(SecondPhone);
        await AddAsync(home.Database, SecondKey, false, [("Wyjazd nad morze", Tomorrow)], lastDay: Tomorrow.AddDays(3));
        var concert = await AddAsync(home.Database, SecondKey, false, [("Koncert", new DateOnly(2027, 1, 21))]);

        await home.PollAtAsync(SixPm.AddDays(2));

        Assert.Equal([new(SecondPhone, "Koncert", "21 stycznia 2027", $"/items/{concert:D}")], home.Push.Received);
    }

    [Fact]
    public async Task SharingAnEventOfSeveralDaysAlertsTheOtherMemberWithItsRange()
    {
        using var home = await StartAsync(OwnerPhone, SecondPhone);
        var item = await AddAsync(home.Database, OwnerKey, false, [("Wyjazd nad morze", Tomorrow)], lastDay: Tomorrow.AddDays(3));

        await SharedEventAlertTests.SetSharedAsync(home.Owner, item, true);

        Assert.Equal([new(SecondPhone, "Wyjazd nad morze", "19–22 stycznia 2027", $"/items/{item:D}")], home.Push.Received);
    }

    [Fact]
    public async Task ABrowserWithRemindersOffIsSkippedButStillGetsSharedAlertsUntilNotificationsAreOff()
    {
        using var home = await StartAsync(OwnerPhone, SecondPhone, SecondLaptop);
        await PushRequestAsync(home.Second, SecondPhone, "reminders", """{"registered":true,"reminders":false}""");
        var item = await SaveAsync(home.Owner, "Aster typed");
        await SharedEventAlertTests.SetSharedAsync(home.Owner, item, true);
        Assert.Equal([new(SecondPhone, "Aster typed event", "19 stycznia 2027", $"/items/{item:D}"),
            new(SecondLaptop, "Aster typed event", "19 stycznia 2027", $"/items/{item:D}")], home.Push.Sorted);
        home.Push.Received.Clear();

        await home.PollAtAsync(SixPm);
        Assert.Equal([SecondLaptop, OwnerPhone], home.Push.Sorted.Select(sent => sent.Endpoint));
        home.Push.Received.Clear();

        foreach (var endpoint in new[] { SecondPhone, SecondLaptop })
        {
            await PushRequestAsync(home.Second, endpoint, "disable", """{"registered":false}""");
        }
        await SharedEventAlertTests.SetSharedAsync(home.Owner, await SaveAsync(home.Owner, "Birch typed"), true);
        await AddAsync(home.Database, SecondKey, false, [("Dentysta Oli", Tomorrow.AddDays(1))]);
        await home.PollAtAsync(SixPm.AddDays(1));
        // Only the owner, whose notifications are still on, is reminded of the shared payments.
        Assert.Equal([OwnerPhone], home.Push.Received.Select(sent => sent.Endpoint));
    }

    [Theory]
    [InlineData("2027-03-27", "2027-03-27T17:00:00Z", "28 marca 2027")]
    [InlineData("2027-03-28", "2027-03-28T16:00:00Z", "29 marca 2027")]
    [InlineData("2027-10-30", "2027-10-30T16:00:00Z", "31 października 2027")]
    [InlineData("2027-10-31", "2027-10-31T17:00:00Z", "1 listopada 2027")]
    public async Task AroundAClockChangeTheDigestLeavesAtSixLocalTimeAndTheWindowEndsAtLocalMidnight(string sendDay, string sixPm, string shownDate)
    {
        var evening = DateTimeOffset.Parse(sixPm, CultureInfo.InvariantCulture);
        var nextDay = DateOnly.Parse(sendDay, CultureInfo.InvariantCulture).AddDays(1);
        using var home = await StartAsync(evening.AddHours(-6), OwnerPhone, SecondPhone);
        await AddAsync(home.Database, OwnerKey, false, [("Dentysta Oli", nextDay)]);

        await home.PollAtAsync(evening.AddHours(-1));
        await home.PollAtAsync(evening.AddMinutes(-1));
        Assert.Empty(home.Push.Received);
        await home.PollAtAsync(evening);
        var sent = Assert.Single(home.Push.Received);
        Assert.Equal((OwnerPhone, shownDate), (sent.Endpoint, sent.Body));

        await AddAsync(home.Database, SecondKey, false, [("Koncert", nextDay)]);
        home.Push.Received.Clear();
        home.Stop();
        using var midnight = Resume(home, evening.AddHours(6));
        await midnight.PollAsync();
        Assert.Empty(midnight.Push.Received);
        midnight.Stop();
        // One minute earlier the same entry is still sent.
        using var before = Resume(home, evening.AddHours(6).AddMinutes(-1));
        await before.PollAsync();
        Assert.Equal((SecondPhone, shownDate), (Assert.Single(before.Push.Received).Endpoint, before.Push.Received.Single().Body));
    }

    [Fact]
    public async Task AMemberRemovedFromTheAllowlistGetsNothing()
    {
        using var home = await StartAsync(OwnerPhone, SecondPhone);
        await AddAsync(home.Database, OwnerKey, true, [("Wspólne", Tomorrow)]);
        home.App.Services.GetRequiredService<IConfiguration>()["Authentication:AllowedEmails"] = IntakeHost.AllowedEmail;

        await home.PollAtAsync(SixPm);

        Assert.Equal(OwnerPhone, Assert.Single(home.Push.Received).Endpoint);
        Assert.Equal(OwnerKey, Assert.Single(await ClaimsAsync(home.Database)).AccountKey);
    }

    [Theory]
    [InlineData("Push:PublicKey")]
    [InlineData("Push:PrivateKey")]
    [InlineData("Push:Subject")]
    public async Task WithoutCompletePushSettingsNothingIsSentOrClaimedAndTheAppKeepsServing(string missing)
    {
        using var home = await StartAsync(SecondPhone);
        await AddAsync(home.Database, SecondKey, false, [("Dentysta Oli", Tomorrow)]);
        home.Stop();

        using var unset = Resume(home, SixPm, new() { [missing] = null });
        using var browser = new AuthTests.Browser(unset.App);
        Assert.Equal("OK", await browser.ReadAsync("/health"));
        // The job never waits for its next check here, so give a wrongly sent digest time to arrive.
        await Task.Delay(TimeSpan.FromMilliseconds(500), Ct);

        Assert.Empty(unset.Push.Received);
        Assert.Empty(await ClaimsAsync(home.Database));
    }

    [Fact]
    public async Task AnExpiredBrowserIsRemovedAndAFailedOneNeitherStopsTheOthersNorIsRetried()
    {
        using var home = await StartAsync(OwnerPhone, SecondPhone, SecondLaptop);
        await AddAsync(home.Database, OwnerKey, true, [("Wspólne", Tomorrow)]);
        home.Push.Answers[SecondPhone] = HttpStatusCode.Gone;
        home.Push.Answers[OwnerPhone] = HttpStatusCode.InternalServerError;

        await home.PollAtAsync(SixPm);
        await home.PollAtAsync(SixPm.AddMinutes(1));

        Assert.Equal([SecondPhone, SecondLaptop, OwnerPhone], home.Push.Sorted.Select(sent => sent.Endpoint));
        await PushRequestAsync(home.Second, SecondPhone, "status", """{"registered":false}""");
        await PushRequestAsync(home.Second, SecondLaptop, "status", """{"registered":true,"reminders":true}""");
        await PushRequestAsync(home.Owner, OwnerPhone, "status", """{"registered":true,"reminders":true}""");
    }

    private Task<RunningHome> StartAsync(params string[] endpoints) => StartAsync(Noon, endpoints);

    /// <summary>Starts the app with both members signed in and the given browsers registered through the app.</summary>
    private async Task<RunningHome> StartAsync(DateTimeOffset now, params string[] endpoints)
    {
        var home = new RunningHome(postgres.NewDatabase(), SharedEventAlertTests.PushSettings(), new PushProviders(), now);
        await SharedEventAlertTests.SignInBothAsync(home.Google, home.Owner, home.Second);
        foreach (var endpoint in endpoints)
        {
            var fields = home.Push.NewBrowser(endpoint);
            fields["operation"] = "enable";
            using var response = await PostAsync(endpoint == OwnerPhone ? home.Owner : home.Second, "/push/subscriptions", fields: fields);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
        return home;
    }

    /// <summary>Another app on the same database, with the same browsers.</summary>
    private static RunningHome Resume(RunningHome earlier, DateTimeOffset now, Dictionary<string, string?>? changes = null)
    {
        var settings = new Dictionary<string, string?>(earlier.Settings);
        foreach (var (name, value) in changes ?? [])
        {
            settings[name] = value;
        }
        return new(earlier.Database, settings, new PushProviders(earlier.Push), now);
    }

    private static async Task PushRequestAsync(AuthTests.Browser browser, string endpoint, string operation, string expected)
    {
        using var response = await PostAsync(browser, "/push/subscriptions",
            fields: new() { ["endpoint"] = endpoint, ["operation"] = operation, ["reminders"] = "false" });
        Assert.Equal(expected, await response.Content.ReadAsStringAsync(Ct));
    }

    private static HouseholdDbContext Open(string database) =>
        new(new DbContextOptionsBuilder<HouseholdDbContext>().UseNpgsql(database).Options);

    private static async Task<ReminderClaim[]> ClaimsAsync(string database)
    {
        await using var store = Open(database);
        return await store.ReminderClaims.AsNoTracking().ToArrayAsync(Ct);
    }

    internal static async Task<Guid> AddAsync(string database, string owner, bool shared, (string Title, DateOnly Date)[] events,
        (string Title, DateOnly Date)[]? payments = null, DateTimeOffset? intakeAt = null, DateOnly? lastDay = null)
    {
        await using var store = Open(database);
        var item = new StoredSource
        {
            Id = Guid.NewGuid(),
            Note = "Wymyślona notatka",
            IntakeAt = intakeAt ?? Noon.AddDays(-1),
            OwnerKey = owner,
            IsShared = shared,
            SharedEventAlertClaimedAt = shared ? Noon : null,
        };
        store.Sources.Add(item);
        store.Events.AddRange(events.Select(row => new CalendarEvent(Guid.NewGuid(), item.Id, row.Title, row.Date, null, null) { EndDate = lastDay }));
        store.Payments.AddRange((payments ?? []).Select(row => new Payment(Guid.NewGuid(), item.Id, row.Title, row.Date, null, null, null, "Nie podano kwoty.")));
        await store.SaveChangesAsync(Ct);
        return item.Id;
    }

    private sealed class RunningHome : IDisposable
    {
        private readonly ReminderClock _clock;

        public RunningHome(string database, Dictionary<string, string?> settings, PushProviders push, DateTimeOffset now)
        {
            (Database, Settings, Push, _clock) = (database, settings, push, new ReminderClock { Now = now });
            App = CreateHost(database, Google, services =>
            {
                services.AddSingleton<TimeProvider>(_clock);
                services.AddHttpClient(SharedEventAlertTests.PushClient).ConfigurePrimaryHttpMessageHandler(() => push);
            }, settings);
            Owner = new(App);
            Second = new(App);
            _ = App.Services;
        }

        public string Database { get; }
        public Dictionary<string, string?> Settings { get; }
        public PushProviders Push { get; }
        public AuthTests.FakeGoogle Google { get; } = new();
        public IntakeHost App { get; }
        public AuthTests.Browser Owner { get; }
        public AuthTests.Browser Second { get; }

        public Task PollAsync() => _clock.WaitForPollsAsync();

        public Task PollAtAsync(DateTimeOffset now)
        {
            _clock.Now = now;
            return PollAsync();
        }

        public void Stop() => App.Dispose();

        public void Dispose()
        {
            Owner.Dispose();
            Second.Dispose();
            App.Dispose();
            Push.Dispose();
        }
    }

    /// <summary>A clock the test moves. The job's one-minute wait is shortened and counted.</summary>
    internal sealed class ReminderClock : TimeProvider
    {
        private int _waits;
        private long _now;

        public DateTimeOffset Now
        {
            get => new(Volatile.Read(ref _now), TimeSpan.Zero);
            set => Volatile.Write(ref _now, value.UtcTicks);
        }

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
            var limit = Stopwatch.StartNew();
            while (Volatile.Read(ref _waits) < seen + 2)
            {
                Assert.True(limit.Elapsed < TimeSpan.FromSeconds(30), "The reminder job did not check in time.");
                await Task.Delay(10, Ct);
            }
        }
    }

    internal sealed record Notification(string Endpoint, string? Title, string? Body, string? ItemUrl);

    /// <summary>Stands in for the push providers and the browsers behind them: it decrypts each message with the browser's own key.</summary>
    private sealed class PushProviders(PushProviders? earlier = null) : HttpMessageHandler
    {
        private readonly ConcurrentDictionary<string, (ECParameters Key, byte[] Auth)> _browsers = earlier?._browsers ?? [];

        public ConcurrentQueue<Notification> Received { get; } = [];
        public ConcurrentQueue<int> TimesToLive { get; } = [];
        public ConcurrentDictionary<string, HttpStatusCode> Answers { get; } = [];
        public Notification[] Sorted => [.. Received.OrderBy(sent => sent.Endpoint, StringComparer.Ordinal)];

        public Dictionary<string, string> NewBrowser(string endpoint)
        {
            using var key = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
            var auth = RandomNumberGenerator.GetBytes(16);
            _browsers[endpoint] = (key.ExportParameters(true), auth);
            return new()
            {
                ["endpoint"] = endpoint,
                ["p256dh"] = WebEncoders.Base64UrlEncode(Point(key.ExportParameters(false))),
                ["auth"] = WebEncoders.Base64UrlEncode(auth),
            };
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var endpoint = (request.RequestUri ?? throw new InvalidOperationException()).AbsoluteUri;
            var body = await (request.Content ?? throw new InvalidOperationException()).ReadAsByteArrayAsync(cancellationToken);
            using var payload = JsonDocument.Parse(Decrypt(body, _browsers[endpoint]));
            Received.Enqueue(new(endpoint, payload.RootElement.GetProperty("title").GetString(),
                payload.RootElement.GetProperty("body").GetString(), payload.RootElement.GetProperty("itemUrl").GetString()));
            TimesToLive.Enqueue(int.Parse(request.Headers.GetValues("TTL").Single(), CultureInfo.InvariantCulture));
            return new(Answers.GetValueOrDefault(endpoint, HttpStatusCode.Created));
        }

        // RFC 8291 and RFC 8188, one record: salt (16), record size (4), key length (1), the sender's point (65), ciphertext.
        private static string Decrypt(byte[] body, (ECParameters Key, byte[] Auth) browser)
        {
            var salt = body[..16];
            var sender = body[21..86];
            using var own = ECDiffieHellman.Create(browser.Key);
            using var other = ECDiffieHellman.Create(new ECParameters
            {
                Curve = ECCurve.NamedCurves.nistP256,
                Q = new() { X = sender[1..33], Y = sender[33..] },
            });
            var secret = own.DeriveRawSecretAgreement(other.PublicKey);
            var input = HKDF.DeriveKey(HashAlgorithmName.SHA256, secret, 32, browser.Auth, [.. "WebPush: info\0"u8, .. Point(browser.Key), .. sender]);
            var key = HKDF.DeriveKey(HashAlgorithmName.SHA256, input, 16, salt, [.. "Content-Encoding: aes128gcm\0"u8]);
            var nonce = HKDF.DeriveKey(HashAlgorithmName.SHA256, input, 12, salt, [.. "Content-Encoding: nonce\0"u8]);
            var text = new byte[body.Length - 86 - 16];
            using var cipher = new AesGcm(key, 16);
            cipher.Decrypt(nonce, body.AsSpan(86, text.Length), body.AsSpan(86 + text.Length), text);
            // A delimiter byte and padding follow the text.
            return Encoding.UTF8.GetString(text.AsSpan(0, Array.LastIndexOf(text, (byte)2)));
        }

        private static byte[] Point(ECParameters key) => [4, .. key.Q.X ?? [], .. key.Q.Y ?? []];
    }
}
