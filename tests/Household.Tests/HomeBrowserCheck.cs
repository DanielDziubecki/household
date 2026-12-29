using System.Collections.Concurrent;
using System.Net;
using Household.Web.Data;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.Google;
using Microsoft.AspNetCore.WebUtilities;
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
        var context = await browser.NewContextAsync(new BrowserNewContextOptions { ViewportSize = new() { Width = 375, Height = 800 } });
        var page = await context.NewPageAsync();
        var pageErrors = new ConcurrentQueue<string>();
        page.PageError += (_, error) => pageErrors.Enqueue(error);
        await using var database = new PostgresFixture();
        await database.InitializeAsync();
        var clock = new CalendarClock();
        await using (var host = BrowserReviewHost.Create(database.ConnectionString, SourceStatus.Succeeded, clock))
        {
            using var client = host.CreateClient();
            await page.GotoAsync(Assert.IsType<Uri>(client.BaseAddress).AbsoluteUri);
            var root = page.Locator("html");
            var light = page.GetByRole(AriaRole.Radio, new() { Name = "Jasny" });
            var dark = page.GetByRole(AriaRole.Radio, new() { Name = "Ciemny" });
            await Assertions.Expect(light).ToBeCheckedAsync();
            Assert.True((await light.BoundingBoxAsync())?.Height >= 44);
            await light.FocusAsync();
            await page.Keyboard.PressAsync("ArrowRight");
            await Assertions.Expect(dark).ToBeCheckedAsync();
            await Assertions.Expect(root).ToHaveAttributeAsync("data-theme", "dark");
            await page.ReloadAsync();
            await Assertions.Expect(dark).ToBeCheckedAsync();
            await Assertions.Expect(root).ToHaveAttributeAsync("data-theme", "dark");
            await AssertNoOverflowAsync(page);

            var bytes = await File.ReadAllBytesAsync(HomeClient.FixturePath("image.png"));
            var longName = new string('a', 100) + ".png";
            await page.Locator("#file").SetInputFilesAsync(new FilePayload { Name = longName, MimeType = "image/png", Buffer = bytes });
            await Assertions.Expect(page.Locator("#file-name")).ToHaveTextAsync(longName);
            await AssertNoOverflowAsync(page);
            await page.GetByRole(AriaRole.Button, new() { Name = "Dodaj do kalendarza" }).ClickAsync();
            var saved = page.Locator(".notice[role=status]");
            await Assertions.Expect(saved).ToContainTextAsync("Zapisano: Wymyślone zebranie w szkole");
            var details = page.GetByRole(AriaRole.Link, new() { Name = "Szczegóły" });
            await Assertions.Expect(details).ToHaveCountAsync(2);
            await saved.GetByRole(AriaRole.Link, new() { Name = "Zobacz odczytane dane" }).ClickAsync();
            await Assertions.Expect(page.GetByRole(AriaRole.Heading, new() { Level = 1 })).ToHaveTextAsync("Wymyślone zebranie w szkole");
            await Assertions.Expect(dark).ToBeCheckedAsync();
            var itemSource = page.GetByRole(AriaRole.Link, new() { Name = "Pokaż źródło" });
            await Assertions.Expect(itemSource).ToHaveCountAsync(1);
            var itemSourceHref = Assert.IsType<string>(await itemSource.GetAttributeAsync("href"));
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
            await light.FocusAsync();
            await page.Keyboard.PressAsync("Space");
            await Assertions.Expect(light).ToBeCheckedAsync();
            await Assertions.Expect(root).ToHaveAttributeAsync("data-theme", "light");
            await page.ReloadAsync();
            await Assertions.Expect(light).ToBeCheckedAsync();
            Assert.Equal("light", await page.EvaluateAsync<string>("localStorage.getItem('household-theme')"));
            await page.GoBackAsync();
            await Assertions.Expect(page.Locator("#event-new")).ToHaveCountAsync(1);
            await page.GetByRole(AriaRole.Link, new() { Name = "Przejdź do wydarzenia" }).ClickAsync();
            await Assertions.Expect(page.Locator(":target")).ToHaveIdAsync("event-new");
            await AssertNoOverflowAsync(page);

            var week = page.GetByRole(AriaRole.Region, new() { Name = "Najbliższe 7 dni" });
            var month = page.Locator("#month");
            await Assertions.Expect(week).ToContainTextAsync("29 grudnia – 4 stycznia");
            await Assertions.Expect(month.GetByRole(AriaRole.Heading, new() { Name = "grudzień 2026" })).ToBeVisibleAsync();
            var next = month.GetByRole(AriaRole.Link, new() { Name = "Następny miesiąc: styczeń 2027" });
            Assert.True((await next.BoundingBoxAsync()) is { Width: >= 44, Height: >= 44 });
            var draft = page.GetByLabel("Wpisz notatkę");
            await draft.FillAsync("Niedokończona notatka");
            await page.EvaluateAsync("""
                () => window.homeBeforeMonth = ['.week', '#payments', '.notice', '#note']
                    .map(selector => document.querySelector(selector))
                """);
            await next.FocusAsync();
            var monthScroll = await ScrollAsync(page);
            await WithHeldResponseAsync(page, "**/?month=2027-01", next,
                "Wczytuję: styczeń 2027…", "Wyświetlono: styczeń 2027.");
            await Assertions.Expect(month.GetByRole(AriaRole.Heading, new() { Name = "styczeń 2027" })).ToBeVisibleAsync();
            await Assertions.Expect(month.GetByRole(AriaRole.Link, new() { Name = "Następny miesiąc: luty 2027" })).ToBeFocusedAsync();
            await AssertScrollAsync(page, monthScroll);
            Assert.True(await page.EvaluateAsync<bool>("""
                () => window.homeBeforeMonth?.every((node, i) => node ===
                    document.querySelector(['.week', '#payments', '.notice', '#note'][i]))
                """));
            await Assertions.Expect(draft).ToHaveValueAsync("Niedokończona notatka");
            await Assertions.Expect(week.GetByRole(AriaRole.Heading, new() { Name = "Wymyślone zebranie w szkole" })).ToBeVisibleAsync();
            await Assertions.Expect(month.GetByRole(AriaRole.Heading, new() { Name = "Wyjazd klasy" })).ToBeVisibleAsync();
            await Assertions.Expect(week.GetByRole(AriaRole.Heading, new() { Name = "Wyjazd klasy" })).ToHaveCountAsync(0);
            await AssertNoOverflowAsync(page);

            var previous = month.GetByRole(AriaRole.Link, new() { Name = "Poprzedni miesiąc: grudzień 2026" });
            Assert.True((await previous.BoundingBoxAsync()) is { Width: >= 44, Height: >= 44 });
            await previous.PressAsync("Enter");
            await Assertions.Expect(saved).ToBeVisibleAsync();
            await Assertions.Expect(month.Locator("#month-label")).ToHaveTextAsync("grudzień 2026");
            await CheckMonthFailuresAsync(page, next);
            await Assertions.Expect(week.GetByRole(AriaRole.Heading, new() { Name = "Wymyślone zebranie w szkole" })).ToBeVisibleAsync();
            await month.GetByRole(AriaRole.Link, new() { Name = "30 grudnia, pokaż wydarzenia" }).ClickAsync();
            await Assertions.Expect(page.Locator(":target")).ToHaveIdAsync("day-2026-12-30");
            await AssertNoOverflowAsync(page);

            var paymentsCard = page.GetByRole(AriaRole.Region, new() { Name = "Do zapłaty" });
            var paymentRows = paymentsCard.GetByRole(AriaRole.Listitem);
            var intakeCard = page.GetByRole(AriaRole.Region, new() { Name = "Dodaj notatkę lub dokument" });
            await Assertions.Expect(paymentRows).ToHaveCountAsync(2);
            await Assertions.Expect(paymentsCard.GetByText("Według terminu", new() { Exact = true })).ToBeVisibleAsync();
            foreach (var theme in new[] { light, dark })
            {
                await theme.FocusAsync();
                await page.Keyboard.PressAsync("Space");
                await Assertions.Expect(theme).ToBeCheckedAsync();
                var homePayments = await BoxAsync(paymentsCard);
                var monthBox = await BoxAsync(month);
                Assert.True(homePayments.Y >= monthBox.Y + monthBox.Height);
                Assert.True((await BoxAsync(intakeCard)).Y >= homePayments.Y + homePayments.Height);
                var firstAmount = paymentRows.First.GetByText("642,00 zł");
                var secondAmount = paymentRows.Last.GetByText("642,00 zł");
                Assert.True(await firstAmount.EvaluateAsync<double>("el => parseFloat(getComputedStyle(el).fontSize)")
                    > await secondAmount.EvaluateAsync<double>("el => parseFloat(getComputedStyle(el).fontSize)"));
                foreach (var (index, title, due, status) in new[]
                {
                    (0, "Zaliczka", "28 grudnia", "po terminie"),
                    (1, "Dopłata", "2 stycznia 2027", "sobota"),
                })
                {
                    var row = paymentRows.Nth(index);
                    await Assertions.Expect(row.GetByText(due, new() { Exact = true })).ToBeVisibleAsync();
                    var dueLabel = row.GetByText(status, new() { Exact = true });
                    await Assertions.Expect(dueLabel).ToBeVisibleAsync();
                    if (index == 0)
                    {
                        await Assertions.Expect(dueLabel).ToHaveCSSAsync("background-color", "rgb(255, 216, 77)");
                        await Assertions.Expect(dueLabel).ToHaveCSSAsync("white-space", "nowrap");
                    }
                    await Assertions.Expect(row.GetByRole(AriaRole.Heading)).ToHaveTextAsync(title);
                    await Assertions.Expect(row.GetByText("642,00 zł")).ToBeVisibleAsync();
                    var source = row.GetByRole(AriaRole.Link, new() { Name = "Pokaż źródło" });
                    var pay = row.GetByRole(AriaRole.Button, new() { Name = "Oznacz jako zapłacone" });
                    await Assertions.Expect(source).ToHaveAttributeAsync("href", itemSourceHref);
                    Assert.True((await BoxAsync(source)).Height >= 44);
                    Assert.True((await BoxAsync(pay)).Height >= 44);
                    await source.FocusAsync();
                    await page.Keyboard.PressAsync("Tab");
                    await Assertions.Expect(pay).ToBeFocusedAsync();
                }
                await AssertNoOverflowAsync(page);
            }
            await page.SetViewportSizeAsync(1280, 900);
            var desktopPayments = await BoxAsync(paymentsCard);
            var desktopWeek = await BoxAsync(week);
            Assert.True(desktopPayments.X >= desktopWeek.X + desktopWeek.Width);
            Assert.Equal(desktopWeek.Y, desktopPayments.Y);
            await AssertNoOverflowAsync(page);
            await page.SetViewportSizeAsync(375, 800);
            var itemUrl = new Uri(Assert.IsType<Uri>(client.BaseAddress),
                Assert.IsType<string>(await saved.GetByRole(AriaRole.Link, new() { Name = "Zobacz odczytane dane" }).GetAttributeAsync("href"))).AbsoluteUri;
            await CheckPaymentActionsAsync(page, itemUrl);
            await light.FocusAsync();
            await page.Keyboard.PressAsync("Space");
            await paymentRows.Filter(new() { HasText = "Zaliczka" }).GetByRole(AriaRole.Button).PressAsync("Enter");
            await Assertions.Expect(paymentRows).ToHaveCountAsync(1);
            await page.ReloadAsync();
            await Assertions.Expect(paymentRows).ToHaveCountAsync(1);
            await Assertions.Expect(paymentRows).ToContainTextAsync("Dopłata");

            var weekSource = week.GetByRole(AriaRole.Link, new() { Name = "Pokaż źródło" });
            var monthSource = month.GetByRole(AriaRole.Link, new() { Name = "Pokaż źródło" });
            await Assertions.Expect(weekSource).ToHaveAttributeAsync("href", itemSourceHref);
            await Assertions.Expect(monthSource).ToHaveAttributeAsync("href", itemSourceHref);
            var sourceUrl = new Uri(Assert.IsType<Uri>(client.BaseAddress), itemSourceHref).AbsoluteUri;
            var itemOriginal = await page.APIRequest.GetAsync(sourceUrl);
            Assert.True(itemOriginal.Ok);
            Assert.Equal("image/png", itemOriginal.Headers["content-type"]);
            Assert.Equal(bytes, await itemOriginal.BodyAsync());
            foreach (var source in new[] { weekSource, monthSource })
            {
                var original = await page.RunAndWaitForResponseAsync(() => source.ClickAsync(), response => response.Url == sourceUrl);
                Assert.True(original.Ok);
                Assert.Equal("image/png", original.Headers["content-type"]);
                Assert.Equal(bytes, await original.BodyAsync());
                await page.GoBackAsync();
            }

            var note = page.GetByLabel("Wpisz notatkę");
            await note.FillAsync("");
            var submit = page.GetByRole(AriaRole.Button, new() { Name = "Dodaj do kalendarza" });
            await submit.ClickAsync();
            var intakeAlert = page.Locator(".notice[role=alert]");
            await Assertions.Expect(intakeAlert).ToContainTextAsync("Nie ma czego dodać");
            const string text = "Przegląd roweru: 14 lutego, 17:00\nZabrać <b>kartę</b>.";
            await note.FillAsync(text);
            var oversizedUpload = Directory.CreateTempSubdirectory();
            try
            {
                var path = Path.Combine(oversizedUpload.FullName, "oversized.pdf");
                await using (var file = File.Create(path))
                {
                    file.SetLength(30_000_001);
                }
                await page.Locator("#file").SetInputFilesAsync(path);
                await submit.ClickAsync();
                await Assertions.Expect(intakeAlert).ToContainTextAsync("Wybierz plik albo notatkę");
                await Assertions.Expect(note).ToHaveValueAsync(text);
                await Assertions.Expect(page.GetByLabel("Upuść tu PDF, zdjęcie lub zrzut ekranu")).ToHaveValueAsync("");
                await Assertions.Expect(weekSource).ToHaveCountAsync(1);
                await Assertions.Expect(monthSource).ToHaveCountAsync(1);
                await AssertNoOverflowAsync(page);
            }
            finally
            {
                oversizedUpload.Delete(recursive: true);
            }

            await page.Locator("#file").SetInputFilesAsync(HomeClient.FixturePath("event-screenshot.jpg"));
            await submit.ClickAsync();
            await Assertions.Expect(intakeAlert).ToContainTextAsync("Wybierz plik albo notatkę");
            await Assertions.Expect(note).ToHaveValueAsync(text);
            await AssertNoOverflowAsync(page);
            await submit.ClickAsync();
            await Assertions.Expect(page.Locator(".notice[role=status]")).ToContainTextAsync("Zapisano: Wymyślone zebranie w szkole");
            await Assertions.Expect(note).ToHaveValueAsync("");
            var newSource = page.Locator("#event-new").GetByRole(AriaRole.Link, new() { Name = "Pokaż źródło" });
            var noteHref = Assert.IsType<string>(await newSource.GetAttributeAsync("href"));
            Assert.StartsWith("/notes/", noteHref, StringComparison.Ordinal);
            await Assertions.Expect(month.Locator($"a[href='{noteHref}']")).ToHaveCountAsync(1);
            await dark.FocusAsync();
            await page.Keyboard.PressAsync("Space");
            await newSource.ClickAsync();
            var label = page.GetByRole(AriaRole.Heading, new() { Name = "Treść notatki" });
            await Assertions.Expect(label).ToBeVisibleAsync();
            await AssertSmallMutedLabelAsync(label);
            await light.FocusAsync();
            await page.Keyboard.PressAsync("Space");
            await Assertions.Expect(root).Not.ToHaveAttributeAsync("data-theme", "dark");
            await AssertSmallMutedLabelAsync(label);
            await dark.FocusAsync();
            await page.Keyboard.PressAsync("Space");
            // The browser serializes textarea line endings as CRLF in multipart submissions.
            Assert.Equal(text.Replace("\n", "\r\n", StringComparison.Ordinal), await page.Locator(".note-text").TextContentAsync());
            await Assertions.Expect(page.Locator(".note-text")).ToHaveCSSAsync("white-space", "pre-wrap");
            await Assertions.Expect(root).ToHaveAttributeAsync("data-theme", "dark");
            await AssertNoOverflowAsync(page);
            await page.SetViewportSizeAsync(1280, 900);
            await AssertNoOverflowAsync(page);
            await page.GetByRole(AriaRole.Link, new() { Name = "Wróć do kalendarza" }).ClickAsync();
            await Assertions.Expect(note).ToBeVisibleAsync();
            await AssertNoOverflowAsync(page);
            await page.SetViewportSizeAsync(375, 800);
        }

        foreach (var (outcome, fixture, heading, retained) in new[]
        {
            (SourceStatus.MissingKey, "image.png", "Brakuje klucza OpenRouter", true),
            (SourceStatus.NoEligibleRoute, "event-document.pdf", "Natywny odczyt PDF jest niedostępny", true),
            (SourceStatus.InvalidOutput, "image.png", "Model zwrócił błędną odpowiedź", true),
            (SourceStatus.Uncertain, "image.png", "Część danych jest niepewna", true),
            (SourceStatus.Succeeded, "protected.pdf", "Nie można odczytać pliku", false),
        })
        {
            await using var host = BrowserReviewHost.Create(database.ConnectionString, outcome, clock);
            using var client = host.CreateClient();
            await page.GotoAsync(Assert.IsType<Uri>(client.BaseAddress).AbsoluteUri);
            await page.GetByRole(AriaRole.Radio, new() { Name = "Ciemny" }).FocusAsync();
            await page.Keyboard.PressAsync("Space");
            await page.Locator("#file").SetInputFilesAsync(HomeClient.FixturePath(fixture));
            await page.GetByRole(AriaRole.Button, new() { Name = "Dodaj do kalendarza" }).ClickAsync();
            var alert = page.Locator(".notice[role=alert]");
            await Assertions.Expect(alert).ToHaveCountAsync(1);
            await Assertions.Expect(alert.GetByRole(AriaRole.Heading)).ToHaveTextAsync(heading);
            await Assertions.Expect(alert).ToContainTextAsync("Nie dodano wydarzenia.");
            var linkText = outcome == SourceStatus.Uncertain ? "Zobacz odczytane dane" : "Pokaż zapisany plik";
            await Assertions.Expect(alert.GetByRole(AriaRole.Link, new() { Name = linkText })).ToHaveCountAsync(retained ? 1 : 0);
            await Assertions.Expect(page.Locator("#month").GetByRole(AriaRole.Heading, new() { Name = "Wymyślone zebranie w szkole" })).ToHaveCountAsync(2);
            await Assertions.Expect(page.Locator(".notice[role=status]")).ToHaveCountAsync(0);
            await AssertNoOverflowAsync(page);
            if (outcome == SourceStatus.Uncertain)
            {
                await alert.GetByRole(AriaRole.Link, new() { Name = linkText }).ClickAsync();
                await Assertions.Expect(page.GetByText("Pieczątka zasłania dzień.")).ToBeVisibleAsync();
                await Assertions.Expect(page.GetByText("Pierwsza cyfra jest rozmazana.")).ToBeVisibleAsync();
                await AssertNoOverflowAsync(page);
            }
        }
        await using (var host = BrowserReviewHost.Create(database.ConnectionString, SourceStatus.Succeeded, clock, untyped: true))
        {
            using var client = host.CreateClient();
            await CheckTypeDecisionsAsync(page, Assert.IsType<Uri>(client.BaseAddress).AbsoluteUri);
            using var scope = host.Services.CreateScope();
            var store = scope.ServiceProvider.GetRequiredService<HouseholdDbContext>();
            store.Sources.Add(new StoredSource { Id = Guid.NewGuid(), Note = "Nieukończony odczyt", IntakeAt = clock.GetUtcNow() });
            await store.SaveChangesAsync();
            await CheckSavedItemsAsync(page);
        }
        await using (var host = BrowserReviewHost.Create(database.ConnectionString, SourceStatus.Succeeded, clock))
        {
            using var client = host.CreateClient();
            await CheckCorrectionsAsync(page, Assert.IsType<Uri>(client.BaseAddress).AbsoluteUri);
        }
        await CheckDelayedIntakeAndNoticeAsync(browser, page, clock);
        await using (var host = BrowserReviewHost.Create(database.ConnectionString, SourceStatus.Succeeded, clock))
        {
            using var client = host.CreateClient();
            await CheckSignOutAndSignInAsync(page, Assert.IsType<Uri>(client.BaseAddress));
        }
        await CheckInPlaceActionsAfterSessionEndsAsync(page, database.ConnectionString, clock);
        Assert.Empty(pageErrors);
        await context.CloseAsync();
        Console.WriteLine("Passed: in-place month history, payment updates, announcements and failures by keyboard in both themes at 375 px; delayed intake, event notice links and no-JavaScript fallback; responsive item layout, type decisions, keyboard corrections, saved item search and filters, original file and note readback, sign-out, sign-in and refusal pages at 375/1280 px, and sign-in after the session ends during in-place actions.");
        return 0;
    }

    private static async Task CheckSignOutAndSignInAsync(IPage page, Uri home)
    {
        await page.GotoAsync(home.AbsoluteUri);
        var signOut = page.GetByRole(AriaRole.Button, new() { Name = "Wyloguj się" });
        Assert.True((await BoxAsync(signOut)).Height >= 44);
        Assert.Equal((await BoxAsync(page.GetByRole(AriaRole.Navigation, new() { Name = "Na tej stronie" }))).Y, (await BoxAsync(signOut)).Y);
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
            Assert.True((await BoxAsync(page.GetByRole(AriaRole.Button, new() { Name = button }))).Height >= 44);
            foreach (var (width, height) in new[] { (1280, 900), (375, 800) })
            {
                await page.SetViewportSizeAsync(width, height);
                await AssertNoOverflowAsync(page);
            }
        }
        await page.GetByRole(AriaRole.Button, new() { Name = "Zaloguj się przez Google" }).PressAsync("Enter");
        await Assertions.Expect(page.GetByRole(AriaRole.Heading, new() { Level = 1 })).ToHaveTextAsync("Dzisiaj");
    }

    private static async Task CheckInPlaceActionsAfterSessionEndsAsync(IPage page, string connectionString, TimeProvider clock)
    {
        await using var host = new IntakeHost(connectionString, services =>
        {
            services.AddSingleton(clock);
            // Chromium checks cookie expiry against wall time, not the fixed calendar date.
            services.Configure<GoogleOptions>(GoogleDefaults.AuthenticationScheme, options =>
            {
                options.TimeProvider = TimeProvider.System;
                options.BackchannelHttpHandler = new AuthTests.FakeGoogle();
            });
            services.Configure<CookieAuthenticationOptions>(CookieAuthenticationDefaults.AuthenticationScheme, options => options.TimeProvider = TimeProvider.System);
        }, realSignIn: true);
        host.UseKestrel(options => options.Listen(IPAddress.Loopback, 0));
        using var client = host.CreateClient();
        var home = Assert.IsType<Uri>(client.BaseAddress);
        var signIn = new Uri(home, "/sign-in").AbsoluteUri;
        await page.GotoAsync(signIn);
        async Task SignInAsync()
        {
            var form = page.APIRequest.CreateFormData();
            form.Set("__RequestVerificationToken", await page.Locator("input[name=__RequestVerificationToken]").InputValueAsync());
            var challenge = await page.APIRequest.PostAsync(signIn, new() { Form = form, MaxRedirects = 0 });
            Assert.Equal(302, challenge.Status);
            var state = QueryHelpers.ParseQuery(new Uri(challenge.Headers["location"]).Query)["state"].ToString();
            await page.GotoAsync(new Uri(home, $"/signin-google?code=invented&state={Uri.EscapeDataString(state)}").AbsoluteUri);
            await Assertions.Expect(page).ToHaveURLAsync(home.AbsoluteUri);
        }
        var google = page.GetByRole(AriaRole.Button, new() { Name = "Zaloguj się przez Google" });
        var pay = page.Locator("#payments").GetByRole(AriaRole.Button, new() { Name = "Oznacz jako zapłacone" });
        var posts = new ConcurrentQueue<IRequest>();
        page.Request += (_, request) =>
        {
            if (request.Method == "POST" && new Uri(request.Url).Query == "?handler=Paid")
            {
                posts.Enqueue(request);
            }
        };

        await SignInAsync();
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

        await Assertions.Expect(pay).ToHaveCountAsync(unpaid);
        Assert.False(Assert.Single(posts).IsNavigationRequest);
    }

    private static async Task CheckDelayedIntakeAndNoticeAsync(IBrowser browser, IPage page, TimeProvider clock)
    {
        await using var database = new PostgresFixture();
        await database.InitializeAsync();
        var extractor = new BrowserReviewHost.RegionExtractor();
        await using var host = BrowserReviewHost.Create(database.ConnectionString, SourceStatus.Succeeded, clock, extractor: extractor);
        using var client = host.CreateClient();
        var home = Assert.IsType<Uri>(client.BaseAddress);
        await page.GotoAsync(home.AbsoluteUri);
        var draft = page.GetByLabel("Wpisz notatkę");
        var submit = page.GetByRole(AriaRole.Button, new() { Name = "Dodaj do kalendarza" });
        await draft.FillAsync(BrowserReviewHost.RegionExtractor.FirstNote);
        await submit.ClickAsync();
        var notice = page.Locator(".notice[role=status]");
        var noticeLink = notice.GetByRole(AriaRole.Link, new() { Name = "Przejdź do wydarzenia" });
        var eventUrl = new Uri(home, Assert.IsType<string>(await noticeLink.GetAttributeAsync("href")));
        var itemUrl = new Uri(home, Assert.IsType<string>(await notice.GetByRole(AriaRole.Link, new() { Name = "Zobacz odczytane dane" }).GetAttributeAsync("href")));
        var month = page.Locator("#month-label");
        await Assertions.Expect(month).ToHaveTextAsync("luty 2027");
        await Assertions.Expect(page.Locator(".week #event-new")).ToHaveCountAsync(0);
        await draft.FillAsync("Nie zastępuj tego szkicu");

        var fields = page.APIRequest.CreateFormData();
        fields.Set("note", BrowserReviewHost.RegionExtractor.DelayedNote);
        fields.Set("__RequestVerificationToken", await page.Locator("#intake input[name=__RequestVerificationToken]").InputValueAsync());
        var intake = page.APIRequest.PostAsync(home.AbsoluteUri, new() { Form = fields });
        var payments = page.Locator("#payments");
        var rows = payments.GetByRole(AriaRole.Listitem);
        var undo = payments.GetByRole(AriaRole.Button, new() { Name = "Cofnij" });
        try
        {
            await extractor.Started.Task.WaitAsync(TimeSpan.FromSeconds(15));
            Assert.False(intake.IsCompleted);
            await rows.GetByRole(AriaRole.Button).PressAsync("Enter");
            await Assertions.Expect(undo).ToBeFocusedAsync();
            await Assertions.Expect(rows).ToHaveCountAsync(0);
            await page.EvaluateAsync("""
                () => window.noticeSiblings = ['.notice', '#note', '#payments', '#payments .undo-button']
                    .map(selector => document.querySelector(selector))
                """);
            await page.GetByRole(AriaRole.Link, new() { Name = "Poprzedni miesiąc: styczeń 2027" }).PressAsync("Enter");
            await Assertions.Expect(month).ToHaveTextAsync("styczeń 2027");
            await Assertions.Expect(page.Locator("#event-new")).ToHaveCountAsync(0);
            await noticeLink.PressAsync("Enter");
            await Assertions.Expect(month).ToHaveTextAsync("luty 2027");
            var target = page.Locator("#month #event-new");
            await Assertions.Expect(target).ToContainTextAsync("Przegląd komina");
            await Assertions.Expect(target).ToBeFocusedAsync();
            await Assertions.Expect(target).ToBeInViewportAsync();
            Assert.Equal(eventUrl.AbsoluteUri, page.Url);
            await Assertions.Expect(draft).ToHaveValueAsync("Nie zastępuj tego szkicu");
        }
        finally
        {
            extractor.Release.TrySetResult();
        }
        var result = await intake;
        Assert.True(result.Ok);
        Assert.True(await page.EvaluateAsync<bool>("url => window.householdRegions.refresh('payments-list', url)", result.Url));
        Assert.True(await page.EvaluateAsync<bool>("() => window.noticeSiblings?.every(node => node?.isConnected)"));
        await Assertions.Expect(rows).ToHaveCountAsync(1);
        await Assertions.Expect(rows).ToContainTextAsync("Nowy rachunek");
        await Assertions.Expect(undo).ToHaveAccessibleNameAsync("Cofnij oznaczenie jako zapłacone: Zaliczka za komin");
        await undo.PressAsync("Enter");
        await Assertions.Expect(rows).ToHaveTextAsync([new System.Text.RegularExpressions.Regex("Zaliczka za komin"), new System.Text.RegularExpressions.Regex("Nowy rachunek")]);
        await Assertions.Expect(undo).ToHaveCountAsync(0);

        await using var native = await browser.NewContextAsync(new() { JavaScriptEnabled = false, ViewportSize = new() { Width = 375, Height = 800 } });
        var nativePage = await native.NewPageAsync();
        var away = new UriBuilder(eventUrl) { Query = eventUrl.Query.Replace("month=2027-02", "month=2026-12", StringComparison.Ordinal), Fragment = "" }.Uri;
        await nativePage.GotoAsync(away.AbsoluteUri);
        await Assertions.Expect(nativePage.Locator("#month-label")).ToHaveTextAsync("grudzień 2026");
        await nativePage.GetByRole(AriaRole.Link, new() { Name = "Przejdź do wydarzenia" }).PressAsync("Enter");
        await Assertions.Expect(nativePage.Locator("#month #event-new:target")).ToContainTextAsync("Przegląd komina");
        await nativePage.GetByRole(AriaRole.Link, new() { Name = "Poprzedni miesiąc: styczeń 2027" }).PressAsync("Enter");
        await Assertions.Expect(nativePage.Locator("#month-label")).ToHaveTextAsync("styczeń 2027");
        var nativePay = nativePage.Locator("#payments").GetByRole(AriaRole.Listitem).Filter(new() { HasText = "Zaliczka za komin" })
            .GetByRole(AriaRole.Button, new() { Name = "Oznacz jako zapłacone" });
        var nativeUndo = nativePage.Locator("#payments").GetByRole(AriaRole.Button, new() { Name = "Cofnij" });
        await nativePay.PressAsync("Enter");
        await Assertions.Expect(nativeUndo).ToBeVisibleAsync();
        Assert.EndsWith("/#payments", nativePage.Url, StringComparison.Ordinal);
        await nativeUndo.PressAsync("Enter");
        await Assertions.Expect(nativePay).ToBeVisibleAsync();
        Assert.EndsWith("/#payments", nativePage.Url, StringComparison.Ordinal);
        await nativePay.PressAsync("Enter");
        await Assertions.Expect(nativeUndo).ToBeVisibleAsync();
        await nativePage.ReloadAsync();
        await Assertions.Expect(nativeUndo).ToHaveCountAsync(0);
        await nativePage.GotoAsync(itemUrl.AbsoluteUri);
        await nativePage.GetByRole(AriaRole.Button, new() { Name = "Cofnij" }).PressAsync("Enter");
        await Assertions.Expect(nativePage.Locator(".item-payments li:target")).ToContainTextAsync("Nie zapłacono");
    }

    private static async Task CheckMonthFailuresAsync(IPage page, ILocator arrow)
    {
        var url = page.Url;
        var historyLength = await page.EvaluateAsync<int>("history.length");
        await page.EvaluateAsync("() => window.failedMonth = document.querySelector('#month')");
        const string pattern = "**/?month=2027-01";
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

    private static async Task CheckRejectedPaymentAsync(IPage page, ILocator pay)
    {
        const string pattern = "**/?handler=Paid";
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

    private static async Task CheckPaymentActionsAsync(IPage page, string itemUrl)
    {
        var month = page.Locator("#month-label");
        var payments = page.Locator("#payments");
        var rows = payments.GetByRole(AriaRole.Listitem);
        var status = page.Locator("#action-status");
        var draft = page.GetByLabel("Wpisz notatkę");
        var home = page.Url;
        foreach (var theme in new[] { "Jasny", "Ciemny" })
        {
            await page.GetByRole(AriaRole.Radio, new() { Name = theme }).PressAsync("Space");
            await draft.FillAsync("Zapamiętaj szkic");
            await page.EvaluateAsync("() => window.paymentSiblings = [document.querySelector('#month'), document.querySelector('#note')]");
            var payFirst = rows.Filter(new() { HasText = "Zaliczka" }).GetByRole(AriaRole.Button);
            await CheckRejectedPaymentAsync(page, payFirst);
            await payFirst.FocusAsync();
            var scroll = await ScrollAsync(page);
            await WithHeldResponseAsync(page, "**/?handler=Paid", payFirst,
                "Zapisuję jako zapłacone: Zaliczka…", "Oznaczono jako zapłacone: Zaliczka.");
            var undo = payments.GetByRole(AriaRole.Button, new() { Name = "Cofnij" });
            await Assertions.Expect(undo).ToBeFocusedAsync();
            await AssertScrollAsync(page, scroll);
            Assert.Equal(home, page.Url);
            Assert.True(await page.EvaluateAsync<bool>("() => window.paymentSiblings?.every(node => node.isConnected)"));

            var payLast = rows.Filter(new() { HasText = "Dopłata" }).GetByRole(AriaRole.Button);
            await payLast.PressAsync("Enter");
            await Assertions.Expect(rows).ToHaveCountAsync(0);
            await Assertions.Expect(payments.GetByText("Nie ma niezapłaconych płatności z terminem.")).ToBeVisibleAsync();
            await Assertions.Expect(undo).ToHaveAccessibleNameAsync("Cofnij oznaczenie jako zapłacone: Dopłata");
            await Assertions.Expect(undo).ToBeFocusedAsync();
            await AssertNoOverflowAsync(page);

            var next = page.GetByRole(AriaRole.Link, new() { Name = "Następny miesiąc: styczeń 2027" });
            await WithHeldResponseAsync(page, "**/?month=2027-01", next,
                "Wczytuję: styczeń 2027…", "Wyświetlono: styczeń 2027.");
            var januaryUrl = page.Url;
            var historyLength = await page.EvaluateAsync<int>("history.length");
            await page.GoBackAsync();
            await Assertions.Expect(month).ToHaveTextAsync("grudzień 2026");
            Assert.Equal(home, page.Url);
            await Assertions.Expect(rows).ToHaveCountAsync(0);
            await Assertions.Expect(undo).ToHaveAccessibleNameAsync("Cofnij oznaczenie jako zapłacone: Dopłata");
            await page.GoForwardAsync();
            await Assertions.Expect(month).ToHaveTextAsync("styczeń 2027");
            Assert.Equal(januaryUrl, page.Url);
            Assert.Equal(historyLength, await page.EvaluateAsync<int>("history.length"));
            await Assertions.Expect(rows).ToHaveCountAsync(0);
            await Assertions.Expect(draft).ToHaveValueAsync("Zapamiętaj szkic");
            await undo.FocusAsync();
            scroll = await ScrollAsync(page);
            await WithHeldResponseAsync(page, "**/?handler=UndoPaid", undo,
                "Cofam zapłatę: Dopłata…", "Cofnięto. Nie zapłacono: Dopłata.");
            await Assertions.Expect(payLast).ToBeFocusedAsync();
            await Assertions.Expect(undo).ToHaveCountAsync(0);
            await Assertions.Expect(rows).ToHaveCountAsync(1);
            await Assertions.Expect(month).ToHaveTextAsync("styczeń 2027");
            await AssertScrollAsync(page, scroll);
            Assert.Equal(januaryUrl, page.Url);

            await page.ReloadAsync();
            await Assertions.Expect(month).ToHaveTextAsync("styczeń 2027");
            await Assertions.Expect(rows).ToHaveCountAsync(1);
            await page.GotoAsync(itemUrl);
            var itemRows = page.GetByRole(AriaRole.Region, new() { Name = "Płatności" }).GetByRole(AriaRole.Listitem);
            var paid = itemRows.Filter(new() { HasText = "Zaliczka" });
            var itemUndo = paid.GetByRole(AriaRole.Button, new() { Name = "Cofnij" });
            await page.EvaluateAsync("() => window.itemSiblings = [document.querySelector('#item-title'), ...document.querySelectorAll('.item-payments li:not(.is-paid)')]");
            await itemUndo.FocusAsync();
            scroll = await ScrollAsync(page);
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
            await page.GotoAsync(home);
            await Assertions.Expect(rows).ToHaveCountAsync(2);
        }
        await Assertions.Expect(status).ToBeEmptyAsync();
    }

    private static async Task WithHeldResponseAsync(IPage page, string pattern, ILocator control, string progress, string done)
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
            await Assertions.Expect(control).ToHaveCSSAsync("background-color", "rgb(2, 3, 7)");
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

    private static Task<double> ScrollAsync(IPage page) => page.EvaluateAsync<double>("scrollY");

    private static async Task AssertScrollAsync(IPage page, double previous)
    {
        var limit = await page.EvaluateAsync<double>("document.documentElement.scrollHeight - innerHeight");
        Assert.InRange(Math.Abs(await ScrollAsync(page) - Math.Min(previous, limit)), 0, 1);
    }

    private static async Task CheckTypeDecisionsAsync(IPage page, string home)
    {
        var card = page.GetByRole(AriaRole.Region, new() { Name = "Wybierz typ" });
        var accept = card.GetByRole(AriaRole.Button, new() { Name = "Zaakceptuj typ" });
        var name = card.GetByLabel("Nazwa typu");
        await UploadAsync();
        await Assertions.Expect(card).ToContainTextAsync("Bez typu");
        Assert.True((await BoxAsync(accept)).Height >= 44);
        await AssertNoOverflowAsync(page);
        await accept.ClickAsync();
        await Assertions.Expect(page.Locator(".notice[role=status]")).ToContainTextAsync("Przypisano typ: Zwierzęta domowe");
        await Assertions.Expect(card).ToHaveCountAsync(0);

        // The same suggestion now duplicates the approved type.
        await UploadAsync();
        await Assertions.Expect(card).ToContainTextAsync("Typ „Zwierzęta domowe” już istnieje.");
        await Assertions.Expect(accept).ToHaveCountAsync(0);
        await Assertions.Expect(card.GetByLabel("Istniejący typ")).ToHaveValueAsync("Zwierzęta domowe");
        await AssertNoOverflowAsync(page);
        await card.GetByText("Popraw", new() { Exact = true }).ClickAsync();
        await name.FillAsync("Inne");
        await card.GetByRole(AriaRole.Button, new() { Name = "Zapisz i przypisz typ" }).ClickAsync();
        await Assertions.Expect(card).ToContainTextAsync("Nazwy „Inne” nie można użyć.");
        await Assertions.Expect(name).ToHaveValueAsync("Inne");
        await AssertNoOverflowAsync(page);
        await page.SetViewportSizeAsync(1280, 900);
        await AssertNoOverflowAsync(page);
        await page.SetViewportSizeAsync(375, 800);
        await card.GetByText("Wybierz istniejący typ", new() { Exact = true }).ClickAsync();
        await card.GetByLabel("Istniejący typ").SelectOptionAsync("Umowy");
        await card.GetByRole(AriaRole.Button, new() { Name = "Przypisz wybrany typ" }).ClickAsync();
        await Assertions.Expect(page.Locator(".notice[role=status]")).ToContainTextAsync("Przypisano typ: Umowy");
        await Assertions.Expect(card).ToHaveCountAsync(0);

        async Task UploadAsync()
        {
            await page.GotoAsync(home);
            await page.Locator("#file").SetInputFilesAsync(HomeClient.FixturePath("image.png"));
            await page.GetByRole(AriaRole.Button, new() { Name = "Dodaj do kalendarza" }).ClickAsync();
        }
    }

    private static async Task CheckCorrectionsAsync(IPage page, string home)
    {
        await page.GotoAsync(home);
        await page.Locator("#file").SetInputFilesAsync(HomeClient.FixturePath("image.png"));
        await page.GetByRole(AriaRole.Button, new() { Name = "Dodaj do kalendarza" }).ClickAsync();
        await page.Locator(".notice[role=status]").GetByRole(AriaRole.Link, new() { Name = "Zobacz odczytane dane" }).ClickAsync();
        var detail = page.Url;
        var itemEvent = page.GetByRole(AriaRole.Region, new() { Name = "Wydarzenia" }).GetByRole(AriaRole.Listitem).Filter(new() { HasText = "Wymyślone zebranie w szkole" });
        var eventId = Assert.IsType<string>(await itemEvent.GetAttributeAsync("id"));
        var itemPayment = page.GetByRole(AriaRole.Region, new() { Name = "Płatności" }).GetByRole(AriaRole.Listitem).Filter(new() { HasText = "Zaliczka" });
        var paymentId = Assert.IsType<string>(await itemPayment.GetAttributeAsync("id"))["payment-".Length..];
        await Assertions.Expect(itemEvent.Locator("time")).ToHaveAttributeAsync("datetime", "2026-12-30T17:00");

        foreach (var (theme, setting, time, typed) in new[] { ("Jasny", "light", "13:15", "643,00"), ("Ciemny", "dark", "12:15", "642,50") })
        {
            await page.GetByRole(AriaRole.Link, new() { Name = "Popraw dane" }).PressAsync("Enter");
            var themeRadio = page.GetByRole(AriaRole.Radio, new() { Name = theme });
            await themeRadio.PressAsync("Space");
            await Assertions.Expect(themeRadio).ToBeCheckedAsync();
            Assert.Equal(setting, await page.EvaluateAsync<string>("document.documentElement.dataset.theme ?? 'light'"));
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

        await page.GetByRole(AriaRole.Link, new() { Name = "Dzisiaj" }).PressAsync("Enter");
        var moved = page.Locator("#" + eventId);
        await Assertions.Expect(moved).ToHaveCountAsync(1);
        await Assertions.Expect(moved.Locator("time")).ToHaveAttributeAsync("datetime", "2026-12-31T12:15");
        await Assertions.Expect(page.Locator("#week-" + eventId).Locator("time")).ToHaveAttributeAsync("datetime", "2026-12-31T12:15");
        var updated = page.Locator("#payments .pay").Filter(new() { Has = page.Locator($"input[name=id][value='{paymentId}']") });
        await Assertions.Expect(updated).ToHaveCountAsync(1);
        await Assertions.Expect(updated.GetByText("642,50 zł")).ToHaveCountAsync(1);

        await page.GetByRole(AriaRole.Link, new() { Name = "Zapisane" }).PressAsync("Enter");
        await page.GetByRole(AriaRole.Listitem).Filter(new() { HasText = "Natywny odczyt PDF jest niedostępny" })
            .GetByRole(AriaRole.Link).PressAsync("Enter");
        var unread = page.Url;
        var unreadHeading = page.GetByRole(AriaRole.Heading, new() { Name = "Natywny odczyt PDF jest niedostępny" });
        var edit = page.GetByRole(AriaRole.Link, new() { Name = "Popraw dane" });
        var draft = page.Locator("form.edit");
        var addEvent = draft.GetByRole(AriaRole.Button, new() { Name = "Dodaj wydarzenie" });
        var addPayment = draft.GetByRole(AriaRole.Button, new() { Name = "Dodaj płatność" });
        var eventName = draft.GetByRole(AriaRole.Group, new() { Name = "Wydarzenie 1 Nowe" }).GetByLabel("Nazwa");
        var paymentName = draft.GetByRole(AriaRole.Group, new() { Name = "Płatność 1 Nowa" }).GetByLabel("Nazwa");
        var date = draft.GetByLabel("Data", new() { Exact = true });
        var save = draft.GetByRole(AriaRole.Button, new() { Name = "Zapisz poprawki" });
        foreach (var theme in new[] { "Jasny", "Ciemny" })
        {
            await edit.PressAsync("Enter");
            await page.GetByRole(AriaRole.Radio, new() { Name = theme }).PressAsync("Space");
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
            await page.GetByRole(AriaRole.Link, new() { Name = "Dzisiaj" }).PressAsync("Enter");
            await Assertions.Expect(page.GetByText("Roboczy odbiór formularza")).ToHaveCountAsync(0);
            await Assertions.Expect(page.GetByText("Roboczy koszt formularza")).ToHaveCountAsync(0);
            await page.GotoAsync(unread);

            await edit.PressAsync("Enter");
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

    private static async Task CheckSavedItemsAsync(IPage page)
    {
        var root = page.Locator("html");
        var light = page.GetByRole(AriaRole.Radio, new() { Name = "Jasny" });
        var dark = page.GetByRole(AriaRole.Radio, new() { Name = "Ciemny" });
        await dark.PressAsync("Space");
        var saved = page.GetByRole(AriaRole.Link, new() { Name = "Zapisane" });
        var nav = page.GetByRole(AriaRole.Navigation, new() { Name = "Na tej stronie" });
        Assert.Equal((await BoxAsync(dark)).Y, (await BoxAsync(saved)).Y);
        Assert.True((await BoxAsync(nav)).Y > (await BoxAsync(saved)).Y);
        await AssertNoOverflowAsync(page);
        await saved.ClickAsync();
        await Assertions.Expect(page.GetByRole(AriaRole.Heading, new() { Level = 1 })).ToHaveTextAsync("Zapisane");
        await Assertions.Expect(dark).ToBeCheckedAsync();
        await Assertions.Expect(root).ToHaveAttributeAsync("data-theme", "dark");
        var entries = page.GetByRole(AriaRole.Listitem);
        var archiveCount = await entries.CountAsync();
        Assert.True(archiveCount > 1);
        const string longTitle = "Wycieczka klasy 4b do Torunia, zgoda rodzica i harmonogram wpłat";
        await Assertions.Expect(page.GetByRole(AriaRole.Link, new() { Name = longTitle })).ToBeVisibleAsync();
        foreach (var status in new[]
        {
            "Brakuje klucza OpenRouter", "Natywny odczyt PDF jest niedostępny", "Model zwrócił błędną odpowiedź",
            "Część danych jest niepewna", "Odczyt nie został dokończony",
        })
        {
            await Assertions.Expect(page.GetByText(status, new() { Exact = true })).ToBeVisibleAsync();
        }
        await AssertNoOverflowAsync(page);

        var search = page.GetByRole(AriaRole.Searchbox);
        var type = page.GetByRole(AriaRole.Combobox, new() { Name = "Typ" });
        await search.FillAsync("torunia");
        await type.SelectOptionAsync("Szkoła i przedszkole");
        await page.GetByRole(AriaRole.Button, new() { Name = "Szukaj" }).ClickAsync();
        await Assertions.Expect(entries).ToHaveCountAsync(1);
        await Assertions.Expect(search).ToHaveValueAsync("torunia");
        await Assertions.Expect(type).ToHaveValueAsync("Szkoła i przedszkole");
        await AssertNoOverflowAsync(page);
        await page.GetByRole(AriaRole.Link, new() { Name = longTitle }).ClickAsync();
        await Assertions.Expect(page.GetByRole(AriaRole.Heading, new() { Level = 1 })).ToHaveTextAsync(longTitle);
        var original = page.GetByRole(AriaRole.Link, new() { Name = "Pokaż źródło" });
        var originalResponse = await page.RunAndWaitForResponseAsync(() => original.ClickAsync(), response => response.Url.Contains("/sources/", StringComparison.Ordinal));
        Assert.True(originalResponse.Ok);
        await page.GoBackAsync();
        await page.GoBackAsync();
        await Assertions.Expect(search).ToHaveValueAsync("torunia");
        await Assertions.Expect(type).ToHaveValueAsync("Szkoła i przedszkole");
        await light.PressAsync("Space");
        await page.ReloadAsync();
        await Assertions.Expect(light).ToBeCheckedAsync();
        await Assertions.Expect(root).Not.ToHaveAttributeAsync("data-theme", "dark");
        await AssertNoOverflowAsync(page);
        await page.GetByRole(AriaRole.Link, new() { Name = "Wyczyść", Exact = true }).ClickAsync();
        await Assertions.Expect(entries).ToHaveCountAsync(archiveCount);
        await Assertions.Expect(search).ToHaveValueAsync("");
        await Assertions.Expect(type).ToHaveValueAsync("");
        await AssertNoOverflowAsync(page);

        await page.SetViewportSizeAsync(1280, 900);
        await AssertNoOverflowAsync(page);
        await page.SetViewportSizeAsync(375, 800);
        var unread = entries.Filter(new() { HasText = "Natywny odczyt PDF jest niedostępny" });
        await unread.ClickAsync();
        await Assertions.Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Natywny odczyt PDF jest niedostępny" })).ToBeVisibleAsync();
        await Assertions.Expect(original).ToBeVisibleAsync();
        await Assertions.Expect(page.GetByRole(AriaRole.Link, new() { Name = "Popraw dane" })).ToBeVisibleAsync();
        await AssertNoOverflowAsync(page);
    }

    // The computed values of --color-ink-soft, --font-size-small and --font-weight-medium.
    private static async Task AssertSmallMutedLabelAsync(ILocator label)
    {
        await Assertions.Expect(label).ToHaveCSSAsync("color", "rgb(63, 74, 92)");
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

    private static async Task<LocatorBoundingBoxResult> BoxAsync(ILocator locator) =>
        Assert.IsType<LocatorBoundingBoxResult>(await locator.BoundingBoxAsync());

    private static async Task AssertNoOverflowAsync(IPage page) =>
        Assert.True(await page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= window.innerWidth"));

    private sealed class CalendarClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 12, 28, 23, 30, 0, TimeSpan.Zero);
    }
}
