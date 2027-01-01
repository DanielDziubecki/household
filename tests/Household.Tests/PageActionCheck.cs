using System.Globalization;
using Household.Web.Data;
using Household.Web.Extraction;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using Xunit;

namespace Household.Tests;

/// <summary>
/// The part of <see cref="HomeBrowserCheck"/> that saves corrections, shares an item and confirms deletions among about 300 invented items.
/// It prints a timing for each action that has none in <see cref="PageNavigationCheck"/>.
/// </summary>
internal static class PageActionCheck
{
    private const string LastOfType = "Ostatnia pozycja o zdrowiu";
    private const string Health = "Zdrowie";

    public static async Task RunAsync(IBrowser browser, TimeProvider clock)
    {
        var timings = new List<(string Path, double Milliseconds)>();
        await using var database = new PostgresFixture();
        await database.InitializeAsync();
        await using var host = BrowserReviewHost.Create(database.ConnectionString, SourceStatus.Succeeded, clock);
        using var client = host.CreateClient();
        var home = Assert.IsType<Uri>(client.BaseAddress);
        await PageNavigationCheck.SeedAsync(host, clock);
        await SeedLastOfTypeAsync(host, clock);
        var unread = await SeedUnreadAsync(host, clock);

        for (var round = 0; round < 3; round++)
        {
            await PageNavigationCheck.InNewContextAsync(browser, page => CheckCorrectionAsync(page, home, round, timings));
            await PageNavigationCheck.InNewContextAsync(browser, page => CheckDeletionFromFilteredListAsync(page, home, timings));
            await PageNavigationCheck.InNewContextAsync(browser, page => CheckRegionTimingsAsync(page, home, round, timings));
            await PageNavigationCheck.InNewContextAsync(browser, page => CheckSharingAsync(page, new Uri(home, $"/items/{unread}"), timings));
        }
        await PageNavigationCheck.InNewContextAsync(browser, page => CheckDeletingTheLastOfATypeAsync(page, home));
        await PageNavigationCheck.InNewContextAsync(browser, page => CheckDeletionWithoutAListAsync(page, home, timings));
        await PageNavigationCheck.InNewContextAsync(browser, page => CheckFailedSubmissionsAsync(page, home));
        await PageNavigationCheck.InNewContextAsync(browser, page => CheckLateRegionResponsesAsync(page, home));
        await PageNavigationCheck.InNewContextAsync(browser, page => CheckFailedSharingAsync(page, new Uri(home, $"/items/{unread}")));
        await PageNavigationCheck.InNewContextAsync(browser, page => CheckSharingWithoutScriptsAsync(page, new Uri(home, $"/items/{unread}")), scripts: false);
        await PageNavigationCheck.InNewContextAsync(browser, page => CheckWithoutScriptsAsync(page, home), scripts: false);
        PageNavigationCheck.PrintTimings($"Action timings, Chromium {browser.Version}, about {PageNavigationCheck.ItemCount} items", timings);
    }

    private static async Task SeedLastOfTypeAsync(IntakeHost host, TimeProvider clock)
    {
        using var scope = host.Services.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<HouseholdDbContext>();
        void Add(ExtractedItem item, int daysAgo)
        {
            var source = new StoredSource { Id = Guid.NewGuid(), Note = "Wymyślona notatka", IntakeAt = clock.GetUtcNow().AddDays(-daysAgo) };
            store.Sources.Add(source);
            store.Entry(source).Property(row => row.Status).CurrentValue = SourceStatus.Succeeded;
            store.Items.Add(ItemFacts.From(source.Id, item));
            if (item.TypeSuggestion is { } suggestion)
            {
                store.TypeSuggestions.Add(new StoredTypeSuggestion(source.Id, suggestion.Name, suggestion.Description));
            }
        }
        Add(new ExtractedItem(Health, null, LastOfType, null, [], [], [], [], []), 3);
        for (var i = 0; i < 9; i++)
        {
            Add(new ExtractedItem(null, null, $"Kurs bez typu {i}", null, [], [], [], [], [],
                TypeSuggestion: new ItemType($"Wymyślony typ {i}", "Wymyślony opis.")), 4);
        }
        await store.SaveChangesAsync();
    }

    private static async Task<Guid> SeedUnreadAsync(IntakeHost host, TimeProvider clock)
    {
        using var scope = host.Services.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<HouseholdDbContext>();
        var source = new StoredSource { Id = Guid.NewGuid(), Note = "Wymyślona nieodczytana notatka", IntakeAt = clock.GetUtcNow().AddDays(-5) };
        store.Sources.Add(source);
        await store.SaveChangesAsync();
        return source.Id;
    }

    private static ILocator Link(IPage page, string name) => page.GetByRole(AriaRole.Link, new() { Name = name, Exact = true });
    private static ILocator Button(IPage page, string name) => page.GetByRole(AriaRole.Button, new() { Name = name, Exact = true });

    private static async Task ExpectSameDocumentAsync(IPage page) =>
        Assert.True(await page.EvaluateAsync<bool>(PageNavigationCheck.IsSameDocument), $"{page.Url} is a new document.");

    /// <summary>Times one action from its click or key press to the first produced frame in which <paramref name="shown"/> is true.</summary>
    private static async Task TimeAsync(IPage page, List<(string, double)> timings, string path, Func<Task> act, string shown)
    {
        await page.EvaluateAsync("""
            shown => {
                const isShown = new Function(`return ${shown}`);
                window.actionStart = undefined;
                for (const type of ['click', 'submit']) {
                    addEventListener(type, event => window.actionStart ??= event.timeStamp, { capture: true, once: true });
                }
                window.actionShown = new Promise(resolve => {
                    const frame = () => window.actionStart !== undefined && isShown()
                        ? requestAnimationFrame(() => resolve(performance.now() - window.actionStart))
                        : requestAnimationFrame(frame);
                    requestAnimationFrame(frame);
                });
            }
            """, shown);
        await act();
        timings.Add((path, await page.EvaluateAsync<double>("() => window.actionShown")));
        await ExpectSameDocumentAsync(page);
    }

    private static async Task SearchAsync(IPage page, string text, string type)
    {
        await page.GetByRole(AriaRole.Searchbox).FillAsync(text);
        await page.GetByRole(AriaRole.Combobox, new() { Name = "Typ" }).SelectOptionAsync(type);
        await Button(page, "Szukaj").ClickAsync();
        await Assertions.Expect(page.Locator("#found p")).ToContainTextAsync("Znaleziono");
    }

    private static async Task CheckCorrectionAsync(IPage page, Uri home, int round, List<(string, double)> timings)
    {
        var posts = new List<string>();
        page.Request += (_, request) =>
        {
            if (request.Method == "POST")
            {
                posts.Add(request.Url);
            }
        };
        await page.GotoAsync(new Uri(home, "/items?q=" + Uri.EscapeDataString(PageNavigationCheck.NoteTitle)).AbsoluteUri);
        await page.Locator(".entry h3 a").First.ClickAsync();
        await Assertions.Expect(page.Locator("#item-title")).ToBeVisibleAsync();
        var detail = page.Url;
        var original = await Link(page, "Pokaż źródło").GetAttributeAsync("href");
        // A direct visit to the edit page saves in place, too.
        await page.GotoAsync(detail + "/edit");
        await page.EvaluateAsync(PageNavigationCheck.MarkDocument);

        var form = page.Locator("form.edit");
        var events = form.Locator("[data-draft=event] [data-row]");
        var payments = form.Locator("[data-draft=payment] [data-row]");
        await Assertions.Expect(events).ToHaveCountAsync(1);
        await Assertions.Expect(payments).ToHaveCountAsync(1);
        await form.GetByLabel("Podsumowanie").FillAsync($"Podsumowanie {round}\nDruga linia");
        await TimeAsync(page, timings, "Edit: add an event row", () => Button(page, "Dodaj wydarzenie").ClickAsync(),
            "document.querySelectorAll('[data-draft=event] [data-row]').length === 2");
        await events.Last.GetByLabel("Nazwa", new() { Exact = true }).FillAsync($"Nowe wydarzenie {round}");
        await events.Last.GetByLabel("Data", new() { Exact = true }).FillAsync("30.02.2027");
        await Button(page, "Dodaj płatność").ClickAsync();
        await payments.Last.GetByLabel("Nazwa", new() { Exact = true }).FillAsync($"Nowa płatność {round}");
        await TimeAsync(page, timings, "Edit: mark a row for removal", () => Button(page, "Usuń płatność 1").ClickAsync(),
            "document.querySelector('[data-draft=payment] [data-row] [data-open-fields]').hidden");

        await TimeAsync(page, timings, "Edit: save with an invalid field → errors", () => Button(page, "Zapisz poprawki").ClickAsync(),
            "document.querySelector('#notice-title')?.textContent === 'Nie zapisano poprawek'");
        Assert.Equal(detail + "/edit", page.Url);
        await Assertions.Expect(page.Locator("#notice-title")).ToBeFocusedAsync();
        await Assertions.Expect(page.Locator("#notice-title")).ToBeInViewportAsync();
        await Assertions.Expect(page.Locator("#event-2-date-wrong")).ToContainTextAsync("nie istnieje");
        await Assertions.Expect(form.GetByLabel("Podsumowanie")).ToHaveValueAsync($"Podsumowanie {round}\nDruga linia");
        await Assertions.Expect(events.Last.GetByLabel("Nazwa", new() { Exact = true })).ToHaveValueAsync($"Nowe wydarzenie {round}");
        await Assertions.Expect(payments.Last.GetByLabel("Nazwa", new() { Exact = true })).ToHaveValueAsync($"Nowa płatność {round}");
        await Assertions.Expect(Button(page, "Przywróć płatność 1")).ToBeVisibleAsync();
        var unchanged = await page.APIRequest.GetAsync(detail);
        Assert.DoesNotContain($"Nowe wydarzenie {round}", await unchanged.TextAsync(), StringComparison.Ordinal);

        // The row controls work once per press on the returned form, and an error link stays on the page.
        await TimeAsync(page, timings, "Edit: restore a removed row", () => Button(page, "Przywróć płatność 1").ClickAsync(),
            "!document.querySelector('[data-draft=payment] [data-row] [data-open-fields]').hidden");
        await Button(page, "Usuń płatność 1").ClickAsync();
        await Assertions.Expect(Button(page, "Przywróć płatność 1")).ToBeVisibleAsync();
        await Button(page, "Dodaj wydarzenie").ClickAsync();
        await Assertions.Expect(events).ToHaveCountAsync(3);
        await TimeAsync(page, timings, "Edit: discard a new row", () => Button(page, "Usuń wydarzenie 3").ClickAsync(),
            "document.querySelectorAll('[data-draft=event] [data-row]').length === 2");
        await Assertions.Expect(events).ToHaveCountAsync(2);
        await TimeAsync(page, timings, "Edit: jump from an error to its field", () => page.Locator(".notice a[href='#event-2-date']").ClickAsync(),
            "document.querySelector('#event-2-date:target')");
        await Assertions.Expect(page).ToHaveURLAsync(detail + "/edit#event-2-date");
        await events.Last.GetByLabel("Data", new() { Exact = true }).FillAsync("30.12.2026");

        await TimeAsync(page, timings, "Edit: save valid corrections → details", () => Button(page, "Zapisz poprawki").ClickAsync(),
            "document.querySelector('#item-title') && !document.querySelector('form.edit')");
        await ExpectSavedAsync();
        await Assertions.Expect(page.Locator("#action-status")).ToHaveTextAsync("Zapisano poprawki.");
        Assert.Equal(2, posts.Count);
        await page.EvaluateAsync("() => history.back()");
        await Assertions.Expect(page.Locator("#edit-title")).ToBeVisibleAsync();
        await page.EvaluateAsync("() => history.forward()");
        await ExpectSavedAsync();
        await ExpectSameDocumentAsync(page);
        await page.ReloadAsync();
        await ExpectSavedAsync();
        Assert.Equal(original, await Link(page, "Pokaż źródło").GetAttributeAsync("href"));
        Assert.Equal(2, posts.Count);

        // Keep one event and one payment for the next round.
        await Link(page, "Popraw dane").ClickAsync();
        await Button(page, "Usuń wydarzenie 1").ClickAsync();
        await Button(page, "Zapisz poprawki").ClickAsync();
        await Assertions.Expect(page.Locator("#item-title")).ToBeVisibleAsync();
        await Assertions.Expect(page.Locator(".item-events li")).ToHaveCountAsync(1);

        async Task ExpectSavedAsync()
        {
            await Assertions.Expect(page).ToHaveURLAsync(detail);
            await Assertions.Expect(page.Locator(".summary")).ToContainTextAsync($"Podsumowanie {round}");
            await Assertions.Expect(page.Locator(".item-events li")).ToHaveCountAsync(2);
            await Assertions.Expect(page.Locator(".item-events")).ToContainTextAsync($"Nowe wydarzenie {round}");
            await Assertions.Expect(page.Locator(".item-payments li")).ToHaveCountAsync(1);
            await Assertions.Expect(page.Locator(".item-payments")).ToContainTextAsync($"Nowa płatność {round}");
        }
    }

    private static readonly (string Button, string Sentence, string Confirmation, string Next)[] SharingSteps =
    [
        ("Udostępnij", "Widzi to też druga osoba", "Udostępniono", "Przestań udostępniać"),
        ("Przestań udostępniać", "Widzisz to tylko Ty", "Cofnięto udostępnienie", "Udostępnij"),
    ];

    /// <summary>One click each way on an item without extracted facts replaces only the sharing panel.</summary>
    private static async Task CheckSharingAsync(IPage page, Uri item, List<(string, double)> timings)
    {
        await page.GotoAsync(item.AbsoluteUri);
        await page.EvaluateAsync(PageNavigationCheck.MarkDocument);
        await page.EvaluateAsync("() => window.unchanged = ['#item-title', '.remove', '.app-header'].map(name => document.querySelector(name))");
        foreach (var (button, sentence, confirmation, next) in SharingSteps)
        {
            await TimeAsync(page, timings, $"Details: {button}", () => Button(page, button).ClickAsync(),
                $"document.querySelector('.shared-now')?.textContent === '{confirmation}'");
            await Assertions.Expect(page.Locator("#sharing-title")).ToHaveTextAsync(sentence);
            await Assertions.Expect(page.Locator("#action-status")).ToHaveTextAsync($"{confirmation}.");
            await Assertions.Expect(Button(page, next)).ToBeFocusedAsync();
            Assert.True((await Button(page, next).BoundingBoxAsync())?.Height >= 44);
            Assert.True(await page.EvaluateAsync<bool>("() => document.documentElement.scrollWidth <= innerWidth"));
            Assert.True(await page.EvaluateAsync<bool>(
                "() => window.unchanged.every((node, index) => node === document.querySelector(['#item-title', '.remove', '.app-header'][index]))"));
            var saved = await (await page.APIRequest.GetAsync(item.AbsoluteUri)).TextAsync();
            Assert.Contains(sentence, System.Net.WebUtility.HtmlDecode(saved), StringComparison.Ordinal);
            Assert.Equal(item.AbsoluteUri, page.Url);
        }
    }

    /// <summary>A lost or refused answer keeps the last known state and never shows a confirmation.</summary>
    private static async Task CheckFailedSharingAsync(IPage page, Uri item)
    {
        await page.GotoAsync(item.AbsoluteUri);
        await page.EvaluateAsync(PageNavigationCheck.MarkDocument);
        foreach (var (button, _, confirmation, next) in SharingSteps)
        {
            var before = await page.Locator("#sharing-title").InnerTextAsync();
            foreach (var isLost in new[] { true, false })
            {
                Func<IRoute, Task> fail = route => isLost ? route.AbortAsync() : route.FulfillAsync(new() { Status = 404, Body = "" });
                await page.RouteAsync("**/items/*handler=Share", fail);
                await Button(page, button).PressAsync("Enter");
                await Assertions.Expect(page.Locator("#sharing .action-problem[role=alert]")).ToContainTextAsync("Nie udało się potwierdzić zmiany");
                await Assertions.Expect(page.Locator(".action-problem")).ToHaveCountAsync(1);
                await Assertions.Expect(page.Locator(".shared-now")).ToHaveCountAsync(0);
                await Assertions.Expect(page.Locator("#sharing-title")).ToHaveTextAsync(before);
                await Assertions.Expect(page.Locator("#action-status")).ToHaveTextAsync("");
                await Assertions.Expect(Button(page, button)).ToBeFocusedAsync();
                await Assertions.Expect(Button(page, button)).Not.ToHaveAttributeAsync("aria-busy", "true");
                await page.UnrouteAsync("**/items/*handler=Share", fail);
            }
            await Button(page, button).PressAsync("Enter");
            await Assertions.Expect(page.Locator(".shared-now")).ToHaveTextAsync(confirmation);
            await Assertions.Expect(page.Locator(".action-problem")).ToHaveCountAsync(0);
            await Assertions.Expect(Button(page, next)).ToBeFocusedAsync();
        }
        await ExpectSameDocumentAsync(page);
    }

    private static async Task CheckSharingWithoutScriptsAsync(IPage page, Uri item)
    {
        await page.GotoAsync(item.AbsoluteUri);
        foreach (var (button, sentence, confirmation, next) in SharingSteps)
        {
            await Button(page, button).ClickAsync();
            await Assertions.Expect(page.Locator(".shared-now")).ToHaveTextAsync(confirmation);
            await Assertions.Expect(page.Locator("#sharing-title")).ToHaveTextAsync(sentence);
            await page.GotoAsync(item.AbsoluteUri);
            await Assertions.Expect(page.Locator(".shared-now")).ToHaveCountAsync(0);
            await Assertions.Expect(Button(page, next)).ToBeVisibleAsync();
        }
    }

    private static async Task CheckDeletionFromFilteredListAsync(IPage page, Uri home, List<(string, double)> timings)
    {
        var posts = 0;
        page.Request += (_, request) =>
        {
            if (request.Method == "POST")
            {
                posts++;
            }
        };
        await page.GotoAsync(new Uri(home, "/items").AbsoluteUri);
        await page.EvaluateAsync(PageNavigationCheck.MarkDocument);
        await SearchAsync(page, "pozycja 1", PageNavigationCheck.School);
        var list = page.Url;
        var found = page.Locator("#found p");
        var count = int.Parse((await found.InnerTextAsync()).Split(' ')[^1], CultureInfo.InvariantCulture);
        await PageNavigationCheck.ScrollToAsync(page, 640);
        var row = page.Locator(".entry h3 a").Nth(4);
        var path = Assert.IsType<string>(await row.GetAttributeAsync("href"));
        var title = await row.InnerTextAsync();
        await PageNavigationCheck.ActivateAsync(row);
        await Assertions.Expect(page.Locator("#item-title")).ToHaveTextAsync(title);

        await Link(page, "Usuń").ClickAsync();
        await Assertions.Expect(page.Locator("#confirm-title")).ToBeVisibleAsync();
        await Link(page, "Anuluj").ClickAsync();
        await Assertions.Expect(page.Locator("#item-title")).ToHaveTextAsync(title);
        // A correction on the way keeps the list to return to.
        await Link(page, "Popraw dane").ClickAsync();
        await Button(page, "Zapisz poprawki").ClickAsync();
        await Assertions.Expect(page.Locator("#item-title")).ToHaveTextAsync(title);
        Assert.Equal(1, posts);
        await Link(page, "Usuń").ClickAsync();
        await Assertions.Expect(page.Locator("#confirm-title")).ToBeVisibleAsync();
        Assert.Equal(1, posts);

        await TimeAsync(page, timings, "Delete confirmation: confirm → filtered Dokumenty", () => Button(page, "Usuń na zawsze").ClickAsync(),
            $"document.querySelector('#found p')?.textContent === 'Znaleziono: {count - 1}'");
        await ExpectListAsync();
        await Assertions.Expect(page.Locator("#action-status")).ToHaveTextAsync($"Usunięto: {title}.");
        Assert.Equal(640, await page.EvaluateAsync<int>("() => Math.round(scrollY)"));

        await page.EvaluateAsync("() => history.back()");
        await Assertions.Expect(page.Locator("#missing-title")).ToBeVisibleAsync();
        await page.EvaluateAsync("() => history.forward()");
        await ExpectListAsync();
        await ExpectSameDocumentAsync(page);
        Assert.Equal(2, posts);

        async Task ExpectListAsync()
        {
            await Assertions.Expect(page).ToHaveURLAsync(list);
            await Assertions.Expect(found).ToHaveTextAsync($"Znaleziono: {count - 1}");
            await Assertions.Expect(page.Locator(".entry")).ToHaveCountAsync(count - 1);
            await Assertions.Expect(page.Locator($".entry a[href='{path}']")).ToHaveCountAsync(0);
            await Assertions.Expect(page.GetByRole(AriaRole.Searchbox)).ToHaveValueAsync("pozycja 1");
            await Assertions.Expect(page.GetByRole(AriaRole.Combobox, new() { Name = "Typ" })).ToHaveValueAsync(PageNavigationCheck.School);
        }
    }

    private static async Task CheckDeletingTheLastOfATypeAsync(IPage page, Uri home)
    {
        await page.GotoAsync(new Uri(home, "/items").AbsoluteUri);
        await page.EvaluateAsync(PageNavigationCheck.MarkDocument);
        await SearchAsync(page, "ostatnia", Health);
        var list = page.Url;
        await Link(page, LastOfType).ClickAsync();
        await Link(page, "Usuń").ClickAsync();
        await Button(page, "Usuń na zawsze").ClickAsync();
        await Assertions.Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Nic nie pasuje" })).ToBeVisibleAsync();
        await Assertions.Expect(page).ToHaveURLAsync(list);
        await Assertions.Expect(page.GetByRole(AriaRole.Searchbox)).ToHaveValueAsync("ostatnia");
        await Assertions.Expect(page.GetByRole(AriaRole.Combobox, new() { Name = "Typ" })).ToHaveValueAsync(Health);
        await Assertions.Expect(page.Locator(".entry")).ToHaveCountAsync(0);
        await Link(page, "Wyczyść i pokaż wszystkie").ClickAsync();
        await Assertions.Expect(page.Locator("#found p")).ToContainTextAsync("Wszystkie zapisane");
        Assert.True(await page.Locator(".entry").CountAsync() > 200);
        await Assertions.Expect(page.GetByRole(AriaRole.Combobox, new() { Name = "Typ" })).ToHaveValueAsync("");
        await ExpectSameDocumentAsync(page);
    }

    private static async Task<string> ItemPathAsync(IPage page, Uri home, string title)
    {
        await page.GotoAsync(new Uri(home, "/items").AbsoluteUri);
        return Assert.IsType<string>(await Link(page, title).GetAttributeAsync("href"));
    }

    private static async Task CheckDeletionWithoutAListAsync(IPage page, Uri home, List<(string, double)> timings)
    {
        foreach (var number in new[] { 250, 251, 252 })
        {
            var path = await ItemPathAsync(page, home, $"Wymyślona pozycja {number}");
            await page.GotoAsync(new Uri(home, path + "/delete").AbsoluteUri);
            await page.EvaluateAsync(PageNavigationCheck.MarkDocument);
            await TimeAsync(page, timings, "Delete confirmation: confirm → whole Dokumenty", () => Button(page, "Usuń na zawsze").ClickAsync(),
                "document.querySelector('#found p')?.textContent.startsWith('Wszystkie zapisane')");
            await Assertions.Expect(page).ToHaveURLAsync(new Uri(home, "/items").AbsoluteUri);
            Assert.Equal(0, await page.EvaluateAsync<int>("() => scrollY"));
            await Assertions.Expect(page.Locator($".entry a[href='{path}']")).ToHaveCountAsync(0);
        }
    }

    /// <summary>A lost, refused or unusable answer is an error in place; only a second press sends the form again.</summary>
    private static async Task CheckFailedSubmissionsAsync(IPage page, Uri home)
    {
        var path = await ItemPathAsync(page, home, "Wymyślona pozycja 253");
        foreach (var (address, name) in new[] { ("/edit", "Zapisz poprawki"), ("/delete", "Usuń na zawsze") })
        {
            await page.GotoAsync(new Uri(home, path + address).AbsoluteUri);
            await page.EvaluateAsync(PageNavigationCheck.MarkDocument);
            var button = page.GetByRole(AriaRole.Button, new() { Name = name });
            foreach (var isLost in new[] { true, false })
            {
                var requests = 0;
                Func<IRoute, Task> fail = async route =>
                {
                    requests++;
                    if (isLost)
                    {
                        await route.AbortAsync();
                    }
                    else
                    {
                        await route.FulfillAsync(new() { Status = 400, Body = "" });
                    }
                };
                await page.RouteAsync("**" + path + address, fail);
                await button.PressAsync("Enter");
                await Assertions.Expect(page.Locator(".action-problem[role=alert]")).ToContainTextAsync("Nie udało się potwierdzić zmiany");
                await Assertions.Expect(page.Locator(".action-problem")).ToHaveCountAsync(1);
                await Assertions.Expect(button).ToBeFocusedAsync();
                await Assertions.Expect(button).Not.ToHaveAttributeAsync("aria-busy", "true");
                await Assertions.Expect(page.Locator("#action-status")).ToHaveTextAsync("");
                await page.UnrouteAsync("**" + path + address, fail);
                Assert.Equal(1, requests);
                await ExpectSameDocumentAsync(page);
            }
            await button.PressAsync("Enter");
            await Assertions.Expect(page).ToHaveURLAsync(new Uri(home, address == "/edit" ? path : "/items").AbsoluteUri);
            await ExpectSameDocumentAsync(page);
        }
    }

    /// <summary>A month or a search asked for while the next page still loads must not reach that page.</summary>
    private static async Task CheckLateRegionResponsesAsync(IPage page, Uri home)
    {
        var list = new Uri(home, "/items");
        foreach (var (from, next, region, start) in new (Uri, Uri, string, ILocator)[]
        {
            (home, list, "month", Link(page, "Następny miesiąc: styczeń 2027")),
            (list, home, "results", Button(page, "Szukaj")),
        })
        {
            await page.GotoAsync(from.AbsoluteUri);
            await page.EvaluateAsync(PageNavigationCheck.MarkDocument);
            var pageAsked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var regionAsked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releasePage = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseRegion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Func<IRoute, Task> hold = async route =>
            {
                var target = route.Request.Headers.GetValueOrDefault("x-household-region");
                if (target == "page")
                {
                    pageAsked.TrySetResult();
                    await releasePage.Task;
                }
                else if (target == region)
                {
                    regionAsked.TrySetResult();
                    await releaseRegion.Task;
                }
                await route.ContinueAsync();
            };
            await page.RouteAsync("**/*", hold);
            try
            {
                await PageNavigationCheck.SharedLink(page, from == home ? "Dokumenty" : "Kalendarz").ClickAsync();
                await pageAsked.Task.WaitAsync(TimeSpan.FromSeconds(5));
                await start.ClickAsync();
                await regionAsked.Task.WaitAsync(TimeSpan.FromSeconds(5));
                releasePage.TrySetResult();
                await Assertions.Expect(page).ToHaveURLAsync(next.AbsoluteUri);
                await Assertions.Expect(page.Locator(next == home ? "#month" : "#results")).ToBeVisibleAsync();
                var shown = await ShownAsync();
                releaseRegion.TrySetResult();
                await page.WaitForTimeoutAsync(500);
                Assert.Equal(shown, await ShownAsync());
                await ExpectSameDocumentAsync(page);
            }
            finally
            {
                releasePage.TrySetResult();
                releaseRegion.TrySetResult();
                await page.UnrouteAllAsync(new() { Behavior = UnrouteBehavior.IgnoreErrors });
            }
        }

        Task<string> ShownAsync() => page.EvaluateAsync<string>(
            "() => JSON.stringify([location.href, history.length, document.title, document.querySelector('main').innerHTML])");
    }

    private static async Task CheckRegionTimingsAsync(IPage page, Uri home, int round, List<(string, double)> timings)
    {
        await page.GotoAsync(home.AbsoluteUri);
        await page.EvaluateAsync(PageNavigationCheck.MarkDocument);
        await TimeAsync(page, timings, "Home: next month", () => page.Locator("[data-direction=next]").ClickAsync(),
            "document.querySelector('#month-label')?.textContent.trim() === 'styczeń 2027'");
        await TimeAsync(page, timings, "Home: previous month", () => page.Locator("[data-direction=previous]").ClickAsync(),
            "document.querySelector('#month-label')?.textContent.trim() === 'grudzień 2026'");
        await TimeAsync(page, timings, "Home: pick a calendar day", () => page.Locator("#month [data-day='2026-12-30']").ClickAsync(),
            "document.querySelector('#month [data-day=\"2026-12-30\"].selected')");
        await TimeAsync(page, timings, "Kalendarz → Płatności", () => PageNavigationCheck.SharedLink(page, "Płatności").ClickAsync(),
            "location.pathname === '/payments' && document.querySelector('#payments')");
        await TimeAsync(page, timings, "Płatności: mark as paid", () => page.Locator(".pay-button").First.ClickAsync(),
            "document.querySelector('.paid')");
        await TimeAsync(page, timings, "Płatności: undo a payment", () => page.Locator(".undo-button").ClickAsync(),
            "!document.querySelector('.paid')");
        await TimeAsync(page, timings, "Płatności → Dodaj", () => PageNavigationCheck.SharedLink(page, "Dodaj").ClickAsync(),
            "location.pathname === '/add' && document.querySelector('#intake')");

        await PageNavigationCheck.SharedLink(page, "Dokumenty").ClickAsync();
        var card = page.Locator(".pending").First;
        await card.Locator("> summary").ClickAsync();
        await card.GetByText("Popraw", new() { Exact = true }).ClickAsync();
        await card.GetByLabel("Nazwa typu").FillAsync("Inne");
        await TimeAsync(page, timings, "Dokumenty: refused type name → error", () => card.GetByRole(AriaRole.Button, new() { Name = "Zapisz i przypisz typ" }).ClickAsync(),
            "document.querySelector('#types .fields .wrong')");
        await card.GetByLabel("Nazwa typu").FillAsync($"Poprawiony typ {round}");
        await TimeAsync(page, timings, "Dokumenty: approve a corrected type", () => card.GetByRole(AriaRole.Button, new() { Name = "Zapisz i przypisz typ" }).ClickAsync(),
            $"document.querySelector('[data-type-confirmation]')?.textContent.includes('Poprawiony typ {round}')");
        await card.Locator("> summary").ClickAsync();
        await TimeAsync(page, timings, "Dokumenty: accept a suggested type", () => page.Locator("form[data-type-action=accept] button").First.ClickAsync(),
            $"document.querySelector('[data-type-confirmation]') && !document.querySelector('[data-type-confirmation]').textContent.includes('Poprawiony typ {round}')");
        await card.Locator("> summary").ClickAsync();
        await card.GetByText("Wybierz istniejący typ", new() { Exact = true }).ClickAsync();
        await card.GetByLabel("Istniejący typ").SelectOptionAsync("Umowy");
        await TimeAsync(page, timings, "Dokumenty: pick an existing type", () => card.GetByRole(AriaRole.Button, new() { Name = "Przypisz wybrany typ" }).ClickAsync(),
            "document.querySelector('[data-type-confirmation]')?.textContent.includes('Umowy')");

        await PageNavigationCheck.SharedLink(page, "Dodaj").ClickAsync();
        await TimeAsync(page, timings, "Dodaj: add nothing → error", () => Button(page, "Dodaj do kalendarza").ClickAsync(),
            "document.querySelector('#intake-feedback [role=alert]')");
        await page.GetByLabel("Wpisz notatkę").FillAsync($"Wymyślona notatka {round}");
        await TimeAsync(page, timings, "Dodaj: add a note → saved (invented instant answer)", () => Button(page, "Dodaj do kalendarza").ClickAsync(),
            "document.querySelector('#intake-feedback .notice h2')?.textContent.startsWith('Zapisano')");

        await TimeAsync(page, timings, "Dodaj: jump to the new event (Przejdź do wydarzenia)", () => Link(page, "Przejdź do wydarzenia").ClickAsync(),
            "document.activeElement?.id === 'event-new' || document.querySelector('#event-new:target')");

        // Undo on the details page: pay on Płatności, then open the item of the payment.
        await page.GotoAsync(new Uri(home, "/payments").AbsoluteUri);
        await page.Locator(".pay-button").Last.ClickAsync();
        var paid = await page.Locator(".paid-title").InnerTextAsync();
        var item = await ItemPathAsync(page, home, paid["Opłata: ".Length..]);
        await page.GotoAsync(new Uri(home, item).AbsoluteUri);
        await page.EvaluateAsync(PageNavigationCheck.MarkDocument);
        await TimeAsync(page, timings, "Details: undo a payment", () => page.Locator(".state button.undo").ClickAsync(), "document.querySelector('.not-paid')");

        await page.GotoAsync(new Uri(home, "/items").AbsoluteUri);
        await page.EvaluateAsync(PageNavigationCheck.MarkDocument);
        await SearchAsync(page, "pozycja 1", "");
        await TimeAsync(page, timings, "Dokumenty: clear the filters", () => Link(page, "Wyczyść").ClickAsync(),
            "document.querySelector('#found p')?.textContent.startsWith('Wszystkie zapisane')");
        await page.GetByRole(AriaRole.Searchbox).FillAsync("brak dopasowania");
        await TimeAsync(page, timings, "Dokumenty: search without a match", () => Button(page, "Szukaj").ClickAsync(),
            "document.querySelector('#nothing-title')?.textContent === 'Nic nie pasuje'");
        await TimeAsync(page, timings, "Dokumenty: clear after no match", () => Link(page, "Wyczyść i pokaż wszystkie").ClickAsync(),
            "document.querySelector('#found p')?.textContent.startsWith('Wszystkie zapisane')");
    }

    private static async Task CheckWithoutScriptsAsync(IPage page, Uri home)
    {
        const string title = "Wymyślona pozycja 255";
        var path = await ItemPathAsync(page, home, title);
        await page.GotoAsync(new Uri(home, path + "/edit").AbsoluteUri);
        await page.GetByLabel("Tytuł").FillAsync("Zmieniona bez skryptów");
        await page.GetByLabel("Typ", new() { Exact = true }).SelectOptionAsync("Zdjęcia i pamiątki");
        await Button(page, "Zapisz poprawki").ClickAsync();
        await Assertions.Expect(page.Locator("#notice-title")).ToHaveTextAsync("Nie zapisano poprawek");
        await Assertions.Expect(page.Locator("#type-wrong")).ToBeVisibleAsync();
        await Assertions.Expect(page.GetByLabel("Tytuł")).ToHaveValueAsync("Zmieniona bez skryptów");
        await page.GetByLabel("Typ", new() { Exact = true }).SelectOptionAsync("Umowy");
        await Button(page, "Zapisz poprawki").ClickAsync();
        await Assertions.Expect(page).ToHaveURLAsync(new Uri(home, path).AbsoluteUri);
        await Assertions.Expect(page.Locator("#item-title")).ToHaveTextAsync("Zmieniona bez skryptów");

        await Link(page, "Usuń").ClickAsync();
        await Link(page, "Anuluj").ClickAsync();
        await Assertions.Expect(page.Locator("#item-title")).ToBeVisibleAsync();
        await Link(page, "Usuń").ClickAsync();
        await Button(page, "Usuń na zawsze").ClickAsync();
        await Assertions.Expect(page).ToHaveURLAsync(new Uri(home, "/items").AbsoluteUri);
        await Assertions.Expect(page.Locator($".entry a[href='{path}']")).ToHaveCountAsync(0);
    }
}
