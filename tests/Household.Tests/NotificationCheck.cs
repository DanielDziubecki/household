using System.Text.Json;
using Household.Web.Data;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using Xunit;

namespace Household.Tests;

/// <summary>
/// The part of <see cref="HomeBrowserCheck"/> for the install metadata, the bell with its panel and the worker.
/// The permission and the Push API are stand-ins, so no push provider is contacted; the server is the real one.
/// </summary>
internal static class NotificationCheck
{
    private const string PermissionAsked = "() => Number(localStorage.getItem('fake-prompts') ?? 0)";
    private const string BrowserSubscribed = "() => localStorage.getItem('fake-subscription') !== null";

    // Kept in local storage, like the browser's own permission and subscription, so they outlive a document.
    private const string FakePush = """
        (() => {
            const store = localStorage;
            const encode = bytes => btoa(String.fromCharCode(...bytes)).replaceAll('+', '-').replaceAll('/', '_').replaceAll('=', '');
            const current = () => {
                const endpoint = store.getItem('fake-subscription');
                return endpoint && {
                    toJSON: () => ({ endpoint, keys: { p256dh: encode([4, ...Array(64).fill(7)]), auth: encode(Array(16).fill(5)) } }),
                    unsubscribe: async () => { store.removeItem('fake-subscription'); return true; },
                };
            };
            const registration = { pushManager: {
                getSubscription: async () => current(),
                subscribe: async options => {
                    if (!options.userVisibleOnly || options.applicationServerKey.length !== 65) throw new Error('Unexpected options');
                    if (!current()) store.setItem('fake-subscription', `https://push.example.test/${crypto.randomUUID()}`);
                    return current();
                },
            } };
            Object.defineProperty(navigator, 'serviceWorker', { value: {
                getRegistration: async () => store.getItem('fake-worker') ? registration : undefined,
                register: async url => { store.setItem('fake-worker', url); return registration; },
                ready: Promise.resolve(registration),
            } });
            window.PushManager = class {};
            window.Notification = class {
                static get permission() { return store.getItem('fake-permission') ?? 'default'; }
                static async requestPermission() {
                    store.setItem('fake-prompts', Number(store.getItem('fake-prompts') ?? 0) + 1);
                    store.setItem('fake-permission', store.getItem('fake-answer') ?? 'granted');
                    return this.permission;
                }
            };
        })();
        """;

    public static async Task RunAsync(IBrowser browser, TimeProvider clock)
    {
        await using var database = new PostgresFixture();
        await database.InitializeAsync();
        var key = Enumerable.Repeat((byte)9, 65).ToArray();
        key[0] = 4;
        await using (var host = BrowserReviewHost.Create(database.ConnectionString, SourceStatus.Succeeded, clock,
            settings: new Dictionary<string, string?> { ["Push:PublicKey"] = WebEncoders.Base64UrlEncode(key) }))
        {
            using var client = host.CreateClient();
            var home = Assert.IsType<Uri>(client.BaseAddress);
            var item = Guid.NewGuid();
            using (var scope = host.Services.CreateScope())
            {
                var store = IntakeHost.OpenDatabaseAsInventedAccount(scope.ServiceProvider);
                await using (store)
                {
                    store.Sources.Add(new StoredSource { Id = item, Note = "Wymyślona notatka", IntakeAt = clock.GetUtcNow() });
                    await store.SaveChangesAsync();
                }
            }
            foreach (var (width, height) in new[] { (375, 800), (1280, 900) })
            {
                await PageNavigationCheck.InNewContextAsync(browser, async page =>
                {
                    await page.SetViewportSizeAsync(width, height);
                    await CheckEnableAndDisableAsync(page, home, item, host);
                });
            }
            await PageNavigationCheck.InNewContextAsync(browser, page => CheckFailuresAsync(page, home, host));
            await PageNavigationCheck.InNewContextAsync(browser, page => CheckRemindersAsync(page, home, host));
            await PageNavigationCheck.InNewContextAsync(browser, page => CheckOtherAccountAsync(page, home, host));
            await PageNavigationCheck.InNewContextAsync(browser, page => CheckRefusalAsync(page, home));
            await PageNavigationCheck.InNewContextAsync(browser, page => CheckExplanationAsync(page, home, "unsupported", "Niedostępne", "delete window.PushManager;"));
            await PageNavigationCheck.InNewContextAsync(browser, page => CheckExplanationAsync(page, home, "install", "Potrzebna aplikacja",
                "delete window.PushManager; Object.defineProperty(navigator, 'userAgent', { value: 'Mozilla/5.0 (iPhone; CPU iPhone OS 26_0 like Mac OS X)' });"));
            // Headless Chromium does not surface a notification from CDP's deliverPushMessage here.
            // Verify the worker's visible text and click output in the browser; real delivery is a device check.
            await PageNavigationCheck.InNewContextAsync(browser, page => CheckWorkerAsync(page, home));
        }
        await using (var host = BrowserReviewHost.Create(database.ConnectionString, SourceStatus.Succeeded, clock))
        {
            using var client = host.CreateClient();
            var home = Assert.IsType<Uri>(client.BaseAddress);
            await PageNavigationCheck.InNewContextAsync(browser, page => CheckExplanationAsync(page, home, "not-configured", "Jeszcze niedostępne", ""));
            await PageNavigationCheck.InNewContextAsync(browser, page => CheckRemovalWithoutAKeyAsync(page, home, host));
        }
    }

    private static async Task CheckEnableAndDisableAsync(IPage page, Uri home, Guid item, IntakeHost host)
    {
        var itemUrl = new Uri(home, $"/items/{item}").AbsoluteUri;
        await page.AddInitScriptAsync(FakePush);
        await page.GotoAsync(itemUrl);
        var itemHeading = page.Locator("#item-title");
        var originalTitle = await itemHeading.InnerTextAsync();
        await page.EvaluateAsync(PageNavigationCheck.MarkDocument);
        var panel = page.Locator("#notifications .panel");
        var bell = page.Locator("#notifications > summary");
        await Assertions.Expect(bell).ToHaveAccessibleNameAsync("Powiadomienia: wyłączone");
        await Assertions.Expect(panel).ToBeHiddenAsync();
        await bell.PressAsync("Enter");
        await Assertions.Expect(panel).ToBeVisibleAsync();
        await ExpectStateAsync(page, "off", "Wyłączone");
        await Assertions.Expect(page.Locator("#notifications .notify-about")).ToHaveTextAsync(
            "Włącz, a damy znać o nowościach we wspólnym kalendarzu i przypomnimy dzień wcześniej o wydarzeniach i płatnościach. W powiadomieniu zobaczysz nazwę i datę, nigdy kwotę.");
        Assert.True(await page.EvaluateAsync<bool>(PageNavigationCheck.IsSameDocument));
        await HomeBrowserCheck.AssertDarkAsync(page);
        await Assertions.Expect(page.Locator("link[rel=manifest]")).ToHaveAttributeAsync("href", "/manifest.webmanifest");
        await Assertions.Expect(page.Locator("link[rel=apple-touch-icon]")).ToHaveAttributeAsync("href", "/household-192.png");

        Assert.Equal(0, await page.EvaluateAsync<int>(PermissionAsked));

        await Button(page, "Włącz powiadomienia").PressAsync("Enter");
        await ExpectStateAsync(page, "on", "Włączone");
        await Assertions.Expect(panel.Locator(".notify-about, .notify-scope")).ToHaveCountAsync(0);
        await Assertions.Expect(page.Locator("#action-status")).ToHaveTextAsync("Powiadomienia włączone");
        await Assertions.Expect(Button(page, "Wyłącz powiadomienia")).ToBeFocusedAsync();
        Assert.Equal(1, await page.EvaluateAsync<int>(PermissionAsked));
        Assert.Equal("google:invented-subject", Assert.Single(await RegistrationsAsync(host)).AccountKey);
        await AssertNoOverflowAsync(page);

        await PageNavigationCheck.SharedLink(page, "Dokumenty").ClickAsync();
        await Assertions.Expect(page.GetByRole(AriaRole.Heading, new() { Level = 1 })).ToHaveTextAsync("Dokumenty");
        await ExpectStateAsync(page, "on", "Włączone");
        await Assertions.Expect(panel).ToBeHiddenAsync();
        await Assertions.Expect(bell).ToHaveAccessibleNameAsync("Powiadomienia: włączone");
        Assert.True(await bell.EvaluateAsync<bool>("bell => [...bell.children].every(part => part.matches('svg, .vh'))"));
        await page.GoBackAsync();
        // Back updates the URL before the item replaces Dokumenty, whose bell can also say "on".
        await Assertions.Expect(page).ToHaveURLAsync(itemUrl);
        await Assertions.Expect(itemHeading).ToHaveTextAsync(originalTitle);
        await Assertions.Expect(itemHeading).ToBeVisibleAsync();
        await ExpectStateAsync(page, "on", "Włączone");
        await bell.PressAsync("Enter");
        Assert.True(await page.EvaluateAsync<bool>(PageNavigationCheck.IsSameDocument));

        await Assertions.Expect(panel).ToBeVisibleAsync();
        var disable = Button(page, "Wyłącz powiadomienia");
        await Assertions.Expect(disable).ToBeVisibleAsync();
        await Assertions.Expect(disable).ToBeEnabledAsync();
        await Assertions.Expect(disable).Not.ToHaveAttributeAsync("aria-busy", "true");
        await disable.PressAsync("Enter");
        await ExpectStateAsync(page, "off", "Wyłączone");
        await Assertions.Expect(itemHeading).ToHaveTextAsync(originalTitle);
        await Assertions.Expect(page.Locator("#action-status[role=status]")).ToHaveTextAsync("Powiadomienia wyłączone");
        await Assertions.Expect(Button(page, "Włącz powiadomienia")).ToBeFocusedAsync();
        Assert.False(await page.EvaluateAsync<bool>(BrowserSubscribed));
        Assert.Empty(await RegistrationsAsync(host));
        Assert.Equal("granted", await page.EvaluateAsync<string>("Notification.permission"));
        Assert.True(await page.EvaluateAsync<bool>(PageNavigationCheck.IsSameDocument));
        await page.ReloadAsync();
        await ExpectStateAsync(page, "off", "Wyłączone");
        Assert.Equal(1, await page.EvaluateAsync<int>(PermissionAsked));
    }

    private static async Task CheckFailuresAsync(IPage page, Uri home, IntakeHost host)
    {
        const string pattern = "**/push/subscriptions";
        Func<IRoute, Task> fail = route => route.FulfillAsync(new() { Status = 500 });
        var problem = page.Locator("#notifications .action-problem[role=alert]");
        await page.AddInitScriptAsync(FakePush);
        await page.GotoAsync(new Uri(home, "/#notifications").AbsoluteUri);
        await page.RouteAsync(pattern, fail);

        await Button(page, "Włącz powiadomienia").ClickAsync();
        await Assertions.Expect(problem).ToContainTextAsync("Nie udało się włączyć powiadomień");
        await ExpectStateAsync(page, "off", "Wyłączone");
        Assert.Empty(await RegistrationsAsync(host));

        await page.UnrouteAsync(pattern, fail);
        await Button(page, "Włącz powiadomienia").ClickAsync();
        await ExpectStateAsync(page, "on", "Włączone");
        await Assertions.Expect(problem).ToHaveCountAsync(0);

        await page.RouteAsync(pattern, fail);
        await Button(page, "Wyłącz powiadomienia").ClickAsync();
        await Assertions.Expect(problem).ToContainTextAsync("Nie udało się wyłączyć powiadomień");
        await ExpectStateAsync(page, "on", "Włączone");
        Assert.True(await page.EvaluateAsync<bool>(BrowserSubscribed));
        Assert.Single(await RegistrationsAsync(host));
        await AssertNoOverflowAsync(page);

        await page.ReloadAsync();
        await ExpectStateAsync(page, "unknown", "Nie sprawdzono");
        await Assertions.Expect(problem).ToContainTextAsync("Nie udało się sprawdzić powiadomień");
        await page.UnrouteAsync(pattern, fail);
        await Button(page, "Sprawdź ponownie").ClickAsync();
        await ExpectStateAsync(page, "on", "Włączone");
        await Button(page, "Wyłącz powiadomienia").ClickAsync();
        await ExpectStateAsync(page, "off", "Wyłączone");
        Assert.False(await page.EvaluateAsync<bool>(BrowserSubscribed));
        Assert.Empty(await RegistrationsAsync(host));
    }

    private static async Task CheckRemindersAsync(IPage page, Uri home, IntakeHost host)
    {
        const string pattern = "**/push/subscriptions";
        Func<IRoute, Task> fail = route => route.FulfillAsync(new() { Status = 500 });
        var reminder = page.GetByRole(AriaRole.Switch, new() { Name = "Przypomnij dzień wcześniej" });
        var problem = page.Locator("#notifications .remind .action-problem[role=alert]");
        await page.AddInitScriptAsync(FakePush);
        await page.GotoAsync(new Uri(home, "/#notifications").AbsoluteUri);
        await ExpectStateAsync(page, "off", "Wyłączone");
        await Assertions.Expect(reminder).ToHaveCountAsync(0);

        await Button(page, "Włącz powiadomienia").ClickAsync();
        await Assertions.Expect(reminder).ToBeCheckedAsync();
        // The whole row is the target: the label covers the switch, so Playwright must not wait for the switch itself.
        await page.Locator(".remind-row").ClickAsync(new() { Force = true });
        await Assertions.Expect(page.Locator("#action-status")).ToHaveTextAsync("Przypomnienia wyłączone");
        await Assertions.Expect(reminder).Not.ToBeCheckedAsync();
        Assert.False(Assert.Single(await RegistrationsAsync(host)).RemindersEnabled);
        await page.ReloadAsync();
        await ExpectStateAsync(page, "on", "Włączone");
        await Assertions.Expect(reminder).Not.ToBeCheckedAsync();

        await page.RouteAsync(pattern, fail);
        await reminder.PressAsync("Space");
        await Assertions.Expect(problem.Locator("strong")).ToHaveTextAsync("Nie udało się zmienić przypomnienia");
        await Assertions.Expect(problem.Locator("p")).ToHaveTextAsync("Przełącznik wrócił do poprzedniego ustawienia. Sprawdź połączenie z internetem i spróbuj ponownie.");
        await Assertions.Expect(reminder).Not.ToBeCheckedAsync();
        await Assertions.Expect(reminder).ToBeFocusedAsync();
        await AssertNoOverflowAsync(page);
        await page.UnrouteAsync(pattern, fail);

        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var requests = 0;
        Func<IRoute, Task> hold = async route =>
        {
            requests++;
            await release.Task;
            await route.ContinueAsync();
        };
        await page.RouteAsync(pattern, hold);
        await reminder.PressAsync("Space");
        await Assertions.Expect(reminder).ToHaveAttributeAsync("aria-busy", "true");
        await reminder.PressAsync("Space");
        await Button(page, "Wyłącz powiadomienia").ClickAsync();
        await Assertions.Expect(reminder).ToBeCheckedAsync();
        await Assertions.Expect(problem).ToHaveCountAsync(0);
        release.SetResult();
        await Assertions.Expect(page.Locator("#action-status")).ToHaveTextAsync("Przypomnienia włączone");
        Assert.Equal(1, requests);
        Assert.True(Assert.Single(await RegistrationsAsync(host)).RemindersEnabled);
        await page.UnrouteAsync(pattern, hold);

        await Button(page, "Wyłącz powiadomienia").ClickAsync();
        await ExpectStateAsync(page, "off", "Wyłączone");
        await Assertions.Expect(reminder).ToHaveCountAsync(0);
        Assert.Empty(await RegistrationsAsync(host));
    }

    private static async Task CheckOtherAccountAsync(IPage page, Uri home, IntakeHost host)
    {
        const string endpoint = "https://push.example.test/already-registered";
        await using var database = OpenDatabase(host);
        database.PushSubscriptions.Add(new PushSubscription(endpoint, "google:other-invented-subject", "invented", "invented"));
        await database.SaveChangesAsync();
        try
        {
            await page.AddInitScriptAsync(FakePush + $$"""

                localStorage.setItem('fake-worker', 'registered');
                localStorage.setItem('fake-permission', 'granted');
                localStorage.setItem('fake-subscription', '{{endpoint}}');
                """);
            await page.GotoAsync(new Uri(home, "/#notifications").AbsoluteUri);
            await ExpectStateAsync(page, "off", "Wyłączone");
            await Button(page, "Włącz powiadomienia").ClickAsync();
            var problem = page.Locator("#notifications .action-problem[role=alert]");
            await Assertions.Expect(problem.Locator("strong")).ToHaveTextAsync("W tej przeglądarce powiadomienia ma już inna osoba");
            await Assertions.Expect(problem.Locator("p")).ToHaveTextAsync("Najpierw musi się tu zalogować i wyłączyć swoje. Potem włączysz własne.");
            await ExpectStateAsync(page, "off", "Wyłączone");
            await Assertions.Expect(Button(page, "Włącz powiadomienia")).ToBeEnabledAsync();
            await AssertNoOverflowAsync(page);
        }
        finally
        {
            await database.PushSubscriptions.Where(row => row.Endpoint == endpoint).ExecuteDeleteAsync();
        }
    }

    private static async Task CheckRefusalAsync(IPage page, Uri home)
    {
        await page.AddInitScriptAsync(FakePush);
        await page.GotoAsync(new Uri(home, "/#notifications").AbsoluteUri);
        await page.EvaluateAsync("localStorage.setItem('fake-answer', 'denied')");
        await Button(page, "Włącz powiadomienia").PressAsync("Enter");
        await ExpectStateAsync(page, "blocked", "Zablokowane");
        await Assertions.Expect(page.Locator("#notifications .notify-state")).ToBeFocusedAsync();
        await Assertions.Expect(page.Locator("#notifications button")).ToBeHiddenAsync();
        Assert.False(await page.EvaluateAsync<bool>(BrowserSubscribed));

        await page.ReloadAsync();
        await ExpectStateAsync(page, "blocked", "Zablokowane");
        Assert.Equal(1, await page.EvaluateAsync<int>(PermissionAsked));

        await page.EvaluateAsync("""
            () => { localStorage.setItem('fake-permission', 'granted'); document.dispatchEvent(new Event('visibilitychange')); }
            """);
        await ExpectStateAsync(page, "off", "Wyłączone");
    }

    private static async Task CheckExplanationAsync(IPage page, Uri home, string state, string heading, string change)
    {
        await page.AddInitScriptAsync(FakePush + change);
        await page.GotoAsync(new Uri(home, "/#notifications").AbsoluteUri);
        await ExpectStateAsync(page, state, heading);
        await Assertions.Expect(page.Locator("#notifications button")).ToBeHiddenAsync();
        await Assertions.Expect(page.Locator("#notifications .steps li")).ToHaveCountAsync(state == "install" ? 3 : 0);
        Assert.Equal(0, await page.EvaluateAsync<int>(PermissionAsked));
        Assert.False(await page.EvaluateAsync<bool>(BrowserSubscribed));
        await AssertNoOverflowAsync(page);
    }

    private static async Task CheckRemovalWithoutAKeyAsync(IPage page, Uri home, IntakeHost host)
    {
        const string endpoint = "https://push.example.test/registered-earlier";
        await using (var database = OpenDatabase(host))
        {
            database.PushSubscriptions.Add(new PushSubscription(endpoint, "google:invented-subject", "invented", "invented"));
            await database.SaveChangesAsync();
        }
        await page.AddInitScriptAsync(FakePush);
        await page.GotoAsync(new Uri(home, "/#notifications").AbsoluteUri);
        await page.EvaluateAsync("""
            endpoint => {
                localStorage.setItem('fake-worker', 'registered');
                localStorage.setItem('fake-permission', 'granted');
                localStorage.setItem('fake-subscription', endpoint);
            }
            """, endpoint);
        await page.ReloadAsync();
        await ExpectStateAsync(page, "on", "Włączone");
        await Button(page, "Wyłącz powiadomienia").ClickAsync();
        await ExpectStateAsync(page, "not-configured", "Jeszcze niedostępne");
        Assert.Empty(await RegistrationsAsync(host));
    }

    private static async Task CheckWorkerAsync(IPage page, Uri home)
    {
        await page.GotoAsync(home.AbsoluteUri);
        // The real browser accepts the file as a worker for the whole app.
        Assert.Equal(home.AbsoluteUri, await page.EvaluateAsync<string>("""
            async () => {
                await navigator.serviceWorker.register('/notification-worker.js');
                return (await navigator.serviceWorker.ready).scope;
            }
            """));

        const string id = "0b0e7a52-3c5e-4d0c-9a55-0f1f4f6f2a11";
        var item = new Uri(home, $"/items/{id}").AbsoluteUri;
        var alert = JsonSerializer.Serialize(new { itemUrl = $"/items/{id}", title = "Dentysta Oli", body = "19 stycznia 2027" });
        var digest = JsonSerializer.Serialize(new { itemUrl = "/", title = "Dentysta Oli", body = "19 stycznia 2027 · jeszcze 2 tego dnia" });
        foreach (var (payload, opened) in new (string?, string?)[]
        {
            (alert, item),
            (JsonSerializer.Serialize(new { itemUrl = $"/items/{id}", title = "Tajna wizyta" }), item),
            (JsonSerializer.Serialize(new { itemUrl = item }), item),
            (JsonSerializer.Serialize(new { itemUrl = $"https://elsewhere.example.test/items/{id}" }), null),
            (JsonSerializer.Serialize(new { itemUrl = $"//elsewhere.example.test/items/{id}" }), null),
            (JsonSerializer.Serialize(new { itemUrl = "http://[" }), null),
            (JsonSerializer.Serialize(new { itemUrl = "javascript:alert(1)" }), null),
            (JsonSerializer.Serialize(new { itemUrl = $"/items/{id}/delete" }), null),
            (JsonSerializer.Serialize(new { itemUrl = "/items/not-a-guid" }), null),
            (digest, home.AbsoluteUri),
            (JsonSerializer.Serialize(new { itemUrl = "https://elsewhere.example.test/" }), null),
            (JsonSerializer.Serialize(new { itemUrl = "//elsewhere.example.test/" }), null),
            (JsonSerializer.Serialize(new { itemUrl = "/items" }), null),
            (JsonSerializer.Serialize(new { itemUrl = "" }), null),
            ("not json", null),
            (null, null),
        })
        {
            var result = await page.EvaluateAsync<JsonElement>("""
                async payload => {
                    const code = await (await fetch('/notification-worker.js')).text();
                    const handlers = {};
                    const shown = [];
                    const opened = [];
                    let work;
                    let closed = false;
                    const waitUntil = promise => { work = promise; };
                    new Function('self', code)({
                        location,
                        addEventListener: (name, handler) => { handlers[name] = handler; },
                        registration: { showNotification: async (title, options) => { shown.push({ title, ...options }); } },
                        clients: { openWindow: async url => { opened.push(url); } },
                    });
                    handlers.push({ data: payload === null ? null : { json: () => JSON.parse(payload) }, waitUntil });
                    await work;
                    handlers.notificationclick({ notification: { data: shown[0].data, close() { closed = true; } }, waitUntil });
                    await work;
                    return { count: shown.length, text: `${shown[0].title}|${shown[0].body}`, opened, closed, all: JSON.stringify(shown) };
                }
                """, payload);
            Assert.Equal(1, result.GetProperty("count").GetInt32());
            Assert.True(result.GetProperty("closed").GetBoolean());
            Assert.Equal(payload == alert ? "Dentysta Oli|19 stycznia 2027"
                : payload == digest ? "Dentysta Oli|19 stycznia 2027 · jeszcze 2 tego dnia" : "Nowość we wspólnym kalendarzu|Otwórz Household, aby zobaczyć szczegóły.",
                result.GetProperty("text").GetString());
            Assert.DoesNotContain("Tajna", result.GetProperty("all").GetString(), StringComparison.Ordinal);
            Assert.Equal(opened is null ? [] : [opened], result.GetProperty("opened").EnumerateArray().Select(url => url.GetString()));
        }
    }

    private static ILocator Button(IPage page, string name) => page.Locator("#notifications").GetByRole(AriaRole.Button, new() { Name = name });

    private static async Task ExpectStateAsync(IPage page, string state, string heading)
    {
        await Assertions.Expect(page.Locator("#notifications")).ToHaveAttributeAsync("data-state", state);
        await Assertions.Expect(page.Locator("#notifications .notify-state")).ToHaveTextAsync(heading);
    }

    private static HouseholdDbContext OpenDatabase(IntakeHost host) => new(new DbContextOptionsBuilder<HouseholdDbContext>()
        .UseNpgsql(host.Services.GetRequiredService<IConfiguration>().GetConnectionString("Household")).Options);

    private static async Task<List<PushSubscription>> RegistrationsAsync(IntakeHost host)
    {
        await using var database = OpenDatabase(host);
        return await database.PushSubscriptions.AsNoTracking().ToListAsync();
    }

    private static async Task AssertNoOverflowAsync(IPage page) =>
        Assert.True(await page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= innerWidth"));
}
