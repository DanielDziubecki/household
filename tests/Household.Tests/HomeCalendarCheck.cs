using System.Collections.Concurrent;
using Household.Web.Data;
using Household.Web.Extraction;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using Xunit;

namespace Household.Tests;

/// <summary>The approved states of the one calendar on Home, on 10 May 2027 in Warsaw: May 2027 has six week rows.</summary>
internal static class HomeCalendarCheck
{
    private const string Nearest = "Dentysta Oli, kontrola po leczeniu";
    private const string PastDay = "/?month=2027-05&day=2027-05-04";
    private static readonly (int Width, int Height)[] Sizes = [(375, 800), (1280, 900)];

    private static readonly (string Title, DateOnly Date, TimeOnly? Time)[] Past =
    [
        ("Wyjazd majowy", new(2027, 5, 2), null),
        ("Wywiadówka klasy 3b", new(2027, 5, 4), new(18, 0)),
        ("Serwis pieca", new(2027, 5, 6), new(9, 30)),
    ];

    private static readonly (string Title, DateOnly Date, TimeOnly? Time)[] Upcoming =
    [
        (Nearest, new(2027, 5, 12), new(17, 30)),
        ("Urodziny babci Krystyny", new(2027, 5, 15), new(14, 0)),
        ("Przegląd techniczny samochodu", new(2027, 5, 18), new(8, 15)),
        ("Zebranie w sprawie wycieczki klasy 3b do Torunia", new(2027, 5, 18), new(17, 30)),
        ("Koncert w filharmonii", new(2027, 5, 22), new(19, 30)),
        ("Odczyt liczników wody i ciepła w całym budynku, proszę udostępnić łazienkę oraz szafkę pod zlewem w kuchni", new(2027, 5, 27), null),
        ("Dzień Dziecka w przedszkolu Kuby", new(2027, 6, 1), new(10, 0)),
        ("Szczepienie kota", new(2027, 6, 9), new(12, 0)),
        ("Wizyta kominiarza", new(2027, 6, 17), new(9, 0)),
        ("Zjazd rodzinny w Kazimierzu", new(2027, 9, 4), new(12, 0)),
        ("Wymiana opon", new(2027, 10, 1), null),
        ("Szczepienie na grypę", new(2027, 10, 2), null),
        ("Dzień Nauczyciela", new(2027, 10, 14), null),
        ("Przegląd gaśnic", new(2027, 11, 3), null),
        ("Andrzejki w szkole", new(2027, 11, 29), null),
        ("Mikołajki", new(2027, 12, 6), null),
        ("Jasełka", new(2027, 12, 17), null),
        ("Bal karnawałowy", new(2028, 1, 22), null),
        ("Ferie zimowe", new(2028, 2, 7), null),
        ("Dzień Kobiet w przedszkolu", new(2028, 3, 8), null),
        ("Przegląd rowerów", new(2028, 4, 1), null),
        ("Odnowienie paszportu", new(2028, 5, 9), null),
    ];

    public static async Task RunAsync(IBrowser browser)
    {
        await using var database = new PostgresFixture();
        await database.InitializeAsync();
        await using var host = BrowserReviewHost.Create(database.ConnectionString, SourceStatus.Succeeded, new MayClock());
        using var client = host.CreateClient();
        var home = Assert.IsType<Uri>(client.BaseAddress);
        await InEveryLookAsync(browser, home, "/", CheckNoEventsAsync);
        await SeedAsync(host);
        await InEveryLookAsync(browser, home, "/", CheckManyEventsAsync);
        await InEveryLookAsync(browser, home, PastDay, CheckPastDayAsync);
        await InEveryLookAsync(browser, home, "/?month=2028-06&day=2028-06-20", CheckNothingAfterAsync);
        await PageNavigationCheck.InNewContextAsync(browser, page => CheckPagingToTheEndAsync(page, home));
        // Last, because it changes the saved events.
        await PageNavigationCheck.InNewContextAsync(browser, page => CheckMoreAfterSavedEventsChangedAsync(page, home, host));
        await CheckSharingAsync(browser);
    }

    private static async Task InEveryLookAsync(IBrowser browser, Uri home, string path, Func<IPage, Task> check)
    {
        foreach (var (width, height) in Sizes)
        {
            foreach (var theme in new[] { "light", "dark" })
            {
                await using var context = await browser.NewContextAsync(new() { ViewportSize = new() { Width = width, Height = height } });
                await context.AddInitScriptAsync($"localStorage.setItem('household-theme', '{theme}')");
                var page = await context.NewPageAsync();
                var errors = new ConcurrentQueue<string>();
                page.PageError += (_, error) => errors.Enqueue(error);
                await page.GotoAsync(new Uri(home, path).AbsoluteUri);
                await Assertions.Expect(page.GetByRole(AriaRole.Radio, new() { Name = theme == "dark" ? "Ciemny" : "Jasny" })).ToBeCheckedAsync();

                await Assertions.Expect(page.Locator(".events > .card")).ToHaveCountAsync(1);
                await Assertions.Expect(page.GetByText("Najbliższe 7 dni")).ToHaveCountAsync(0);
                foreach (var control in await page.Locator("#month .month-nav a, #month .days a, #month .shared-toggle").AllAsync())
                {
                    var target = await HomeBrowserCheck.BoxAsync(control);
                    Assert.True(target is { Width: >= 43.9f, Height: >= 43.9f }, $"A calendar control is only {target.Width} x {target.Height}.");
                }
                var grid = await HomeBrowserCheck.BoxAsync(page.Locator("#month .days"));
                Assert.True((await HomeBrowserCheck.BoxAsync(page.Locator("#month .from"))).Y >= grid.Y + grid.Height);
                var month = await HomeBrowserCheck.BoxAsync(page.Locator("#month"));
                var payments = await HomeBrowserCheck.BoxAsync(page.Locator("#payments"));
                var ask = await HomeBrowserCheck.BoxAsync(page.Locator("#ask"));
                // Ask comes first: above the calendar on a phone, on top of the right column on a desktop.
                Assert.True(width < 960 ? month.Y >= ask.Y + ask.Height : ask.X >= month.X + month.Width && ask.Y == month.Y);
                Assert.True(width < 960 ? payments.Y >= month.Y + month.Height : payments.X == ask.X && payments.Y >= ask.Y + ask.Height);
                Assert.True((await HomeBrowserCheck.BoxAsync(page.Locator("#intake"))).Y >= payments.Y + payments.Height);
                await HomeBrowserCheck.AssertNoOverflowAsync(page);
                await check(page);
                Assert.Empty(errors);
            }
        }
    }

    private static async Task CheckManyEventsAsync(IPage page)
    {
        await Assertions.Expect(page.Locator("#untyped, .notice")).ToHaveCountAsync(0);
        await Assertions.Expect(page.Locator("#month .days tbody tr")).ToHaveCountAsync(6);
        await Assertions.Expect(page.Locator("#month .row h3")).ToHaveTextAsync(Upcoming.Take(10).Select(item => item.Title));
        var lead = page.Locator("#month .row").First;
        await Assertions.Expect(lead.Locator(".when")).ToHaveTextAsync("środa, 12 maja 17:30");
        var titleSize = await FontSizeAsync(lead.Locator("h3"));
        Assert.True(titleSize > await FontSizeAsync(page.Locator("#month .row h3").Nth(1)));
        Assert.True(titleSize >= await FontSizeAsync(page.Locator("#month-label")));

        await AssertFirstEventVisibleAsync(page);
    }

    private static async Task AssertFirstEventVisibleAsync(IPage page)
    {
        var lead = page.Locator("#month .row").First;
        // Nothing here may scroll the page first: this is what the first look at the calendar shows.
        Assert.Equal(0, await HomeBrowserCheck.ScrollAsync(page));
        foreach (var part in new[] { lead.Locator("h3"), lead.Locator(".when") })
        {
            // Every line of the text itself, not only the element's box, and nothing cut off inside it.
            Assert.True(await part.EvaluateAsync<bool>("""
                element => {
                    const text = document.createRange();
                    text.selectNodeContents(element);
                    const lines = [...text.getClientRects()];
                    const card = element.closest('.card').getBoundingClientRect();
                    // On a phone the approved Ask card stands above the calendar; only its own height may push the event down.
                    const ask = card.top - document.querySelector('#ask').getBoundingClientRect().top;
                    return lines.length > 0 && element.scrollWidth <= element.clientWidth && element.scrollHeight <= element.clientHeight + 1 &&
                        lines.every(line => line.top >= 0 && line.bottom - ask <= innerHeight && line.left >= card.left && line.right <= card.right);
                }
                """), "The nearest event must be fully visible in the first look at the calendar.");
        }
        Assert.Equal(0, await HomeBrowserCheck.ScrollAsync(page));
    }

    private static async Task CheckPastDayAsync(IPage page)
    {
        var selected = page.Locator("#month .selected");
        var today = page.Locator("#month .days [aria-current=date]");
        await Assertions.Expect(selected).ToHaveAccessibleNameAsync("4 maja, wybrany, pokaż wydarzenia");
        await Assertions.Expect(today).ToHaveAccessibleNameAsync("10 maja, dzisiaj");
        Assert.NotEqual(await BackgroundAsync(selected), await BackgroundAsync(today));
        Assert.Equal("solid", await selected.EvaluateAsync<string>("day => getComputedStyle(day, '::before').borderTopStyle"));
        await Assertions.Expect(page.Locator("#month .from")).ToHaveTextAsync("Wydarzenia od 4 maja");
        await Assertions.Expect(page.Locator("#month .row h3")).ToHaveTextAsync(Past.Skip(1).Concat(Upcoming).Take(10).Select(item => item.Title));
        await Assertions.Expect(page.Locator("#month [data-day='2027-05-02']")).ToHaveClassAsync("has-events");
        await Assertions.Expect(page.Locator("#month .row h3").First).ToHaveCSSAsync("font-weight", "400");
    }

    private static async Task CheckNoEventsAsync(IPage page)
    {
        var month = page.Locator("#month");
        await Assertions.Expect(month.Locator(".none")).ToHaveTextAsync("Nie ma jeszcze żadnych wydarzeń.");
        await Assertions.Expect(month.Locator(".hint")).ToContainTextAsync("Wpisz notatkę albo dodaj PDF");
        await Assertions.Expect(month.Locator(".row, .has-events, .more")).ToHaveCountAsync(0);
        await month.Locator("[data-direction=next]").PressAsync("Enter");
        await Assertions.Expect(month.Locator("#month-label")).ToHaveTextAsync("czerwiec 2027");
        await month.Locator("[data-direction=today]").PressAsync("Enter");
        await Assertions.Expect(month.Locator("#month-label")).ToHaveTextAsync("maj 2027");
        await Assertions.Expect(month.Locator(".selected")).ToHaveAttributeAsync("data-day", "2027-05-10");
        await Assertions.Expect(month.Locator(".none")).ToHaveTextAsync("Nie ma jeszcze żadnych wydarzeń.");
    }

    private static async Task CheckNothingAfterAsync(IPage page)
    {
        var month = page.Locator("#month");
        await Assertions.Expect(month.Locator(".none")).ToHaveTextAsync("Od wybranego dnia nie ma wydarzeń.");
        await Assertions.Expect(month.Locator(".hint, .row, .more")).ToHaveCountAsync(0);
    }

    private static async Task CheckPagingToTheEndAsync(IPage page, Uri home)
    {
        await page.GotoAsync(new Uri(home, PastDay).AbsoluteUri);
        await page.EvaluateAsync(PageNavigationCheck.MarkDocument);
        var titles = page.Locator("#month .row h3");
        var more = page.GetByRole(AriaRole.Link, new() { Name = "Pokaż więcej wydarzeń" });
        var expected = Past.Skip(1).Concat(Upcoming).Select(item => item.Title).ToArray();
        Assert.Equal(24, expected.Length);
        foreach (var shown in new[] { 10, 20, 24 })
        {
            await Assertions.Expect(titles).ToHaveTextAsync(expected.Take(shown));
            await Assertions.Expect(page.Locator("#month-label")).ToHaveTextAsync("maj 2027");
            await Assertions.Expect(page.Locator("#month .selected")).ToHaveAttributeAsync("data-day", "2027-05-04");
            await Assertions.Expect(more).ToHaveCountAsync(shown < 24 ? 1 : 0);
            if (shown < 24)
            {
                await more.PressAsync("Enter");
            }
        }
        Assert.True(await page.EvaluateAsync<bool>(PageNavigationCheck.IsSameDocument));
    }

    /// <summary>Another member removes a listed event while Home is open.</summary>
    private static async Task CheckMoreAfterSavedEventsChangedAsync(IPage page, Uri home, IntakeHost host)
    {
        await page.GotoAsync(home.AbsoluteUri);
        await page.EvaluateAsync(PageNavigationCheck.MarkDocument);
        var month = page.Locator("#month");
        var titles = month.Locator(".row h3");
        var more = page.GetByRole(AriaRole.Link, new() { Name = "Pokaż więcej wydarzeń" });
        var draft = page.GetByLabel("Wpisz notatkę");
        await draft.FillAsync("Niedokończona notatka");
        using (var scope = host.Services.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<HouseholdDbContext>();
            Assert.Equal(1, await store.Events.IgnoreQueryFilters().Where(item => item.Title == "Koncert w filharmonii").ExecuteDeleteAsync());
        }
        var left = Upcoming.Select(item => item.Title).Where(title => title != "Koncert w filharmonii").ToArray();
        await more.FocusAsync();
        var scroll = await HomeBrowserCheck.ScrollAsync(page);
        Assert.True(scroll > 0);

        await more.PressAsync("Enter");

        await Assertions.Expect(titles).ToHaveTextAsync(left.Take(20));
        await HomeBrowserCheck.AssertScrollAsync(page, scroll);
        await Assertions.Expect(month.GetByRole(AriaRole.Alert)).ToHaveCountAsync(0);
        // The first event that wasn't on the page before.
        await Assertions.Expect(month.Locator(".row").Nth(9)).ToBeFocusedAsync();
        await Assertions.Expect(draft).ToHaveValueAsync("Niedokończona notatka");
        await more.PressAsync("Enter");
        await Assertions.Expect(titles).ToHaveTextAsync(left);
        await Assertions.Expect(more).ToHaveCountAsync(0);
        Assert.True(await page.EvaluateAsync<bool>(PageNavigationCheck.IsSameDocument));
        await page.ReloadAsync();
        await Assertions.Expect(titles).ToHaveTextAsync(left);
    }

    private const string Private = "Prywatne";
    private const string SharedByYou = "Udostępnione przez Ciebie";
    private const string SharedByOther = "Udostępnione przez drugą osobę";
    private const string Hidden = "shared=hidden";

    private static readonly (string Title, DateOnly Date, string Label)[] Mixed =
    [
        (Nearest, new(2027, 5, 12), SharedByYou),
        ("Urodziny babci Krystyny", new(2027, 5, 15), SharedByOther),
        ("Przegląd techniczny samochodu", new(2027, 5, 18), Private),
        ("Koncert w filharmonii", new(2027, 5, 22), Private),
        .. Enumerable.Range(1, 10).Select(day => ($"Trening {day}", new DateOnly(2027, 6, day), Private)),
        ("Zjazd rodzinny w Kazimierzu", new(2027, 6, 25), SharedByOther),
    ];

    private static async Task CheckSharingAsync(IBrowser browser)
    {
        await using var database = new PostgresFixture();
        await database.InitializeAsync();
        await using var host = BrowserReviewHost.Create(database.ConnectionString, SourceStatus.Succeeded, new MayClock());
        using var client = host.CreateClient();
        var home = Assert.IsType<Uri>(client.BaseAddress);
        using (var scope = host.Services.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<HouseholdDbContext>();
            foreach (var (title, date, label) in Mixed)
            {
                var source = new StoredSource
                {
                    Id = Guid.NewGuid(),
                    Note = title,
                    IntakeAt = new(2027, 4, 28, 17, 42, 0, TimeSpan.Zero),
                    OwnerKey = label == SharedByOther ? "invented-other-account" : new StoredSource().OwnerKey,
                    IsShared = label != Private,
                };
                store.Sources.Add(source);
                store.Entry(source).Property(item => item.Status).CurrentValue = SourceStatus.Succeeded;
                store.Events.Add(new CalendarEvent(Guid.NewGuid(), source.Id, title, date, new TimeOnly(17, 30), null));
            }
            await store.SaveChangesAsync();
        }

        await InEveryLookAsync(browser, home, "/", CheckLabelsAsync);
        await InEveryLookAsync(browser, home, "/?month=2027-06&day=2027-06-20&" + Hidden, CheckOnlySharedLeftAsync);
        await PageNavigationCheck.InNewContextAsync(browser, page => CheckToggleFailureAsync(page, home));
        await PageNavigationCheck.InNewContextAsync(browser, page => CheckSharedToggleWithoutScriptsAsync(page, home), scripts: false);
        // Last, because it saves a new event.
        await PageNavigationCheck.InNewContextAsync(browser, page => CheckSharedToggleInPlaceAsync(page, home));
    }

    private static ILocator Toggle(IPage page) => page.Locator("#month .shared-toggle");

    private static async Task CheckLabelsAsync(IPage page)
    {
        await Assertions.Expect(page.Locator("#month .days tbody tr")).ToHaveCountAsync(6);
        await AssertFirstEventVisibleAsync(page);
        await Assertions.Expect(page.Locator("#month .row h3")).ToHaveTextAsync(Mixed.Take(10).Select(item => item.Title));
        await Assertions.Expect(page.Locator("#month .row .whose")).ToHaveTextAsync(Mixed.Take(10).Select(item => item.Label));
        await Assertions.Expect(Toggle(page)).ToHaveTextAsync("Ukryj udostępnione");
        foreach (var text in await page.Locator("#month .whose, #month .shared-toggle").AllAsync())
        {
            Assert.True(await text.EvaluateAsync<bool>("el => el.scrollWidth <= el.clientWidth && el.scrollHeight <= el.clientHeight + 1"));
        }
    }

    private static async Task CheckOnlySharedLeftAsync(IPage page)
    {
        await Assertions.Expect(page.Locator("#month .none")).ToHaveTextAsync("Od wybranego dnia nie ma prywatnych wydarzeń.");
        await Assertions.Expect(page.Locator("#month .row")).ToHaveCountAsync(0);
        await Assertions.Expect(Toggle(page)).ToHaveTextAsync("Pokaż udostępnione");
        Assert.NotEqual("none", await Toggle(page).EvaluateAsync<string>("el => getComputedStyle(el).boxShadow"));
    }

    private static async Task CheckToggleFailureAsync(IPage page, Uri home)
    {
        await page.GotoAsync(home.AbsoluteUri);
        await page.RouteAsync("**/?*" + Hidden + "*", route => route.FulfillAsync(new() { Status = 503 }));
        await Toggle(page).PressAsync("Enter");
        var problem = page.Locator("#month .list-head + .action-problem");
        await Assertions.Expect(problem).ToContainTextAsync("Nie udało się ukryć udostępnionych");
        await Assertions.Expect(problem).ToContainTextAsync("Kalendarz się nie zmienił. Spróbuj jeszcze raz.");
        await Assertions.Expect(Toggle(page)).ToHaveTextAsync("Ukryj udostępnione");
        await Assertions.Expect(Toggle(page)).ToBeFocusedAsync();
        Assert.Equal(home.AbsoluteUri, page.Url);
        await HomeBrowserCheck.AssertNoOverflowAsync(page);
    }

    private static async Task CheckSharedToggleWithoutScriptsAsync(IPage page, Uri home)
    {
        await page.GotoAsync(new Uri(home, "/?month=2027-05&day=2027-05-15").AbsoluteUri);
        foreach (var (hidden, first) in new[] { (true, "Przegląd techniczny samochodu"), (false, "Urodziny babci Krystyny") })
        {
            await Toggle(page).ClickAsync();
            await Assertions.Expect(Toggle(page)).ToHaveTextAsync(hidden ? "Pokaż udostępnione" : "Ukryj udostępnione");
            await Assertions.Expect(page.Locator("#month .row h3").First).ToHaveTextAsync(first);
            await Assertions.Expect(page.Locator("#month-label")).ToHaveTextAsync("maj 2027");
            await Assertions.Expect(page.Locator("#month .selected")).ToHaveAttributeAsync("data-day", "2027-05-15");
        }
    }

    private static async Task CheckSharedToggleInPlaceAsync(IPage page, Uri home)
    {
        const string draftText = "Niedokończona notatka";
        var month = page.Locator("#month");
        var heading = page.Locator("#month-label");
        var labels = month.Locator(".whose");
        var status = page.Locator("#action-status");
        var draft = page.GetByLabel("Wpisz notatkę");
        var sharedDay = month.Locator("[data-day='2027-05-15']");
        await page.GotoAsync(new Uri(home, "/?month=2027-05&day=2027-05-12").AbsoluteUri);
        await page.EvaluateAsync(PageNavigationCheck.MarkDocument);
        await draft.FillAsync(draftText);

        await Toggle(page).PressAsync("Enter");
        await ExpectHiddenAsync(10);
        await Assertions.Expect(status).ToHaveTextAsync("Ukryto udostępnione wydarzenia.");
        await Assertions.Expect(Toggle(page)).ToBeFocusedAsync();
        await Assertions.Expect(sharedDay).ToHaveAccessibleNameAsync("15 maja");
        await Toggle(page).PressAsync("Enter");
        await ExpectAllAsync();
        await Assertions.Expect(status).ToHaveTextAsync("Pokazano udostępnione wydarzenia.");
        await Assertions.Expect(Toggle(page)).ToBeFocusedAsync();
        await Assertions.Expect(sharedDay).ToHaveAccessibleNameAsync("15 maja, pokaż wydarzenia");
        await Assertions.Expect(month.Locator(".selected")).ToHaveAttributeAsync("data-day", "2027-05-12");

        await page.GoBackAsync();
        await ExpectHiddenAsync(10);
        await page.GoBackAsync();
        await ExpectAllAsync();
        await page.GoForwardAsync();
        await ExpectHiddenAsync(10);
        await Assertions.Expect(heading).ToHaveTextAsync("maj 2027");

        await page.GetByRole(AriaRole.Link, new() { Name = "Pokaż więcej wydarzeń" }).PressAsync("Enter");
        await ExpectHiddenAsync(12);
        await month.Locator("[data-direction=next]").PressAsync("Enter");
        await Assertions.Expect(heading).ToHaveTextAsync("czerwiec 2027");
        await ExpectHiddenAsync(12);
        await month.Locator("[data-day='2027-06-05']").PressAsync("Enter");
        await ExpectHiddenAsync(6);
        await month.Locator("[data-direction=today]").PressAsync("Enter");
        await Assertions.Expect(heading).ToHaveTextAsync("maj 2027");
        await ExpectHiddenAsync(10);
        await Assertions.Expect(draft).ToHaveValueAsync(draftText);
        Assert.True(await page.EvaluateAsync<bool>(PageNavigationCheck.IsSameDocument));
        await page.ReloadAsync();
        await ExpectHiddenAsync(10);

        // The new private event is on 11 May, after the selected 10 May.
        await page.EvaluateAsync(PageNavigationCheck.MarkDocument);
        await AddNoteAsync();
        var added = month.Locator("#event-new");
        await Assertions.Expect(added.Locator("h3")).ToHaveTextAsync("Wymyślone zebranie w szkole");
        await Assertions.Expect(added.Locator(".whose")).ToHaveTextAsync(Private);
        await ExpectHiddenAsync(10);

        // From 20 May the next new event isn't listed. Its link opens a view that shows shared events, and the control says so.
        await month.Locator("[data-day='2027-05-20']").PressAsync("Enter");
        await Assertions.Expect(month.Locator(".selected")).ToHaveAttributeAsync("data-day", "2027-05-20");
        await AddNoteAsync();
        await ExpectHiddenAsync(10);
        await page.GetByRole(AriaRole.Link, new() { Name = "Przejdź do wydarzenia" }).PressAsync("Enter");
        await Assertions.Expect(added).ToBeFocusedAsync();
        await ExpectAllAsync();
        Assert.True(await page.EvaluateAsync<bool>(PageNavigationCheck.IsSameDocument));

        async Task ExpectHiddenAsync(int count)
        {
            await Assertions.Expect(Toggle(page)).ToHaveTextAsync("Pokaż udostępnione");
            await Assertions.Expect(labels).ToHaveTextAsync(Enumerable.Repeat(Private, count));
        }

        async Task ExpectAllAsync()
        {
            await Assertions.Expect(Toggle(page)).ToHaveTextAsync("Ukryj udostępnione");
            await Assertions.Expect(labels.Filter(new() { HasText = SharedByYou })).ToHaveCountAsync(1);
            await Assertions.Expect(labels.Filter(new() { HasText = SharedByOther })).ToHaveCountAsync(1);
        }

        async Task AddNoteAsync()
        {
            await draft.FillAsync("Wymyślona notatka");
            var submit = page.Locator("#intake button[type=submit]");
            await submit.PressAsync("Enter");
            await Assertions.Expect(page.Locator("#intake-feedback")).ToContainTextAsync("Zapisano: Wymyślone zebranie w szkole");
            await Assertions.Expect(submit).Not.ToHaveAttributeAsync("aria-busy", "true");
        }
    }

    private static Task<double> FontSizeAsync(ILocator text) => text.EvaluateAsync<double>("el => parseFloat(getComputedStyle(el).fontSize)");

    private static Task<string> BackgroundAsync(ILocator element) => element.EvaluateAsync<string>("el => getComputedStyle(el).backgroundColor");

    private static async Task SeedAsync(IntakeHost host)
    {
        using var scope = host.Services.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<HouseholdDbContext>();
        foreach (var (title, date, time) in Past.Concat(Upcoming))
        {
            var source = new StoredSource { Id = Guid.NewGuid(), Note = title, IntakeAt = new(2027, 4, 28, 17, 42, 0, TimeSpan.Zero) };
            store.Sources.Add(source);
            store.Entry(source).Property(item => item.Status).CurrentValue = SourceStatus.Succeeded;
            store.Items.Add(ItemFacts.From(source.Id, new ExtractedItem("Dom i naprawy", null, title, null, [], [], [], [], [])));
            store.Events.Add(new CalendarEvent(Guid.NewGuid(), source.Id, title, date, time, null));
            if (title == Nearest)
            {
                store.Payments.Add(new Payment(Guid.NewGuid(), source.Id, "Prąd, rozliczenie za marzec i kwiecień", new(2027, 5, 14), null, 148.27m, "PLN", null));
            }
        }
        await store.SaveChangesAsync();
    }

    private sealed class MayClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2027, 5, 10, 8, 0, 0, TimeSpan.Zero);
    }
}
