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
        await using (var host = BrowserReviewHost.Create(database.ConnectionString, SourceStatus.Succeeded))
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
            var sourceLink = page.GetByRole(AriaRole.Link, new() { Name = "Pokaż źródło" });
            await Assertions.Expect(sourceLink).ToHaveCountAsync(1);
            var link = Assert.IsType<string>(await sourceLink.GetAttributeAsync("href"));
            var original = await page.APIRequest.GetAsync(new Uri(Assert.IsType<Uri>(client.BaseAddress), link).AbsoluteUri);
            Assert.True(original.Ok);
            Assert.Equal("image/png", original.Headers["content-type"]);
            Assert.Equal(bytes, await original.BodyAsync());
            await AssertNoOverflowAsync(page);
        }

        foreach (var (outcome, fixture, heading, retained) in new[]
        {
            (SourceStatus.MissingKey, "image.png", "Brakuje klucza OpenRouter", true),
            (SourceStatus.NoEligibleRoute, "scan.pdf", "Żaden dostawca nie spełnia wymagań", true),
            (SourceStatus.InvalidOutput, "image.png", "Model zwrócił błędną odpowiedź", true),
            (SourceStatus.Uncertain, "image.png", "Nie ma pewności co do wydarzenia", true),
            (SourceStatus.Succeeded, "protected.pdf", "Nie można odczytać pliku", false),
        })
        {
            await using var host = BrowserReviewHost.Create(database.ConnectionString, outcome);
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
            await Assertions.Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Wymyślone zebranie w szkole" })).ToHaveCountAsync(1);
            await Assertions.Expect(page.GetByRole(AriaRole.Status)).ToHaveCountAsync(0);
            await AssertNoOverflowAsync(page);
        }
        await context.CloseAsync();
        Console.WriteLine("Passed: 375 px keyboard theme/reload, original-file readback, and five Polish notices.");
        return 0;
    }

    private static async Task AssertNoOverflowAsync(IPage page) =>
        Assert.True(await page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= window.innerWidth"));
}
