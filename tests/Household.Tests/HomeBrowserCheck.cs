using System.Collections.Concurrent;
using Household.Web.Data;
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
            var saved = page.GetByRole(AriaRole.Status);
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
            await next.ClickAsync();
            await Assertions.Expect(month.GetByRole(AriaRole.Heading, new() { Name = "styczeń 2027" })).ToBeVisibleAsync();
            await Assertions.Expect(week.GetByRole(AriaRole.Heading, new() { Name = "Wymyślone zebranie w szkole" })).ToBeVisibleAsync();
            await Assertions.Expect(month.GetByRole(AriaRole.Heading, new() { Name = "Wyjazd klasy" })).ToBeVisibleAsync();
            await Assertions.Expect(week.GetByRole(AriaRole.Heading, new() { Name = "Wyjazd klasy" })).ToHaveCountAsync(0);
            await AssertNoOverflowAsync(page);

            var previous = month.GetByRole(AriaRole.Link, new() { Name = "Poprzedni miesiąc: grudzień 2026" });
            Assert.True((await previous.BoundingBoxAsync()) is { Width: >= 44, Height: >= 44 });
            await previous.ClickAsync();
            await Assertions.Expect(page.GetByRole(AriaRole.Status)).ToHaveCountAsync(0);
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
            var submit = page.GetByRole(AriaRole.Button, new() { Name = "Dodaj do kalendarza" });
            await submit.ClickAsync();
            await Assertions.Expect(page.GetByRole(AriaRole.Alert)).ToContainTextAsync("Nie ma czego dodać");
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
                await Assertions.Expect(page.GetByRole(AriaRole.Alert)).ToContainTextAsync("Wybierz plik albo notatkę");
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
            await Assertions.Expect(page.GetByRole(AriaRole.Alert)).ToContainTextAsync("Wybierz plik albo notatkę");
            await Assertions.Expect(note).ToHaveValueAsync(text);
            await AssertNoOverflowAsync(page);
            await submit.ClickAsync();
            await Assertions.Expect(page.GetByRole(AriaRole.Status)).ToContainTextAsync("Zapisano: Wymyślone zebranie w szkole");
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
            var alert = page.GetByRole(AriaRole.Alert);
            await Assertions.Expect(alert).ToHaveCountAsync(1);
            await Assertions.Expect(alert.GetByRole(AriaRole.Heading)).ToHaveTextAsync(heading);
            await Assertions.Expect(alert).ToContainTextAsync("Nie dodano wydarzenia.");
            var linkText = outcome == SourceStatus.Uncertain ? "Zobacz odczytane dane" : "Pokaż zapisany plik";
            await Assertions.Expect(alert.GetByRole(AriaRole.Link, new() { Name = linkText })).ToHaveCountAsync(retained ? 1 : 0);
            await Assertions.Expect(page.Locator("#month").GetByRole(AriaRole.Heading, new() { Name = "Wymyślone zebranie w szkole" })).ToHaveCountAsync(2);
            await Assertions.Expect(page.GetByRole(AriaRole.Status)).ToHaveCountAsync(0);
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
        Assert.Empty(pageErrors);
        await context.CloseAsync();
        Console.WriteLine("Passed: item layout at 375/1280 px, calendar navigation across the year boundary, payment rows by keyboard in both themes, original file and note readback, keyboard themes and Polish notices at 375 px; type decisions at 375/1280 px; keyboard corrections in both themes at 375 px; Home and note at desktop width; saved item search, filters, source links and both themes at 375 px.");
        return 0;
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
        await Assertions.Expect(page.GetByRole(AriaRole.Status)).ToContainTextAsync("Przypisano typ: Zwierzęta domowe");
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
        await Assertions.Expect(page.GetByRole(AriaRole.Status)).ToContainTextAsync("Przypisano typ: Umowy");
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
        await page.GetByRole(AriaRole.Status).GetByRole(AriaRole.Link, new() { Name = "Zobacz odczytane dane" }).ClickAsync();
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
