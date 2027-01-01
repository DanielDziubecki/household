using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Household.Web.Data;
using Household.Web.Extraction;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Npgsql;
using Xunit;
using static Household.Tests.OwnerPrivacyTests;

namespace Household.Tests;

public sealed class SharedEventAlertTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    internal const string PushClient = "SharedEventPush";
    internal const string RecipientPhone = "https://fcm.googleapis.com/push/invented-phone";
    internal const string RecipientLaptop = "https://updates.push.services.mozilla.com/wpush/invented-laptop";
    internal const string OwnerPhone = "https://web.push.apple.com/push/invented-owner";

    [Fact]
    public async Task SharingSendsOncePerRecipientBrowserOnlyAfterTheItemIsVisible()
    {
        using var push = new PushTransport();
        var google = new AuthTests.FakeGoogle();
        using var app = Host(postgres.NewDatabase(), google, push);
        using var owner = new AuthTests.Browser(app);
        using var recipient = new AuthTests.Browser(app);
        await SignInBothAsync(google, owner, recipient);
        await RegisterAsync(owner, OwnerPhone);
        await RegisterAsync(recipient, RecipientPhone);
        await RegisterAsync(recipient, RecipientLaptop);
        var item = await SaveAsync(owner, "Aster typed");
        Assert.Empty(push.Requests);
        push.Answer = async (_, _) =>
        {
            using var observer = new AuthTests.Browser(app) { Session = recipient.Session ?? throw new InvalidOperationException() };
            var detail = await observer.ReadAsync($"/items/{item:D}");
            // Checked again outside the transport so a swallowed error cannot make this test pass.
            if (detail.Contains("Aster typed event", StringComparison.Ordinal))
            {
                push.VisibleAtDelivery.Enqueue(true);
            }
            return new(HttpStatusCode.Created);
        };

        await SetSharedAsync(owner, item, true);

        Assert.Equal([RecipientPhone, RecipientLaptop], push.Requests.Order(StringComparer.Ordinal));
        Assert.Equal([true, true], push.VisibleAtDelivery);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DatingAnUndatedSharedEventAlertsOnlyTheOtherAccount(bool ownerEdits)
    {
        using var push = new PushTransport();
        var google = new AuthTests.FakeGoogle();
        using var app = Host(postgres.NewDatabase(), google, push);
        using var owner = new AuthTests.Browser(app);
        using var recipient = new AuthTests.Browser(app);
        await SignInBothAsync(google, owner, recipient);
        await RegisterAsync(owner, OwnerPhone);
        await RegisterAsync(recipient, RecipientPhone);
        var item = await SaveAsync(owner, "Notatka bez daty");
        await ChangeEventAsync(owner, item, new() { ["event-1-id"] = "", ["event-1-name"] = "Kurs ceramiki", ["event-1-date"] = "", ["event-1-time"] = "", ["event-1-end-date"] = "" });
        await SetSharedAsync(owner, item, true);
        await ChangeEventAsync(owner, item, new() { ["event-1-name"] = "Kurs rysunku" });
        Assert.Empty(push.Requests);

        await ChangeEventAsync(ownerEdits ? owner : recipient, item, new() { ["event-1-date"] = "19.01.2027" });

        Assert.Equal([ownerEdits ? RecipientPhone : OwnerPhone], push.Requests);
    }

    [Fact]
    public async Task AnEventSavedByAReadingAfterTheItemWasSharedAlertsTheOtherAccount()
    {
        using var push = new PushTransport();
        var reader = new WaitingExtractor();
        var google = new AuthTests.FakeGoogle();
        using var app = Host(postgres.NewDatabase(), google, push, services => services.AddSingleton<IEventExtractor>(reader));
        using var writer = new AuthTests.Browser(app);
        using var recipient = new AuthTests.Browser(app);
        await SignInBothAsync(google, writer, recipient);
        await RegisterAsync(writer, OwnerPhone);
        await RegisterAsync(recipient, RecipientPhone);
        using var owner = new AuthTests.Browser(app) { Session = writer.Session ?? throw new InvalidOperationException() };
        using var input = HomeClient.IntakeRequest(await writer.ReadAsync("/add"), "Odczytaj wymyśloną wizytę", null, enhanced: false);
        var reading = writer.SendAsync(input);
        try
        {
            await reader.Gate.Started.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
            var item = Assert.Single(Regex.Matches(await owner.ReadAsync("/items"), "href=\"/items/([0-9a-f-]{36})\"", RegexOptions.None, TimeSpan.FromSeconds(1)));
            await SetSharedAsync(owner, Guid.Parse(item.Groups[1].Value), true);
            Assert.Empty(push.Requests);
        }
        finally
        {
            reader.Gate.Release.TrySetResult();
            using var saved = await reading;
            Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        }
        Assert.Equal([RecipientPhone], push.Requests);
    }

    [Fact]
    public async Task EditingAPrivateDatedItemIsSilentButSharingCanStillAlert()
    {
        using var push = new PushTransport();
        var google = new AuthTests.FakeGoogle();
        using var app = Host(postgres.NewDatabase(), google, push);
        using var owner = new AuthTests.Browser(app);
        using var recipient = new AuthTests.Browser(app);
        await SignInBothAsync(google, owner, recipient);
        await RegisterAsync(recipient, RecipientPhone);
        var item = await SaveAsync(owner, "Aster typed");
        await ChangeEventAsync(owner, item, new() { ["event-1-date"] = "19.01.2027" });
        Assert.Empty(push.Requests);

        await SetSharedAsync(owner, item, true);

        Assert.Equal([RecipientPhone], push.Requests);
    }

    [Fact]
    public async Task RepeatedSharesEditsRemovingEventsAndResharingNeverSendAgain()
    {
        using var push = new PushTransport();
        var google = new AuthTests.FakeGoogle();
        using var app = Host(postgres.NewDatabase(), google, push);
        using var owner = new AuthTests.Browser(app);
        using var recipient = new AuthTests.Browser(app);
        await SignInBothAsync(google, owner, recipient);
        await RegisterAsync(owner, OwnerPhone);
        await RegisterAsync(recipient, RecipientPhone);
        var item = await SaveAsync(owner, "Aster typed");
        await SetSharedAsync(owner, item, true);

        await SetSharedAsync(owner, item, true);
        await ChangeEventAsync(recipient, item, new() { ["event-1-date"] = "19.01.2027" });
        var eventId = Assert.Single(Regex.Matches(await owner.ReadAsync($"/items/{item:D}"), "id=\"event-([0-9a-f-]{36})\"", RegexOptions.None, TimeSpan.FromSeconds(1))).Groups[1].Value;
        await ChangeEventAsync(owner, item, new() { ["event-1-remove"] = eventId }, omit: ["event-1-id"]);
        await SetSharedAsync(owner, item, false);
        await SetSharedAsync(owner, item, true);
        await ChangeEventAsync(recipient, item, new() { ["event-1-id"] = "", ["event-1-name"] = "Nowe zajęcia", ["event-1-date"] = "22.01.2027", ["event-1-time"] = "", ["event-1-end-date"] = "" });

        Assert.Equal([RecipientPhone], push.Requests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConcurrentSharesOrShareAndFirstDateSendExactlyOncePerBrowser(bool editAtTheSameTime)
    {
        using var push = new PushTransport();
        var google = new AuthTests.FakeGoogle();
        using var app = Host(postgres.NewDatabase(), google, push);
        using var owner = new AuthTests.Browser(app);
        using var recipient = new AuthTests.Browser(app);
        await SignInBothAsync(google, owner, recipient);
        await RegisterAsync(recipient, RecipientPhone);
        await RegisterAsync(recipient, RecipientLaptop);
        using var secondTab = new AuthTests.Browser(app) { Session = owner.Session ?? throw new InvalidOperationException() };
        var token = HomeClient.IntakeToken(await owner.ReadAsync("/"));
        var secondToken = HomeClient.IntakeToken(await secondTab.ReadAsync("/"));

        for (var attempt = 0; attempt < 4; attempt++)
        {
            var item = await SaveAsync(owner, editAtTheSameTime ? "Bez daty" : "Aster typed");
            var share = $"/items/{item:D}?handler=Share";
            var edit = $"/items/{item:D}/edit";
            using var secondRequest = editAtTheSameTime
                ? HomeClient.CorrectionRequest(edit, await secondTab.ReadAsync(edit), new()
                {
                    ["event-1-id"] = "",
                    ["event-1-name"] = "Pierwsza data",
                    ["event-1-date"] = "19.01.2027",
                    ["event-1-time"] = "",
                    ["event-1-end-date"] = "",
                })
                : new HttpRequestMessage(HttpMethod.Post, share)
                {
                    Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["shared"] = "true", ["__RequestVerificationToken"] = secondToken }),
                };
            var before = push.Requests.Count;

            var first = owner.PostAsync(share, new() { ["shared"] = "true", ["__RequestVerificationToken"] = token });
            var second = secondTab.SendAsync(secondRequest);
            await Task.WhenAll(first, second);
            using var shared = await first;
            using var concurrent = await second;

            Assert.Equal($"/items/{item:D}#sharing", shared.Headers.Location?.OriginalString);
            Assert.Equal($"/items/{item:D}" + (editAtTheSameTime ? "" : "#sharing"), concurrent.Headers.Location?.OriginalString);
            Assert.Equal([RecipientPhone, RecipientLaptop], push.Requests.Skip(before).Order(StringComparer.Ordinal));
        }
    }

    [Fact]
    public async Task OptedOutBrowsersAndAccountsRemovedFromTheAllowlistGetNothing()
    {
        using var push = new PushTransport();
        var google = new AuthTests.FakeGoogle();
        using var app = Host(postgres.NewDatabase(), google, push);
        using var owner = new AuthTests.Browser(app);
        using var recipient = new AuthTests.Browser(app);
        await SignInBothAsync(google, owner, recipient);
        await RegisterAsync(recipient, RecipientPhone);
        await RegisterAsync(recipient, RecipientLaptop);
        Assert.False(await RegistrationAsync(recipient, RecipientPhone, "disable"));
        var first = await SaveAsync(owner, "Aster typed");
        await SetSharedAsync(owner, first, true);
        Assert.Equal([RecipientLaptop], push.Requests);

        app.Services.GetRequiredService<IConfiguration>()["Authentication:AllowedEmails"] = IntakeHost.AllowedEmail;
        var second = await SaveAsync(owner, "Aster typed");
        await SetSharedAsync(owner, second, true);
        Assert.Equal([RecipientLaptop], push.Requests);
    }

    [Fact]
    public async Task AnExistingOptInBecomesEligibleAfterItsOwnSignedInBrowserChecksStatus()
    {
        using var push = new PushTransport();
        var google = new AuthTests.FakeGoogle();
        using var app = Host(postgres.NewDatabase(), google, push);
        using var owner = new AuthTests.Browser(app);
        using var recipient = new AuthTests.Browser(app);
        await SignInBothAsync(google, owner, recipient);
        // A pre-upgrade registration has keys and an account subject, but no verified email.
        using (var scope = app.Services.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<HouseholdDbContext>();
            var fields = SubscriptionFields(RecipientPhone);
            store.PushSubscriptions.Add(new(RecipientPhone, $"google:{SecondSubject}", fields["p256dh"], fields["auth"]));
            await store.SaveChangesAsync(Ct);
        }
        var first = await SaveAsync(owner, "Aster typed");
        Assert.False(await RegistrationAsync(owner, RecipientPhone));
        await SetSharedAsync(owner, first, true);
        Assert.Empty(push.Requests);

        Assert.True(await RegistrationAsync(recipient, RecipientPhone));
        var second = await SaveAsync(owner, "Aster typed");
        await SetSharedAsync(owner, second, true);

        Assert.Equal([RecipientPhone], push.Requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, false)]
    [InlineData(HttpStatusCode.Gone, false)]
    [InlineData(HttpStatusCode.InternalServerError, true)]
    [InlineData(HttpStatusCode.TooManyRequests, true)]
    public async Task OnlyAnExpiredRegistrationIsRemovedAndTheOtherDeviceStillGetsItsAlert(HttpStatusCode failure, bool staysRegistered)
    {
        using var push = new PushTransport
        {
            Answer = (address, _) =>
            {
                var result = new HttpResponseMessage(address.AbsoluteUri == RecipientPhone ? failure : HttpStatusCode.Created);
                if (result.StatusCode == HttpStatusCode.TooManyRequests)
                {
                    result.Headers.RetryAfter = new(TimeSpan.Zero);
                }
                return Task.FromResult(result);
            },
        };
        var google = new AuthTests.FakeGoogle();
        using var app = Host(postgres.NewDatabase(), google, push);
        using var owner = new AuthTests.Browser(app);
        using var recipient = new AuthTests.Browser(app);
        await SignInBothAsync(google, owner, recipient);
        await RegisterAsync(recipient, RecipientPhone);
        await RegisterAsync(recipient, RecipientLaptop);
        var item = await SaveAsync(owner, "Aster typed");

        await SetSharedAsync(owner, item, true);

        Assert.Equal([RecipientPhone, RecipientLaptop], push.Requests.Order(StringComparer.Ordinal));
        Assert.Equal(staysRegistered, await RegistrationAsync(recipient, RecipientPhone));
        Assert.True(await RegistrationAsync(recipient, RecipientLaptop));
    }

    [Fact]
    public async Task OnlySupportedHttpsEndpointsAreContactedAndRedirectsAreNotFollowed()
    {
        using var push = new PushTransport
        {
            Answer = (address, _) => Task.FromResult(address.AbsoluteUri == RecipientPhone
                ? new HttpResponseMessage(HttpStatusCode.TemporaryRedirect) { Headers = { Location = new("https://elsewhere.example.test/") } }
                : new HttpResponseMessage(HttpStatusCode.Created)),
        };
        var google = new AuthTests.FakeGoogle();
        using var app = Host(postgres.NewDatabase(), google, push);
        using var owner = new AuthTests.Browser(app);
        using var recipient = new AuthTests.Browser(app);
        await SignInBothAsync(google, owner, recipient);
        var edge = "https://wns2-par02p.notify.windows.com/push/invented-edge";
        foreach (var endpoint in new[] { RecipientPhone, RecipientLaptop, edge, "https://web.push.apple.com/push/invented-safari",
            "https://example.test/", "https://fcm.googleapis.com.example.test/", "https://fakepush.apple.com/", "https://fcm.googleapis.com:444/" })
        {
            await RegisterAsync(recipient, endpoint);
        }
        // Previous storage versions/imports may hold values the current registration endpoint refuses.
        using (var scope = app.Services.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<HouseholdDbContext>();
            var keys = SubscriptionFields(RecipientPhone);
            store.PushSubscriptions.Add(new("http://fcm.googleapis.com/invented-http", $"google:{SecondSubject}", keys["p256dh"], keys["auth"])
            {
                VerifiedEmail = SecondEmail,
            });
            await store.SaveChangesAsync(Ct);
        }
        var item = await SaveAsync(owner, "Aster typed");

        await SetSharedAsync(owner, item, true);

        Assert.Equal([RecipientPhone, RecipientLaptop, "https://web.push.apple.com/push/invented-safari", edge], push.Requests.Order(StringComparer.Ordinal));
        Assert.True(await RegistrationAsync(recipient, RecipientPhone));
        using var actual = Host(postgres.NewDatabase(), new AuthTests.FakeGoogle());
        using var chain = Assert.IsAssignableFrom<DelegatingHandler>(actual.Services.GetRequiredService<IHttpMessageHandlerFactory>().CreateHandler(PushClient));
        var handler = (HttpMessageHandler)chain;
        while (handler is DelegatingHandler delegating && delegating.InnerHandler is { } inner)
        {
            handler = inner;
        }
        Assert.False(Assert.IsType<SocketsHttpHandler>(handler).AllowAutoRedirect);
    }

    [Fact]
    public async Task AStalledPushIsBoundedAndDoesNotUndoTheShareOrLeaveAnExpiredDeviceRegistered()
    {
        using var push = new PushTransport
        {
            Answer = async (address, cancellationToken) =>
            {
                if (address.AbsoluteUri == RecipientPhone)
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                }
                return new(HttpStatusCode.Gone);
            },
        };
        var google = new AuthTests.FakeGoogle();
        using var app = Host(postgres.NewDatabase(), google, push);
        using var owner = new AuthTests.Browser(app);
        using var recipient = new AuthTests.Browser(app);
        await SignInBothAsync(google, owner, recipient);
        await RegisterAsync(recipient, RecipientPhone);
        await RegisterAsync(recipient, RecipientLaptop);
        var item = await SaveAsync(owner, "Aster typed");
        var fields = new Dictionary<string, string> { ["shared"] = "true", ["__RequestVerificationToken"] = HomeClient.IntakeToken(await owner.ReadAsync("/")) };

        var watch = Stopwatch.StartNew();
        using var response = await owner.PostAsync($"/items/{item:D}?handler=Share", fields).WaitAsync(TimeSpan.FromSeconds(12), Ct);
        watch.Stop();

        Assert.Equal($"/items/{item:D}#sharing", response.Headers.Location?.OriginalString);
        Assert.InRange(watch.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(11)); // includes local app/database overhead
        Assert.Contains("Aster typed event", await recipient.ReadAsync($"/items/{item:D}"), StringComparison.Ordinal);
        Assert.Equal([RecipientPhone, RecipientLaptop], push.Requests.Order(StringComparer.Ordinal));
        Assert.True(await RegistrationAsync(recipient, RecipientPhone));
        Assert.False(await RegistrationAsync(recipient, RecipientLaptop));
    }

    [Fact]
    public async Task WithoutPushKeysTheAppMigratesAndSharesNormallyAndDoesNotSendRetroactively()
    {
        using var push = new PushTransport();
        var google = new AuthTests.FakeGoogle();
        var connection = postgres.NewDatabase();
        Guid item;
        using (var app = Host(connection, google, push, withKeys: false))
        {
            using var owner = new AuthTests.Browser(app);
            using var recipient = new AuthTests.Browser(app);
            Assert.Equal("OK", await owner.ReadAsync("/health"));
            await SignInBothAsync(google, owner, recipient);
            await RegisterAsync(recipient, RecipientPhone);
            item = await SaveAsync(owner, "Aster typed");
            await SetSharedAsync(owner, item, true);
            Assert.Contains("Aster typed event", await recipient.ReadAsync($"/items/{item:D}"), StringComparison.Ordinal);
            Assert.Empty(push.Requests);
        }

        using var afterRestart = new PushTransport();
        using var restarted = Host(connection, google, afterRestart);
        using var signedIn = new AuthTests.Browser(restarted);
        await SignInAsync(google, signedIn, OwnerSubject, IntakeHost.AllowedEmail);
        await SetSharedAsync(signedIn, item, true);
        Assert.Empty(afterRestart.Requests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SigningInFromAnAlertForAnUnsharedOrDeletedItemShowsOnlyTheMissingPage(bool delete)
    {
        using var push = new PushTransport();
        var google = new AuthTests.FakeGoogle();
        using var app = Host(postgres.NewDatabase(), google, push);
        using var owner = new AuthTests.Browser(app);
        using var recipient = new AuthTests.Browser(app);
        await SignInBothAsync(google, owner, recipient);
        await RegisterAsync(recipient, RecipientPhone);
        var item = await SaveAsync(owner, "Aster typed");
        var path = $"/items/{item:D}";
        await SetSharedAsync(owner, item, true);
        Assert.Equal([RecipientPhone], push.Requests);
        if (delete)
        {
            using var deleted = await PostAsync(owner, $"{path}/delete");
            Assert.Equal("/items", deleted.Headers.Location?.OriginalString);
        }
        else
        {
            await SetSharedAsync(owner, item, false);
        }

        using var signedOut = new AuthTests.Browser(app);
        using var tap = await signedOut.GetAsync(path);
        google.Answer(SecondSubject, SecondEmail, true);
        using var signedIn = await signedOut.SignInAsync(signInPath: Assert.IsType<Uri>(tap.Headers.Location).OriginalString);
        Assert.Equal(path, signedIn.Headers.Location?.OriginalString);
        using var hidden = await signedOut.GetAsync(path);
        Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
        await AssertMissingEquivalentAsync(id => signedOut.GetAsync($"/items/{id:D}"), item, Guid.NewGuid());
    }

    [Fact]
    public async Task AnItemAlreadySharedAndDatedBeforeUpgradeDoesNotAlertWhenEditedOrSharedAgain()
    {
        var database = postgres.NewDatabase();
        await using var old = new HouseholdDbContext(new DbContextOptionsBuilder<HouseholdDbContext>().UseNpgsql(database).Options);
        await old.GetService<IMigrator>().MigrateAsync("20261229151500_AddPushSubscriptions", Ct);
        Guid item;
        await using (var connection = new NpgsqlConnection(database))
        {
            await connection.OpenAsync(Ct);
            item = await MigrationCommandTests.SeedBeforeAlertsAsync(connection);
        }
        using var push = new PushTransport();
        var google = new AuthTests.FakeGoogle();
        using var app = Host(database, google, push);
        using var owner = new AuthTests.Browser(app);
        using var recipient = new AuthTests.Browser(app);
        await SignInBothAsync(google, owner, recipient);
        await RegisterAsync(recipient, RecipientPhone);
        Assert.Contains("Wspólne zajęcia", await recipient.ReadAsync($"/items/{item:D}"), StringComparison.Ordinal);

        await ChangeEventAsync(owner, item, new() { ["event-1-date"] = "19.01.2027" });
        await SetSharedAsync(owner, item, true);

        Assert.Empty(push.Requests);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task ChangeEventAsync(AuthTests.Browser browser, Guid item, Dictionary<string, string> changes, string[]? omit = null)
    {
        var edit = $"/items/{item:D}/edit";
        using var response = await browser.SendAsync(HomeClient.CorrectionRequest(edit, await browser.ReadAsync(edit), changes, omit));
        Assert.Equal($"/items/{item:D}", response.Headers.Location?.OriginalString);
    }

    private static async Task<bool> RegistrationAsync(AuthTests.Browser browser, string endpoint, string operation = "status")
    {
        using var response = await PostAsync(browser, "/push/subscriptions", fields: new() { ["endpoint"] = endpoint, ["operation"] = operation });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadAsStringAsync(Ct)) == "{\"registered\":true,\"reminders\":true}";
    }

    private sealed class WaitingExtractor : IEventExtractor
    {
        public BrowserReviewHost.ReadingGate Gate { get; } = new();

        public async Task<ExtractionResult> ExtractAsync(byte[] bytes, string mediaType, DateOnly intakeDay, TypeCatalog catalog, CancellationToken cancellationToken)
        {
            await Gate.HoldAsync(cancellationToken);
            return new(SourceStatus.Succeeded, new ExtractedItem("Zdrowie", null, "Dentysta Oli", null, [], [], [],
                [new("Dentysta Oli", new DateOnly(2027, 1, 19), new TimeOnly(17, 0), null)], []));
        }
    }

    internal static IntakeHost Host(string database, AuthTests.FakeGoogle google, PushTransport? transport = null,
        Action<IServiceCollection>? configure = null, bool withKeys = true) => CreateHost(database, google, services =>
        {
            if (transport is not null)
            {
                services.AddHttpClient(PushClient).ConfigurePrimaryHttpMessageHandler(() => transport);
            }
            configure?.Invoke(services);
        }, withKeys ? PushSettings() : new()
        {
            ["Push:PublicKey"] = null,
            ["Push:PrivateKey"] = null,
            ["Push:Subject"] = null,
        });

    internal static Dictionary<string, string?> PushSettings()
    {
        using var pair = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var keys = pair.ExportParameters(true);
        return new()
        {
            ["Push:PublicKey"] = WebEncoders.Base64UrlEncode([4, .. keys.Q.X ?? [], .. keys.Q.Y ?? []]),
            ["Push:PrivateKey"] = WebEncoders.Base64UrlEncode(keys.D ?? []),
            ["Push:Subject"] = "https://household.example.test",
        };
    }

    internal static async Task SignInBothAsync(AuthTests.FakeGoogle google, AuthTests.Browser owner, AuthTests.Browser recipient)
    {
        await SignInAsync(google, owner, OwnerSubject, IntakeHost.AllowedEmail);
        await SignInAsync(google, recipient, SecondSubject, SecondEmail);
    }

    internal static async Task RegisterAsync(AuthTests.Browser browser, string endpoint)
    {
        var fields = SubscriptionFields(endpoint);
        fields["operation"] = "enable";
        using var response = await PostAsync(browser, "/push/subscriptions", fields: fields);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    internal static Dictionary<string, string> SubscriptionFields(string endpoint)
    {
        using var subscriber = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var point = subscriber.ExportParameters(false).Q;
        return new()
        {
            ["endpoint"] = endpoint,
            ["p256dh"] = WebEncoders.Base64UrlEncode([4, .. point.X ?? [], .. point.Y ?? []]),
            ["auth"] = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(16)),
        };
    }

    internal static async Task SetSharedAsync(AuthTests.Browser owner, Guid item, bool shared)
    {
        using var response = await PostAsync(owner, $"/items/{item:D}?handler=Share", fields: new() { ["shared"] = shared ? "true" : "false" });
        Assert.Equal($"/items/{item:D}#sharing", response.Headers.Location?.OriginalString);
    }

    internal sealed class PushTransport : HttpMessageHandler
    {
        public ConcurrentQueue<string> Requests { get; } = [];
        public ConcurrentQueue<bool> VisibleAtDelivery { get; } = [];
        public Func<Uri, CancellationToken, Task<HttpResponseMessage>> Answer { get; set; } = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Created));

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var address = request.RequestUri ?? throw new InvalidOperationException();
            Requests.Enqueue(address.AbsoluteUri);
            return Answer(address, cancellationToken);
        }
    }
}
