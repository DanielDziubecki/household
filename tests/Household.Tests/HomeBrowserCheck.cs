using Household.Web.Data;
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
            await Assertions.Expect(page.GetByRole(AriaRole.Status)).ToContainTextAsync("Dodano do kalendarza");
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
            await Assertions.Expect(month).ToContainTextAsync("W wybranym miesiącu nie ma wydarzeń.");
            await AssertNoOverflowAsync(page);

            var previous = month.GetByRole(AriaRole.Link, new() { Name = "Poprzedni miesiąc: grudzień 2026" });
            Assert.True((await previous.BoundingBoxAsync()) is { Width: >= 44, Height: >= 44 });
            await previous.ClickAsync();
            await Assertions.Expect(page.GetByRole(AriaRole.Status)).ToHaveCountAsync(0);
            await Assertions.Expect(week.GetByRole(AriaRole.Heading, new() { Name = "Wymyślone zebranie w szkole" })).ToBeVisibleAsync();
            await month.GetByRole(AriaRole.Link, new() { Name = "30 grudnia, pokaż wydarzenia" }).ClickAsync();
            await Assertions.Expect(page.Locator(":target")).ToHaveIdAsync("day-2026-12-30");
            await AssertNoOverflowAsync(page);

            var weekSource = week.GetByRole(AriaRole.Link, new() { Name = "Pokaż źródło" });
            var monthSource = month.GetByRole(AriaRole.Link, new() { Name = "Pokaż źródło" });
            var href = Assert.IsType<string>(await weekSource.GetAttributeAsync("href"));
            await Assertions.Expect(monthSource).ToHaveAttributeAsync("href", href);
            var sourceUrl = new Uri(Assert.IsType<Uri>(client.BaseAddress), href).AbsoluteUri;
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
            await Assertions.Expect(page.GetByRole(AriaRole.Status)).ToContainTextAsync("Dodano do kalendarza");
            await Assertions.Expect(note).ToHaveValueAsync("");
            var newSource = page.Locator("#event-new").GetByRole(AriaRole.Link, new() { Name = "Pokaż źródło" });
            var noteHref = Assert.IsType<string>(await newSource.GetAttributeAsync("href"));
            Assert.StartsWith("/notes/", noteHref, StringComparison.Ordinal);
            await Assertions.Expect(month.Locator($"a[href='{noteHref}']")).ToHaveCountAsync(1);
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
            (SourceStatus.Uncertain, "image.png", "Nie ma pewności co do wydarzenia", true),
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
            await Assertions.Expect(alert.GetByRole(AriaRole.Link, new() { Name = "Pokaż zapisany plik" })).ToHaveCountAsync(retained ? 1 : 0);
            await Assertions.Expect(page.Locator("#month").GetByRole(AriaRole.Heading, new() { Name = "Wymyślone zebranie w szkole" })).ToHaveCountAsync(2);
            await Assertions.Expect(page.GetByRole(AriaRole.Status)).ToHaveCountAsync(0);
            await AssertNoOverflowAsync(page);
        }
        await context.CloseAsync();
        Console.WriteLine("Passed: calendar navigation across the year boundary, original file and note readback, keyboard themes and Polish notices at 375 px; Home and note at desktop width.");
        return 0;
    }

    // The computed values of --color-ink-soft, --font-size-small and --font-weight-medium.
    private static async Task AssertSmallMutedLabelAsync(ILocator label)
    {
        await Assertions.Expect(label).ToHaveCSSAsync("color", "rgb(63, 74, 92)");
        await Assertions.Expect(label).ToHaveCSSAsync("font-size", "15.008px");
        await Assertions.Expect(label).ToHaveCSSAsync("font-weight", "500");
    }

    private static async Task AssertNoOverflowAsync(IPage page) =>
        Assert.True(await page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= window.innerWidth"));

    private sealed class CalendarClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 12, 28, 23, 30, 0, TimeSpan.Zero);
    }
}
