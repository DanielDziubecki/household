using System.Collections.Concurrent;
using System.Net;
using Household.Web.Data;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.Google;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Net.Http.Headers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using Xunit;

namespace Household.Tests;

internal static class HomeBrowserCheck
{
    public static async Task<int> RunAsync(string? browserEndpoint)
    {
        using var playwright = await Playwright.CreateAsync();
        await using var browser = browserEndpoint is null
            ? await playwright.Chromium.LaunchAsync()
            : await playwright.Chromium.ConnectAsync(browserEndpoint);
        var context = await browser.NewContextAsync(new BrowserNewContextOptions { ColorScheme = ColorScheme.Light, ViewportSize = new() { Width = 375, Height = 800 } });
        var page = await context.NewPageAsync();
        var pageErrors = new ConcurrentQueue<string>();
        page.PageError += (_, error) => pageErrors.Enqueue(error);
        await using var database = new PostgresFixture();
        await database.InitializeAsync();
        var clock = new CalendarClock();
        await CheckAskAsync(browser, database.NewDatabase(), new CalendarClock());
        await CheckHybridAskAsync(browser, database.NewDatabase(), clock);
        await CheckLongAnswerTitlesAsync(browser, database.NewDatabase(), clock);
        await CheckPastedImageSubmitAsync(browser, clock);
        await CheckClipboardButtonAndKeyboardAsync(browser, database.ConnectionString, clock);
        await CheckPastedImageRecoveryAsync(browser, clock);
        await CheckPhoneIntakeAsync(browser, database.NewDatabase(), clock, playwright.Devices["iPhone 13"]);
        await CheckPhoneAttachmentReplacementAsync(browser, database.NewDatabase(), clock, playwright.Devices["iPhone 13"]);
        await CheckPhonePasteButtonAsync(browser, database.NewDatabase(), clock, playwright.Devices["iPhone 13"]);
        await CheckDelayedIntakeAndNoticeAsync(browser, page, clock);
        await using (var host = BrowserReviewHost.Create(database.ConnectionString, SourceStatus.Succeeded, clock))
        {
            using var client = host.CreateClient();
            await page.GotoAsync(Assert.IsType<Uri>(client.BaseAddress).AbsoluteUri);
            await AssertDarkAsync(page);
            await page.EvaluateAsync("localStorage.setItem('household-theme', 'light')");
            await page.ReloadAsync();
            await AssertDarkAsync(page);
            await AssertNoOverflowAsync(page);

            var add = new Uri(Assert.IsType<Uri>(client.BaseAddress), HomeClient.AddPath).AbsoluteUri;
            await page.GotoAsync(add);
            await AssertDarkAsync(page);
            var bytes = await File.ReadAllBytesAsync(HomeClient.FixturePath("image.png"));
            var longName = new string('a', 100) + ".png";
            await page.Locator("#file").SetInputFilesAsync(new FilePayload { Name = longName, MimeType = "image/png", Buffer = bytes });
            await Assertions.Expect(page.Locator("#file-name")).ToHaveTextAsync(longName);
            await AssertNoOverflowAsync(page);
            await page.GetByRole(AriaRole.Button, new() { Name = "Dodaj do kalendarza" }).ClickAsync();
            var saved = page.Locator("#intake-feedback .notice:not(.problem)");
            await Assertions.Expect(saved).ToContainTextAsync("Zapisano: Wymyślone zebranie w szkole");
            await Assertions.Expect(page.Locator("#intake-status")).ToContainTextAsync("Zapisano: Wymyślone zebranie w szkole");
            await saved.GetByRole(AriaRole.Link, new() { Name = "Zobacz odczytane dane" }).ClickAsync();
            await Assertions.Expect(page.GetByRole(AriaRole.Heading, new() { Level = 1 })).ToHaveTextAsync("Wymyślone zebranie w szkole");
            await AssertDarkAsync(page);
            var itemSource = page.GetByRole(AriaRole.Link, new() { Name = "Pokaż źródło" });
            await Assertions.Expect(itemSource).ToHaveCountAsync(1);
            var itemSourceHref = Assert.IsType<string>(await itemSource.GetAttributeAsync("href"));
            var receipt = new Uri(Assert.IsType<Uri>(client.BaseAddress), $"{HomeClient.AddPath}?submitted={itemSourceHref.Split('/')[^1]}#intake-feedback");
            var paymentCard = page.GetByRole(AriaRole.Region, new() { Name = "Płatności" });
            var payment = paymentCard.GetByRole(AriaRole.Listitem).Filter(new() { HasText = "Zaliczka" });
            var paymentName = payment.GetByRole(AriaRole.Heading, new() { Name = "Zaliczka" });
            var paymentAmount = payment.GetByText("642,00 zł");
            var mobileName = await BoxAsync(paymentName);
            var mobileAmount = await BoxAsync(paymentAmount);
            Assert.Equal(mobileName.X, mobileAmount.X);
            Assert.True(mobileAmount.Y >= mobileName.Y + mobileName.Height, "The mobile amount should be below the payment name.");
            var mobileFacts = await BoxAsync(page.GetByRole(AriaRole.Region, new() { Name = "Odczytane dane" }));
            var payments = await BoxAsync(paymentCard);
            Assert.True(mobileFacts.Y >= payments.Y + payments.Height);
            await AssertItemLayersOverlapAsync(page);
            await AssertNoOverflowAsync(page);

            await page.SetViewportSizeAsync(1280, 900);
            var desktopName = await BoxAsync(paymentName);
            var desktopAmount = await BoxAsync(paymentAmount);
            Assert.True(desktopAmount.X >= desktopName.X + desktopName.Width, "The desktop amount should be to the right of the payment name.");
            Assert.Equal(desktopName.Y, desktopAmount.Y);
            await AssertItemLayersOverlapAsync(page);
            var desktopFacts = Assert.IsType<LocatorBoundingBoxResult>(await page.Locator(".facts").BoundingBoxAsync());
            var desktopLead = Assert.IsType<LocatorBoundingBoxResult>(await page.Locator(".lead").BoundingBoxAsync());
            Assert.True(desktopFacts.X >= desktopLead.X + desktopLead.Width);
            Assert.Equal(desktopLead.Y, desktopFacts.Y);
            await page.SetViewportSizeAsync(375, 800);
            await page.ReloadAsync();
            await AssertDarkAsync(page);
            Assert.Equal("light", await page.EvaluateAsync<string>("localStorage.getItem('household-theme')"));
            // An enhanced intake doesn't write its receipt into Dodaj's URL; open the ordinary Razor receipt explicitly.
            await page.GotoAsync(receipt.AbsoluteUri);
            await Assertions.Expect(saved).ToContainTextAsync("Zapisano: Wymyślone zebranie w szkole");
            await page.EvaluateAsync(PageNavigationCheck.MarkDocument);
            var jump = saved.GetByRole(AriaRole.Link, new() { Name = "Przejdź do wydarzenia" });
            await jump.ClickAsync();
            await Assertions.Expect(page.Locator("#event-new")).ToBeFocusedAsync();
            await Assertions.Expect(page.Locator("#month .row").GetByRole(AriaRole.Link)).ToHaveCountAsync(2);
            Assert.True(await page.EvaluateAsync<bool>(PageNavigationCheck.IsSameDocument));
            await AssertNoOverflowAsync(page);

            var month = page.Locator("#month");
            await Assertions.Expect(month.GetByRole(AriaRole.Heading, new() { Name = "grudzień 2026" })).ToBeVisibleAsync();
            var next = month.GetByRole(AriaRole.Link, new() { Name = "Następny miesiąc: styczeń 2027" });
            Assert.True((await next.BoundingBoxAsync()) is { Width: >= 44, Height: >= 44 });
            await page.EvaluateAsync("""
                () => window.homeBeforeMonth = ['.app-header', '#types', '#notifications']
                    .map(selector => document.querySelector(selector))
                """);
            await next.FocusAsync();
            var monthScroll = await ScrollAsync(page);
            await WithHeldResponseAsync(page, "**/?month=2027-01&*", next,
                "Wczytuję: styczeń 2027…", "Wyświetlono: styczeń 2027.");
            await Assertions.Expect(month.GetByRole(AriaRole.Heading, new() { Name = "styczeń 2027" })).ToBeVisibleAsync();
            await Assertions.Expect(month.GetByRole(AriaRole.Link, new() { Name = "Następny miesiąc: luty 2027" })).ToBeFocusedAsync();
            await AssertScrollAsync(page, monthScroll);
            Assert.True(await page.EvaluateAsync<bool>("""
                () => window.homeBeforeMonth?.every((node, i) => node ===
                    document.querySelector(['.app-header', '#types', '#notifications'][i]))
                """));
            await Assertions.Expect(month.Locator(".row h3")).ToHaveTextAsync(["Wymyślone zebranie w szkole", "Wyjazd klasy"]);
            await AssertNoOverflowAsync(page);

            var previous = month.GetByRole(AriaRole.Link, new() { Name = "Poprzedni miesiąc: grudzień 2026" });
            Assert.True((await previous.BoundingBoxAsync()) is { Width: >= 44, Height: >= 44 });
            await previous.PressAsync("Enter");
            await Assertions.Expect(month.Locator("#month-label")).ToHaveTextAsync("grudzień 2026");
            await CheckMonthFailuresAsync(page, next);
            await Assertions.Expect(month.GetByRole(AriaRole.Heading, new() { Name = "Wymyślone zebranie w szkole" })).ToBeVisibleAsync();
            await month.Locator("[data-day='2026-12-30']").ClickAsync();
            // The event link had this day selected already, so only the announcement tells that the card was replaced.
            await Assertions.Expect(page.Locator("#action-status")).ToHaveTextAsync("Wybrano: 30 grudnia.");
            await Assertions.Expect(month.Locator(".selected")).ToHaveAccessibleNameAsync("30 grudnia, wybrany, pokaż wydarzenia");
            await AssertNoOverflowAsync(page);
            await CheckDayFailuresAsync(page);
            await page.GotoAsync(receipt.AbsoluteUri);
            await AssertNoOverflowAsync(page);

            var itemUrl = new Uri(Assert.IsType<Uri>(client.BaseAddress),
                Assert.IsType<string>(await saved.GetByRole(AriaRole.Link, new() { Name = "Zobacz odczytane dane" }).GetAttributeAsync("href"))).AbsoluteUri;
            await jump.ClickAsync();
            var eventLink = month.Locator(".row.lead").GetByRole(AriaRole.Link);
            await eventLink.ClickAsync();
            await Assertions.Expect(page).ToHaveURLAsync(itemUrl);
            var sourceUrl = new Uri(Assert.IsType<Uri>(client.BaseAddress), itemSourceHref).AbsoluteUri;
            var original = await page.RunAndWaitForResponseAsync(() => itemSource.ClickAsync(), response => response.Url == sourceUrl);
            Assert.True(original.Ok);
            Assert.Equal("image/png", original.Headers["content-type"]);
            Assert.Equal(bytes, await original.BodyAsync());
            await page.GotoAsync(receipt.AbsoluteUri);

            await PageNavigationCheck.SharedLink(page, "Płatności").ClickAsync();
            await Assertions.Expect(page).ToHaveURLAsync(new Uri(Assert.IsType<Uri>(client.BaseAddress), "/payments").AbsoluteUri);
            await CheckPaymentRowsAsync(page, itemSourceHref);
            await CheckPaymentActionsAsync(page, itemUrl);
            var paymentRows = page.Locator("#payments-list li");
            await paymentRows.Filter(new() { HasText = "Zaliczka" }).GetByRole(AriaRole.Button).PressAsync("Enter");
            await Assertions.Expect(paymentRows).ToHaveCountAsync(1);
            await page.ReloadAsync();
            await Assertions.Expect(paymentRows).ToHaveCountAsync(1);
            await Assertions.Expect(paymentRows).ToContainTextAsync("Dopłata");
            await page.GotoAsync(receipt.AbsoluteUri);

            var note = page.GetByLabel("Wpisz notatkę");
            var submit = page.GetByRole(AriaRole.Button, new() { Name = "Dodaj do kalendarza" });
            var intakeAlert = page.Locator("#intake-feedback [role=alert]");
            const string text = "Przegląd roweru: 14 lutego, 17:00\nZabrać <b>kartę</b>.";
            await note.FillAsync(text);
            await page.Locator("#file").SetInputFilesAsync(HomeClient.FixturePath("event-screenshot.jpg"));
            await submit.ClickAsync();
            await Assertions.Expect(intakeAlert).ToContainTextAsync("Wybierz plik albo notatkę");
            await Assertions.Expect(note).ToHaveValueAsync(text);
            await Assertions.Expect(submit).Not.ToHaveAttributeAsync("aria-busy", "true");
            await AssertNoOverflowAsync(page);

            await note.FillAsync("");
            await submit.ClickAsync();
            await Assertions.Expect(intakeAlert).ToContainTextAsync("Nie ma czego dodać");
            await Assertions.Expect(submit).Not.ToHaveAttributeAsync("aria-busy", "true");

            await CheckOversizedIntakeRecoveryAsync(page, Assert.IsType<Uri>(client.BaseAddress), text, itemUrl);
            await jump.ClickAsync();
            var newDetails = page.Locator("#event-new").GetByRole(AriaRole.Link);
            await newDetails.ClickAsync();
            await Assertions.Expect(page.Locator("#item-title")).ToBeVisibleAsync();
            await page.GetByRole(AriaRole.Link, new() { Name = "Pokaż źródło" }).ClickAsync();
            var label = page.GetByRole(AriaRole.Heading, new() { Name = "Treść notatki" });
            await Assertions.Expect(label).ToBeVisibleAsync();
            await AssertSmallMutedLabelAsync(label);
            // The browser serializes textarea line endings as CRLF in multipart submissions.
            Assert.Equal(text.Replace("\n", "\r\n", StringComparison.Ordinal), await page.Locator(".note-text").TextContentAsync());
            await Assertions.Expect(page.Locator(".note-text")).ToHaveCSSAsync("white-space", "pre-wrap");
            await AssertDarkAsync(page);
            await AssertNoOverflowAsync(page);
            await page.SetViewportSizeAsync(1280, 900);
            await AssertNoOverflowAsync(page);
            await page.GetByRole(AriaRole.Link, new() { Name = "Wróć do kalendarza" }).ClickAsync();
            await Assertions.Expect(month).ToBeVisibleAsync();
            await AssertNoOverflowAsync(page);
            await page.SetViewportSizeAsync(375, 800);
        }

        var failedItems = new List<string>();
        var failedPdf = "";
        foreach (var (outcome, fixture, heading, retained) in new[]
        {
            (SourceStatus.MissingKey, "image.png", "Nie udało się odczytać danych", true),
            (SourceStatus.NoEligibleRoute, "event-document.pdf", "Nie udało się odczytać danych", true),
            (SourceStatus.InvalidOutput, "image.png", "Nie udało się odczytać danych", true),
            (SourceStatus.Uncertain, "image.png", "Część danych jest niepewna", true),
            (SourceStatus.Succeeded, "protected.pdf", "Nie można odczytać pliku", false),
        })
        {
            await using var host = BrowserReviewHost.Create(database.ConnectionString, outcome, clock);
            using var client = host.CreateClient();
            var home = Assert.IsType<Uri>(client.BaseAddress);
            await page.GotoAsync(new Uri(home, HomeClient.AddPath).AbsoluteUri);
            await page.Locator("#file").SetInputFilesAsync(HomeClient.FixturePath(fixture));
            await page.GetByRole(AriaRole.Button, new() { Name = "Dodaj do kalendarza" }).ClickAsync();
            var alert = page.Locator("#intake-feedback [role=alert]");
            await Assertions.Expect(alert).ToHaveCountAsync(1);
            await Assertions.Expect(alert.GetByRole(AriaRole.Heading)).ToHaveTextAsync(heading);
            await Assertions.Expect(alert).ToContainTextAsync("Nie dodano wydarzenia.");
            var linkText = outcome == SourceStatus.Uncertain ? "Zobacz odczytane dane" : "Pokaż zapisany plik";
            await Assertions.Expect(alert.GetByRole(AriaRole.Link, new() { Name = linkText })).ToHaveCountAsync(retained ? 1 : 0);
            await Assertions.Expect(page.Locator("#intake-feedback .notice:not(.problem)")).ToHaveCountAsync(0);
            await AssertNoOverflowAsync(page);
            if (heading == "Nie udało się odczytać danych")
            {
                var item = await alert.GetByRole(AriaRole.Link, new() { Name = "Otwórz zapisaną pozycję" }).GetAttributeAsync("href") ?? "";
                Assert.StartsWith("/items/", item, StringComparison.Ordinal);
                failedItems.Add(item);
                failedPdf = outcome == SourceStatus.NoEligibleRoute ? item : failedPdf;
            }
            if (outcome == SourceStatus.Uncertain)
            {
                await alert.GetByRole(AriaRole.Link, new() { Name = linkText }).ClickAsync();
                await Assertions.Expect(page.GetByText("Pieczątka zasłania dzień.")).ToBeVisibleAsync();
                await Assertions.Expect(page.GetByText("Pierwsza cyfra jest rozmazana.")).ToBeVisibleAsync();
                await AssertNoOverflowAsync(page);
            }
            await page.GotoAsync(home.AbsoluteUri);
            await Assertions.Expect(page.Locator("#month").GetByRole(AriaRole.Heading, new() { Name = "Wymyślone zebranie w szkole" })).ToHaveCountAsync(2);
        }
        {
            await using var typeDatabase = new PostgresFixture();
            await typeDatabase.InitializeAsync();
            await using var host = BrowserReviewHost.Create(typeDatabase.ConnectionString, SourceStatus.Succeeded, clock, untyped: true);
            using var client = host.CreateClient();
            var home = Assert.IsType<Uri>(client.BaseAddress);
            await CheckTypeDecisionsAsync(page, home);
            await CheckNativeSearchAndTypesAsync(browser, home, playwright.Devices["iPhone 13"]);
        }
        await using (var host = BrowserReviewHost.Create(database.ConnectionString, SourceStatus.Succeeded, clock))
        {
            using var client = host.CreateClient();
            await page.GotoAsync(Assert.IsType<Uri>(client.BaseAddress).AbsoluteUri);
            using var scope = host.Services.CreateScope();
            var store = scope.ServiceProvider.GetRequiredService<HouseholdDbContext>();
            store.Sources.Add(new StoredSource { Id = Guid.NewGuid(), Note = "Nieukończony odczyt", IntakeAt = clock.GetUtcNow() });
            await store.SaveChangesAsync();
            await CheckSavedItemsAsync(page, failedItems, failedPdf);
        }
        await using (var host = BrowserReviewHost.Create(database.ConnectionString, SourceStatus.Succeeded, clock))
        {
            using var client = host.CreateClient();
            await CheckCorrectionsAsync(page, Assert.IsType<Uri>(client.BaseAddress).AbsoluteUri, failedPdf);
        }
        await using (var host = BrowserReviewHost.Create(database.ConnectionString, SourceStatus.Succeeded, clock))
        {
            using var client = host.CreateClient();
            await CheckSignOutAndSignInAsync(page, Assert.IsType<Uri>(client.BaseAddress));
        }
        await CheckInPlaceActionsAfterSessionEndsAsync(page, database.ConnectionString, clock);
        Assert.Empty(pageErrors);
        await context.CloseAsync();
        await HomeCalendarCheck.RunAsync(browser);
        await PageNavigationCheck.RunAsync(browser, clock);
        await PageActionCheck.RunAsync(browser, clock);
        await NotificationCheck.RunAsync(browser, clock);
        Console.WriteLine("Passed: in-place Ask from a note and saved page at 375 px, progress and quota; the single calendar with many events, none and a past day selected at 375/1280 px; in-place month history, payment updates, announcements and failures by keyboard at 375 px; delayed intake, event notice links and no-JavaScript fallback; responsive item layout, type decisions, keyboard corrections, saved item search and filters, original file and note readback, sign-out, sign-in and refusal pages at 375/1280 px, sign-in after the session ends during in-place actions, page navigation, history and return state, saved corrections and confirmed deletions without a document reload, and install metadata, notification controls and the notification worker.");
        return 0;
    }

    private static async Task CheckSignOutAndSignInAsync(IPage page, Uri home)
    {
        await page.GotoAsync(home.AbsoluteUri);
        var signOut = page.GetByRole(AriaRole.Button, new() { Name = "Wyloguj się" });
        await page.Locator(".account > summary").PressAsync("Enter");
        Assert.True((await BoxAsync(signOut)).Height >= 44);
        await AssertNoOverflowAsync(page);
        await signOut.PressAsync("Enter");
        await Assertions.Expect(page).ToHaveURLAsync(new Uri(home, "/sign-in").AbsoluteUri);

        foreach (var (path, heading, button) in new[]
        {
            ("/sign-in?result=refused", "Brak dostępu", "Wybierz inne konto Google"),
            ("/sign-in?result=failed", "Nie udało się zalogować", "Spróbuj ponownie"),
            ("/sign-in", "Zaloguj się", "Zaloguj się przez Google"),
        })
        {
            await page.GotoAsync(new Uri(home, path).AbsoluteUri);
            await Assertions.Expect(page.GetByRole(AriaRole.Heading, new() { Level = 1 })).ToHaveTextAsync(heading);
            await AssertDarkAsync(page);
            await Assertions.Expect(page.Locator(".app-nav")).ToHaveCountAsync(0);
            Assert.True((await BoxAsync(page.GetByRole(AriaRole.Button, new() { Name = button }))).Height >= 44);
            foreach (var (width, height) in new[] { (1280, 900), (375, 800) })
            {
                await page.SetViewportSizeAsync(width, height);
                await AssertNoOverflowAsync(page);
            }
        }
        await page.GetByRole(AriaRole.Button, new() { Name = "Zaloguj się przez Google" }).PressAsync("Enter");
        await Assertions.Expect(page.GetByRole(AriaRole.Heading, new() { Level = 1 })).ToHaveTextAsync("Kalendarz");
    }

    private static async Task CheckInPlaceActionsAfterSessionEndsAsync(IPage page, string connectionString, TimeProvider clock)
    {
        // The same account that saved the items of the earlier checks.
        var account = new AuthTests.FakeGoogle();
        account.Answer("invented-subject", IntakeHost.AllowedEmail, true);
        await using var host = new IntakeHost(connectionString, services =>
        {
            services.AddSingleton(clock);
            // Chromium checks cookie expiry against wall time, not the fixed calendar date.
            services.Configure<GoogleOptions>(GoogleDefaults.AuthenticationScheme, options =>
            {
                options.TimeProvider = TimeProvider.System;
                options.BackchannelHttpHandler = account;
            });
            services.Configure<CookieAuthenticationOptions>(CookieAuthenticationDefaults.AuthenticationScheme, options => options.TimeProvider = TimeProvider.System);
        }, realSignIn: true);
        host.UseKestrel(options => options.Listen(IPAddress.Loopback, 0));
        using var client = host.CreateClient();
        var home = Assert.IsType<Uri>(client.BaseAddress);
        var signIn = new Uri(home, "/sign-in").AbsoluteUri;
        await page.GotoAsync(signIn);
        async Task SignInAsync(string expectedPath = "/")
        {
            var form = page.APIRequest.CreateFormData();
            form.Set("__RequestVerificationToken", await page.Locator("input[name=__RequestVerificationToken]").InputValueAsync());
            if (expectedPath != "/")
            {
                form.Set("destination", await page.Locator("input[name=destination]").InputValueAsync());
            }
            var challenge = await page.APIRequest.PostAsync(signIn, new() { Form = form, MaxRedirects = 0 });
            Assert.Equal(302, challenge.Status);
            var state = QueryHelpers.ParseQuery(new Uri(challenge.Headers["location"]).Query)["state"].ToString();
            await page.GotoAsync(new Uri(home, $"/signin-google?code=invented&state={Uri.EscapeDataString(state)}").AbsoluteUri);
            await Assertions.Expect(page).ToHaveURLAsync(new Uri(home, expectedPath).AbsoluteUri);
        }
        var google = page.GetByRole(AriaRole.Button, new() { Name = "Zaloguj się przez Google" });
        var pay = page.Locator("#payments").GetByRole(AriaRole.Button, new() { Name = "Zapłacone" });
        var posts = new ConcurrentQueue<IRequest>();
        page.Request += (_, request) =>
        {
            if (request.Method == "POST" && new Uri(request.Url).Query == "?handler=Paid")
            {
                posts.Enqueue(request);
            }
        };

        await SignInAsync();
        await PageNavigationCheck.SharedLink(page, "Płatności").ClickAsync();
        await Assertions.Expect(pay.First).ToBeVisibleAsync();
        var unpaid = await pay.CountAsync();
        foreach (var action in new[] { pay.First, page.GetByRole(AriaRole.Link, new() { Name = "Następny miesiąc: styczeń 2027" }) })
        {
            await page.Context.ClearCookiesAsync(new() { Name = "Household.Session" });
            await action.PressAsync("Enter");
            await Assertions.Expect(page).ToHaveURLAsync(signIn);
            await Assertions.Expect(google).ToBeVisibleAsync();
            await SignInAsync();
        }

        await PageNavigationCheck.SharedLink(page, "Płatności").ClickAsync();
        await Assertions.Expect(pay).ToHaveCountAsync(unpaid);
        Assert.False(Assert.Single(posts).IsNavigationRequest);

        await PageNavigationCheck.SharedLink(page, "Dokumenty").ClickAsync();
        // Home links to items too: read the first link only after the list has replaced it.
        await Assertions.Expect(page).ToHaveURLAsync(new Uri(home, "/items").AbsoluteUri);
        var item = page.Locator("main a[href^='/items/']").First;
        var path = Assert.IsType<string>(await item.GetAttributeAsync("href"));
        var itemUrl = new Uri(home, path).AbsoluteUri;
        var reads = new ConcurrentQueue<IRequest>();
        void RecordItemRequest(object? sender, IRequest request)
        {
            if (request.Url == itemUrl)
            {
                reads.Enqueue(request);
            }
        }
        page.Request += RecordItemRequest;
        try
        {
            await page.Context.ClearCookiesAsync(new() { Name = "Household.Session" });
            await item.PressAsync("Enter");
            await Assertions.Expect(google).ToBeVisibleAsync();
            await Assertions.Expect(page.Locator("input[name=destination]")).ToHaveValueAsync(path);
            Assert.False(Assert.Single(reads).IsNavigationRequest);
        }
        finally
        {
            page.Request -= RecordItemRequest;
        }
        await SignInAsync(path);
    }

    private static async Task CheckAskAsync(IBrowser browser, string database, CalendarClock clock)
    {
        var gate = new BrowserReviewHost.ReadingGate();
        var router = new AskTransport
        {
            Respond = async (data, cancellationToken) =>
            {
                await gate.HoldAsync(cancellationToken);
                return AskTransport.QuoteFirst(data);
            },
        };
        await using var host = new IntakeHost(database, services =>
        {
            services.AddSingleton<TimeProvider>(clock);
            services.AddHttpClient("OpenRouter").ConfigurePrimaryHttpMessageHandler(() => router);
        }, HomeAskTests.RouterSettings());
        host.UseKestrel(options => options.Listen(IPAddress.Loopback, 0));
        using var client = host.CreateClient();
        var note = await HomeAskTests.SeedAsync(database, "invented-subject", false, "Przychodnia na Lipowej jest czynna do 18:00.");
        const string pageFact = "Zapisy na półkolonie zimowe w hali przy ulicy Szkolnej przyjmujemy do 12 stycznia 2027 do godziny 15:00.";
        var savedPage = await HomeAskTests.SeedAsync(database, "invented-subject", false, "Zachowaj stronę o feriach", pageFact);
        var context = await browser.NewContextAsync(new BrowserNewContextOptions { ViewportSize = new() { Width = 375, Height = 800 } });
        var page = await context.NewPageAsync();
        var home = Assert.IsType<Uri>(client.BaseAddress);
        var askUrl = new Uri(home, "/ask").AbsoluteUri;
        await page.GotoAsync(askUrl);
        var ask = page.GetByRole(AriaRole.Region, new() { Name = "Pytanie i odpowiedź" });
        var input = ask.GetByLabel("Twoje pytanie");
        var submit = ask.GetByRole(AriaRole.Button, new() { Name = "Zapytaj" });
        var status = ask.GetByRole(AriaRole.Status);
        var source = ask.Locator(".ask-source");
        await page.EvaluateAsync("() => window.askHomeControls = ['.app-header', '.app-nav'].map(s => document.querySelector(s))");
        try
        {
            await input.FillAsync("Do której jest przychodnia?");
            await submit.ClickAsync();
            await gate.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await Assertions.Expect(ask.GetByText("Szukam odpowiedzi…", new() { Exact = true }).Filter(new() { Visible = true }).Last).ToBeVisibleAsync();
            await Assertions.Expect(status).ToHaveTextAsync("Szukam odpowiedzi…");
            await Assertions.Expect(input).ToHaveAttributeAsync("readonly", "");
            await Assertions.Expect(submit).ToHaveAttributeAsync("aria-busy", "true");
            await submit.DispatchEventAsync("click");
            await ask.Locator("form").EvaluateAsync("form => form.requestSubmit()");
        }
        finally
        {
            gate.Release.TrySetResult();
        }
        await Assertions.Expect(ask.Locator(".said")).ToHaveTextAsync("Przychodnia na Lipowej jest czynna do 18:00.");
        Assert.Equal(2, router.Requests.Count);
        Assert.Single(router.ContentRequests);
        await Assertions.Expect(input).ToHaveValueAsync("");
        await Assertions.Expect(page).ToHaveURLAsync(askUrl);
        Assert.True(await page.EvaluateAsync<bool>("() => window.askHomeControls?.every((node, i) => node === document.querySelector(['.app-header', '.app-nav'][i]))"));
        await AssertNoOverflowAsync(page);
        await source.ClickAsync();
        await Assertions.Expect(page).ToHaveURLAsync(new Uri(home, $"/notes/{note}").AbsoluteUri);
        await Assertions.Expect(page.Locator(".note-text")).ToContainTextAsync("18:00");

        await page.GotoAsync(askUrl);
        const string pageQuestion = "Do kiedy są zapisy na półkolonie zimowe w hali przy ulicy Szkolnej?";
        await input.FillAsync(pageQuestion);
        await input.PressAsync("Enter");
        await Assertions.Expect(ask.Locator(".said")).ToHaveTextAsync(pageFact);
        await Assertions.Expect(input).ToBeFocusedAsync();
        await Assertions.Expect(status).ToContainTextAsync("Jest odpowiedź:");
        await AssertNoOverflowAsync(page);
        var save = ask.GetByRole(AriaRole.Button, new() { Name = "Zapisz jako notatkę" });
        await input.FillAsync("Jeszcze jedno pytanie");
        await page.EvaluateAsync(PageNavigationCheck.MarkDocument);
        await save.FocusAsync();
        var scroll = await ScrollAsync(page);
        await save.PressAsync("Enter");
        var openNote = ask.GetByRole(AriaRole.Link, new() { Name = "Otwórz notatkę" });
        await Assertions.Expect(openNote).ToBeFocusedAsync();
        await Assertions.Expect(status).ToHaveTextAsync("Zapisano jako notatkę.");
        await Assertions.Expect(input).ToHaveValueAsync("Jeszcze jedno pytanie");
        await Assertions.Expect(ask.Locator(".said")).ToHaveTextAsync(pageFact);
        await Assertions.Expect(source).ToHaveCountAsync(1);
        await Assertions.Expect(page).ToHaveURLAsync(askUrl);
        Assert.True(await page.EvaluateAsync<bool>(PageNavigationCheck.IsSameDocument));
        await AssertScrollAsync(page, scroll);
        await openNote.ClickAsync();
        await Assertions.Expect(page.Locator(".note-text")).ToHaveTextAsync(pageFact);
        await page.Locator(".source-list .ask-source").ClickAsync();
        await Assertions.Expect(page).ToHaveURLAsync(new Uri(home, $"/notes/{savedPage}#page-label").AbsoluteUri);
        await Assertions.Expect(page.Locator(".saved-page")).ToContainTextAsync(pageFact);

        await page.GotoAsync(askUrl);
        var pause = ask.Locator(".ask-paused");
        await Assertions.Expect(pause).ToHaveCountAsync(0);
        await page.EvaluateAsync("() => window.askHomeControls = ['.app-header', '.app-nav'].map(s => document.querySelector(s))");
        await using (var scope = host.Services.CreateAsyncScope())
        {
            var services = scope.ServiceProvider;
            var usage = services.GetRequiredService<AskUsageStore>();
            for (var slot = 0; slot < 50; slot++)
            {
                Assert.NotNull(await usage.TryClaimAsync(AskOperation.Transcription, CancellationToken.None));
            }
            // Supply a worker's deferred outcome without running any paid file reads in this browser check.
            await using var db = IntakeHost.OpenDatabaseAsInventedAccount(services);
            var bytes = await File.ReadAllBytesAsync(HomeClient.FixturePath("image.png"));
            var file = await new SourceStore(db).SaveAsync(bytes, "image/png", null, clock.GetUtcNow(), CancellationToken.None);
            db.AskFileTexts.Add(new(file.Id, FileTextOutcome.Deferred) { DeferredDay = Household.Web.Calendar.HomeCalendar.WarsawDay(clock.GetUtcNow()) });
            await db.SaveChangesAsync(CancellationToken.None);
        }
        await input.FillAsync(pageQuestion);
        await submit.ClickAsync();
        await Assertions.Expect(pause).ToContainTextAsync("Odczyt części plików jest wstrzymany");
        await Assertions.Expect(pause).ToContainTextAsync("Pozostałe pliki odczytają się same w kolejnych dniach.");
        await Assertions.Expect(ask.Locator(".said")).ToHaveTextAsync(pageFact);
        clock.AdvanceOneDay();
        await input.FillAsync(pageQuestion);
        await submit.ClickAsync();
        await Assertions.Expect(pause).ToHaveCountAsync(0);
        await Assertions.Expect(ask.Locator(".said")).ToHaveTextAsync(pageFact);
        Assert.True(await page.EvaluateAsync<bool>("() => window.askHomeControls?.every((node, i) => node === document.querySelector(['.app-header', '.app-nav'][i]))"));

        router.Respond = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        await input.FillAsync(pageQuestion);
        await submit.ClickAsync();
        await Assertions.Expect(ask.GetByRole(AriaRole.Alert)).ToContainTextAsync("Nie udało się uzyskać odpowiedzi");
        await Assertions.Expect(input).ToHaveValueAsync(pageQuestion);
        await using (var scope = host.Services.CreateAsyncScope())
        {
            var usage = scope.ServiceProvider.GetRequiredService<AskUsageStore>();
            for (var i = 2; i < 100; i++)
            {
                Assert.NotNull(await usage.TryClaimAsync(AskOperation.Question, CancellationToken.None));
            }
        }
        await submit.ClickAsync();
        await Assertions.Expect(status).ToHaveTextAsync("Limit pytań na dziś jest wykorzystany");
        await Assertions.Expect(ask.GetByText("Zapytaj ponownie po północy.", new() { Exact = false })).ToBeVisibleAsync();
        Assert.Equal(10, router.Requests.Count);
        Assert.Equal(5, router.ContentRequests.Count());
        await AssertNoOverflowAsync(page);
        await context.CloseAsync();
    }

    private static async Task CheckLongAnswerTitlesAsync(IBrowser browser, string database, TimeProvider clock)
    {
        var router = new AskTransport();
        await using var host = new IntakeHost(database, services =>
        {
            services.AddSingleton(clock);
            services.AddHttpClient("OpenRouter").ConfigurePrimaryHttpMessageHandler(() => router);
        }, HomeAskTests.RouterSettings());
        host.UseKestrel(options => options.Listen(IPAddress.Loopback, 0));
        using var client = host.CreateClient();
        await HomeAskTests.SeedAsync(database, IntakeHost.InventedSubject, false, "Na obóz trzeba zabrać śpiwór i kalosze.");
        await using var context = await browser.NewContextAsync(new() { ViewportSize = new() { Width = 375, Height = 800 } });
        var page = await context.NewPageAsync();
        var home = Assert.IsType<Uri>(client.BaseAddress);
        var askUrl = new Uri(home, "/ask").AbsoluteUri;
        // The unbroken question finds the note by its first five letters.
        foreach (var question in new[] { string.Concat(Enumerable.Repeat("co zabrać ", 30))[..299] + "?", "zabrać" + new string('w', 294) })
        {
            Assert.Equal(300, question.Length);
            await page.GotoAsync(askUrl);
            var ask = page.GetByRole(AriaRole.Region, new() { Name = "Pytanie i odpowiedź" });
            await ask.GetByLabel("Twoje pytanie").FillAsync(question);
            await ask.GetByRole(AriaRole.Button, new() { Name = "Zapytaj" }).ClickAsync();
            await ask.GetByRole(AriaRole.Button, new() { Name = "Zapisz jako notatkę" }).ClickAsync();
            await Assertions.Expect(ask.GetByRole(AriaRole.Link, new() { Name = "Otwórz notatkę" })).ToBeVisibleAsync();

            await page.GotoAsync(new Uri(home, "/items").AbsoluteUri);
            var row = page.Locator(".entry").Filter(new() { HasText = question });
            var title = row.Locator("h3");
            Assert.Equal(question, await title.TextContentAsync());
            Assert.True(await title.EvaluateAsync<bool>("el => el.scrollHeight > el.clientHeight"), "The list should shorten a long title.");
            await AssertNoOverflowAsync(page);
            // The label lies outside the shortened title, so this click proves that the whole row still opens the item.
            var kind = row.Locator(".kind");
            await kind.ScrollIntoViewIfNeededAsync();
            var label = await BoxAsync(kind);
            await page.Mouse.ClickAsync(label.X + label.Width / 2, label.Y + label.Height / 2);

            var full = page.Locator("#item-title");
            await Assertions.Expect(full).ToHaveTextAsync(question);
            Assert.True(await full.EvaluateAsync<bool>("el => getComputedStyle(el).overflow === 'visible' && el.scrollWidth <= el.clientWidth"),
                "The item page should show the whole title.");
            await AssertNoOverflowAsync(page);
        }
    }

    private static async Task CheckHybridAskAsync(IBrowser browser, string database, TimeProvider clock)
    {
        var router = new AskTransport
        {
            Embed = text => text is AskEvaluation.WorkshopQuestion or AskEvaluation.WorkshopPage ? [1, 0] : [0, 1],
        };
        var settings = HomeAskTests.RouterSettings();
        HomeAskTests.AddFixtureEmbeddingRoute(settings);
        await using var host = new IntakeHost(database, services =>
        {
            services.AddSingleton(clock);
            HomeAskTests.DisableBackgroundIndexing(services);
            services.AddHttpClient("OpenRouter").ConfigurePrimaryHttpMessageHandler(() => router);
        }, settings);
        host.UseKestrel(options => options.Listen(IPAddress.Loopback, 0));
        using var client = host.CreateClient();
        var source = await HomeAskTests.SeedAsync(database, IntakeHost.InventedSubject, false, "Zapisane godziny", AskEvaluation.WorkshopPage);
        await HomeAskTests.SeedAsync(database, IntakeHost.InventedSubject, false, AskEvaluation.WorkshopDistractor);
        await HomeAskTests.IndexForAskAsync(host);

        await using var context = await browser.NewContextAsync(new() { ViewportSize = new() { Width = 375, Height = 800 } });
        var page = await context.NewPageAsync();
        var home = Assert.IsType<Uri>(client.BaseAddress);
        var askUrl = new Uri(home, "/ask").AbsoluteUri;
        await page.GotoAsync(askUrl);
        await page.EvaluateAsync(PageNavigationCheck.MarkDocument);
        var ask = page.GetByRole(AriaRole.Region, new() { Name = "Pytanie i odpowiedź" });
        await ask.GetByLabel("Twoje pytanie").FillAsync(AskEvaluation.WorkshopQuestion);
        await ask.GetByRole(AriaRole.Button, new() { Name = "Zapytaj" }).ClickAsync();
        await Assertions.Expect(ask.Locator(".said")).ToHaveTextAsync(AskEvaluation.WorkshopPage);
        Assert.True(await page.EvaluateAsync<bool>(PageNavigationCheck.IsSameDocument));
        await Assertions.Expect(page).ToHaveURLAsync(askUrl);
        await ask.Locator(".ask-source").ClickAsync();
        await Assertions.Expect(page).ToHaveURLAsync(new Uri(home, $"/notes/{source}#page-label").AbsoluteUri);
        await Assertions.Expect(page.Locator(".saved-page")).ToContainTextAsync(AskEvaluation.WorkshopPage);
        await AssertNoOverflowAsync(page);
    }

    private static async Task CheckPastedImageSubmitAsync(IBrowser browser, TimeProvider clock)
    {
        await using var database = new PostgresFixture();
        await database.InitializeAsync();
        var extractor = new BrowserReviewHost.RegionExtractor();
        var posts = new IntakePosts();
        await using var host = BrowserReviewHost.Create(database.ConnectionString, SourceStatus.Succeeded, clock, extractor: extractor, observer: posts);
        using var client = host.CreateClient();
        var home = Assert.IsType<Uri>(client.BaseAddress);
        await using var context = await browser.NewContextAsync(new() { ViewportSize = new() { Width = 375, Height = 800 } });
        var page = await context.NewPageAsync();
        await page.GotoAsync(home.AbsoluteUri);
        await page.EvaluateAsync(PageNavigationCheck.MarkDocument);
        var add = new Uri(home, HomeClient.AddPath).AbsoluteUri;
        var note = page.GetByLabel("Wpisz notatkę");
        var month = page.Locator("#month");
        await PasteAsync(month, text: "Tekst ze schowka");
        await Assertions.Expect(page).ToHaveURLAsync(home.AbsoluteUri);
        await Assertions.Expect(month).ToBeVisibleAsync();
        var bytes = await File.ReadAllBytesAsync(HomeClient.FixturePath("event-screenshot.png"));
        await PasteAsync(month, bytes, another: await File.ReadAllBytesAsync(HomeClient.FixturePath("image.png")));
        await Assertions.Expect(page).ToHaveURLAsync(add);
        Assert.True(await page.EvaluateAsync<bool>(PageNavigationCheck.IsSameDocument));
        var preview = page.GetByRole(AriaRole.Img, new() { Name = "Podgląd wklejonego obrazu" });
        await Assertions.Expect(preview).ToBeVisibleAsync();
        Assert.True(await preview.EvaluateAsync<bool>("image => image.decode().then(() => image.naturalWidth > 0)"));
        await Assertions.Expect(page.GetByText("Wklejony obraz", new() { Exact = true })).ToBeVisibleAsync();
        Assert.Empty(posts.Files);
        var submit = page.GetByRole(AriaRole.Button, new() { Name = "Dodaj do kalendarza" });
        await submit.ClickAsync();
        string? laterPreview;
        try
        {
            await extractor.File.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await Assertions.Expect(page.Locator("#intake-feedback")).ToContainTextAsync("Odczytuję plik");
            await Assertions.Expect(page.Locator("#intake-feedback")).ToContainTextAsync("Wklejony obraz");
            Assert.Equal(bytes, Assert.Single(Assert.Single(posts.Files)));
            var earlierPreview = await preview.GetAttributeAsync("src");
            await note.FillAsync("Nowy szkic w czasie odczytu");
            await PasteAsync(note, await File.ReadAllBytesAsync(HomeClient.FixturePath("image.png")));
            laterPreview = await preview.GetAttributeAsync("src");
            Assert.NotEqual(earlierPreview, laterPreview);
        }
        finally
        {
            extractor.File.Release.TrySetResult();
        }
        var saved = page.Locator("#intake-feedback");
        await Assertions.Expect(saved).ToContainTextAsync("Zapisano: Nowy rachunek");
        var details = saved.GetByRole(AriaRole.Link, new() { Name = "Zobacz odczytane dane" });
        var href = Assert.IsType<string>(await details.GetAttributeAsync("href"));
        var original = await page.APIRequest.GetAsync(new Uri(home, "/sources/" + href.Split('/')[^1]).AbsoluteUri);
        Assert.True(original.Ok);
        Assert.Equal(bytes, await original.BodyAsync());
        await Assertions.Expect(submit).Not.ToHaveAttributeAsync("aria-busy", "true");
        await Assertions.Expect(note).ToHaveValueAsync("Nowy szkic w czasie odczytu");
        await Assertions.Expect(preview).ToHaveAttributeAsync("src", Assert.IsType<string>(laterPreview));
        await Assertions.Expect(preview).ToBeVisibleAsync();
        await PageNavigationCheck.SharedLink(page, "Płatności").ClickAsync();
        await Assertions.Expect(page.Locator("#payments")).ToContainTextAsync("Nowy rachunek");
        Assert.True(await page.EvaluateAsync<bool>(PageNavigationCheck.IsSameDocument));
    }

    private static async Task CheckClipboardButtonAndKeyboardAsync(IBrowser browser, string connectionString, TimeProvider clock)
    {
        await using var host = BrowserReviewHost.Create(connectionString, SourceStatus.Succeeded, clock);
        using var client = host.CreateClient();
        var home = new Uri(Assert.IsType<Uri>(client.BaseAddress), HomeClient.AddPath).AbsoluteUri;
        await using var context = await browser.NewContextAsync(new() { ViewportSize = new() { Width = 375, Height = 800 } });
        await context.AddInitScriptAsync("""
            Object.defineProperty(navigator, 'clipboard', { value: {
                async read() {
                    if (window.clipboardScenario === 'refused') throw new DOMException('Refused', 'NotAllowedError');
                    if (window.clipboardScenario === 'text') return [new ClipboardItem({ 'text/plain': new Blob(['Rower'], { type: 'text/plain' }) })];
                    const png = await fetch(window.clipboardImage).then(response => response.blob());
                    return [new ClipboardItem({ 'image/png': png })];
                }
            } });
            """);
        var page = await context.NewPageAsync();
        // Intercept the chooser from the start: turning it on only for the wait can lose the race with the key press.
        page.FileChooser += (_, _) => { };
        var posts = 0;
        page.Request += (_, request) =>
        {
            if (request.Method == "POST")
            {
                Interlocked.Increment(ref posts);
            }
        };
        await page.GotoAsync(home);
        var bytes = await File.ReadAllBytesAsync(HomeClient.FixturePath("event-screenshot.png"));
        await page.EvaluateAsync("image => window.clipboardImage = image", "data:image/png;base64," + Convert.ToBase64String(bytes));
        var note = page.GetByLabel("Wpisz notatkę");
        var picker = page.GetByRole(AriaRole.Button, new() { Name = "Wybierz plik", Exact = true });
        var paste = page.GetByRole(AriaRole.Button, new() { Name = "Wklej zrzut ekranu", Exact = true });
        var remove = page.GetByRole(AriaRole.Button, new() { Name = "Usuń wklejony obraz", Exact = true });
        var submit = page.GetByRole(AriaRole.Button, new() { Name = "Dodaj do kalendarza", Exact = true });
        var preview = page.GetByRole(AriaRole.Img, new() { Name = "Podgląd wklejonego obrazu" });
        var problem = page.Locator("#intake .drop").GetByRole(AriaRole.Alert);
        var fileName = page.Locator("#file-name");
        await Assertions.Expect(paste).ToBeVisibleAsync();
        await Assertions.Expect(page.Locator("textarea[name=note]")).ToBeVisibleAsync();
        await note.FillAsync("Wymyślony szkic");
        await page.Keyboard.PressAsync("Tab");
        await Assertions.Expect(picker).ToBeFocusedAsync();
        await Assertions.Expect(page.Locator(".file-face")).ToHaveCSSAsync("outline-style", "solid");
        var chooser = await page.RunAndWaitForFileChooserAsync(() => page.Keyboard.PressAsync("Enter"));
        await chooser.SetFilesAsync(HomeClient.FixturePath("event-document.pdf"));
        await page.Keyboard.PressAsync("Tab");
        await Assertions.Expect(paste).ToBeFocusedAsync();
        await Assertions.Expect(paste).ToHaveCSSAsync("outline-style", "solid");
        await page.Keyboard.PressAsync("Enter");
        await Assertions.Expect(preview).ToBeVisibleAsync();
        await Assertions.Expect(paste).ToBeFocusedAsync();
        await AssertNoOverflowAsync(page);
        Assert.True((await BoxAsync(preview)).Height <= 224);
        Assert.True((await BoxAsync(remove)).Height >= 44);
        Assert.True((await BoxAsync(picker)).Y >= (await BoxAsync(remove)).Y + (await BoxAsync(remove)).Height);
        var pill = await BoxAsync(page.GetByText("Wybierz plik", new() { Exact = true }));
        var pasteBox = await BoxAsync(paste);
        Assert.Equal(pill.Width, pasteBox.Width);
        Assert.Equal(pill.X, pasteBox.X);
        Assert.True(pasteBox.Y >= pill.Y + pill.Height);

        await page.EvaluateAsync("() => window.clipboardScenario = 'text'");
        await page.Keyboard.PressAsync("Enter");
        await Assertions.Expect(problem).ToContainTextAsync("W schowku nie ma obrazu");
        await Assertions.Expect(preview).ToBeVisibleAsync();
        await Assertions.Expect(note).ToHaveValueAsync("Wymyślony szkic");
        Assert.True((await BoxAsync(problem)).Y >= pasteBox.Y + pasteBox.Height);
        await AssertNoOverflowAsync(page);
        await page.Keyboard.PressAsync("Tab");
        await Assertions.Expect(submit).ToBeFocusedAsync();
        await Assertions.Expect(submit).ToHaveCSSAsync("outline-style", "solid");

        await note.FocusAsync();
        await page.Keyboard.PressAsync("Tab");
        await Assertions.Expect(remove).ToBeFocusedAsync();
        await Assertions.Expect(remove).ToHaveCSSAsync("outline-style", "solid");
        await page.Keyboard.PressAsync("Space");
        await Assertions.Expect(picker).ToBeFocusedAsync();
        await Assertions.Expect(preview).ToBeHiddenAsync();
        await Assertions.Expect(page.Locator("#intake-status")).ToHaveTextAsync("Usunięto wklejony obraz.");
        await chooser.SetFilesAsync(HomeClient.FixturePath("event-document.pdf"));
        await Assertions.Expect(problem).ToBeHiddenAsync();
        await page.EvaluateAsync("() => window.clipboardScenario = 'refused'");
        await paste.PressAsync("Enter");
        await Assertions.Expect(problem).ToContainTextAsync("Brak dostępu do schowka");
        await Assertions.Expect(fileName).ToHaveTextAsync("event-document.pdf");
        await Assertions.Expect(note).ToHaveValueAsync("Wymyślony szkic");
        await chooser.SetFilesAsync(HomeClient.FixturePath("event-screenshot.jpg"));
        await Assertions.Expect(fileName).ToHaveTextAsync("event-screenshot.jpg");
        await Assertions.Expect(problem).ToBeHiddenAsync();
        Assert.Equal(0, Volatile.Read(ref posts));

        await using var unsupported = await browser.NewContextAsync();
        await unsupported.AddInitScriptAsync("Object.defineProperty(navigator, 'clipboard', { value: { readText() {} } })");
        var other = await unsupported.NewPageAsync();
        await other.GotoAsync(home);
        await Assertions.Expect(other.GetByRole(AriaRole.Button, new() { Name = "Wklej zrzut ekranu" })).ToHaveCountAsync(0);
        await other.GetByRole(AriaRole.Button, new() { Name = "Wybierz plik" }).FocusAsync();
        await other.Keyboard.PressAsync("Tab");
        await Assertions.Expect(other.GetByRole(AriaRole.Button, new() { Name = "Dodaj do kalendarza" })).ToBeFocusedAsync();
    }

    private static async Task CheckPastedImageRecoveryAsync(IBrowser browser, TimeProvider clock)
    {
        await using var database = new PostgresFixture();
        await database.InitializeAsync();
        var posts = new IntakePosts();
        await using var host = BrowserReviewHost.Create(database.ConnectionString, SourceStatus.Succeeded, clock, observer: posts);
        using var client = host.CreateClient();
        var home = Assert.IsType<Uri>(client.BaseAddress);
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        var savedPage = await context.NewPageAsync();
        var requests = 0;
        page.Request += (_, request) =>
        {
            if (request.Method == "POST")
            {
                Interlocked.Increment(ref requests);
            }
        };
        await page.GotoAsync(new Uri(home, HomeClient.AddPath).AbsoluteUri);
        var note = page.GetByLabel("Wpisz notatkę");
        var submit = page.GetByRole(AriaRole.Button, new() { Name = "Dodaj do kalendarza" });
        var fileName = page.Locator("#file-name");
        var preview = page.GetByRole(AriaRole.Img, new() { Name = "Podgląd wklejonego obrazu" });
        var feedback = page.Locator("#intake-feedback");
        var alerts = feedback.GetByRole(AriaRole.Alert);
        var clipboardBytes = await File.ReadAllBytesAsync(HomeClient.FixturePath("event-screenshot.png"));
        const string draft = "  Rower do przeglądu\nW piątek.  ";
        await note.FillAsync(draft);
        await PasteAsync(note, clipboardBytes);
        await Assertions.Expect(preview).ToBeVisibleAsync();
        Assert.True(await PasteAsync(note, text: "Tekst ze schowka"), "Text-only paste was canceled.");
        await Assertions.Expect(preview).ToBeVisibleAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Usuń wklejony obraz" }).ClickAsync();
        await Assertions.Expect(note).ToHaveValueAsync(draft);
        await Assertions.Expect(preview).ToBeHiddenAsync();
        await submit.ClickAsync();
        await ExpectSavedAsync();
        Assert.Empty(Assert.Single(posts.Files));

        await note.FocusAsync();
        await PasteAsync(note, clipboardBytes);
        await Assertions.Expect(preview).ToBeVisibleAsync();
        var picked = HomeClient.FixturePath("event-screenshot.jpg");
        await page.Locator("#file").SetInputFilesAsync(picked);
        await Assertions.Expect(fileName).ToHaveTextAsync("event-screenshot.jpg");
        await Assertions.Expect(preview).ToBeHiddenAsync();
        await submit.ClickAsync();
        await ExpectSavedAsync();
        Assert.Equal(await File.ReadAllBytesAsync(picked), Assert.Single(posts.Files.ElementAt(1)));

        var savedUrl = new Uri(home, "/items").AbsoluteUri;
        await savedPage.GotoAsync(savedUrl);
        var entries = savedPage.Locator(".saved .entry");
        await Assertions.Expect(entries).ToHaveCountAsync(2);
        await note.FillAsync(draft);
        Assert.True(await PasteAsync(note, clipboardBytes, text: "Tekst i obraz"), "Mixed paste was canceled.");
        await Assertions.Expect(note).ToBeFocusedAsync();
        await Assertions.Expect(preview).ToBeVisibleAsync();
        await submit.ClickAsync();
        await Assertions.Expect(alerts).ToContainTextAsync("Wybierz plik albo notatkę");
        await Assertions.Expect(note).ToHaveValueAsync(draft);
        await Assertions.Expect(fileName).ToHaveTextAsync("Nie wybrano pliku");
        await Assertions.Expect(preview).ToBeHiddenAsync();
        await savedPage.ReloadAsync();
        await Assertions.Expect(entries).ToHaveCountAsync(2);
        await submit.ClickAsync();
        await ExpectSavedAsync();
        Assert.Empty(posts.Files.ElementAt(3));

        var beforeOversized = Volatile.Read(ref requests);
        await PasteAsync(note, size: 10 * 1024 * 1024 + 1);
        await submit.ClickAsync();
        await Assertions.Expect(alerts).ToContainTextAsync("Plik przekracza 10 MiB.");
        Assert.Equal(beforeOversized, Volatile.Read(ref requests));
        await Assertions.Expect(fileName).ToHaveTextAsync("Nie wybrano pliku");

        byte[] corrupt = [1, 2, 3];
        await PasteAsync(note, corrupt);
        await Assertions.Expect(page.GetByText("Nie można pokazać podglądu.")).ToBeVisibleAsync();
        await submit.ClickAsync();
        await Assertions.Expect(alerts).ToContainTextAsync("Nie można odczytać pliku");
        Assert.Equal(corrupt, Assert.Single(posts.Files.Last()));
        await savedPage.ReloadAsync();
        await Assertions.Expect(entries).ToHaveCountAsync(3);

        async Task ExpectSavedAsync()
        {
            await Assertions.Expect(feedback).ToContainTextAsync("Zapisano: Wymyślone zebranie w szkole");
            await Assertions.Expect(submit).Not.ToHaveAttributeAsync("aria-busy", "true");
        }
    }

    private static async Task CheckPhoneAttachmentReplacementAsync(IBrowser browser, string connectionString, TimeProvider clock, BrowserNewContextOptions iphone)
    {
        var posts = new IntakePosts();
        await using var host = BrowserReviewHost.Create(connectionString, SourceStatus.Succeeded, clock, observer: posts);
        using var client = host.CreateClient();
        var add = new Uri(Assert.IsType<Uri>(client.BaseAddress), HomeClient.AddPath).AbsoluteUri;
        await using var context = await browser.NewContextAsync(iphone);
        var page = await context.NewPageAsync();
        // Intercept the chooser before tapping it, as in the desktop keyboard check.
        page.FileChooser += (_, _) => { };
        var attachments = page.Locator("#intake .drop");
        var picker = attachments.GetByRole(AriaRole.Button, new() { Name = "Wybierz plik", Exact = true });
        var paste = attachments.GetByRole(AriaRole.Button, new() { Name = "Wklej zrzut ekranu", Exact = true });
        var editor = page.GetByRole(AriaRole.Textbox, new() { Name = "Wpisz notatkę", Exact = true });
        var preview = attachments.GetByRole(AriaRole.Img, new() { Name = "Podgląd wklejonego obrazu" });
        var fileName = attachments.Locator("#file-name");
        var submit = page.GetByRole(AriaRole.Button, new() { Name = "Dodaj do kalendarza" });
        var feedback = page.Locator("#intake-feedback");
        const string pdf = "event-document.pdf";
        const string image = "event-screenshot.png";
        var pasted = await File.ReadAllBytesAsync(HomeClient.FixturePath("event-screenshot.jpg"));

        await page.GotoAsync(add);
        await Assertions.Expect(picker).ToBeVisibleAsync();
        await Assertions.Expect(paste).ToBeVisibleAsync();
        await Assertions.Expect(attachments.GetByRole(AriaRole.Button)).ToHaveCountAsync(2);

        var chooser = await page.RunAndWaitForFileChooserAsync(() => picker.TapAsync());
        Assert.False(chooser.IsMultiple);
        var accept = Assert.IsType<string>(await chooser.Element.GetAttributeAsync("accept"));
        string[] formats = [".pdf", ".png", ".jpg", ".jpeg", ".webp", "application/pdf", "image/png", "image/jpeg", "image/webp"];
        Assert.Equal(formats.Order(StringComparer.Ordinal), accept.Split(',').Order(StringComparer.Ordinal));
        await chooser.SetFilesAsync(HomeClient.FixturePath(pdf));
        await Assertions.Expect(fileName).ToHaveTextAsync(pdf);
        await paste.TapAsync();
        await Assertions.Expect(editor).ToBeFocusedAsync();
        await PasteAsync(editor, pasted, mime: "image/jpeg");
        await Assertions.Expect(preview).ToBeVisibleAsync();
        await Assertions.Expect(fileName).ToHaveTextAsync("Nowy plik lub obraz zastąpi wklejony.");
        await AssertNoOverflowAsync(page);
        Assert.Empty(posts.Files);
        await submit.TapAsync();
        await Assertions.Expect(feedback).ToContainTextAsync("Zapisano: Wymyślone zebranie w szkole");
        Assert.Equal(pasted, Assert.Single(Assert.Single(posts.Files)));

        await page.GotoAsync(add);
        await editor.TapAsync();
        await PasteAsync(editor, pasted, mime: "image/jpeg");
        await Assertions.Expect(preview).ToBeVisibleAsync();
        chooser = await page.RunAndWaitForFileChooserAsync(() => picker.TapAsync());
        await chooser.SetFilesAsync(HomeClient.FixturePath(image));
        await Assertions.Expect(preview).ToBeHiddenAsync();
        await Assertions.Expect(fileName).ToHaveTextAsync(image);
        await AssertNoOverflowAsync(page);
        Assert.Single(posts.Files);
        await submit.TapAsync();
        await Assertions.Expect(feedback).ToContainTextAsync("Zapisano: Wymyślone zebranie w szkole");
        Assert.Equal(2, posts.Files.Count);
        Assert.Equal(await File.ReadAllBytesAsync(HomeClient.FixturePath(image)), Assert.Single(posts.Files.Last()));
    }

    private static async Task CheckPhonePasteButtonAsync(IBrowser browser, string connectionString, TimeProvider clock, BrowserNewContextOptions iphone)
    {
        await using var host = BrowserReviewHost.Create(connectionString, SourceStatus.Succeeded, clock);
        using var client = host.CreateClient();
        await using var context = await browser.NewContextAsync(iphone);
        await context.AddInitScriptAsync("""
            Object.defineProperty(navigator, 'clipboard', { value: undefined });
            const execCommand = document.execCommand.bind(document);
            document.execCommand = (command, ...args) => {
                if (command !== 'paste') return execCommand(command, ...args);
                const target = document.activeElement;
                window.pasteAttempt = { focused: target.isContentEditable, event: window.event?.type ?? null };
                if (!window.pasteImage) return true;
                const clipboardData = new DataTransfer();
                const bytes = Uint8Array.from(atob(window.pasteImage), ch => ch.charCodeAt(0));
                clipboardData.items.add(new File([bytes], 'schowek.png', { type: 'image/png' }));
                target.dispatchEvent(new ClipboardEvent('paste', { bubbles: true, cancelable: true, clipboardData }));
                return false;
            };
            """);
        var page = await context.NewPageAsync();
        await page.GotoAsync(new Uri(Assert.IsType<Uri>(client.BaseAddress), HomeClient.AddPath).AbsoluteUri);
        var editor = page.GetByRole(AriaRole.Textbox, new() { Name = "Wpisz notatkę", Exact = true });
        var textarea = page.Locator("textarea[name=note]");
        var paste = page.GetByRole(AriaRole.Button, new() { Name = "Wklej zrzut ekranu", Exact = true });
        const string hintText = "Przytrzymaj pole notatki i wybierz „Wklej”.";
        var hint = page.GetByRole(AriaRole.Status).Filter(new() { HasText = hintText });
        var preview = page.GetByRole(AriaRole.Img, new() { Name = "Podgląd wklejonego obrazu" });
        const string draft = "Odebrać rower";
        await editor.FillAsync(draft);
        await paste.TapAsync(new() { Timeout = 3_000 });
        Assert.Equal("true:click", await page.EvaluateAsync<string>("`${window.pasteAttempt?.focused}:${window.pasteAttempt?.event}`"));
        await Assertions.Expect(editor).ToBeFocusedAsync();
        await Assertions.Expect(hint).ToHaveTextAsync(hintText);
        await Assertions.Expect(page.GetByRole(AriaRole.Alert)).ToHaveCountAsync(0);
        await Assertions.Expect(textarea).ToHaveValueAsync(draft);
        await Assertions.Expect(preview).ToBeHiddenAsync();

        var png = await File.ReadAllBytesAsync(HomeClient.FixturePath("event-screenshot.png"));
        await page.EvaluateAsync("image => window.pasteImage = image", Convert.ToBase64String(png));
        // Unlike a browser-driven tap, click() on a JS stack cannot run an awaited microtask before returning.
        Assert.Equal("true:click", await paste.EvaluateAsync<string>("""
            button => {
                window.pasteAttempt = null;
                button.focus();
                button.click();
                return `${window.pasteAttempt?.focused}:${window.pasteAttempt?.event}`;
            }
            """));
        await Assertions.Expect(preview).ToBeVisibleAsync();
        await Assertions.Expect(hint).ToHaveCountAsync(0);
        await Assertions.Expect(textarea).ToHaveValueAsync(draft);

        await page.EvaluateAsync("() => window.pasteImage = null");
        await paste.TapAsync();
        await Assertions.Expect(hint).ToHaveTextAsync(hintText);
        await Assertions.Expect(preview).ToBeVisibleAsync();
        await page.Keyboard.PressAsync("ControlOrMeta+a");
        // #186 intentionally cancels native rich paste and inserts plain text itself; assert what the user gets.
        await PasteAsync(editor, text: "Odebrać tramwaj", html: "<b>Nie ten tekst</b>");
        await Assertions.Expect(editor).ToHaveTextAsync("Odebrać tramwaj");
        await Assertions.Expect(textarea).ToHaveValueAsync("Odebrać tramwaj");
        await Assertions.Expect(hint).ToHaveCountAsync(0);
        await Assertions.Expect(preview).ToBeVisibleAsync();
    }

    private static async Task CheckPhoneIntakeAsync(IBrowser browser, string connectionString, TimeProvider clock, BrowserNewContextOptions iphone)
    {
        var posts = new IntakePosts();
        await using var host = BrowserReviewHost.Create(connectionString, SourceStatus.Succeeded, clock, observer: posts);
        using var client = host.CreateClient();
        var home = Assert.IsType<Uri>(client.BaseAddress);
        await using var context = await browser.NewContextAsync(iphone);
        var page = await context.NewPageAsync();
        await page.GotoAsync(new Uri(home, HomeClient.AddPath).AbsoluteUri);
        Assert.True(await page.EvaluateAsync<bool>("matchMedia('(pointer: coarse)').matches"));
        var label = page.GetByText("Wpisz notatkę", new() { Exact = true });
        var editor = page.GetByRole(AriaRole.Textbox, new() { Name = "Wpisz notatkę", Exact = true });
        var textarea = page.Locator("textarea[name=note]");
        await Assertions.Expect(editor).ToHaveCountAsync(1);
        await Assertions.Expect(page.GetByLabel("Wpisz notatkę", new() { Exact = true })).ToHaveCountAsync(1);
        await Assertions.Expect(editor).ToHaveAttributeAsync("contenteditable", "true");
        await Assertions.Expect(editor).ToHaveAttributeAsync("aria-multiline", "true");
        await Assertions.Expect(textarea).ToBeHiddenAsync();
        await label.TapAsync();
        await Assertions.Expect(editor).ToBeFocusedAsync();
        await page.Keyboard.PressAsync("Tab");
        await Assertions.Expect(page.GetByRole(AriaRole.Button, new() { Name = "Wybierz plik" })).ToBeFocusedAsync();
        await page.Keyboard.PressAsync("Shift+Tab");
        await Assertions.Expect(editor).ToBeFocusedAsync();
        await Assertions.Expect(editor).ToHaveCSSAsync("outline-style", "solid");
        const string example = "Na przykład: w piątek o 17:00 dentysta Oli, zabrać skierowanie";
        await Assertions.Expect(editor).ToHaveAttributeAsync("aria-placeholder", example);
        Assert.NotEqual("none", await editor.EvaluateAsync<string>("node => getComputedStyle(node, '::before').content"));
        await page.Keyboard.InsertTextAsync("Rower");
        Assert.Equal("none", await editor.EvaluateAsync<string>("node => getComputedStyle(node, '::before').content"));
        Assert.Equal(["Rower"], await textarea.EvaluateAsync<string[]>("node => new FormData(node.form).getAll('note')"));

        await editor.FillAsync("");
        var jpeg = await File.ReadAllBytesAsync(HomeClient.FixturePath("event-screenshot.jpg"));
        var preview = page.GetByRole(AriaRole.Img, new() { Name = "Podgląd wklejonego obrazu" });
        var remove = page.GetByRole(AriaRole.Button, new() { Name = "Usuń wklejony obraz" });
        var submit = page.GetByRole(AriaRole.Button, new() { Name = "Dodaj do kalendarza" });
        var feedback = page.Locator("#intake-feedback");
        var requests = 0;
        page.Request += (_, request) =>
        {
            if (request.Method == "POST")
            {
                Interlocked.Increment(ref requests);
            }
        };
        Assert.False(await PasteAsync(editor, jpeg, mime: "image/jpeg"));
        await Assertions.Expect(preview).ToBeVisibleAsync();
        await Assertions.Expect(editor).ToBeFocusedAsync();
        await Assertions.Expect(editor.Locator("img")).ToHaveCountAsync(0);
        await Assertions.Expect(textarea).ToHaveValueAsync("");
        await Assertions.Expect(remove).ToBeVisibleAsync();
        Assert.Equal(0, Volatile.Read(ref requests));
        await remove.TapAsync();
        await Assertions.Expect(preview).ToBeHiddenAsync();
        Assert.Empty(posts.Files);
        Assert.Equal(0, Volatile.Read(ref requests));
        await editor.TapAsync();
        Assert.False(await PasteAsync(editor, jpeg, mime: "image/jpeg"));
        await Assertions.Expect(preview).ToBeVisibleAsync();
        await submit.TapAsync();
        await Assertions.Expect(feedback).ToContainTextAsync("Zapisano: Wymyślone zebranie w szkole");
        await Assertions.Expect(preview).ToBeHiddenAsync();
        Assert.Equal(jpeg, Assert.Single(Assert.Single(posts.Files)));
        Assert.Equal(1, Volatile.Read(ref requests));

        var savedPage = await context.NewPageAsync();
        await savedPage.GotoAsync(new Uri(home, "/items").AbsoluteUri);
        var entries = savedPage.Locator(".saved .entry");
        await Assertions.Expect(entries).ToHaveCountAsync(1);
        const string draft = "Odebrać rower";
        await editor.FillAsync(draft);
        Assert.False(await PasteAsync(editor, jpeg, mime: "image/jpeg"));
        Assert.False(await PasteAsync(editor, jpeg, text: "Tekst i obraz", html: "<b>Tekst i obraz</b>", mime: "image/jpeg"));
        await Assertions.Expect(preview).ToBeVisibleAsync();
        await Assertions.Expect(editor).ToBeFocusedAsync();
        Assert.Equal(draft, await editor.TextContentAsync());
        await Assertions.Expect(editor.Locator("*")).ToHaveCountAsync(0);
        await submit.TapAsync();
        await Assertions.Expect(feedback.GetByRole(AriaRole.Alert)).ToContainTextAsync("Wybierz plik albo notatkę");
        await Assertions.Expect(preview).ToBeHiddenAsync();
        Assert.Equal(draft, await editor.TextContentAsync());
        await Assertions.Expect(textarea).ToHaveValueAsync(draft);
        await savedPage.ReloadAsync();
        await Assertions.Expect(entries).ToHaveCountAsync(1);
        await submit.TapAsync();
        await Assertions.Expect(feedback).ToContainTextAsync("Zapisano: Wymyślone zebranie w szkole");
        Assert.Empty(posts.Files.Last());
        await savedPage.ReloadAsync();
        await Assertions.Expect(entries).ToHaveCountAsync(2);

        var alert = feedback.GetByRole(AriaRole.Alert);
        var beforeLimits = Volatile.Read(ref requests);
        await editor.TapAsync();
        Assert.False(await PasteAsync(editor, size: 10 * 1024 * 1024 + 1));
        await submit.TapAsync();
        await Assertions.Expect(alert.GetByText("Plik przekracza 10 MiB.", new() { Exact = true })).ToBeVisibleAsync();
        Assert.Equal(beforeLimits, Volatile.Read(ref requests));
        await savedPage.ReloadAsync();
        await Assertions.Expect(entries).ToHaveCountAsync(2);

        await editor.TapAsync();
        Assert.False(await PasteAsync(editor, IntakeFormatsTests.OverPixelLimitPng()));
        await submit.TapAsync();
        await Assertions.Expect(alert.GetByText("Zdjęcie przekracza 20 megapikseli.", new() { Exact = true })).ToBeVisibleAsync();
        Assert.Equal(beforeLimits + 1, Volatile.Read(ref requests));
        await savedPage.ReloadAsync();
        await Assertions.Expect(entries).ToHaveCountAsync(2);

        await CheckPlainPhoneEditingAsync(page, editor, textarea);
        await CheckPhoneNoteOriginalAsync(page, editor, textarea, submit, feedback);
        await CheckPhoneDraftsAsync(page, home, editor, textarea, submit, feedback);
        await CheckNativeIntakeFallbacksAsync(browser, home, iphone);

        await using var uncertain = BrowserReviewHost.Create(connectionString, SourceStatus.Uncertain, clock);
        using var uncertainClient = uncertain.CreateClient();
        var uncertainHome = Assert.IsType<Uri>(uncertainClient.BaseAddress);
        await page.GotoAsync(new Uri(uncertainHome, HomeClient.AddPath).AbsoluteUri);
        await page.EvaluateAsync(PageNavigationCheck.MarkDocument);
        const string keep = "Może w sobotę spotkanie";
        await editor.FillAsync(keep);
        await submit.TapAsync();
        await Assertions.Expect(feedback.GetByRole(AriaRole.Alert)).ToContainTextAsync("Część danych jest niepewna");
        await PageNavigationCheck.SharedLink(page, "Kalendarz").TapAsync();
        await Assertions.Expect(page).ToHaveURLAsync(uncertainHome.AbsoluteUri);
        await PageNavigationCheck.SharedLink(page, "Dodaj").TapAsync();
        await Assertions.Expect(textarea).ToHaveValueAsync(keep);
        Assert.Equal(keep, await editor.TextContentAsync());
        Assert.True(await page.EvaluateAsync<bool>(PageNavigationCheck.IsSameDocument));
    }

    private static async Task CheckPlainPhoneEditingAsync(IPage page, ILocator editor, ILocator textarea)
    {
        await editor.FillAsync("Ala ma rower.");
        await editor.EvaluateAsync("node => getSelection().setBaseAndExtent(node.firstChild, 7, node.firstChild, 12)");
        Assert.False(await PasteAsync(editor, text: "<tramwaj>", html: "<b>Nie ten tekst</b>"));
        const string pasted = "Ala ma <tramwaj>.";
        await Assertions.Expect(textarea).ToHaveValueAsync(pasted);
        Assert.Equal(pasted, await editor.TextContentAsync());
        Assert.False(await PasteAsync(editor, html: "<a href='/items'>Odnośnik</a>"));
        Assert.False(await editor.EvaluateAsync<bool>("""
            node => {
                const dataTransfer = new DataTransfer();
                dataTransfer.setData('text/html', '<a href="/items">Odnośnik</a>');
                dataTransfer.setData('text/plain', 'Upuszczony tekst');
                return node.dispatchEvent(new DragEvent('drop', { bubbles: true, cancelable: true, dataTransfer }));
            }
            """));
        Assert.Equal(pasted, await editor.TextContentAsync());
        await page.Keyboard.PressAsync("Control+b");
        await page.Keyboard.InsertTextAsync(" z balkonu");
        await page.Keyboard.PressAsync("Backspace");
        await Assertions.Expect(textarea).ToHaveValueAsync("Ala ma <tramwaj> z balkon.");
        await Assertions.Expect(editor.Locator("*")).ToHaveCountAsync(0);
        await editor.FillAsync("Rower.");
        await page.Keyboard.PressAsync("Home");
        Assert.False(await PasteAsync(editor, text: "Plan:\r\n\r\n", html: "<p>Plan:</p><p><br></p>"));
        Assert.Equal("Plan:\n\nRower.", await textarea.InputValueAsync());
        await Assertions.Expect(editor.Locator(":not(div, br)")).ToHaveCountAsync(0);
    }

    private static async Task CheckPhoneNoteOriginalAsync(IPage page, ILocator editor, ILocator textarea, ILocator submit, ILocator feedback)
    {
        await editor.FillAsync("");
        await page.Keyboard.PressAsync("Enter");
        Assert.Equal("none", await editor.EvaluateAsync<string>("node => getComputedStyle(node, '::before').content"));
        await page.Keyboard.InsertTextAsync("Przegląd roweru");
        await page.Keyboard.PressAsync("Enter");
        await page.Keyboard.PressAsync("Enter");
        await page.Keyboard.InsertTextAsync("Zabrać <b>kartę</b>.");
        await page.Keyboard.PressAsync("Enter");
        const string text = "\nPrzegląd roweru\n\nZabrać <b>kartę</b>.\n";
        Assert.Equal(text, await textarea.InputValueAsync());
        await submit.TapAsync();
        await Assertions.Expect(feedback).ToContainTextAsync("Zapisano: Wymyślone zebranie w szkole");
        await Assertions.Expect(textarea).ToHaveValueAsync("");
        Assert.Equal("", await editor.TextContentAsync());
        Assert.NotEqual("none", await editor.EvaluateAsync<string>("node => getComputedStyle(node, '::before').content"));
        await feedback.GetByRole(AriaRole.Link, new() { Name = "Zobacz odczytane dane" }).TapAsync();
        await page.GetByRole(AriaRole.Link, new() { Name = "Pokaż źródło" }).TapAsync();
        var original = Assert.IsType<string>(await page.Locator(".note-text").TextContentAsync());
        Assert.Equal(text, original.Replace("\r\n", "\n", StringComparison.Ordinal));
    }

    private static async Task CheckPhoneDraftsAsync(IPage page, Uri home, ILocator editor, ILocator textarea, ILocator submit, ILocator feedback)
    {
        var add = new Uri(home, HomeClient.AddPath).AbsoluteUri;
        var calendarLink = PageNavigationCheck.SharedLink(page, "Kalendarz");
        var addLink = PageNavigationCheck.SharedLink(page, "Dodaj");
        await page.EvaluateAsync(PageNavigationCheck.MarkDocument);
        await addLink.TapAsync();
        await Assertions.Expect(page).ToHaveURLAsync(add);
        Assert.True(await page.EvaluateAsync<bool>(PageNavigationCheck.IsSameDocument));
        const string unsent = "Serwis roweru";
        await editor.FillAsync(unsent);
        await RoundTripAsync();
        await ExpectDraftAsync(unsent);
        await editor.FillAsync("");
        await RoundTripAsync();
        await ExpectDraftAsync("");

        await HoldConfirmationAsync("Przegląd lampy", async (release, _) =>
        {
            await OpenCalendarAsync();
            var newEvent = page.Locator("#event-new");
            await Assertions.Expect(newEvent).ToHaveCountAsync(0);
            release.TrySetResult();
            await Assertions.Expect(newEvent).ToBeVisibleAsync();
            await addLink.TapAsync();
            await Assertions.Expect(page).ToHaveURLAsync(add);
            await ExpectDraftAsync("");
        });
        const string returned = "Odebrać nowe klucze";
        await HoldConfirmationAsync(returned, async (release, _) =>
        {
            await RoundTripAsync();
            await ExpectDraftAsync(returned);
            release.TrySetResult();
            await ExpectDraftAsync("");
        });
        const string edited = "Kupić farbę";
        await HoldConfirmationAsync(edited, async (release, originalButton) =>
        {
            await RoundTripAsync();
            await ExpectDraftAsync(edited);
            await editor.FillAsync("Kupić dwie farby");
            await editor.FillAsync(edited);
            release.TrySetResult();
            // The replacement form shows no receipt for the old form; wait for its submit to finish.
            await page.WaitForFunctionAsync("button => !button.hasAttribute('aria-busy')", originalButton);
            await ExpectDraftAsync(edited);
        });

        Func<IRoute, Task> abort = route => route.Request.Method == "POST" ? route.AbortAsync() : route.ContinueAsync();
        await page.RouteAsync(add, abort);
        try
        {
            const string interrupted = "Podlać zioła na balkonie";
            await editor.FillAsync(interrupted);
            await submit.TapAsync();
            await Assertions.Expect(feedback.GetByRole(AriaRole.Alert)).ToContainTextAsync("Nie udało się potwierdzić wyniku");
            await RoundTripAsync();
            await ExpectDraftAsync(interrupted);
        }
        finally
        {
            await page.UnrouteAsync(add, abort);
        }

        async Task OpenCalendarAsync()
        {
            await calendarLink.TapAsync();
            await Assertions.Expect(page).ToHaveURLAsync(home.AbsoluteUri);
            Assert.True(await page.EvaluateAsync<bool>(PageNavigationCheck.IsSameDocument));
        }

        async Task RoundTripAsync()
        {
            await OpenCalendarAsync();
            await addLink.TapAsync();
            await Assertions.Expect(page).ToHaveURLAsync(add);
            Assert.True(await page.EvaluateAsync<bool>(PageNavigationCheck.IsSameDocument));
        }

        async Task ExpectDraftAsync(string text)
        {
            await Assertions.Expect(textarea).ToHaveValueAsync(text);
            Assert.Equal(text, await editor.TextContentAsync());
        }

        async Task HoldConfirmationAsync(string text, Func<TaskCompletionSource, IElementHandle, Task> whileHeld)
        {
            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Func<IRoute, Task> hold = async route =>
            {
                if (route.Request.Method != "POST")
                {
                    await route.ContinueAsync();
                    return;
                }
                var response = await route.FetchAsync();
                ready.TrySetResult();
                await release.Task;
                await route.FulfillAsync(new() { Response = response });
            };
            await page.RouteAsync(add, hold);
            try
            {
                await editor.FillAsync(text);
                await using var originalButton = await submit.ElementHandleAsync();
                await submit.TapAsync();
                await ready.Task.WaitAsync(TimeSpan.FromSeconds(10));
                await Assertions.Expect(submit).ToHaveAttributeAsync("aria-busy", "true");
                await whileHeld(release, originalButton);
            }
            finally
            {
                release.TrySetResult();
                await page.UnrouteAsync(add, hold);
            }
        }
    }

    private static async Task CheckNativeIntakeFallbacksAsync(IBrowser browser, Uri home, BrowserNewContextOptions iphone)
    {
        var add = new Uri(home, HomeClient.AddPath).AbsoluteUri;
        await using var desktop = await browser.NewContextAsync(new() { ViewportSize = new() { Width = 375, Height = 800 } });
        await desktop.GrantPermissionsAsync(["clipboard-read", "clipboard-write"], new() { Origin = home.GetLeftPart(UriPartial.Authority) });
        var page = await desktop.NewPageAsync();
        var posts = 0;
        page.Request += (_, request) =>
        {
            if (request.Method == "POST")
            {
                Interlocked.Increment(ref posts);
            }
        };
        await page.GotoAsync(add);
        Assert.True(await page.EvaluateAsync<bool>("matchMedia('(pointer: fine)').matches"));
        var note = page.GetByLabel("Wpisz notatkę", new() { Exact = true });
        Assert.Equal("TEXTAREA", await note.EvaluateAsync<string>("node => node.tagName"));
        await Assertions.Expect(note).ToBeVisibleAsync();
        var preview = page.GetByRole(AriaRole.Img, new() { Name = "Podgląd wklejonego obrazu" });
        var png = await File.ReadAllBytesAsync(HomeClient.FixturePath("event-screenshot.png"));
        var clipboardImage = "data:image/png;base64," + Convert.ToBase64String(png);
        await WriteClipboardAsync();
        await note.PressAsync("Control+V");
        await Assertions.Expect(preview).ToBeVisibleAsync();
        Assert.Equal(0, Volatile.Read(ref posts));

        await page.GotoAsync(home.AbsoluteUri);
        await page.EvaluateAsync(PageNavigationCheck.MarkDocument);
        await WriteClipboardAsync();
        await PageNavigationCheck.SharedLink(page, "Kalendarz").PressAsync("Control+V");
        await Assertions.Expect(page).ToHaveURLAsync(add);
        await Assertions.Expect(preview).ToBeVisibleAsync();
        Assert.True(await page.EvaluateAsync<bool>(PageNavigationCheck.IsSameDocument));
        Assert.Equal(0, Volatile.Read(ref posts));

        await using var native = await browser.NewContextAsync(new BrowserNewContextOptions(iphone) { JavaScriptEnabled = false });
        var nativePage = await native.NewPageAsync();
        await nativePage.GotoAsync(add);
        var textarea = nativePage.GetByLabel("Wpisz notatkę", new() { Exact = true });
        Assert.Equal("TEXTAREA", await textarea.EvaluateAsync<string>("node => node.tagName"));
        const string text = "Odebrać książkę z biblioteki";
        await textarea.FillAsync(text);
        await nativePage.GetByRole(AriaRole.Button, new() { Name = "Dodaj do kalendarza" }).TapAsync();
        var feedback = nativePage.Locator("#intake-feedback");
        await Assertions.Expect(feedback).ToContainTextAsync("Zapisano: Wymyślone zebranie w szkole");
        await feedback.GetByRole(AriaRole.Link, new() { Name = "Zobacz odczytane dane" }).TapAsync();
        await nativePage.GetByRole(AriaRole.Link, new() { Name = "Pokaż źródło" }).TapAsync();
        Assert.Equal(text, await nativePage.Locator(".note-text").TextContentAsync());

        Task WriteClipboardAsync() => page.EvaluateAsync("""
            async image => {
                const png = await fetch(image).then(response => response.blob());
                await navigator.clipboard.write([new ClipboardItem({ 'image/png': png })]);
            }
            """, clipboardImage);
    }

    private static Task<bool> PasteAsync(ILocator target, byte[]? bytes = null, string? text = null, int size = 0, byte[]? another = null,
        string? html = null, string mime = "image/png") =>
        target.EvaluateAsync<bool>("""
            (target, { image, text, size, another, html, mime }) => {
                const clipboardData = new DataTransfer();
                if (text !== null) clipboardData.setData('text/plain', text);
                if (html !== null) clipboardData.setData('text/html', html);
                if (image !== null || size) {
                    const data = image === null ? new Uint8Array(size) : Uint8Array.from(atob(image), ch => ch.charCodeAt(0));
                    const extension = mime === 'image/jpeg' ? 'jpg' : 'png';
                    clipboardData.items.add(new File([data], `schowek.${extension}`, { type: mime }));
                }
                if (another !== null) {
                    const data = Uint8Array.from(atob(another), ch => ch.charCodeAt(0));
                    clipboardData.items.add(new File([data], 'drugi.png', { type: 'image/png' }));
                }
                return target.dispatchEvent(new ClipboardEvent('paste', { bubbles: true, cancelable: true, clipboardData }));
            }
            """, new { image = bytes is null ? null : Convert.ToBase64String(bytes), text, size, another = another is null ? null : Convert.ToBase64String(another), html, mime });

    // Chromium's request events omit multipart file bytes; capture the actual HTTP body before intake reads it.
    private sealed class IntakePosts : IStartupFilter
    {
        public ConcurrentQueue<List<byte[]>> Files { get; } = new();

        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (context, proceed) =>
            {
                var request = context.Request;
                if (HttpMethods.IsPost(request.Method) && request.Path == HomeClient.AddPath)
                {
                    var type = MediaTypeHeaderValue.Parse(request.ContentType ?? "");
                    Assert.Equal("multipart/form-data", type.MediaType.Value);
                    request.EnableBuffering();
                    var reader = new MultipartReader(type.Boundary.Value ?? "", request.Body);
                    var files = new List<byte[]>();
                    while (await reader.ReadNextSectionAsync(context.RequestAborted) is { } section)
                    {
                        var disposition = ContentDispositionHeaderValue.Parse(section.ContentDisposition ?? "");
                        if (!disposition.Parameters.Any(parameter => parameter.Name.Value is "filename" or "filename*"))
                        {
                            continue;
                        }
                        Assert.Equal("file", HeaderUtilities.RemoveQuotes(disposition.Name).Value);
                        using var contents = new MemoryStream();
                        await section.Body.CopyToAsync(contents, context.RequestAborted);
                        files.Add(contents.ToArray());
                    }
                    Files.Enqueue(files);
                    request.Body.Position = 0;
                }
                await proceed(context);
            });
            next(app);
        };
    }

    private static async Task CheckOversizedIntakeRecoveryAsync(IPage page, Uri home, string text, string previousItemUrl)
    {
        var note = page.GetByLabel("Wpisz notatkę");
        var file = page.Locator("#file");
        var fileName = page.Locator("#file-name");
        var submit = page.Locator("#intake button[type=submit]");
        var feedback = page.Locator("#intake-feedback");
        var oversized = new FilePayload { Name = "oversized.pdf", MimeType = "application/pdf", Buffer = new byte[10 * 1024 * 1024 + 1] };
        var posts = 0;
        page.Request += CountPosts;
        try
        {
            await note.FillAsync(text);
            await file.SetInputFilesAsync(oversized);
            await Assertions.Expect(fileName).ToHaveTextAsync(oversized.Name);
            await submit.ClickAsync();
            await Assertions.Expect(feedback.GetByRole(AriaRole.Alert)).ToContainTextAsync("Wybierz plik albo notatkę");
            await Assertions.Expect(note).ToHaveValueAsync(text);
            await Assertions.Expect(file).ToHaveValueAsync("");
            await Assertions.Expect(fileName).ToHaveTextAsync("Nie wybrano pliku");
            Assert.Equal(0, Volatile.Read(ref posts));
            await AssertNoOverflowAsync(page);

            await note.FillAsync("");
            await file.SetInputFilesAsync(oversized);
            await Assertions.Expect(fileName).ToHaveTextAsync(oversized.Name);
            await submit.PressAsync("Enter");
            await Assertions.Expect(feedback.GetByRole(AriaRole.Alert)).ToContainTextAsync("Plik przekracza 10 MiB.");
            await Assertions.Expect(submit).ToBeFocusedAsync();
            Assert.Equal(0, Volatile.Read(ref posts));
            await Assertions.Expect(file).ToHaveValueAsync("");
            await Assertions.Expect(fileName).ToHaveTextAsync("Nie wybrano pliku");
            await AssertNoOverflowAsync(page);

            await note.FillAsync(text);
            await submit.ClickAsync();
            await Assertions.Expect(feedback).ToContainTextAsync("Zapisano: Wymyślone zebranie w szkole");
            var item = feedback.GetByRole(AriaRole.Link, new() { Name = "Zobacz odczytane dane" });
            var href = Assert.IsType<string>(await item.GetAttributeAsync("href"));
            Assert.StartsWith("/items/", href, StringComparison.Ordinal);
            Assert.NotEqual(previousItemUrl, new Uri(home, href).AbsoluteUri);
            await Assertions.Expect(note).ToHaveValueAsync("");
            Assert.Equal(1, Volatile.Read(ref posts));
        }
        finally
        {
            page.Request -= CountPosts;
        }

        void CountPosts(object? sender, IRequest request)
        {
            if (request.Method == "POST" && new Uri(request.Url).AbsolutePath == HomeClient.AddPath)
            {
                Interlocked.Increment(ref posts);
            }
        }
    }

    private static async Task CheckDelayedIntakeAndNoticeAsync(IBrowser browser, IPage page, TimeProvider clock)
    {
        await using var database = new PostgresFixture();
        await database.InitializeAsync();
        var extractor = new BrowserReviewHost.RegionExtractor();
        await using var host = BrowserReviewHost.Create(database.ConnectionString, SourceStatus.Succeeded, clock, extractor: extractor);
        using var client = host.CreateClient();
        var home = Assert.IsType<Uri>(client.BaseAddress);
        var seed = await HomeClient.SubmitAsync(client, BrowserReviewHost.RegionExtractor.FirstNote, null, CancellationToken.None);
        var firstItem = System.Text.RegularExpressions.Regex.Match(seed, "href=\"(/items/[0-9a-f-]{36})\"",
            System.Text.RegularExpressions.RegexOptions.None, TimeSpan.FromSeconds(1)).Groups[1].Value;
        Assert.NotEmpty(firstItem);
        var itemUrl = new Uri(home, firstItem);
        var sourceId = firstItem.Split('/')[^1];
        var eventUrl = new Uri(home, $"/?month=2027-02&day=2027-02-12&shown=1&submitted={sourceId}#event-new");

        await page.Clock.InstallAsync();
        var addUrl = new Uri(home, HomeClient.AddPath).AbsoluteUri;
        await page.GotoAsync(addUrl);
        await page.EvaluateAsync(PageNavigationCheck.MarkDocument);
        var draft = page.GetByLabel("Wpisz notatkę");
        var submit = page.Locator("#intake button[type=submit]");
        var status = page.Locator("#intake-status[role=status]");
        var feedback = page.Locator("#intake-feedback");
        var month = page.Locator("#month-label");
        var posts = 0;
        page.Request += CountPosts;
        void CountPosts(object? sender, IRequest request)
        {
            if (request.Method == "POST" && new Uri(request.Url).AbsolutePath == HomeClient.AddPath)
            {
                Interlocked.Increment(ref posts);
            }
        }

        var staleCalendar = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var deliverCalendar = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        const string pattern = "**/?month=2027-01&submitted=*";
        Func<IRoute, Task> holdCalendar = async route =>
        {
            if (route.Request.Headers.TryGetValue("x-household-region", out var region) && region == "month")
            {
                var old = await route.FetchAsync();
                staleCalendar.TrySetResult();
                await deliverCalendar.Task;
                await route.FulfillAsync(new() { Response = old });
            }
            else
            {
                await route.ContinueAsync();
            }
        };
        await page.RouteAsync(pattern, holdCalendar);
        try
        {
            var file = page.Locator("#file");
            var longName = new string('a', 100) + ".png";
            await file.SetInputFilesAsync(new FilePayload { Name = longName, MimeType = "image/png", Buffer = await File.ReadAllBytesAsync(HomeClient.FixturePath("image.png")) });
            await submit.PressAsync("Enter");
            await extractor.File.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await Assertions.Expect(status).ToContainTextAsync("Odczytuję plik");
            await Assertions.Expect(feedback).ToContainTextAsync(longName);
            await Assertions.Expect(submit).ToHaveAttributeAsync("aria-disabled", "true");
            await Assertions.Expect(submit).ToBeFocusedAsync();
            // The turning ring is in the strip, so the button has none of its own.
            Assert.Equal("none", await submit.EvaluateAsync<string>("button => getComputedStyle(button, '::before').content"));
            await AssertNoOverflowAsync(page);
            // requestSubmit also exercises the guard when a second submit does not use this button.
            await page.Locator("#intake form").EvaluateAsync("form => form.requestSubmit()");
            // A reading may take longer than the deadline of the quick widget requests.
            await page.Clock.FastForwardAsync(90_000);
            await Assertions.Expect(submit).ToHaveAttributeAsync("aria-disabled", "true");
            await Assertions.Expect(feedback).ToContainTextAsync("Odczytuję plik");
            // The member goes back to Kalendarz before the reading ends: its result must not disturb what they do there.
            await PageNavigationCheck.SharedLink(page, "Kalendarz").ClickAsync();
            await Assertions.Expect(month).ToHaveTextAsync("grudzień 2026");
            var next = page.Locator("#month [data-direction=next]");
            await next.PressAsync("Enter");
            await Assertions.Expect(month).ToHaveTextAsync("styczeń 2027");
            extractor.File.Release.TrySetResult();
            await staleCalendar.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await Assertions.Expect(next).ToBeFocusedAsync();
            await next.PressAsync("Enter");
            await Assertions.Expect(month).ToHaveTextAsync("luty 2027");
            var februaryUrl = page.Url;
            await Assertions.Expect(next).ToHaveCSSAsync("outline-style", "solid");
            deliverCalendar.TrySetResult();
            await Assertions.Expect(page.Locator("#event-new")).ToContainTextAsync("Spis licznika");
            await Assertions.Expect(page.Locator("main #types, main #notifications, main .gmail-proof")).ToHaveCountAsync(0);
            await ExpectWaitingAsync(page, 2);
            await Assertions.Expect(next).ToBeFocusedAsync();
            await Assertions.Expect(month).ToHaveTextAsync("luty 2027");
            Assert.Equal(februaryUrl, page.Url);
            Assert.Equal(1, Volatile.Read(ref posts));
            Assert.True(await page.EvaluateAsync<bool>(PageNavigationCheck.IsSameDocument));
            await AssertNoOverflowAsync(page);

            await CheckOutsideEventAsync(page, home, extractor.Outside);

            await draft.FillAsync(BrowserReviewHost.RegionExtractor.UncertainNote);
            await submit.PressAsync("Enter");
            await extractor.Uncertain.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await Assertions.Expect(status).ToContainTextAsync("Odczytuję notatkę");
            extractor.Uncertain.Release.TrySetResult();
            await Assertions.Expect(feedback.GetByRole(AriaRole.Alert)).ToContainTextAsync("Część danych jest niepewna");
            await Assertions.Expect(draft).ToHaveValueAsync(BrowserReviewHost.RegionExtractor.UncertainNote);
            await Assertions.Expect(submit).ToBeFocusedAsync();

            await Assertions.Expect(submit).Not.ToHaveAttributeAsync("aria-busy", "true");
            var beforeInterruption = Volatile.Read(ref posts);
            const string interruptedNote = "Podlać zioła na balkonie";
            await draft.FillAsync(interruptedNote);
            Func<IRoute, Task> loseIntake = route => route.Request.Method == "POST" ? route.AbortAsync() : route.ContinueAsync();
            await page.RouteAsync(addUrl, loseIntake);
            try
            {
                await submit.PressAsync("Enter");
                var lost = feedback.GetByRole(AriaRole.Alert);
                await Assertions.Expect(lost).ToContainTextAsync("Nie udało się potwierdzić wyniku");
                await Assertions.Expect(lost.GetByRole(AriaRole.Link, new() { Name = "Otwórz Dokumenty" })).ToHaveAttributeAsync("href", "/items");
                await Assertions.Expect(draft).ToHaveValueAsync(interruptedNote);
                Assert.Equal(addUrl, page.Url);
                Assert.Equal(beforeInterruption + 1, Volatile.Read(ref posts));
                await AssertNoOverflowAsync(page);
            }
            finally
            {
                await page.UnrouteAsync(addUrl, loseIntake);
            }
            await CheckTypeActionDuringIntakeAsync(page, home, extractor.Untyped);
        }
        finally
        {
            extractor.File.Release.TrySetResult();
            extractor.Outside.Release.TrySetResult();
            extractor.Uncertain.Release.TrySetResult();
            extractor.Untyped.Release.TrySetResult();
            deliverCalendar.TrySetResult();
            await page.UnrouteAsync(pattern, holdCalendar);
            page.Request -= CountPosts;
        }

        await using var native = await browser.NewContextAsync(new() { JavaScriptEnabled = false, ViewportSize = new() { Width = 375, Height = 800 } });
        var nativePage = await native.NewPageAsync();
        await nativePage.GotoAsync(new Uri(home, $"{HomeClient.AddPath}?submitted={sourceId}").AbsoluteUri);
        await nativePage.GetByRole(AriaRole.Link, new() { Name = "Przejdź do wydarzenia" }).PressAsync("Enter");
        await Assertions.Expect(nativePage.Locator("#month #event-new:target")).ToContainTextAsync("Przegląd komina");
        await Assertions.Expect(nativePage.Locator("#month .selected")).ToHaveAttributeAsync("data-day", "2027-02-12");
        await nativePage.GetByRole(AriaRole.Link, new() { Name = "Poprzedni miesiąc: styczeń 2027" }).PressAsync("Enter");
        await Assertions.Expect(nativePage.Locator("#month-label")).ToHaveTextAsync("styczeń 2027");
        await AssertDarkAsync(nativePage);
        await PageNavigationCheck.SharedLink(nativePage, "Płatności").PressAsync("Enter");
        var nativePay = nativePage.Locator("#payments").GetByRole(AriaRole.Listitem).Filter(new() { HasText = "Zaliczka za komin" })
            .GetByRole(AriaRole.Button, new() { Name = "Zapłacone" });
        var nativeUndo = nativePage.Locator("#payments").GetByRole(AriaRole.Button, new() { Name = "Cofnij" });
        await nativePay.PressAsync("Enter");
        await Assertions.Expect(nativeUndo).ToBeVisibleAsync();
        Assert.EndsWith("/payments", nativePage.Url, StringComparison.Ordinal);
        await nativeUndo.PressAsync("Enter");
        await Assertions.Expect(nativePay).ToBeVisibleAsync();
        Assert.EndsWith("/payments", nativePage.Url, StringComparison.Ordinal);
        var paidForm = nativePay.Locator("..");
        var fields = nativePage.APIRequest.CreateFormData();
        fields.Set("id", await paidForm.Locator("input[name=id]").InputValueAsync());
        fields.Set("__RequestVerificationToken", await paidForm.Locator("input[name=__RequestVerificationToken]").InputValueAsync());
        var action = new Uri(home, Assert.IsType<string>(await paidForm.GetAttributeAsync("action")));
        var marked = await nativePage.APIRequest.PostAsync(action.AbsoluteUri, new() { Form = fields, MaxRedirects = 0 });
        Assert.Equal(302, marked.Status);
        await nativePage.GotoAsync(eventUrl.AbsoluteUri);
        await Assertions.Expect(nativeUndo).ToHaveCountAsync(0);
        await nativePage.GotoAsync(new Uri(home, "/payments").AbsoluteUri);
        await Assertions.Expect(nativeUndo).ToBeVisibleAsync();
        await nativePage.ReloadAsync();
        await Assertions.Expect(nativeUndo).ToHaveCountAsync(0);
        await nativePage.GotoAsync(itemUrl.AbsoluteUri);
        await nativePage.GetByRole(AriaRole.Button, new() { Name = "Cofnij" }).PressAsync("Enter");
        await Assertions.Expect(nativePage.Locator(".item-payments li:target")).ToContainTextAsync("Nie zapłacono");

        await CheckPaymentOnlyIntakeAsync(page, home);
        await CheckJumpsToAddedEventsAsync(page, home);
    }

    private static async Task CheckJumpsToAddedEventsAsync(IPage page, Uri home)
    {
        var feedback = page.Locator("#intake-feedback");
        var submit = page.Locator("#intake button[type=submit]");
        var selected = page.Locator("#month .selected");
        var added = page.Locator("#month #event-new");
        foreach (var (note, saved, month, day) in new[]
        {
            (BrowserReviewHost.RegionExtractor.VisibleEventAndPaymentNote, "Przegląd roweru", "grudzień 2026", "2026-12-30"),
            (BrowserReviewHost.RegionExtractor.FirstNote, "Przegląd komina", "luty 2027", "2027-02-12"),
        })
        {
            await page.GotoAsync(new Uri(home, HomeClient.AddPath).AbsoluteUri);
            await AddAsync(note, saved);
            await JumpAsync();
            await Assertions.Expect(page.Locator("#month-label")).ToHaveTextAsync(month);
            await Assertions.Expect(selected).ToHaveAttributeAsync("data-day", day);
            await Assertions.Expect(added).ToBeFocusedAsync();
            await Assertions.Expect(added).ToContainTextAsync(saved);
        }

        // Twelve earlier events of the same past day push the added one beyond the first batch.
        await page.GotoAsync(new Uri(home, HomeClient.AddPath).AbsoluteUri);
        await AddAsync(BrowserReviewHost.RegionExtractor.EarlierPastNote, "Warsztaty jesienne");
        await AddAsync(BrowserReviewHost.RegionExtractor.PastNote, "Zebranie jesienne");
        await JumpAsync();
        await Assertions.Expect(page.Locator("#month-label")).ToHaveTextAsync("listopad 2026");
        await Assertions.Expect(selected).ToHaveAttributeAsync("data-day", "2026-11-18");
        await Assertions.Expect(added).ToBeFocusedAsync();
        var target = page.Locator("#month .row").Nth(12);
        await Assertions.Expect(target).ToHaveIdAsync("event-new");
        await Assertions.Expect(target).ToContainTextAsync("Zebranie jesienne");
        await Assertions.Expect(target.GetByText("Nowe")).ToBeVisibleAsync();

        async Task AddAsync(string note, string saved)
        {
            await page.GetByLabel("Wpisz notatkę").FillAsync(note);
            await submit.PressAsync("Enter");
            await Assertions.Expect(feedback).ToContainTextAsync($"Zapisano: {saved}");
            await Assertions.Expect(submit).Not.ToHaveAttributeAsync("aria-busy", "true");
        }

        async Task JumpAsync()
        {
            await page.EvaluateAsync(PageNavigationCheck.MarkDocument);
            await feedback.GetByRole(AriaRole.Link, new() { Name = "Przejdź do wydarzenia" }).PressAsync("Enter");
            await Assertions.Expect(added).ToHaveCountAsync(1);
            Assert.True(await page.EvaluateAsync<bool>(PageNavigationCheck.IsSameDocument));
        }
    }

    private static async Task CheckPaymentOnlyIntakeAsync(IPage page, Uri home)
    {
        await page.GotoAsync(new Uri(home, HomeClient.AddPath).AbsoluteUri);
        await page.EvaluateAsync(PageNavigationCheck.MarkDocument);
        var intake = page.Locator("#intake");
        await intake.GetByLabel("Wpisz notatkę").FillAsync(BrowserReviewHost.RegionExtractor.PaymentOnlyNote);
        await intake.GetByRole(AriaRole.Button, new() { Name = "Dodaj do kalendarza" }).PressAsync("Enter");
        await Assertions.Expect(intake.Locator("#intake-feedback")).ToContainTextAsync("Zapisano: Naprawa lampy");
        await Assertions.Expect(page.Locator("#payments")).ToHaveCountAsync(0);
        await PageNavigationCheck.SharedLink(page, "Płatności").ClickAsync();
        await Assertions.Expect(page.Locator("#payments-list")).ToContainTextAsync("Opłata za naprawę lampy");
        Assert.True(await page.EvaluateAsync<bool>(PageNavigationCheck.IsSameDocument));
    }

    /// <summary>The number on Dokumenty in the shared navigation.</summary>
    private static async Task ExpectWaitingAsync(IPage page, int expected)
    {
        var count = page.Locator(".app-nav .count");
        await Assertions.Expect(count).ToHaveCountAsync(expected == 0 ? 0 : 1);
        if (expected > 0)
        {
            await Assertions.Expect(count).ToHaveTextAsync($"{expected}, bez typu: {expected}");
        }
    }

    /// <summary>An intake on Dodaj and a type decision in Dokumenty overlap: the count and the rows show both results.</summary>
    private static async Task CheckTypeActionDuringIntakeAsync(IPage page, Uri home, BrowserReviewHost.ReadingGate reading)
    {
        var addUrl = new Uri(home, HomeClient.AddPath).AbsoluteUri;
        await page.GotoAsync(addUrl);
        await page.EvaluateAsync(PageNavigationCheck.MarkDocument);
        var draft = page.GetByLabel("Wpisz notatkę");
        var submit = page.Locator("#intake button[type=submit]");
        await ExpectWaitingAsync(page, 2);
        var rows = page.Locator("#types .pending");
        var status = page.Locator("#action-status");
        var answered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var deliver = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        const string pattern = "**/items?*handler=Pick*";
        Func<IRoute, Task> holdPick = async route =>
        {
            var old = await route.FetchAsync();
            answered.TrySetResult();
            await deliver.Task;
            await route.FulfillAsync(new() { Response = old });
        };
        await page.RouteAsync(pattern, holdPick);
        try
        {
            await draft.FillAsync(BrowserReviewHost.RegionExtractor.UntypedNote);
            await submit.PressAsync("Enter");
            await reading.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await PageNavigationCheck.SharedLink(page, "Dokumenty").ClickAsync();
            await Assertions.Expect(rows).ToHaveCountAsync(2);
            await PickAsync("Przegląd komina");
            await answered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await page.RunAndWaitForResponseAsync(() =>
            {
                reading.Release.TrySetResult();
                return Task.CompletedTask;
            }, response => response.Request.Method == "POST" && response.Url == addUrl);
            deliver.TrySetResult();
            await Assertions.Expect(status).ToHaveTextAsync("Przypisano typ Umowy: Przegląd komina.");
            // The type answer was read before the note was saved: the card keeps both results.
            await Assertions.Expect(rows).ToHaveCountAsync(2);
            var newRow = rows.Filter(new() { HasText = "Kurs ceramiki" });
            await Assertions.Expect(newRow.GetByText("Nowe", new() { Exact = true })).ToHaveCountAsync(1);
            await Assertions.Expect(rows.Filter(new() { HasText = "Nowy rachunek" })).ToHaveCountAsync(1);
            await Assertions.Expect(page.Locator("#assigned")).ToContainTextAsync("Przegląd komina");
            await ExpectWaitingAsync(page, 2);
        }
        finally
        {
            deliver.TrySetResult();
            await page.UnrouteAsync(pattern, holdPick);
        }

        await PageNavigationCheck.SharedLink(page, "Dokumenty").ClickAsync();
        await Assertions.Expect(rows).ToHaveCountAsync(2);
        await Assertions.Expect(rows.Filter(new() { HasText = "Przegląd komina" })).ToHaveCountAsync(0);
        await PickAsync("Nowy rachunek");
        await Assertions.Expect(status).ToHaveTextAsync("Przypisano typ Umowy: Nowy rachunek.");
        await ExpectWaitingAsync(page, 1);
        await PickAsync("Kurs ceramiki");
        await Assertions.Expect(status).ToHaveTextAsync("Przypisano typ Umowy: Kurs ceramiki.");
        await ExpectWaitingAsync(page, 0);
        await Assertions.Expect(page.Locator("#types").GetByRole(AriaRole.Link, new() { Name = "Zobacz odczytane dane" })).ToBeVisibleAsync();

        await PageNavigationCheck.SharedLink(page, "Dodaj").ClickAsync();
        await ExpectWaitingAsync(page, 0);
        await draft.FillAsync(BrowserReviewHost.RegionExtractor.UntypedNote);
        await submit.PressAsync("Enter");
        await ExpectWaitingAsync(page, 1);
        await Assertions.Expect(page.Locator("main #types")).ToHaveCountAsync(0);
        await PageNavigationCheck.SharedLink(page, "Dokumenty").ClickAsync();
        await Assertions.Expect(rows).ToHaveCountAsync(1);
        await PickAsync("Kurs ceramiki");
        await ExpectWaitingAsync(page, 0);
        await AssertNoOverflowAsync(page);
        Assert.True(await page.EvaluateAsync<bool>(PageNavigationCheck.IsSameDocument));
        await PageNavigationCheck.SharedLink(page, "Kalendarz").ClickAsync();
        await Assertions.Expect(page.Locator("#month")).ToBeVisibleAsync();
        await Assertions.Expect(page.Locator("main #types, main #notifications, main .gmail-proof")).ToHaveCountAsync(0);
        await ExpectWaitingAsync(page, 0);
        Assert.True(await page.EvaluateAsync<bool>(PageNavigationCheck.IsSameDocument));

        async Task PickAsync(string title)
        {
            var row = rows.Filter(new() { HasText = title });
            await row.Locator("> summary").PressAsync("Enter");
            await row.GetByText("Wybierz istniejący typ", new() { Exact = true }).PressAsync("Enter");
            await row.GetByLabel("Istniejący typ").SelectOptionAsync("Umowy");
            await row.GetByRole(AriaRole.Button, new() { Name = "Przypisz wybrany typ" }).PressAsync("Enter");
        }
    }

    private static async Task CheckOutsideEventAsync(IPage page, Uri home, BrowserReviewHost.ReadingGate reading)
    {
        await page.GotoAsync(new Uri(home, HomeClient.AddPath).AbsoluteUri);
        await page.EvaluateAsync(PageNavigationCheck.MarkDocument);
        var baseUrl = page.Url;
        var draft = page.GetByLabel("Wpisz notatkę");
        var submit = page.Locator("#intake button[type=submit]");
        var status = page.Locator("#intake-status");
        var noticeLink = page.Locator("#intake-feedback").GetByRole(AriaRole.Link, new() { Name = "Przejdź do wydarzenia" });
        var month = page.Locator("#month-label");
        try
        {
            await draft.FillAsync(BrowserReviewHost.RegionExtractor.OutsideNote);
            await submit.PressAsync("Enter");
            await reading.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await Assertions.Expect(status).ToContainTextAsync("Odczytuję notatkę");
            await AssertNoOverflowAsync(page);
            await draft.FillAsync("Nie zastępuj tego szkicu");
            await draft.FocusAsync();
            reading.Release.TrySetResult();
            await Assertions.Expect(status).ToContainTextAsync("Zapisano: Wiosenna wycieczka");
            await Assertions.Expect(noticeLink).ToBeVisibleAsync();
            await Assertions.Expect(page.Locator("#intake-feedback [role=status]")).ToHaveCountAsync(0);
            await Assertions.Expect(draft).ToBeFocusedAsync();
            await Assertions.Expect(draft).ToHaveCSSAsync("outline-style", "solid");
            await Assertions.Expect(draft).ToHaveValueAsync("Nie zastępuj tego szkicu");
            Assert.Equal(baseUrl, page.Url);
            await AssertNoOverflowAsync(page);
            await noticeLink.PressAsync("Enter");
            await Assertions.Expect(month).ToHaveTextAsync("marzec 2027");
            await Assertions.Expect(page.Locator("#month .selected")).ToHaveAttributeAsync("data-day", "2027-03-29");
            var eventRow = page.Locator("#month #event-new");
            await Assertions.Expect(eventRow).ToContainTextAsync("Wiosenna wycieczka");
            await Assertions.Expect(eventRow.GetByText("Nowe")).ToBeVisibleAsync();
            await Assertions.Expect(eventRow).ToBeFocusedAsync();
            await Assertions.Expect(eventRow).ToBeInViewportAsync();
            Assert.True(await page.EvaluateAsync<bool>(PageNavigationCheck.IsSameDocument));
            await page.EvaluateAsync("() => history.back()");
            await Assertions.Expect(page).ToHaveURLAsync(baseUrl);
            await Assertions.Expect(draft).ToBeVisibleAsync();
            await page.EvaluateAsync("() => history.forward()");
            await Assertions.Expect(eventRow).ToContainTextAsync("Wiosenna wycieczka");
            Assert.True(await page.EvaluateAsync<bool>(PageNavigationCheck.IsSameDocument));
            await page.GotoAsync(baseUrl);
        }
        finally
        {
            reading.Release.TrySetResult();
        }
    }

    internal static async Task CheckTimelinePagingAsync(IPage page, Uri home)
    {
        await page.GotoAsync(new Uri(home, "/?month=2027-01&day=2026-12-29").AbsoluteUri);
        var more = page.GetByRole(AriaRole.Link, new() { Name = "Pokaż więcej wydarzeń" });
        var rows = page.Locator("#month .row");
        await more.FocusAsync();
        var scroll = await ScrollAsync(page);
        var originalUrl = page.Url;
        await page.EvaluateAsync("() => window.beforePaging = [...document.querySelectorAll('.app-header, #notifications, #month .row')]");
        var originalTitles = await rows.Locator("h3").AllTextContentsAsync();
        const string request = "**/*shown=20*";
        await page.RouteAsync(request, route => route.FulfillAsync(new() { Status = 503 }));
        try
        {
            await more.PressAsync("Enter");
            await Assertions.Expect(page.Locator("#month").GetByRole(AriaRole.Alert)).ToContainTextAsync("Nie udało się wczytać kolejnych wydarzeń");
            Assert.Equal(originalUrl, page.Url);
            Assert.Equal(originalTitles, await rows.Locator("h3").AllTextContentsAsync());
            await AssertScrollAsync(page, scroll);
        }
        finally
        {
            await page.UnrouteAsync(request);
        }
        await more.PressAsync("Enter");
        await Assertions.Expect(rows).ToHaveCountAsync(20);
        await Assertions.Expect(rows.Nth(10)).ToBeFocusedAsync();
        await Assertions.Expect(page.Locator("#action-status")).ToHaveTextAsync("Pokazano kolejne wydarzenia: 10.");
        await Assertions.Expect(page.Locator("#month").GetByRole(AriaRole.Alert)).ToHaveCountAsync(0);
        Assert.True(await page.EvaluateAsync<bool>("() => window.beforePaging.every(node => node.isConnected)"));
        await AssertScrollAsync(page, scroll);
    }

    private static async Task CheckMonthFailuresAsync(IPage page, ILocator arrow)
    {
        var url = page.Url;
        var historyLength = await page.EvaluateAsync<int>("history.length");
        await page.EvaluateAsync("() => window.failedMonth = document.querySelector('#month')");
        const string pattern = "**/?month=2027-01&*";
        Func<IRoute, Task>[] failures =
        [
            route => route.AbortAsync(),
            route => route.FulfillAsync(new() { Status = 503 }),
            route => route.FulfillAsync(new() { ContentType = "text/html", Body = "<main>Bez kalendarza</main>" }),
        ];
        foreach (var fail in failures)
        {
            await page.RouteAsync(pattern, fail);
            try
            {
                await arrow.PressAsync("Enter");
                await Assertions.Expect(page.Locator("#month").GetByRole(AriaRole.Alert)).ToContainTextAsync("Nie udało się wczytać: styczeń 2027");
                await Assertions.Expect(page.Locator("#action-status")).ToBeEmptyAsync();
                await Assertions.Expect(arrow).Not.ToHaveAttributeAsync("aria-busy", "true");
                await Assertions.Expect(arrow).ToBeFocusedAsync();
                Assert.True(await page.EvaluateAsync<bool>("() => window.failedMonth?.isConnected === true"));
                Assert.Equal(url, page.Url);
                Assert.Equal(historyLength, await page.EvaluateAsync<int>("history.length"));
                await AssertNoOverflowAsync(page);
            }
            finally
            {
                await page.UnrouteAsync(pattern, fail);
            }
        }
        await WithHeldResponseAsync(page, pattern, arrow, "Wczytuję: styczeń 2027…", "Wyświetlono: styczeń 2027.");
        await Assertions.Expect(page.Locator("#month").GetByRole(AriaRole.Alert)).ToHaveCountAsync(0);
        await page.GoBackAsync();
        await Assertions.Expect(page.Locator("#month-label")).ToHaveTextAsync("grudzień 2026");
    }

    /// <summary>30 December is selected; 15 December can't be loaded until the last try.</summary>
    private static async Task CheckDayFailuresAsync(IPage page)
    {
        var day = page.Locator("#month [data-day='2026-12-15']");
        var today = page.Locator("#month [data-direction=today]");
        var selected = page.Locator("#month .selected");
        Assert.True((await BoxAsync(day)).Height >= 44);
        Assert.True((await BoxAsync(today)) is { Width: >= 44, Height: >= 44 });
        var url = page.Url;
        var historyLength = await page.EvaluateAsync<int>("history.length");
        await page.EvaluateAsync("() => window.failedMonth = document.querySelector('#month')");
        await page.Mouse.MoveAsync(0, 0);
        const string pattern = "**/?month=2026-12&day=2026-12-15&*";
        Func<IRoute, Task> fail = route => route.FulfillAsync(new() { Status = 503 });
        await page.RouteAsync(pattern, fail);
        try
        {
            await day.PressAsync("Enter");
            await Assertions.Expect(page.Locator("#month").GetByRole(AriaRole.Alert)).ToContainTextAsync("Nie udało się wczytać: 15 grudnia");
            await Assertions.Expect(page.Locator("#action-status")).ToBeEmptyAsync();
            await Assertions.Expect(day).ToBeFocusedAsync();
            await Assertions.Expect(day).Not.ToHaveAttributeAsync("aria-busy", "true");
            await Assertions.Expect(selected).ToHaveAttributeAsync("data-day", "2026-12-30");
            Assert.True(await page.EvaluateAsync<bool>("() => window.failedMonth?.isConnected === true"));
            Assert.Equal(url, page.Url);
            Assert.Equal(historyLength, await page.EvaluateAsync<int>("history.length"));
            await AssertNoOverflowAsync(page);
        }
        finally
        {
            await page.UnrouteAsync(pattern, fail);
        }
        await WithHeldResponseAsync(page, pattern, day, "Wczytuję: 15 grudnia…", "Wybrano: 15 grudnia.", busyColor: "rgba(0, 0, 0, 0)");
        await Assertions.Expect(page.Locator("#month").GetByRole(AriaRole.Alert)).ToHaveCountAsync(0);
        await Assertions.Expect(selected).ToHaveAttributeAsync("data-day", "2026-12-15");
        await Assertions.Expect(day).ToBeFocusedAsync();
    }

    private static async Task CheckRejectedPaymentAsync(IPage page, ILocator pay)
    {
        const string pattern = "**/payments?handler=Paid";
        var posts = 0;
        Func<IRoute, Task> fail = route =>
        {
            Interlocked.Increment(ref posts);
            return route.FulfillAsync(new() { Status = 400 });
        };
        var url = page.Url;
        await page.RouteAsync(pattern, fail);
        try
        {
            await pay.PressAsync("Enter");
            await Assertions.Expect(page.Locator("#payments").GetByRole(AriaRole.Alert)).ToContainTextAsync("Nie udało się potwierdzić zmiany");
            await Assertions.Expect(page.Locator("#action-status")).ToBeEmptyAsync();
            await Assertions.Expect(pay).Not.ToHaveAttributeAsync("aria-disabled", "true");
            await Assertions.Expect(pay).ToBeFocusedAsync();
            await Assertions.Expect(page.Locator("#payments").GetByRole(AriaRole.Listitem)).ToHaveCountAsync(2);
            Assert.Equal(url, page.Url);
            Assert.Equal(1, Volatile.Read(ref posts));
            await AssertNoOverflowAsync(page);
        }
        finally
        {
            await page.UnrouteAsync(pattern, fail);
        }
    }

    private static async Task CheckPaymentRowsAsync(IPage page, string itemSourceHref)
    {
        var rows = page.Locator("#payments-list li");
        await Assertions.Expect(rows).ToHaveCountAsync(2);
        await Assertions.Expect(page.Locator(".app-heading")).ToContainTextAsync("Według terminu");
        foreach (var (index, title, due, status) in new[]
        {
            (0, "Zaliczka", "28 grudnia", "po terminie"),
            (1, "Dopłata", "2 stycznia 2027", "sobota"),
        })
        {
            var row = rows.Nth(index);
            await Assertions.Expect(row.GetByText(due, new() { Exact = true })).ToBeVisibleAsync();
            await Assertions.Expect(row.GetByText(status, new() { Exact = true })).ToBeVisibleAsync();
            await Assertions.Expect(row.GetByRole(AriaRole.Heading)).ToHaveTextAsync(title);
            var amount = row.GetByText("642,00 zł");
            var source = row.GetByRole(AriaRole.Link, new() { Name = "Pokaż źródło" });
            var pay = row.GetByRole(AriaRole.Button, new() { NameRegex = new($"^Zapłacone ?: {title}$") });
            await Assertions.Expect(source).ToHaveAttributeAsync("href", itemSourceHref);
            var buttonBox = await BoxAsync(pay);
            var amountBox = await BoxAsync(amount);
            Assert.True(buttonBox.Height >= 44 && amountBox.Y < buttonBox.Y + buttonBox.Height && amountBox.Y + amountBox.Height > buttonBox.Y);
            Assert.True(amountBox.X + amountBox.Width <= buttonBox.X);
            await source.FocusAsync();
            await page.Keyboard.PressAsync("Tab");
            await Assertions.Expect(pay).ToBeFocusedAsync();
        }
        await AssertNoOverflowAsync(page);
        await page.SetViewportSizeAsync(1280, 900);
        var first = rows.First;
        Assert.True((await BoxAsync(first.GetByRole(AriaRole.Heading))).X < (await BoxAsync(first.Locator(".sum"))).X);
        await AssertNoOverflowAsync(page);
        await page.SetViewportSizeAsync(375, 800);
    }

    private static async Task CheckPaymentActionsAsync(IPage page, string itemUrl)
    {
        var payments = page.Locator("#payments");
        var rows = payments.GetByRole(AriaRole.Listitem);
        var url = page.Url;
        await page.EvaluateAsync(PageNavigationCheck.MarkDocument);
        await page.EvaluateAsync("() => window.paymentNav = [...document.querySelectorAll('.app-header, .app-nav a')]");
        var payFirst = rows.Filter(new() { HasText = "Zaliczka" }).GetByRole(AriaRole.Button);
        await CheckRejectedPaymentAsync(page, payFirst);
        await WithHeldResponseAsync(page, "**/payments?handler=Paid", payFirst,
            "Zapisuję jako zapłacone: Zaliczka…", "Oznaczono jako zapłacone: Zaliczka.");
        var undo = payments.GetByRole(AriaRole.Button, new() { Name = "Cofnij" });
        await Assertions.Expect(undo).ToBeFocusedAsync();
        await Assertions.Expect(rows).ToHaveCountAsync(1);
        await Assertions.Expect(rows).ToContainTextAsync("Dopłata");
        await SamePageAsync();

        var payLast = rows.Filter(new() { HasText = "Dopłata" }).GetByRole(AriaRole.Button);
        await payLast.PressAsync("Enter");
        await Assertions.Expect(rows).ToHaveCountAsync(0);
        await Assertions.Expect(payments.GetByText("Nie ma niezapłaconych płatności z terminem.")).ToBeVisibleAsync();
        await Assertions.Expect(undo).ToHaveAccessibleNameAsync("Cofnij oznaczenie jako zapłacone: Dopłata");
        await Assertions.Expect(undo).ToBeFocusedAsync();
        await AssertNoOverflowAsync(page);
        await WithHeldResponseAsync(page, "**/payments?handler=UndoPaid", undo,
            "Cofam zapłatę: Dopłata…", "Cofnięto. Nie zapłacono: Dopłata.");
        await Assertions.Expect(payLast).ToBeFocusedAsync();
        await Assertions.Expect(undo).ToHaveCountAsync(0);
        await Assertions.Expect(rows).ToHaveCountAsync(1);
        await SamePageAsync();

        await page.ReloadAsync();
        await Assertions.Expect(rows).ToHaveCountAsync(1);
        await page.GotoAsync(itemUrl);
        var itemRows = page.GetByRole(AriaRole.Region, new() { Name = "Płatności" }).GetByRole(AriaRole.Listitem);
        var paid = itemRows.Filter(new() { HasText = "Zaliczka" });
        var itemUndo = paid.GetByRole(AriaRole.Button, new() { Name = "Cofnij" });
        await page.EvaluateAsync("() => window.itemSiblings = [document.querySelector('#item-title'), ...document.querySelectorAll('.item-payments li:not(.is-paid)')]");
        await itemUndo.FocusAsync();
        var scroll = await ScrollAsync(page);
        await WithHeldResponseAsync(page, "**/items/*?handler=UndoPaid", itemUndo,
            "Cofam zapłatę: Zaliczka…", "Cofnięto. Nie zapłacono: Zaliczka.");
        await Assertions.Expect(paid).ToContainTextAsync("Nie zapłacono");
        await Assertions.Expect(paid).ToBeFocusedAsync();
        Assert.True(await page.EvaluateAsync<bool>("() => window.itemSiblings?.length === 2 && window.itemSiblings.every(node => node.isConnected)"));
        await AssertScrollAsync(page, scroll);
        Assert.Equal(itemUrl, page.Url);
        await AssertNoOverflowAsync(page);
        await page.ReloadAsync();
        await Assertions.Expect(paid).ToContainTextAsync("Nie zapłacono");
        await page.GotoAsync(url);
        await Assertions.Expect(rows).ToHaveCountAsync(2);
        await Assertions.Expect(rows.First).ToContainTextAsync("Zaliczka");
        await Assertions.Expect(page.Locator("#action-status")).ToBeEmptyAsync();

        async Task SamePageAsync()
        {
            Assert.Equal(url, page.Url);
            Assert.True(await page.EvaluateAsync<bool>(PageNavigationCheck.IsSameDocument));
            Assert.True(await page.EvaluateAsync<bool>("() => window.paymentNav.length === 6 && window.paymentNav.every(node => node.isConnected)"));
        }
    }

    private static async Task WithHeldResponseAsync(IPage page, string pattern, ILocator control, string progress, string done,
        string busyColor = "rgb(241, 244, 251)")
    {
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Func<IRoute, Task> hold = async route =>
        {
            // Hold only a region fetch, not the native navigation on the red run.
            if (route.Request.Headers.ContainsKey("x-household-region"))
            {
                reached.TrySetResult();
                await release.Task;
            }
            await route.ContinueAsync();
        };
        await page.RouteAsync(pattern, hold);
        try
        {
            await control.PressAsync("Enter");
            await Assertions.Expect(page.Locator("#action-status[role=status]")).ToHaveTextAsync(progress);
            await reached.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await Assertions.Expect(control).ToHaveAttributeAsync("aria-busy", "true");
            await Assertions.Expect(control).ToHaveCSSAsync("background-color", busyColor);
            await Assertions.Expect(control).ToBeFocusedAsync();
            await AssertNoOverflowAsync(page);
        }
        finally
        {
            release.TrySetResult();
            await page.UnrouteAsync(pattern, hold);
        }
        await Assertions.Expect(page.Locator("#action-status")).ToHaveTextAsync(done);
    }

    private static async Task CheckRegionFailuresAsync(IPage page, string pattern, ILocator control, string progress,
        string error, ILocator errorHost, string unusableResponse, Func<Task> assertPreserved)
    {
        // Shorten the actual region timer in this page, not the route or the assertions.
        await page.EvaluateAsync("""
            () => {
                window.normalTimeout = window.setTimeout;
                window.setTimeout = (callback, delay, ...args) =>
                    window.normalTimeout(callback, delay === 15000 ? 1500 : delay, ...args);
            }
            """);
        var url = page.Url;
        var historyLength = await page.EvaluateAsync<int>("history.length");
        try
        {
            foreach (var failure in new[] { "abort", "missing", "stall" })
            {
                var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var requests = 0;
                Func<IRoute, Task> hold = async route =>
                {
                    Interlocked.Increment(ref requests);
                    if (!route.Request.Headers.ContainsKey("x-household-region"))
                    {
                        await route.ContinueAsync();
                        return;
                    }
                    reached.TrySetResult();
                    await release.Task;
                    if (failure == "missing")
                    {
                        await route.FulfillAsync(new() { Status = 200, ContentType = "text/html", Body = unusableResponse });
                    }
                    else
                    {
                        await route.AbortAsync();
                    }
                };
                await page.RouteAsync(pattern, hold);
                try
                {
                    await control.FocusAsync();
                    var scroll = await ScrollAsync(page);
                    await control.PressAsync("Enter");
                    await Assertions.Expect(page.Locator("#action-status[role=status]")).ToHaveTextAsync(progress);
                    await reached.Task.WaitAsync(TimeSpan.FromSeconds(5));
                    await Assertions.Expect(control).ToHaveAttributeAsync("aria-busy", "true");
                    await Assertions.Expect(control).ToHaveCSSAsync("background-color", "rgb(11, 17, 32)");
                    if (failure != "stall")
                    {
                        release.TrySetResult();
                    }
                    var alert = errorHost.Locator(".action-problem[role=alert]");
                    await Assertions.Expect(alert).ToContainTextAsync(error, new() { Timeout = 4000 });
                    await Assertions.Expect(control).Not.ToHaveAttributeAsync("aria-busy", "true");
                    await Assertions.Expect(control).Not.ToHaveAttributeAsync("aria-disabled", "true");
                    await Assertions.Expect(control).ToBeFocusedAsync();
                    Assert.Equal(url, page.Url);
                    Assert.Equal(historyLength, await page.EvaluateAsync<int>("history.length"));
                    await AssertScrollAsync(page, scroll);
                    await assertPreserved();
                    Assert.Equal(1, Volatile.Read(ref requests));
                }
                finally
                {
                    release.TrySetResult();
                    await page.UnrouteAsync(pattern, hold);
                }
            }
        }
        finally
        {
            await page.EvaluateAsync("() => { window.setTimeout = window.normalTimeout; delete window.normalTimeout; }");
        }
    }

    internal static Task<double> ScrollAsync(IPage page) => page.EvaluateAsync<double>("scrollY");

    internal static async Task AssertScrollAsync(IPage page, double previous)
    {
        var limit = await page.EvaluateAsync<double>("document.documentElement.scrollHeight - innerHeight");
        Assert.InRange(Math.Abs(await ScrollAsync(page) - Math.Min(previous, limit)), 0, 1);
    }

    private static async Task CheckTypeDecisionsAsync(IPage page, Uri home)
    {
        await page.GotoAsync(new Uri(home, HomeClient.AddPath).AbsoluteUri);
        for (var i = 0; i < 3; i++)
        {
            await page.Locator("#file").SetInputFilesAsync(HomeClient.FixturePath("image.png"));
            var submit = page.Locator("#intake button[type=submit]");
            await submit.ClickAsync();
            await Assertions.Expect(submit).Not.ToHaveAttributeAsync("aria-busy", "true");
        }
        await ExpectWaitingAsync(page, 3);
        var list = new Uri(home, "/items?q=figi").AbsoluteUri;
        await page.GotoAsync(new Uri(home, "/items").AbsoluteUri);
        // The back link names the page alone, without the count beside it in the navigation.
        await page.Locator("#results .entry h3 a").First.ClickAsync();
        await Assertions.Expect(page.Locator("#item-title")).ToBeVisibleAsync();
        await ExpectWaitingAsync(page, 3);
        await Assertions.Expect(page.Locator("a.back")).ToHaveTextAsync("Dokumenty");
        await page.Locator("a.back").ClickAsync();
        await Assertions.Expect(page.Locator("#results")).ToBeVisibleAsync();
        foreach (var (width, height) in new[] { (1280, 900), (375, 800) })
        {
            await page.SetViewportSizeAsync(width, height);
            await AssertNoOverflowAsync(page);
            var first = await BoxAsync(page.Locator("#results .entry h3").First);
            Assert.True(first.Y + first.Height <= (width == 375 ? (await BoxAsync(page.Locator(".app-nav"))).Y : height));
            if (width == 375)
            {
                var query = await BoxAsync(page.Locator("#q"));
                var filter = await BoxAsync(page.Locator("#type"));
                Assert.InRange(filter.Y - query.Y - query.Height, 0, 16);
                Assert.True(filter.Height >= 44 && filter.Width < query.Width);
            }
        }
        await page.EvaluateAsync(PageNavigationCheck.MarkDocument);
        await page.GetByRole(AriaRole.Searchbox).FillAsync("figi");
        await page.GetByRole(AriaRole.Button, new() { Name = "Szukaj" }).ClickAsync();
        Assert.True(await page.EvaluateAsync<bool>(PageNavigationCheck.IsSameDocument));
        await Assertions.Expect(page).ToHaveURLAsync(list);
        await page.EvaluateAsync("""
            () => window.homeBeforeTypes = ['.app-header', '#saved-search', '#q']
                .map(selector => document.querySelector(selector))
            """);
        var card = page.GetByRole(AriaRole.Region, new() { Name = "Wybierz typ" });
        var items = card.Locator(".pending");
        var status = page.Locator("#action-status[role=status]");
        var confirmation = page.Locator("#types").GetByRole(AriaRole.Link, new() { Name = "Zobacz odczytane dane" });
        await Assertions.Expect(items).ToHaveCountAsync(3);
        await card.GetByText("Pozostałe bez typu: 1").PressAsync("Enter");
        await items.Last.Locator("> summary").PressAsync("Enter");
        var accept = items.Last.GetByRole(AriaRole.Button, new() { Name = "Zaakceptuj typ" });
        Assert.True((await BoxAsync(accept)).Height >= 44);
        await accept.PressAsync("Enter");
        await CheckAssignmentAsync("Zwierzęta domowe", 2);
        await Assertions.Expect(card.GetByText("Typ „Zwierzęta domowe” już istnieje.")).ToHaveCountAsync(2);
        await Assertions.Expect(items.First.GetByLabel("Istniejący typ")).ToHaveValueAsync("Zwierzęta domowe");

        await items.First.Locator("> summary").PressAsync("Enter");
        await items.First.GetByText("Popraw", new() { Exact = true }).PressAsync("Enter");
        var name = items.First.GetByLabel("Nazwa typu");
        var about = items.First.GetByLabel("Krótki opis");
        var approve = items.First.GetByRole(AriaRole.Button, new() { Name = "Zapisz i przypisz typ" });
        await name.FillAsync("Inne");
        await about.FillAsync("Szczepienia i wydatki.");
        await approve.PressAsync("Enter");
        await Assertions.Expect(items.First.GetByText("Nazwy „Inne” nie można użyć.")).ToBeVisibleAsync();
        await Assertions.Expect(items.First.GetByRole(AriaRole.Alert)).ToContainTextAsync("Nie dodano typu");
        await Assertions.Expect(name).ToHaveValueAsync("Inne");
        await Assertions.Expect(about).ToHaveValueAsync("Szczepienia i wydatki.");
        await Assertions.Expect(name).ToBeFocusedAsync();
        await Assertions.Expect(name).ToBeInViewportAsync();
        await CheckHomeAsync();
        await name.FillAsync("Opieka nad psem");
        await page.SetViewportSizeAsync(1280, 900);
        await AssertNoOverflowAsync(page);
        await page.SetViewportSizeAsync(375, 800);
        var item = Guid.Parse(Assert.IsType<string>(await items.First.GetAttributeAsync("data-type-item")));
        var form = items.First.Locator("form.fields:visible");
        await CheckRegionFailuresAsync(page, "**/items?*handler=Approve*", approve,
            "Przypisuję typ: Kurs posłuszeństwa dla Figi…", "Nie udało się potwierdzić zmiany", form,
            $"<div id=\"types\" data-type-item=\"{item:D}\"></div>", async () =>
            {
                await Assertions.Expect(form.GetByRole(AriaRole.Alert).Filter(new() { HasText = "Nie udało się potwierdzić zmiany" }))
                    .ToContainTextAsync("odśwież stronę");
                await Assertions.Expect(items).ToHaveCountAsync(2);
                await Assertions.Expect(name).ToHaveValueAsync("Opieka nad psem");
                await Assertions.Expect(about).ToHaveValueAsync("Szczepienia i wydatki.");
                await CheckHomeAsync();
            });
        await approve.PressAsync("Enter");
        await CheckAssignmentAsync("Opieka nad psem", 1);

        await items.First.Locator("> summary").PressAsync("Enter");
        var picker = card.GetByLabel("Istniejący typ");
        await Assertions.Expect(picker).ToHaveValueAsync("Zwierzęta domowe");
        await picker.PressAsync("Home");
        await Assertions.Expect(picker).ToHaveValueAsync("");
        var pick = card.GetByRole(AriaRole.Button, new() { Name = "Przypisz wybrany typ" });
        await pick.PressAsync("Enter");
        await Assertions.Expect(card.GetByRole(AriaRole.Alert)).ToHaveTextAsync("Tego typu nie ma na liście. Wybierz inny.");
        await Assertions.Expect(picker).ToHaveValueAsync("");
        await Assertions.Expect(picker).ToBeFocusedAsync();
        await Assertions.Expect(picker).ToBeInViewportAsync();
        await CheckHomeAsync();
        await picker.SelectOptionAsync("Umowy");
        await pick.PressAsync("Enter");
        await CheckAssignmentAsync("Umowy", 0);
        await Assertions.Expect(card).ToHaveCountAsync(0);

        async Task CheckAssignmentAsync(string type, int remaining)
        {
            await Assertions.Expect(status).ToHaveTextAsync($"Przypisano typ {type}: Kurs posłuszeństwa dla Figi.");
            await Assertions.Expect(items).ToHaveCountAsync(remaining);
            await Assertions.Expect(confirmation).ToBeFocusedAsync();
            await Assertions.Expect(confirmation).ToBeInViewportAsync();
            await ExpectWaitingAsync(page, remaining);
            await Assertions.Expect(page.Locator("#results .entry").Filter(new() { HasText = type })).Not.ToHaveCountAsync(0);
            await Assertions.Expect(page.Locator("#found p")).ToHaveTextAsync("Znaleziono: 3");
            await Assertions.Expect(page.Locator("#types [role=status]")).ToHaveCountAsync(0);
            await CheckHomeAsync();
        }

        async Task CheckHomeAsync()
        {
            Assert.Equal(list, page.Url);
            Assert.True(await page.EvaluateAsync<bool>("""
                () => window.homeBeforeTypes?.every((node, i) => node ===
                    document.querySelector(['.app-header', '#saved-search', '#q'][i]))
                """));
            await Assertions.Expect(page.GetByRole(AriaRole.Searchbox)).ToHaveValueAsync("figi");
            await AssertNoOverflowAsync(page);
        }
    }

    private static async Task CheckNativeSearchAndTypesAsync(IBrowser browser, Uri home, BrowserNewContextOptions iphone)
    {
        var context = await browser.NewContextAsync(new BrowserNewContextOptions(iphone) { JavaScriptEnabled = false });
        try
        {
            var page = await context.NewPageAsync();
            await page.GotoAsync(new Uri(home, HomeClient.AddPath).AbsoluteUri);
            var textarea = page.Locator("textarea[name=note]");
            await Assertions.Expect(textarea).ToBeVisibleAsync();
            await Assertions.Expect(textarea).ToBeEnabledAsync();
            await Assertions.Expect(page.GetByRole(AriaRole.Button, new() { Name = "Wybierz plik", Exact = true })).ToBeVisibleAsync();
            await Assertions.Expect(page.GetByRole(AriaRole.Button, new() { Name = "Wklej zrzut ekranu" })).ToHaveCountAsync(0);
            await page.Locator("#file").SetInputFilesAsync(HomeClient.FixturePath("image.png"));
            await page.GetByRole(AriaRole.Button, new() { Name = "Dodaj do kalendarza" }).ClickAsync();
            await Assertions.Expect(page.Locator("#intake-feedback:target")).ToContainTextAsync("Zapisano: Kurs posłuszeństwa dla Figi");
            await page.GotoAsync(new Uri(home, "/items?q=figi&type=Umowy").AbsoluteUri);
            await page.Locator(".pending > summary").PressAsync("Enter");
            await page.GetByText("Popraw", new() { Exact = true }).PressAsync("Enter");
            await page.GetByLabel("Nazwa typu").FillAsync("Inne");
            await page.GetByRole(AriaRole.Button, new() { Name = "Zapisz i przypisz typ" }).PressAsync("Enter");
            await Assertions.Expect(page.GetByText("Nazwy „Inne” nie można użyć.")).ToBeVisibleAsync();
            await CheckFiltersAsync();
            await page.GetByText("Wybierz istniejący typ", new() { Exact = true }).PressAsync("Enter");
            await page.GetByLabel("Istniejący typ").SelectOptionAsync("Zwierzęta domowe");
            await page.GetByRole(AriaRole.Button, new() { Name = "Przypisz wybrany typ" }).PressAsync("Enter");
            await Assertions.Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Przypisano typ: Zwierzęta domowe" })).ToBeInViewportAsync();
            await CheckFiltersAsync();
            await ExpectWaitingAsync(page, 0);
            await PageNavigationCheck.SharedLink(page, "Dokumenty").PressAsync("Enter");
            await page.GetByRole(AriaRole.Searchbox).FillAsync("figi");
            await page.GetByRole(AriaRole.Button, new() { Name = "Szukaj" }).PressAsync("Enter");
            await Assertions.Expect(page.Locator("#found p")).ToHaveTextAsync("Znaleziono: 4");
            await page.GetByRole(AriaRole.Link, new() { Name = "Wyczyść", Exact = true }).PressAsync("Enter");
            await Assertions.Expect(page.Locator("#found p")).ToHaveTextAsync("Wszystkie zapisane: 4");
            await Assertions.Expect(page.GetByRole(AriaRole.Searchbox)).ToHaveValueAsync("");

            async Task CheckFiltersAsync()
            {
                await Assertions.Expect(page.GetByRole(AriaRole.Searchbox)).ToHaveValueAsync("figi");
                await Assertions.Expect(page.Locator("#type")).ToHaveValueAsync("Umowy");
                await Assertions.Expect(page.Locator("#found p")).ToHaveTextAsync("Znaleziono: 1");
            }
        }
        finally
        {
            await context.CloseAsync();
        }
    }

    private static async Task CheckCorrectionsAsync(IPage page, string home, string failedPdf)
    {
        await page.GotoAsync(new Uri(new Uri(home), HomeClient.AddPath).AbsoluteUri);
        await page.Locator("#file").SetInputFilesAsync(HomeClient.FixturePath("image.png"));
        await page.GetByRole(AriaRole.Button, new() { Name = "Dodaj do kalendarza" }).ClickAsync();
        await page.Locator("#intake-feedback").GetByRole(AriaRole.Link, new() { Name = "Zobacz odczytane dane" }).ClickAsync();
        await Assertions.Expect(page.Locator("#item-title")).ToBeVisibleAsync();
        var detail = page.Url;
        var itemEvent = page.GetByRole(AriaRole.Region, new() { Name = "Wydarzenia" }).GetByRole(AriaRole.Listitem).Filter(new() { HasText = "Wymyślone zebranie w szkole" });
        var eventId = Assert.IsType<string>(await itemEvent.GetAttributeAsync("id"));
        var itemPayment = page.GetByRole(AriaRole.Region, new() { Name = "Płatności" }).GetByRole(AriaRole.Listitem).Filter(new() { HasText = "Zaliczka" });
        var paymentId = Assert.IsType<string>(await itemPayment.GetAttributeAsync("id"))["payment-".Length..];
        await Assertions.Expect(itemEvent.Locator("time")).ToHaveAttributeAsync("datetime", "2026-12-30T17:00");

        foreach (var (width, height, time, typed) in new[] { (1280, 900, "13:15", "643,00"), (375, 800, "12:15", "642,50") })
        {
            await page.GetByRole(AriaRole.Link, new() { Name = "Popraw dane" }).PressAsync("Enter");
            await Assertions.Expect(page.Locator("form.edit")).ToBeVisibleAsync();
            await page.SetViewportSizeAsync(width, height);
            await AssertDarkAsync(page);
            var form = page.Locator("form.edit");
            await Assertions.Expect(form.GetByRole(AriaRole.Group)).ToHaveCountAsync(6);
            var title = form.GetByLabel("Tytuł");
            await TypeAsync(title, "Niezapisany tytuł");
            foreach (var (addLabel, rowName) in new[] { ("Dodaj wydarzenie", "wydarzenie"), ("Dodaj płatność", "płatność") })
            {
                var add = form.GetByRole(AriaRole.Button, new() { Name = addLabel });
                Assert.True((await BoxAsync(add)).Height >= 44);
                await add.PressAsync("Enter");
                var newName = add.Locator("..").GetByLabel("Nazwa", new() { Exact = true }).Last;
                await Assertions.Expect(newName).ToBeFocusedAsync();
                await TypeAsync(newName, "Niezapisany wiersz");
                var discard = form.GetByRole(AriaRole.Button, new() { Name = $"Usuń {rowName} 3", Exact = true });
                Assert.True((await BoxAsync(discard)).Height >= 44);
                await discard.PressAsync("Space");
                await Assertions.Expect(add).ToBeFocusedAsync();
                await form.GetByRole(AriaRole.Button, new() { Name = $"Usuń {rowName} 1", Exact = true }).PressAsync("Enter");
                await Assertions.Expect(form.GetByRole(AriaRole.Button, new() { Name = $"Przywróć {rowName} 1" })).ToBeFocusedAsync();
                await Assertions.Expect(title).ToHaveValueAsync("Niezapisany tytuł");
            }
            await Assertions.Expect(form.GetByText("Do usunięcia po zapisaniu:").Filter(new() { Visible = true })).ToHaveCountAsync(2);
            await AssertNoOverflowAsync(page);
            await form.GetByRole(AriaRole.Link, new() { Name = "Anuluj" }).PressAsync("Enter");
            await Assertions.Expect(page).ToHaveURLAsync(detail);
            await Assertions.Expect(itemEvent).ToBeVisibleAsync();
            await Assertions.Expect(itemPayment).ToBeVisibleAsync();
            await page.GetByRole(AriaRole.Link, new() { Name = "Popraw dane" }).PressAsync("Enter");
            await Assertions.Expect(title).ToHaveValueAsync("Wymyślone zebranie w szkole");
            await Assertions.Expect(form.GetByRole(AriaRole.Button, new() { Name = "Usuń wydarzenie 1" })).ToBeVisibleAsync();
            await Assertions.Expect(form.GetByRole(AriaRole.Button, new() { Name = "Usuń płatność 1" })).ToBeVisibleAsync();
            Assert.True(await form.EvaluateAsync<bool>("""
                form => [...form.querySelectorAll('input:not([type=hidden]), textarea, select')].every(field =>
                    field.tabIndex >= 0 && [...field.labels].some(label => label.getBoundingClientRect().height > 0 && label.textContent.trim()))
                """));
            await AssertNoOverflowAsync(page);

            var firstEvent = form.GetByRole(AriaRole.Group, new() { Name = "Wydarzenie 1" });
            await TypeAsync(firstEvent.GetByLabel("Data", new() { Exact = true }), "31.12.2026");
            await page.Keyboard.PressAsync("Tab");
            await Assertions.Expect(firstEvent.GetByLabel("Godzina")).ToBeFocusedAsync();
            await TypeAsync(firstEvent.GetByLabel("Godzina"), time);
            await TypeAsync(form.GetByRole(AriaRole.Group, new() { Name = "Płatność 1" }).GetByLabel("Kwota"), typed);
            await form.GetByRole(AriaRole.Button, new() { Name = "Zapisz poprawki" }).PressAsync("Enter");
            await Assertions.Expect(page).ToHaveURLAsync(detail);
            await Assertions.Expect(itemEvent.Locator("time")).ToHaveAttributeAsync("datetime", $"2026-12-31T{time}");
            await Assertions.Expect(itemPayment.GetByText(typed + " zł")).ToHaveCountAsync(1);
        }

        await page.Locator(".app-nav").GetByRole(AriaRole.Link, new() { Name = "Kalendarz", Exact = true }).PressAsync("Enter");
        var moved = page.Locator("#" + eventId);
        await Assertions.Expect(moved).ToHaveCountAsync(1);
        await Assertions.Expect(moved.Locator("time")).ToHaveAttributeAsync("datetime", "2026-12-31T12:15");
        await PageNavigationCheck.SharedLink(page, "Płatności").ClickAsync();
        var updated = page.Locator("#payments .pay").Filter(new() { Has = page.Locator($"input[name=id][value='{paymentId}']") });
        await Assertions.Expect(updated).ToHaveCountAsync(1);
        await Assertions.Expect(updated.GetByText("642,50 zł")).ToHaveCountAsync(1);

        await PageNavigationCheck.SharedLink(page, "Dokumenty").PressAsync("Enter");
        await page.Locator($"#results a[href='{failedPdf}']").PressAsync("Enter");
        var unreadHeading = page.GetByRole(AriaRole.Heading, new() { Name = "Nie udało się odczytać danych" });
        await Assertions.Expect(unreadHeading).ToBeVisibleAsync();
        var unread = page.Url;
        var edit = page.GetByRole(AriaRole.Link, new() { Name = "Popraw dane" });
        var draft = page.Locator("form.edit");
        var addEvent = draft.GetByRole(AriaRole.Button, new() { Name = "Dodaj wydarzenie" });
        var addPayment = draft.GetByRole(AriaRole.Button, new() { Name = "Dodaj płatność" });
        var eventName = draft.GetByRole(AriaRole.Group, new() { Name = "Wydarzenie 1 Nowe" }).GetByLabel("Nazwa");
        var paymentName = draft.GetByRole(AriaRole.Group, new() { Name = "Płatność 1 Nowa" }).GetByLabel("Nazwa");
        var date = draft.GetByLabel("Data", new() { Exact = true });
        var save = draft.GetByRole(AriaRole.Button, new() { Name = "Zapisz poprawki" });
        foreach (var (width, height) in new[] { (1280, 900), (375, 800) })
        {
            await page.SetViewportSizeAsync(width, height);
            await edit.PressAsync("Enter");
            await AssertDarkAsync(page);
            await Assertions.Expect(draft.GetByLabel("Tytuł")).ToHaveCountAsync(0);
            await Assertions.Expect(draft.GetByText("Brak wydarzeń.")).ToBeVisibleAsync();
            await Assertions.Expect(draft.GetByText("Brak płatności.")).ToBeVisibleAsync();
            await addEvent.PressAsync("Enter");
            await Assertions.Expect(eventName).ToBeFocusedAsync();
            await TypeAsync(eventName, "Roboczy odbiór formularza");
            await TypeAsync(date, "30.12.2026");
            await addPayment.PressAsync("Enter");
            await Assertions.Expect(paymentName).ToBeFocusedAsync();
            await TypeAsync(paymentName, "Roboczy koszt formularza");
            await TypeAsync(draft.GetByLabel("Termin"), "30.12.2026");
            await draft.GetByRole(AriaRole.Link, new() { Name = "Anuluj" }).PressAsync("Enter");
            await Assertions.Expect(unreadHeading).ToBeVisibleAsync();
            await AssertNoSavedRowsAsync();
            await page.Locator(".app-nav").GetByRole(AriaRole.Link, new() { Name = "Kalendarz", Exact = true }).PressAsync("Enter");
            await Assertions.Expect(page.GetByText("Roboczy odbiór formularza")).ToHaveCountAsync(0);
            await PageNavigationCheck.SharedLink(page, "Płatności").ClickAsync();
            await Assertions.Expect(page.Locator("#payments")).ToBeVisibleAsync();
            await Assertions.Expect(page.GetByText("Roboczy koszt formularza")).ToHaveCountAsync(0);
            await page.GotoAsync(unread);

            await edit.PressAsync("Enter");
            await Assertions.Expect(page.Locator("#edit-title")).ToBeVisibleAsync();
            var editUrl = page.Url;
            await page.EvaluateAsync("() => window.correctionDocument = 'original'");
            await addEvent.PressAsync("Enter");
            await addPayment.PressAsync("Enter");
            await TypeAsync(paymentName, "Koszt formularza");
            await TypeAsync(date, "30.02.2027");
            await date.PressAsync("Enter");
            await Assertions.Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Nie zapisano poprawek" })).ToBeVisibleAsync();
            await Assertions.Expect(page.GetByRole(AriaRole.Link, new() { Name = "Wydarzenie 1: nazwa" })).ToBeVisibleAsync();
            await Assertions.Expect(draft.GetByText("Wpisz nazwę.")).ToBeVisibleAsync();
            await Assertions.Expect(draft.GetByText("Data „30.02.2027” nie istnieje.", new() { Exact = false })).ToBeVisibleAsync();
            await Assertions.Expect(paymentName).ToHaveValueAsync("Koszt formularza");
            Assert.Equal(editUrl, page.Url);
            await AssertNoOverflowAsync(page);
            await TypeAsync(eventName, "Odbiór formularza");
            await TypeAsync(date, "30.12.2026");
            await save.PressAsync("Enter");
            await Assertions.Expect(page).ToHaveURLAsync(unread);
            await Assertions.Expect(unreadHeading).ToBeVisibleAsync();
            await Assertions.Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Odbiór formularza" })).ToBeVisibleAsync();
            await Assertions.Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Koszt formularza" })).ToBeVisibleAsync();
            await AssertNoOverflowAsync(page);

            await edit.PressAsync("Enter");
            var removeEvent = draft.GetByRole(AriaRole.Button, new() { Name = "Usuń wydarzenie 1" });
            var restoreEvent = draft.GetByRole(AriaRole.Button, new() { Name = "Przywróć wydarzenie 1" });
            var savedName = draft.GetByRole(AriaRole.Group, new() { Name = "Wydarzenie 1" }).GetByLabel("Nazwa");
            await TypeAsync(savedName, "Nazwa do przywrócenia");
            await removeEvent.PressAsync("Enter");
            await Assertions.Expect(restoreEvent).ToBeFocusedAsync();
            await Assertions.Expect(savedName).ToBeHiddenAsync();
            await restoreEvent.PressAsync("Enter");
            await Assertions.Expect(removeEvent).ToBeFocusedAsync();
            await Assertions.Expect(savedName).ToHaveValueAsync("Nazwa do przywrócenia");
            await removeEvent.PressAsync("Enter");
            await draft.GetByRole(AriaRole.Button, new() { Name = "Usuń płatność 1" }).PressAsync("Enter");
            await AssertNoOverflowAsync(page);
            await save.PressAsync("Enter");
            await Assertions.Expect(page).ToHaveURLAsync(unread);
            await AssertNoSavedRowsAsync();
            Assert.Equal("original", await page.EvaluateAsync<string?>("() => window.correctionDocument"));
        }

        async Task AssertNoSavedRowsAsync()
        {
            await Assertions.Expect(page.GetByRole(AriaRole.Region, new() { Name = "Płatności" })).ToHaveCountAsync(0);
            await Assertions.Expect(page.GetByRole(AriaRole.Region, new() { Name = "Wydarzenia" })).ToHaveCountAsync(0);
        }

        async Task TypeAsync(ILocator field, string text)
        {
            await field.PressAsync("Control+a");
            await page.Keyboard.InsertTextAsync(text);
        }
    }

    private static async Task CheckSavedItemsAsync(IPage page, List<string> failedItems, string failedPdf)
    {
        await AssertNoOverflowAsync(page);
        await PageNavigationCheck.SharedLink(page, "Dokumenty").ClickAsync();
        await Assertions.Expect(page.GetByRole(AriaRole.Heading, new() { Level = 1 })).ToHaveTextAsync("Dokumenty");
        await AssertDarkAsync(page);
        var entries = page.Locator("#results .entry");
        var archiveCount = await entries.CountAsync();
        Assert.True(archiveCount > 1);
        const string longTitle = "Wycieczka klasy 4b do Torunia, zgoda rodzica i harmonogram wpłat";
        await Assertions.Expect(page.GetByRole(AriaRole.Link, new() { Name = longTitle })).ToBeVisibleAsync();
        Assert.Equal(3, failedItems.Count);
        foreach (var item in failedItems)
        {
            await Assertions.Expect(entries.Filter(new() { Has = page.Locator($"a[href='{item}']") })).ToContainTextAsync("Nie udało się odczytać danych");
        }
        foreach (var status in new[] { "Część danych jest niepewna", "Odczyt nie został dokończony" })
        {
            await Assertions.Expect(page.GetByText(status, new() { Exact = true })).ToBeVisibleAsync();
        }
        await AssertNoOverflowAsync(page);

        var search = page.GetByRole(AriaRole.Searchbox);
        var type = page.GetByRole(AriaRole.Combobox, new() { Name = "Typ" });
        var find = page.GetByRole(AriaRole.Button, new() { Name = "Szukaj" });
        var rows = page.Locator("#results .entry h3 a");
        var count = page.Locator("#found p");
        var allRows = await RowLinksAsync();
        var schoolRows = await page.Locator(".entry").Filter(new() { HasText = "Szkoła i przedszkole" })
            .Locator("h3 a").EvaluateAllAsync<string[]>("links => links.map(link => link.href)");
        var matchingRow = new[] { await page.GetByRole(AriaRole.Link, new() { Name = longTitle }).EvaluateAsync<string>("link => link.href") };
        foreach (var (width, height) in new[] { (375, 800), (1280, 900) })
        {
            await page.SetViewportSizeAsync(width, height);
            await RememberControlsAsync();
            if (width == 375)
            {
                await search.FillAsync("proba-awarii");
                await type.SelectOptionAsync("Szkoła i przedszkole");
                await CheckRegionFailuresAsync(page, "**/items?q=proba-awarii*", find, "Szukam…", "Nie udało się wyszukać",
                    page.Locator(".finder"), "<div id=\"results\"><p>Niepełna odpowiedź</p></div>",
                    () => CheckViewAsync("proba-awarii", "Szkoła i przedszkole", $"Wszystkie zapisane: {archiveCount}", allRows));
                await type.SelectOptionAsync("");
            }
            await search.FillAsync("torunia");
            await search.PressAsync("Enter");
            await CheckViewAsync("torunia", "", "Znaleziono: 1", matchingRow);
            await Assertions.Expect(search).ToBeFocusedAsync();
            var textUrl = page.Url;

            await search.FillAsync("");
            await type.SelectOptionAsync("Szkoła i przedszkole");
            Assert.Equal(textUrl, page.Url);
            await find.PressAsync("Enter");
            await CheckViewAsync("", "Szkoła i przedszkole", $"Znaleziono: {schoolRows.Length}", schoolRows);
            await Assertions.Expect(find).ToBeFocusedAsync();
            var typeUrl = page.Url;

            await search.FillAsync("torunia");
            await find.PressAsync("Enter");
            await CheckViewAsync("torunia", "Szkoła i przedszkole", "Znaleziono: 1", matchingRow);
            var combinedUrl = page.Url;
            await ClearAsync("Wyczyść");
            await search.FillAsync("brak dopasowania");
            await find.PressAsync("Enter");
            await CheckViewAsync("brak dopasowania", "", "Znaleziono: 0", []);
            await Assertions.Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Nic nie pasuje" })).ToBeVisibleAsync();
            var noMatchUrl = page.Url;
            await ClearAsync("Wyczyść i pokaż wszystkie");
            var clearedUrl = page.Url;

            await page.ReloadAsync();
            await RememberControlsAsync();
            await CheckViewAsync("", "", $"Wszystkie zapisane: {archiveCount}", allRows);
            var historyLength = await page.EvaluateAsync<int>("history.length");
            var views = new[]
            {
                (textUrl, "torunia", "", "Znaleziono: 1", matchingRow),
                (typeUrl, "", "Szkoła i przedszkole", $"Znaleziono: {schoolRows.Length}", schoolRows),
                (combinedUrl, "torunia", "Szkoła i przedszkole", "Znaleziono: 1", matchingRow),
                (clearedUrl, "", "", $"Wszystkie zapisane: {archiveCount}", allRows),
                (noMatchUrl, "brak dopasowania", "", "Znaleziono: 0", Array.Empty<string>()),
                (clearedUrl, "", "", $"Wszystkie zapisane: {archiveCount}", allRows),
            };
            foreach (var (direction, expectedViews) in new[] { ("back", views[..^1].Reverse()), ("forward", views.Skip(1)) })
            {
                foreach (var (url, query, selectedType, label, expected) in expectedViews)
                {
                    await page.EvaluateAsync("direction => history[direction]()", direction);
                    await CheckViewAsync(query, selectedType, label, expected);
                    Assert.Equal(url, page.Url);
                    Assert.Equal(historyLength, await page.EvaluateAsync<int>("history.length"));
                }
            }
        }
        await search.FillAsync("torunia");
        await type.SelectOptionAsync("Szkoła i przedszkole");
        await find.PressAsync("Enter");
        await CheckViewAsync("torunia", "Szkoła i przedszkole", "Znaleziono: 1", matchingRow);
        await page.GetByRole(AriaRole.Link, new() { Name = longTitle }).ClickAsync();
        await Assertions.Expect(page.GetByRole(AriaRole.Heading, new() { Level = 1 })).ToHaveTextAsync(longTitle);
        var original = page.GetByRole(AriaRole.Link, new() { Name = "Pokaż źródło" });
        var originalResponse = await page.RunAndWaitForResponseAsync(() => original.ClickAsync(), response => response.Url.Contains("/sources/", StringComparison.Ordinal));
        Assert.True(originalResponse.Ok);
        await page.GoBackAsync();
        await page.GoBackAsync();
        await Assertions.Expect(search).ToHaveValueAsync("torunia");
        await Assertions.Expect(type).ToHaveValueAsync("Szkoła i przedszkole");
        await page.ReloadAsync();
        await AssertDarkAsync(page);
        await AssertNoOverflowAsync(page);
        await page.GetByRole(AriaRole.Link, new() { Name = "Wyczyść", Exact = true }).ClickAsync();
        await Assertions.Expect(entries).ToHaveCountAsync(archiveCount);
        await Assertions.Expect(search).ToHaveValueAsync("");
        await Assertions.Expect(type).ToHaveValueAsync("");
        await AssertNoOverflowAsync(page);

        await page.SetViewportSizeAsync(1280, 900);
        await AssertNoOverflowAsync(page);
        await page.SetViewportSizeAsync(375, 800);
        var unread = entries.Filter(new() { Has = page.Locator($"a[href='{failedPdf}']") });
        await unread.ClickAsync();
        await Assertions.Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Nie udało się odczytać danych" })).ToBeVisibleAsync();
        await Assertions.Expect(original).ToBeVisibleAsync();
        await Assertions.Expect(page.GetByRole(AriaRole.Link, new() { Name = "Popraw dane" })).ToBeVisibleAsync();
        await AssertNoOverflowAsync(page);

        Task<string[]> RowLinksAsync() => rows.EvaluateAllAsync<string[]>("links => links.map(link => link.href)");

        Task RememberControlsAsync() => page.EvaluateAsync("""
            () => window.savedControls = ['form[role=search]', '#q', '#type'].map(s => document.querySelector(s))
            """);

        async Task CheckViewAsync(string query, string selectedType, string label, string[] expected)
        {
            await Assertions.Expect(count).ToHaveTextAsync(label);
            await Assertions.Expect(search).ToHaveValueAsync(query);
            await Assertions.Expect(type).ToHaveValueAsync(selectedType);
            Assert.Equal(expected, await RowLinksAsync());
            Assert.True(await page.EvaluateAsync<bool>("""
                () => window.savedControls?.every((node, i) => node ===
                    document.querySelector(['form[role=search]', '#q', '#type'][i]))
                """));
            await AssertNoOverflowAsync(page);
        }

        async Task ClearAsync(string label)
        {
            var clear = page.GetByRole(AriaRole.Link, new() { Name = label, Exact = true });
            await clear.PressAsync("Enter");
            await CheckViewAsync("", "", $"Wszystkie zapisane: {archiveCount}", allRows);
            await Assertions.Expect(count).ToBeFocusedAsync();
            await Assertions.Expect(count).ToBeInViewportAsync();
            Assert.Equal("/items", new Uri(page.Url).PathAndQuery);
        }
    }

    // The computed values of --color-text-soft, --font-size-small and --font-weight-medium.
    private static async Task AssertSmallMutedLabelAsync(ILocator label)
    {
        await Assertions.Expect(label).ToHaveCSSAsync("color", "rgb(169, 180, 204)");
        await Assertions.Expect(label).ToHaveCSSAsync("font-size", "15.008px");
        await Assertions.Expect(label).ToHaveCSSAsync("font-weight", "500");
    }

    private static async Task AssertItemLayersOverlapAsync(IPage page)
    {
        var lead = await BoxAsync(page.GetByRole(AriaRole.Region, new() { Name = "Wymyślone zebranie w szkole" }));
        var events = await BoxAsync(page.GetByRole(AriaRole.Region, new() { Name = "Wydarzenia" }));
        var payments = await BoxAsync(page.GetByRole(AriaRole.Region, new() { Name = "Płatności" }));
        Assert.InRange(events.Y, lead.Y + 1, lead.Y + lead.Height - 1);
        Assert.InRange(payments.Y, events.Y + 1, events.Y + events.Height - 1);
    }

    internal static async Task<LocatorBoundingBoxResult> BoxAsync(ILocator locator) =>
        Assert.IsType<LocatorBoundingBoxResult>(await locator.BoundingBoxAsync());

    internal static async Task AssertDarkAsync(IPage page)
    {
        var root = page.Locator("html");
        await Assertions.Expect(root).ToHaveCSSAsync("color-scheme", "dark");
        await Assertions.Expect(root).ToHaveCSSAsync("background-color", "rgb(7, 11, 22)");
        await Assertions.Expect(page.Locator("meta[name=theme-color]")).ToHaveAttributeAsync("content", "#070b16");
        await Assertions.Expect(page.Locator("input[name=theme]")).ToHaveCountAsync(0);
    }

    internal static async Task AssertNoOverflowAsync(IPage page) =>
        Assert.True(await page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= window.innerWidth"));

    private sealed class CalendarClock : TimeProvider
    {
        private int _days;
        public void AdvanceOneDay() => Interlocked.Increment(ref _days);
        public override DateTimeOffset GetUtcNow() => new DateTimeOffset(2026, 12, 28, 23, 30, 0, TimeSpan.Zero).AddDays(Volatile.Read(ref _days));
    }
}
