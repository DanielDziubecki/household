using System.Collections.Concurrent;
using Household.Web.Data;
using Household.Web.Extraction;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using Xunit;

namespace Household.Tests;

/// <summary>
/// The part of <see cref="HomeBrowserCheck"/> that walks between pages, on its own databases:
/// one with about 300 invented items and an empty one. It prints a timing for each path.
/// </summary>
internal static class PageNavigationCheck
{
    internal const int ItemCount = 300;
    internal const string FileTitle = "Polisa wymyślonego mieszkania";
    internal const string NoteTitle = "Przegląd wymyślonego roweru";
    internal const string School = "Szkoła i przedszkole";

    // A new document would lose this value.
    internal const string MarkDocument = "() => window.householdDocument = 'original'";
    internal const string IsSameDocument = "() => window.householdDocument === 'original'";

    public static async Task RunAsync(IBrowser browser, TimeProvider clock)
    {
        var timings = new List<(string Path, double Milliseconds)>();
        await using (var database = new PostgresFixture())
        {
            await database.InitializeAsync();
            await using var host = BrowserReviewHost.Create(database.ConnectionString, SourceStatus.Succeeded, clock);
            using var client = host.CreateClient();
            var home = Assert.IsType<Uri>(client.BaseAddress);
            await SeedAsync(host, clock);
            await InNewContextAsync(browser, page => HomeBrowserCheck.CheckTimelinePagingAsync(page, home));

            for (var round = 0; round < 3; round++)
            {
                await InNewContextAsync(browser, page => CheckLinksAsync(page, home, "dark", timings));
                await InNewContextAsync(browser, page => CheckLinksAsync(page, home, "light", timings));
                await InNewContextAsync(browser, page => CheckHistoryAsync(page, home, timings));
            }
            await InNewContextAsync(browser, page => CheckDaySelectionAsync(page, home));
            await InNewContextAsync(browser, page => CheckReturnStateAsync(page, home));
            await InNewContextAsync(browser, page => CheckNativeLinksAsync(page, home));
            await InNewContextAsync(browser, page => CheckSharedNavigationAsync(page, home));
            await InNewContextAsync(browser, page => CheckControlsAsync(page, home));
            await InNewContextAsync(browser, page => CheckFailedSwapAsync(page, home));
            await InNewContextAsync(browser, page => CheckWithoutScriptsAsync(page, home), scripts: false, legacyHome: home);
        }
        await using (var database = new PostgresFixture())
        {
            await database.InitializeAsync();
            await using var host = BrowserReviewHost.Create(database.ConnectionString, SourceStatus.Succeeded, clock);
            using var client = host.CreateClient();
            var home = Assert.IsType<Uri>(client.BaseAddress);
            await InNewContextAsync(browser, page => CheckEmptyListAsync(page, home, timings));
            await InNewContextAsync(browser, page => CheckEmptyListAsync(page, home, null), scripts: false);
        }
        await using (var database = new PostgresFixture())
        {
            await database.InitializeAsync();
            var extractor = new BrowserReviewHost.RegionExtractor();
            await using var host = BrowserReviewHost.Create(database.ConnectionString, SourceStatus.Succeeded, clock, extractor: extractor);
            using var client = host.CreateClient();
            var home = Assert.IsType<Uri>(client.BaseAddress);
            await InNewContextAsync(browser, page => CheckReadingAcrossPagesAsync(page, home, extractor.File));
        }

        PrintTimings($"Navigation timings, Chromium {browser.Version}, {ItemCount} items (the empty-list link: 0 items)", timings);
    }

    internal static void PrintTimings(string heading, List<(string Path, double Milliseconds)> timings)
    {
        Console.WriteLine($"{heading}. Path, median, slowest, runs:");
        foreach (var path in timings.GroupBy(timing => timing.Path))
        {
            var sorted = path.Select(timing => timing.Milliseconds).Order().ToArray();
            Console.WriteLine($"| {path.Key} | {sorted[sorted.Length / 2]:F0} ms | {sorted[^1]:F0} ms | {sorted.Length} |");
        }
    }

    internal static async Task InNewContextAsync(IBrowser browser, Func<IPage, Task> check, bool scripts = true, Uri? legacyHome = null)
    {
        var storage = legacyHome is null ? null : System.Text.Json.JsonSerializer.Serialize(new
        {
            cookies = Array.Empty<object>(),
            origins = new[] { new { origin = legacyHome.GetLeftPart(UriPartial.Authority), localStorage = new[] { new { name = "household-theme", value = "light" } } } },
        });
        await using var context = await browser.NewContextAsync(new() { JavaScriptEnabled = scripts, StorageState = storage, ColorScheme = ColorScheme.Light, ViewportSize = new() { Width = 375, Height = 800 } });
        var page = await context.NewPageAsync();
        var errors = new ConcurrentQueue<string>();
        page.PageError += (_, error) => errors.Enqueue(error);
        await check(page);
        Assert.Empty(errors);
    }

    internal static async Task SeedAsync(IntakeHost host, TimeProvider clock)
    {
        using var scope = host.Services.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<HouseholdDbContext>();
        var png = await File.ReadAllBytesAsync(HomeClient.FixturePath("image.png"));
        var now = clock.GetUtcNow();
        var today = new DateOnly(2026, 12, 29);
        string[] types = [School, "Rachunki i płatności", "Umowy"];
        for (var i = 0; i < ItemCount; i++)
        {
            var title = i switch { 0 => FileTitle, 1 => NoteTitle, _ => $"Wymyślona pozycja {i}" };
            var isNote = i % 2 == 1;
            var source = new StoredSource
            {
                Id = Guid.NewGuid(),
                Bytes = isNote ? null : png,
                MediaType = isNote ? null : "image/png",
                Note = isNote ? $"Treść notatki: {title}" : null,
                IntakeAt = now.AddHours(-7 * i),
            };
            store.Sources.Add(source);
            store.Entry(source).Property(item => item.Status).CurrentValue = SourceStatus.Succeeded;
            store.Items.Add(ItemFacts.From(source.Id, new ExtractedItem(types[i % types.Length], null, title, "Wymyślone podsumowanie.", ["Ola Próbna"], [], [], [], [])));
            // The first two are among the first events listed; the others fill December, January and the payments card.
            if (i < 40)
            {
                store.Events.Add(new CalendarEvent(Guid.NewGuid(), source.Id, title, today.AddDays(i < 2 ? i + 1 : i - 15), new TimeOnly(17, 0), null));
            }
            if (i < 10)
            {
                store.Payments.Add(new Payment(Guid.NewGuid(), source.Id, $"Opłata: {title}", today.AddDays(i), null, 100 + i, "PLN", null));
            }
        }
        await store.SaveChangesAsync();
    }

    /// <summary>
    /// Runs <paramref name="act"/> and waits for the first frame that shows the destination. Fails if the document was
    /// replaced, or if any frame until then was empty, had no page background or was not dark.
    /// Between two views of Dokumenty only <paramref name="count"/> tells the rows have changed: Back changes the URL first.
    /// </summary>
    private static async Task FollowAsync(IPage page, List<(string, double)>? timings, string path, Func<Task> act, Uri url, string title, string heading, string count = "")
    {
        await page.EvaluateAsync("""
            ([url, title, heading, count]) => {
                const root = document.documentElement;
                window.navigationStart = undefined;
                addEventListener('click', event => window.navigationStart ??= event.timeStamp, { capture: true, once: true });
                window.arrival = new Promise(resolve => {
                    let bad = 0;
                    const frame = () => {
                        const isStyled = document.querySelector('.page h1, .page h2') && getComputedStyle(root).colorScheme === 'dark' &&
                            getComputedStyle(document.body).backgroundImage !== 'none';
                        if (!isStyled) bad++;
                        const shown = location.href === url && document.title === title &&
                            [...document.querySelectorAll('h1')].some(h1 => h1.textContent.trim() === heading) &&
                            (!count || document.querySelector('#found p')?.textContent === count);
                        // The callback after next runs once the frame with the destination has been produced.
                        if (shown) requestAnimationFrame(() => resolve([performance.now() - window.navigationStart, bad]));
                        else requestAnimationFrame(frame);
                    };
                    requestAnimationFrame(frame);
                });
            }
            """, new[] { url.AbsoluteUri, title, heading, count });
        await act();
        await Assertions.Expect(page).ToHaveURLAsync(url.AbsoluteUri);
        await Assertions.Expect(page).ToHaveTitleAsync(title);
        Assert.True(await page.EvaluateAsync<bool>(IsSameDocument), $"{path} loaded a new document.");
        var arrival = await page.EvaluateAsync<double[]>("() => window.arrival");
        Assert.True(arrival[1] == 0, $"{path} showed {arrival[1]} blank, unstyled or wrong-theme frames.");
        timings?.Add((path, arrival[0]));
    }

    private static async Task GoAsync(IPage page, int delta) =>
        await page.EvaluateAsync("delta => { window.navigationStart = performance.now(); history.go(delta); }", delta);

    private static async Task CheckLinksAsync(IPage page, Uri home, string legacy, List<(string, double)> timings)
    {
        var fullLoad = await page.Context.NewPageAsync();
        await page.GotoAsync(home.AbsoluteUri);
        await page.EvaluateAsync("legacy => localStorage.setItem('household-theme', legacy)", legacy);
        await HomeBrowserCheck.AssertDarkAsync(page);
        await page.EvaluateAsync(MarkDocument);
        var list = new Uri(home, "/items");
        var file = new Uri(home, Assert.IsType<string>(await EventLink(page, FileTitle).GetAttributeAsync("href")));
        var noteItem = new Uri(home, Assert.IsType<string>(await EventLink(page, NoteTitle).GetAttributeAsync("href")));
        var note = new Uri(home, "/notes/" + noteItem.Segments[^1]);
        var edit = new Uri(noteItem.AbsoluteUri + "/edit");
        var delete = new Uri(noteItem.AbsoluteUri + "/delete");

        await ToAsync("Home → Dokumenty", SharedLink(page, "Dokumenty"), list, "Dokumenty", "Dokumenty");
        await ToAsync("Dokumenty → Home (Dzisiaj)", SharedLink(page, "Kalendarz"), home, "Kalendarz", "Kalendarz");
        await ToAsync("Kalendarz → details", EventLink(page, FileTitle), file, FileTitle, FileTitle);
        await ToAsync("Details → Home (Dzisiaj)", SharedLink(page, "Kalendarz"), home, "Kalendarz", "Kalendarz");
        await ToAsync("Kalendarz → note details", EventLink(page, NoteTitle), noteItem, NoteTitle, NoteTitle);
        await ToAsync("Details → note", Link("Pokaż źródło"), note, "Notatka", "Notatka");
        await ToAsync("Note → Home (Wróć do kalendarza)", Link("Wróć do kalendarza"), home, "Kalendarz", "Kalendarz");
        await ToAsync("Home → Dokumenty", SharedLink(page, "Dokumenty"), list, "Dokumenty", "Dokumenty");
        await ToAsync("Dokumenty → details", Link(NoteTitle), noteItem, NoteTitle, NoteTitle);
        await ToAsync("Details → note", Link("Pokaż źródło"), note, "Notatka", "Notatka");
        await FollowAsync(page, timings, "Note → details (Back)", () => GoAsync(page, -1), noteItem, Title(NoteTitle), NoteTitle);
        foreach (var back in new[] { "Szczegóły", "Anuluj" })
        {
            await ToAsync("Details → Popraw dane", Link("Popraw dane"), edit, $"Popraw dane: {NoteTitle}", "Popraw dane");
            await ToAsync($"Popraw dane → details ({back})", Link(back), noteItem, NoteTitle, NoteTitle);
            await ToAsync("Details → delete confirmation", Link("Usuń"), delete, $"Usunąć na zawsze? {NoteTitle}", "Usunąć na zawsze?");
            await ToAsync($"Delete confirmation → details ({back})", Link(back), noteItem, NoteTitle, NoteTitle);
        }
        await ToAsync("Details → Home (Dzisiaj)", SharedLink(page, "Kalendarz"), home, "Kalendarz", "Kalendarz");
        await ToAsync("Home → Dokumenty", SharedLink(page, "Dokumenty"), list, "Dokumenty", "Dokumenty");
        await Assertions.Expect(page.Locator("#found p")).ToHaveTextAsync($"Wszystkie zapisane: {ItemCount}");

        ILocator Link(string name) => page.GetByRole(AriaRole.Link, new() { Name = name, Exact = true });

        async Task ToAsync(string path, ILocator link, Uri url, string title, string heading)
        {
            await FollowAsync(page, timings, path, () => link.ClickAsync(), url, Title(title), heading);
            await HomeBrowserCheck.AssertDarkAsync(page);
            await fullLoad.GotoAsync(url.AbsoluteUri);
            var back = page.Locator("a.back[data-origin] span");
            if (await back.CountAsync() == 1)
            {
                // Only an item opened in place knows the page it came from; a full load always leads back to Kalendarz.
                var label = fullLoad.Locator("a.back[data-origin] span");
                await Assertions.Expect(label).ToHaveTextAsync("Kalendarz");
                await label.EvaluateAsync("(span, name) => span.textContent = name", await back.InnerTextAsync());
            }
            Assert.Equal(await LookAsync(fullLoad), await LookAsync(page));
        }
    }

    private static ILocator EventLink(IPage page, string title) =>
        page.Locator("#month .row").GetByRole(AriaRole.Link, new() { Name = title });

    internal static ILocator SharedLink(IPage page, string name) =>
        page.GetByRole(AriaRole.Navigation, new() { Name = "Główna nawigacja" }).GetByRole(AriaRole.Link,
            // The Dokumenty badge is announced with a space before its comma in Chromium.
            new() { NameRegex = new System.Text.RegularExpressions.Regex($"^{name}( *, bez typu: [0-9]+)?$") });

    internal static string Title(string page) => $"{page} – Household";

    /// <summary>The box, colors and type size of every element, to compare a swapped page with a full load.</summary>
    private static async Task<string> LookAsync(IPage page)
    {
        await page.Mouse.MoveAsync(0, 0);
        return await page.EvaluateAsync<string>("""
            () => [...document.body.querySelectorAll('*')].map(element => {
                const box = element.getBoundingClientRect();
                const style = getComputedStyle(element);
                return [element.tagName, element.className?.baseVal ?? element.className, Math.round(box.x), Math.round(box.y + scrollY),
                    Math.round(box.width), Math.round(box.height), style.color, style.backgroundColor, style.fontSize].join(' ');
            }).join('\n')
            """);
    }

    /// <summary>What a history entry shows: its URL, scroll position, month, selected day and events, or search, type and rows.</summary>
    private static Task<string> EntryAsync(IPage page) => page.EvaluateAsync<string>("""
        () => JSON.stringify([location.href, Math.round(scrollY), document.title,
            document.querySelector('#month-label')?.textContent, document.querySelector('#month .selected')?.dataset.day, [...document.querySelectorAll('#month .row h3')].map(h3 => h3.textContent),
            document.querySelector('#q')?.value, document.querySelector('#type')?.value, document.querySelector('#found p')?.textContent,
            [...document.querySelectorAll('.entry h3 a')].map(link => link.getAttribute('href'))], null, 1)
        """);

    private static async Task ExpectEntryAsync(IPage page, string expected)
    {
        var shown = "";
        for (var attempt = 0; attempt < 100 && shown != expected; attempt++)
        {
            await Task.Delay(50);
            shown = await EntryAsync(page);
        }
        Assert.Equal(expected, shown);
    }

    // Activates the control where it is: Playwright's own click would first scroll the page.
    internal static async Task ActivateAsync(ILocator control) => await control.EvaluateAsync("element => element.click()");

    internal static async Task ScrollToAsync(IPage page, int top) => await page.EvaluateAsync("top => scrollTo({ top, behavior: 'instant' })", top);

    private static async Task CheckHistoryAsync(IPage page, Uri home, List<(string, double)> timings)
    {
        await page.GotoAsync(home.AbsoluteUri);
        await page.EvaluateAsync(MarkDocument);
        var entries = new List<string>();
        ILocator Link(string name) => page.GetByRole(AriaRole.Link, new() { Name = name, Exact = true });

        // `prepare` fills in the form after the entry is noted: values that were never submitted don't come back.
        async Task LeaveAsync(int scroll, ILocator control, ILocator arrived, Func<Task>? prepare = null)
        {
            await ScrollToAsync(page, scroll);
            Assert.Equal(scroll, await page.EvaluateAsync<int>("() => Math.round(scrollY)"));
            entries.Add(await EntryAsync(page));
            if (prepare is not null)
            {
                await prepare();
                await ScrollToAsync(page, scroll);
            }
            await ActivateAsync(control);
            await Assertions.Expect(arrived).ToBeVisibleAsync();
        }

        var month = page.Locator("#month-label");
        var saved = page.GetByRole(AriaRole.Heading, new() { Name = "Dokumenty", Level = 1 });
        var item = page.Locator("#item-title");
        var found = page.Locator("#found p");
        await LeaveAsync(150, Link("Następny miesiąc: styczeń 2027"), month.Filter(new() { HasText = "styczeń 2027" }));
        await LeaveAsync(420, Link("5 stycznia, pokaż wydarzenia"), SelectedDay(page, "2027-01-05"));
        await LeaveAsync(500, Link("Poprzedni miesiąc: grudzień 2026"), month.Filter(new() { HasText = "grudzień 2026" }));
        await LeaveAsync(460, Link("Dziś"), SelectedDay(page, "2026-12-29"));
        await LeaveAsync(610, SharedLink(page, "Dokumenty"), saved);
        await LeaveAsync(90, page.GetByRole(AriaRole.Button, new() { Name = "Szukaj" }), found.Filter(new() { HasText = "Znaleziono" }),
            () => page.GetByRole(AriaRole.Searchbox).FillAsync("pozycja 1"));
        await LeaveAsync(330, page.GetByRole(AriaRole.Button, new() { Name = "Szukaj" }), page.Locator($"#found p:text-is('Znaleziono: {SchoolMatches}')"),
            () => page.GetByRole(AriaRole.Combobox, new() { Name = "Typ" }).SelectOptionAsync(School));
        await LeaveAsync(700, page.Locator(".entry h3 a").Nth(5), item);
        await LeaveAsync(20, SharedLink(page, "Kalendarz"), month);
        // The same two URLs again, at other positions.
        await LeaveAsync(880, SharedLink(page, "Dokumenty"), saved);
        await LeaveAsync(1500, page.Locator(".entry h3 a").Nth(20), item);
        await LeaveAsync(0, SharedLink(page, "Kalendarz"), month);
        await ScrollToAsync(page, 260);
        entries.Add(await EntryAsync(page));

        for (var i = entries.Count - 2; i >= 0; i--)
        {
            await page.EvaluateAsync("() => history.back()");
            await ExpectEntryAsync(page, entries[i]);
        }
        foreach (var entry in entries.Skip(1))
        {
            await page.EvaluateAsync("() => history.forward()");
            await ExpectEntryAsync(page, entry);
        }
        Assert.True(await page.EvaluateAsync<bool>(IsSameDocument));
        // The last step crosses a reload: the entry keeps its position.
        await page.ReloadAsync();
        await ExpectEntryAsync(page, entries[^1]);

        await page.GotoAsync(new Uri(home, "/?month=2026-12&day=2026-12-29").AbsoluteUri);
        await ActivateAsync(Link("Pokaż więcej wydarzeń"));
        var timeline = page.Locator("#month .row");
        await Assertions.Expect(timeline).ToHaveCountAsync(20);
        await ActivateAsync(Link("Następny miesiąc: styczeń 2027"));
        await Assertions.Expect(month).ToHaveTextAsync("styczeń 2027");
        await Assertions.Expect(timeline).ToHaveCountAsync(20);
        var details = timeline.Nth(14).GetByRole(AriaRole.Link);
        await details.ScrollIntoViewIfNeededAsync();
        var longerList = await EntryAsync(page);
        await ActivateAsync(details);
        await Assertions.Expect(item).ToBeVisibleAsync();
        var detailsEntry = await EntryAsync(page);
        await page.EvaluateAsync("() => history.back()");
        await ExpectEntryAsync(page, longerList);
        await page.EvaluateAsync("() => history.forward()");
        await ExpectEntryAsync(page, detailsEntry);
        await page.EvaluateAsync("() => history.back()");
        await ExpectEntryAsync(page, longerList);
        await page.ReloadAsync();
        await ExpectEntryAsync(page, longerList);

        await page.GotoAsync(home.AbsoluteUri);
        await page.EvaluateAsync(MarkDocument);
        var january = new Uri(home, "/?month=2027-01#month");
        await FollowAsync(page, timings, "Home: next month", () => Link("Następny miesiąc: styczeń 2027").ClickAsync(), january, Title("Kalendarz"), "Kalendarz");
        var list = new Uri(home, "/items");
        await SharedLink(page, "Dokumenty").ClickAsync();
        await Assertions.Expect(saved).ToBeVisibleAsync();
        await page.GetByRole(AriaRole.Searchbox).FillAsync("pozycja 1");
        await page.GetByRole(AriaRole.Combobox, new() { Name = "Typ" }).SelectOptionAsync(School);
        var filtered = new Uri(home, "/items?q=pozycja+1&type=" + Uri.EscapeDataString(School).Replace("%20", "+", StringComparison.Ordinal));
        await FollowAsync(page, timings, "Dokumenty: search and type", () => page.GetByRole(AriaRole.Button, new() { Name = "Szukaj" }).ClickAsync(), filtered, Title("Dokumenty"), "Dokumenty", $"Znaleziono: {SchoolMatches}");
        await FollowAsync(page, timings, "Filtered Dokumenty → whole list (Back)", () => GoAsync(page, -1), list, Title("Dokumenty"), "Dokumenty", $"Wszystkie zapisane: {ItemCount}");
        await FollowAsync(page, timings, "Dokumenty → Home (Back)", () => GoAsync(page, -1), january, Title("Kalendarz"), "Kalendarz");
        await FollowAsync(page, timings, "Home → Dokumenty (Forward)", () => GoAsync(page, 1), list, Title("Dokumenty"), "Dokumenty");
        await FollowAsync(page, timings, "Whole list → filtered Dokumenty (Forward)", () => GoAsync(page, 1), filtered, Title("Dokumenty"), "Dokumenty", $"Znaleziono: {SchoolMatches}");
        var first = page.Locator(".entry h3 a").First;
        var firstTitle = await first.InnerTextAsync();
        var firstUrl = new Uri(home, Assert.IsType<string>(await first.GetAttributeAsync("href")));
        await FollowAsync(page, null, "Filtered Dokumenty → details", () => first.ClickAsync(), firstUrl, Title(firstTitle), firstTitle);
        await FollowAsync(page, timings, "Details → filtered Dokumenty (Back)", () => GoAsync(page, -1), filtered, Title("Dokumenty"), "Dokumenty");
        await FollowAsync(page, timings, "Filtered Dokumenty → details (Forward)", () => GoAsync(page, 1), firstUrl, Title(firstTitle), firstTitle);
    }

    private static ILocator SelectedDay(IPage page, string day) => page.Locator($"#month [data-day='{day}'].selected");

    /// <summary>Picks days, arrows and "Dziś" with the keyboard, then walks the same views through history and a reload.</summary>
    private static async Task CheckDaySelectionAsync(IPage page, Uri home)
    {
        await page.GotoAsync(home.AbsoluteUri);
        await page.EvaluateAsync(MarkDocument);
        await page.EvaluateAsync("() => window.besideMonth = ['.app-header', '#notifications'].map(selector => document.querySelector(selector))");
        var selected = page.Locator("#month .selected");
        var label = page.Locator("#month-label");
        var today = page.Locator("#month [data-direction=today]");
        var entries = new List<string>();
        ILocator Day(string day) => page.Locator($"#month [data-day='{day}']");

        await PickAsync(Day("2026-12-20"), "/?month=2026-12&day=2026-12-20#month", "grudzień 2026", "2026-12-20", "Wybrano: 20 grudnia.");
        // Today's cell and "Dziś" have one address, but focus stays on the one that was pressed.
        await PickAsync(Day("2026-12-29"), "/?month=2026-12&day=2026-12-29#month", "grudzień 2026", "2026-12-29", "Wybrano: 29 grudnia.");
        await PickAsync(page.Locator("#month [data-direction=next]"), "/?month=2027-01&day=2026-12-29#month", "styczeń 2027", null, "Wyświetlono: styczeń 2027.");
        await PickAsync(today, "/?month=2026-12&day=2026-12-29#month", "grudzień 2026", "2026-12-29", "Wybrano: 29 grudnia.");
        await PickAsync(page.Locator("#month [data-direction=previous]"), "/?month=2026-11&day=2026-12-29#month", "listopad 2026", null, "Wyświetlono: listopad 2026.");
        await PickAsync(Day("2026-11-07"), "/?month=2026-11&day=2026-11-07#month", "listopad 2026", "2026-11-07", "Wybrano: 7 listopada.");
        Assert.True(await page.EvaluateAsync<bool>(IsSameDocument));

        for (var i = entries.Count - 2; i >= 0; i--)
        {
            await page.EvaluateAsync("() => history.back()");
            await ExpectEntryAsync(page, entries[i]);
            if (i == entries.Count - 3)
            {
                // The focused November day is not in December, so focus moves to the heading.
                await Assertions.Expect(label).ToBeFocusedAsync();
            }
        }
        Assert.True(await page.EvaluateAsync<bool>(IsSameDocument));
        foreach (var entry in entries.Skip(1))
        {
            await page.EvaluateAsync("() => history.forward()");
            await ExpectEntryAsync(page, entry);
            await page.ReloadAsync();
            await ExpectEntryAsync(page, entry);
        }

        async Task PickAsync(ILocator control, string url, string month, string? day, string status)
        {
            // The month is at the top of the page, so focus alone doesn't scroll.
            await ScrollToAsync(page, 64);
            await control.FocusAsync();
            var scroll = await HomeBrowserCheck.ScrollAsync(page);
            Assert.True(scroll > 0);
            await control.PressAsync("Enter");
            await Assertions.Expect(page.Locator("#action-status")).ToHaveTextAsync(status);
            await Assertions.Expect(page).ToHaveURLAsync(new Uri(home, url).AbsoluteUri);
            await Assertions.Expect(label).ToHaveTextAsync(month);
            await Assertions.Expect(selected).ToHaveCountAsync(day is null ? 0 : 1);
            if (day is not null)
            {
                await Assertions.Expect(selected).ToHaveAttributeAsync("data-day", day);
            }
            await Assertions.Expect(control).ToBeFocusedAsync();
            await HomeBrowserCheck.AssertScrollAsync(page, scroll);
            Assert.True(await page.EvaluateAsync<bool>("() => window.besideMonth.every(node => node.isConnected)"));
            entries.Add(await EntryAsync(page));
        }
    }

    // "Wymyślona pozycja 1…" of the first type: multiples of 3 among 1, 10-19 and 100-199.
    private const int SchoolMatches = 3 + 33;

    private static async Task CheckReturnStateAsync(IPage page, Uri home)
    {
        const string read = "() => JSON.stringify(window.householdPages.savedListReturn())";
        var confirm = page.Locator("#confirm-title");
        var item = page.Locator("#item-title");
        ILocator Link(string name) => page.GetByRole(AriaRole.Link, new() { Name = name, Exact = true });
        var search = new Uri(home, "/items?q=pozycja+1&type=" + Uri.EscapeDataString(School).Replace("%20", "+", StringComparison.Ordinal));

        await page.GotoAsync(new Uri(home, "/items").AbsoluteUri);
        await page.EvaluateAsync(MarkDocument);
        await page.GetByRole(AriaRole.Searchbox).FillAsync("pozycja 1");
        await page.GetByRole(AriaRole.Combobox, new() { Name = "Typ" }).SelectOptionAsync(School);
        await page.GetByRole(AriaRole.Button, new() { Name = "Szukaj" }).ClickAsync();
        await Assertions.Expect(page).ToHaveURLAsync(search.AbsoluteUri);
        await ScrollToAsync(page, 640);
        // The third row is "Wymyślona pozycja 18", a file.
        var row = page.GetByRole(AriaRole.Link, new() { Name = "Wymyślona pozycja 18", Exact = true });
        await ActivateAsync(row);
        await Assertions.Expect(item).ToBeVisibleAsync();
        var expected = $$"""{"url":"{{search.PathAndQuery}}","scrollY":640}""";

        await Link("Usuń").ClickAsync();
        await ExpectReturnAsync(expected);
        await Link("Anuluj").ClickAsync();
        await Assertions.Expect(item).ToBeVisibleAsync();
        await Link("Popraw dane").ClickAsync();
        await Link("Anuluj").ClickAsync();
        await Assertions.Expect(item).ToBeVisibleAsync();
        await Link("Usuń").ClickAsync();
        await ExpectReturnAsync(expected);
        Assert.True(await page.EvaluateAsync<bool>(IsSameDocument));

        // Leaving for the original file ends the document, but not the entry.
        await Link("Szczegóły").ClickAsync();
        await Assertions.Expect(item).ToBeVisibleAsync();
        var original = await page.RunAndWaitForResponseAsync(() => Link("Pokaż źródło").ClickAsync(), response => response.Url.Contains("/sources/", StringComparison.Ordinal));
        Assert.Equal("image/png", original.Headers["content-type"]);
        await page.GoBackAsync();
        await Assertions.Expect(item).ToBeVisibleAsync();
        await Link("Usuń").ClickAsync();
        await ExpectReturnAsync(expected);
        var confirmation = page.Url;

        // Opened from Home, the same kind of item has no list to return to.
        await page.GotoAsync(home.AbsoluteUri);
        await EventLink(page, FileTitle).ClickAsync();
        await Link("Usuń").ClickAsync();
        await ExpectReturnAsync("null");
        await page.GotoAsync(confirmation);
        await ExpectReturnAsync("null");

        async Task ExpectReturnAsync(string state)
        {
            await Assertions.Expect(confirm).ToBeVisibleAsync();
            var before = (page.Url, await page.EvaluateAsync<int>("history.length"));
            Assert.Equal(state, await page.EvaluateAsync<string>(read));
            Assert.Equal(before, (page.Url, await page.EvaluateAsync<int>("history.length")));
            await Assertions.Expect(confirm).ToBeVisibleAsync();
        }
    }

    private static async Task CheckNativeLinksAsync(IPage page, Uri home)
    {
        await page.GotoAsync(new Uri(home, "/items").AbsoluteUri);
        await page.EvaluateAsync(MarkDocument);
        await page.GetByRole(AriaRole.Link, new() { Name = "Kalendarz", Exact = true }).ClickAsync();
        await page.GetByRole(AriaRole.Link, new() { Name = "30 grudnia, pokaż wydarzenia" }).ClickAsync();
        await Assertions.Expect(SelectedDay(page, "2026-12-30")).ToBeInViewportAsync();
        await page.GetByRole(AriaRole.Link, new() { Name = "Płatności", Exact = true }).ClickAsync();
        await Assertions.Expect(page.Locator("#payments")).ToBeInViewportAsync();
        Assert.True(await page.EvaluateAsync<bool>(IsSameDocument));

        var url = page.Url;
        foreach (var modifier in new[] { KeyboardModifier.Control, KeyboardModifier.Meta })
        {
            // Headless Chromium on Linux opens a tab for Ctrl only; with Meta the script must still leave the click alone.
            var link = page.GetByRole(AriaRole.Link, new() { Name = "Dokumenty", Exact = true });
            if (modifier == KeyboardModifier.Control)
            {
                var tab = await page.Context.RunAndWaitForPageAsync(() => link.ClickAsync(new() { Modifiers = [modifier] }));
                await Assertions.Expect(tab).ToHaveURLAsync(new Uri(home, "/items").AbsoluteUri);
                await tab.CloseAsync();
                Assert.Equal(url, page.Url);
                Assert.True(await page.EvaluateAsync<bool>(IsSameDocument));
            }
            else
            {
                Assert.False(await link.EvaluateAsync<bool>("""
                    link => {
                        let handled;
                        addEventListener('click', event => { handled = event.defaultPrevented; event.preventDefault(); }, { once: true });
                        link.dispatchEvent(new MouseEvent('click', { bubbles: true, cancelable: true, metaKey: true }));
                        return handled;
                    }
                    """));
            }
        }

        await GoAsync(page, -1);
        await Assertions.Expect(SelectedDay(page, "2026-12-30")).ToBeVisibleAsync();
        await EventLink(page, FileTitle).ClickAsync();
        await page.GetByRole(AriaRole.Link, new() { Name = "Popraw dane", Exact = true }).ClickAsync();
        var source = await page.Context.RunAndWaitForPageAsync(() =>
            page.GetByRole(AriaRole.Link, new() { Name = "Pokaż źródło w nowej karcie" }).ClickAsync());
        await source.WaitForURLAsync("**/sources/*");
        await source.CloseAsync();
        Assert.EndsWith("/edit", page.Url, StringComparison.Ordinal);
        Assert.True(await page.EvaluateAsync<bool>(IsSameDocument));
    }

    private static async Task CheckSharedNavigationAsync(IPage page, Uri home)
    {
        var nav = page.GetByRole(AriaRole.Navigation, new() { Name = "Główna nawigacja" });
        foreach (var (width, height) in new[] { (375, 800), (1280, 900) })
        {
            await page.SetViewportSizeAsync(width, height);
            await page.GotoAsync(home.AbsoluteUri);
            await page.EvaluateAsync(MarkDocument);
            await Assertions.Expect(nav.GetByRole(AriaRole.Link)).ToHaveTextAsync(["Kalendarz", "Płatności", "Dodaj", "Dokumenty", "Zapytaj"]);
            await Assertions.Expect(nav).ToHaveCSSAsync("position", width == 375 ? "fixed" : "static");
            await AssertActiveAsync("Kalendarz");
            await page.Locator("#month [data-day='2026-12-30']").PressAsync("Enter");
            await Assertions.Expect(SelectedDay(page, "2026-12-30")).ToBeVisibleAsync();
            var selected = page.Url;
            var payments = new Uri(home, "/payments");
            await FollowAsync(page, null, "Kalendarz → Płatności", () => SharedLink(page, "Płatności").ClickAsync(), payments, Title("Płatności"), "Płatności");
            await AssertActiveAsync("Płatności");
            if (width == 375)
            {
                var lastRow = page.Locator("#payments-list li").Last;
                var button = lastRow.GetByRole(AriaRole.Button);
                await lastRow.GetByRole(AriaRole.Link).FocusAsync();
                await page.Keyboard.PressAsync("Tab");
                await Assertions.Expect(button).ToBeFocusedAsync();
                var focused = await HomeBrowserCheck.BoxAsync(button);
                Assert.True(focused.Y >= 0 && focused.Y + focused.Height <= (await HomeBrowserCheck.BoxAsync(nav)).Y);
            }
            await HomeBrowserCheck.AssertNoOverflowAsync(page);
            await GoAsync(page, -1);
            await Assertions.Expect(page).ToHaveURLAsync(selected);
            await Assertions.Expect(SelectedDay(page, "2026-12-30")).ToBeVisibleAsync();
            await AssertActiveAsync("Kalendarz");
            await FollowAsync(page, null, "Płatności (Forward)", () => GoAsync(page, 1), payments, Title("Płatności"), "Płatności");
            await AssertActiveAsync("Płatności");

            var add = new Uri(home, HomeClient.AddPath);
            var ask = new Uri(home, "/ask");
            await FollowAsync(page, null, "Płatności → Dodaj", () => SharedLink(page, "Dodaj").ClickAsync(), add, Title("Dodaj"), "Dodaj");
            await AssertActiveAsync("Dodaj");
            await Assertions.Expect(page.Locator("#intake")).ToBeInViewportAsync();
            await HomeBrowserCheck.AssertNoOverflowAsync(page);
            await FollowAsync(page, null, "Dodaj → Zapytaj", () => SharedLink(page, "Zapytaj").ClickAsync(), ask, Title("Zapytaj"), "Zapytaj");
            await AssertActiveAsync("Zapytaj");
            await Assertions.Expect(page.Locator("#ask")).ToBeInViewportAsync();
            await HomeBrowserCheck.AssertNoOverflowAsync(page);
            await FollowAsync(page, null, "Dodaj (Back)", () => GoAsync(page, -1), add, Title("Dodaj"), "Dodaj");
            await AssertActiveAsync("Dodaj");
            await FollowAsync(page, null, "Zapytaj (Forward)", () => GoAsync(page, 1), ask, Title("Zapytaj"), "Zapytaj");
            await AssertActiveAsync("Zapytaj");

            // An item's back link leads to the page it was opened from.
            await SharedLink(page, "Dokumenty").ClickAsync();
            await Assertions.Expect(page).ToHaveTitleAsync(Title("Dokumenty"));
            await AssertActiveAsync("Dokumenty");
            await page.Locator(".entry h3 a").First.ClickAsync();
            await Assertions.Expect(page.Locator("#item-title")).ToBeVisibleAsync();
            await Assertions.Expect(page.Locator("a.back")).ToHaveTextAsync("Dokumenty");
            await page.Locator("a.back").ClickAsync();
            await Assertions.Expect(page).ToHaveURLAsync(new Uri(home, "/items").AbsoluteUri);
            var bell = page.Locator("#notifications");
            await bell.Locator("> summary").ClickAsync();
            await Assertions.Expect(bell.Locator(".panel")).ToBeVisibleAsync();
            await page.Keyboard.PressAsync("Escape");
            await Assertions.Expect(bell.Locator(".panel")).ToBeHiddenAsync();
            await Assertions.Expect(bell.Locator("> summary")).ToBeFocusedAsync();
            await page.Keyboard.PressAsync("Enter");
            await page.Locator(".account > summary").PressAsync("Enter");
            await Assertions.Expect(bell.Locator(".panel")).ToBeHiddenAsync();
            await Assertions.Expect(page.GetByRole(AriaRole.Button, new() { Name = "Wyloguj się" })).ToBeVisibleAsync();
            Assert.True(await page.EvaluateAsync<bool>(IsSameDocument));
            await HomeBrowserCheck.AssertNoOverflowAsync(page);
        }

        async Task AssertActiveAsync(string name)
        {
            await Assertions.Expect(nav.Locator("[aria-current=page]")).ToHaveTextAsync(name);
            var active = SharedLink(page, name);
            var mark = (await active.Locator(".mark").IsVisibleAsync()) ? active.Locator(".mark") : active;
            await Assertions.Expect(mark).ToHaveCSSAsync("background-color", "rgb(255, 216, 77)");
        }
    }

    private static async Task CheckControlsAsync(IPage page, Uri home)
    {
        var upload = Directory.CreateTempSubdirectory();
        try
        {
            var oversized = Path.Combine(upload.FullName, "oversized.pdf");
            await using (var file = File.Create(oversized))
            {
                file.SetLength(30_000_001);
            }
            ILocator Link(string name) => page.GetByRole(AriaRole.Link, new() { Name = name, Exact = true });
            await page.GotoAsync(new Uri(home, "/items").AbsoluteUri);
            await page.EvaluateAsync(MarkDocument);
            for (var visit = 0; visit < 2; visit++)
            {
                await SharedLink(page, "Dodaj").ClickAsync();
                var note = page.GetByLabel("Wpisz notatkę");
                await Assertions.Expect(note).ToHaveValueAsync("");
                await page.Locator("#file").SetInputFilesAsync(oversized);
                await Assertions.Expect(page.Locator("#file-name")).ToHaveTextAsync("oversized.pdf");
                await note.FillAsync("Notatka do zachowania");
                await page.GetByRole(AriaRole.Button, new() { Name = "Dodaj do kalendarza" }).ClickAsync();
                await Assertions.Expect(page.Locator(".notice[role=alert]")).ToHaveCountAsync(1);
                await Assertions.Expect(page.Locator(".notice[role=alert]")).ToContainTextAsync("Wybierz plik albo notatkę");
                await Assertions.Expect(note).ToHaveValueAsync("Notatka do zachowania");

                await SharedLink(page, "Kalendarz").ClickAsync();
                await EventLink(page, FileTitle).ClickAsync();
                await Link("Popraw dane").ClickAsync();
                var rows = page.Locator("[data-draft=event] [data-row]");
                await Assertions.Expect(rows).ToHaveCountAsync(1);
                var add = page.GetByRole(AriaRole.Button, new() { Name = "Dodaj wydarzenie" });
                await add.PressAsync("Enter");
                await Assertions.Expect(rows).ToHaveCountAsync(2);
                await Assertions.Expect(rows.Last.GetByLabel("Nazwa", new() { Exact = true })).ToBeFocusedAsync();
                await page.GetByRole(AriaRole.Button, new() { Name = "Usuń wydarzenie 2", Exact = true }).PressAsync("Enter");
                await Assertions.Expect(rows).ToHaveCountAsync(1);
                await Assertions.Expect(add).ToBeFocusedAsync();
                await page.GetByRole(AriaRole.Button, new() { Name = "Usuń wydarzenie 1", Exact = true }).PressAsync("Enter");
                var restore = page.GetByRole(AriaRole.Button, new() { Name = "Przywróć wydarzenie 1" });
                await Assertions.Expect(restore).ToBeFocusedAsync();
                await restore.PressAsync("Enter");
                await Assertions.Expect(page.GetByRole(AriaRole.Button, new() { Name = "Usuń wydarzenie 1", Exact = true })).ToBeFocusedAsync();
                await Link("Anuluj").ClickAsync();
            }
            await SharedLink(page, "Kalendarz").ClickAsync();
            await HomeBrowserCheck.AssertDarkAsync(page);
            Assert.True(await page.EvaluateAsync<bool>(IsSameDocument));
            await page.ReloadAsync();
            await HomeBrowserCheck.AssertDarkAsync(page);
        }
        finally
        {
            upload.Delete(recursive: true);
        }
    }

    /// <summary>A document is still being read when the user leaves Dodaj: its result reaches the Kalendarz they open.</summary>
    private static async Task CheckReadingAcrossPagesAsync(IPage page, Uri home, BrowserReviewHost.ReadingGate reading)
    {
        var add = new Uri(home, HomeClient.AddPath).AbsoluteUri;
        try
        {
            await page.GotoAsync(add);
            await page.EvaluateAsync(MarkDocument);
            await page.Locator("#file").SetInputFilesAsync(HomeClient.FixturePath("image.png"));
            await page.Locator("#intake button[type=submit]").ClickAsync();
            await reading.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await SharedLink(page, "Dokumenty").ClickAsync();
            await Assertions.Expect(page.Locator("#saved-search, #results").First).ToBeAttachedAsync();
            await SharedLink(page, "Kalendarz").ClickAsync();
            await Assertions.Expect(page.Locator("#month")).ToBeVisibleAsync();
            await Assertions.Expect(page.Locator("#month")).Not.ToContainTextAsync("Spis licznika");
            reading.Release.TrySetResult();
            await Assertions.Expect(page.Locator("#month")).ToContainTextAsync("Spis licznika");
            await Assertions.Expect(page.Locator(".app-nav .count")).ToHaveTextAsync("1, bez typu: 1");
            await SharedLink(page, "Płatności").ClickAsync();
            await Assertions.Expect(page.Locator("#payments")).ToContainTextAsync("Nowy rachunek");
            await SharedLink(page, "Dodaj").ClickAsync();

            // An intake that fails after its Dodaj is gone must not raise an error on the page shown now.
            var failed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var fail = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            await page.RouteAsync(add, async route =>
            {
                if (route.Request.Method != "POST")
                {
                    await route.ContinueAsync();
                    return;
                }
                await fail.Task;
                await route.AbortAsync();
                failed.TrySetResult();
            });
            await page.GetByLabel("Wpisz notatkę").FillAsync("Notatka bez odpowiedzi");
            await page.Locator("#intake button[type=submit]").ClickAsync();
            await SharedLink(page, "Dokumenty").ClickAsync();
            await Assertions.Expect(page).ToHaveTitleAsync(Title("Dokumenty"));
            fail.TrySetResult();
            await failed.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await SharedLink(page, "Kalendarz").ClickAsync();
            await Assertions.Expect(page.Locator("#month")).ToBeVisibleAsync();
            Assert.True(await page.EvaluateAsync<bool>(IsSameDocument));
        }
        finally
        {
            reading.Release.TrySetResult();
        }
    }

    private static async Task CheckFailedSwapAsync(IPage page, Uri home)
    {
        await page.GotoAsync(home.AbsoluteUri);
        await page.EvaluateAsync(MarkDocument);
        await page.RouteAsync("**/items", route =>
            route.Request.Headers.ContainsKey("x-household-region") ? route.AbortAsync() : route.ContinueAsync());
        await page.GetByRole(AriaRole.Link, new() { Name = "Dokumenty", Exact = true }).ClickAsync();
        await Assertions.Expect(page.Locator("#found p")).ToHaveTextAsync($"Wszystkie zapisane: {ItemCount}");
        Assert.False(await page.EvaluateAsync<bool>(IsSameDocument));
    }

    private static async Task CheckWithoutScriptsAsync(IPage page, Uri home)
    {
        ILocator Link(string name) => page.GetByRole(AriaRole.Link, new() { Name = name, Exact = true });
        await page.GotoAsync(home.AbsoluteUri);
        await HomeBrowserCheck.AssertDarkAsync(page);
        await SharedLink(page, "Płatności").ClickAsync();
        await Assertions.Expect(page.Locator("#payments")).ToBeVisibleAsync();
        await HomeBrowserCheck.AssertDarkAsync(page);
        foreach (var name in new[] { "Dodaj", "Zapytaj" })
        {
            await SharedLink(page, name).ClickAsync();
            await Assertions.Expect(page).ToHaveTitleAsync(Title(name));
            await Assertions.Expect(page.Locator(".app-nav [aria-current=page]")).ToHaveTextAsync(name);
            await HomeBrowserCheck.AssertDarkAsync(page);
        }
        await SharedLink(page, "Dokumenty").ClickAsync();
        await HomeBrowserCheck.AssertDarkAsync(page);
        await page.GetByRole(AriaRole.Searchbox).FillAsync("pozycja 1");
        await page.GetByRole(AriaRole.Combobox, new() { Name = "Typ" }).SelectOptionAsync(School);
        await page.GetByRole(AriaRole.Button, new() { Name = "Szukaj" }).ClickAsync();
        await Assertions.Expect(page.Locator("#found p")).ToHaveTextAsync($"Znaleziono: {SchoolMatches}");
        await page.Locator(".entry h3 a").First.ClickAsync();
        foreach (var back in new[] { "Szczegóły", "Anuluj" })
        {
            await Link("Popraw dane").ClickAsync();
            await Assertions.Expect(page.Locator("#edit-title")).ToBeVisibleAsync();
            await HomeBrowserCheck.AssertDarkAsync(page);
            await Link(back).ClickAsync();
            await Link("Usuń").ClickAsync();
            await Assertions.Expect(page.Locator("#confirm-title")).ToBeVisibleAsync();
            await HomeBrowserCheck.AssertDarkAsync(page);
            await Link(back).ClickAsync();
            await Assertions.Expect(page.Locator("#item-title")).ToBeVisibleAsync();
        }
        await SharedLink(page, "Kalendarz").ClickAsync();
        await EventLink(page, NoteTitle).ClickAsync();
        await HomeBrowserCheck.AssertDarkAsync(page);
        await Link("Pokaż źródło").ClickAsync();
        await HomeBrowserCheck.AssertDarkAsync(page);
        await Assertions.Expect(page.Locator(".note-text")).ToContainTextAsync(NoteTitle);
        await Link("Wróć do kalendarza").ClickAsync();
        var month = page.Locator("#month-label");
        await Assertions.Expect(month).ToBeVisibleAsync();
        await Link("30 grudnia, pokaż wydarzenia").ClickAsync();
        await Assertions.Expect(SelectedDay(page, "2026-12-30")).ToBeVisibleAsync();
        await Assertions.Expect(page.Locator("#month .row.lead .when")).ToContainTextAsync("30 grudnia");
        await Link("Następny miesiąc: styczeń 2027").ClickAsync();
        await Assertions.Expect(month).ToHaveTextAsync("styczeń 2027");
        await Assertions.Expect(page.Locator("#month .selected")).ToHaveCountAsync(0);
        await Link("Dziś").ClickAsync();
        await Assertions.Expect(month).ToHaveTextAsync("grudzień 2026");
        await Assertions.Expect(SelectedDay(page, "2026-12-29")).ToBeVisibleAsync();
        await Assertions.Expect(page.Locator("#month .row.lead .when")).ToContainTextAsync("29 grudnia");
        foreach (var path in new[] { "/sign-in", "/sign-in?result=refused", "/sign-in?result=failed" })
        {
            await page.GotoAsync(new Uri(home, path).AbsoluteUri);
            await HomeBrowserCheck.AssertDarkAsync(page);
        }
    }

    /// <param name="timings">Null when scripts are off: the link then loads Dodaj as a new document.</param>
    private static async Task CheckEmptyListAsync(IPage page, Uri home, List<(string, double)>? timings)
    {
        await page.GotoAsync(new Uri(home, "/items").AbsoluteUri);
        var link = page.GetByRole(AriaRole.Link, new() { Name = "Dodaj notatkę lub dokument" });
        var intake = new Uri(home, HomeClient.AddPath);
        if (timings is null)
        {
            await link.ClickAsync();
        }
        else
        {
            await page.EvaluateAsync(MarkDocument);
            await FollowAsync(page, timings, "Empty Dokumenty → Dodaj", () => link.ClickAsync(), intake, Title("Dodaj"), "Dodaj");
        }
        await Assertions.Expect(page).ToHaveURLAsync(intake.AbsoluteUri);
        await Assertions.Expect(page.Locator("#note")).ToBeInViewportAsync();
        Assert.True((await page.Locator("#intake").BoundingBoxAsync())?.Y < 400);
    }
}
