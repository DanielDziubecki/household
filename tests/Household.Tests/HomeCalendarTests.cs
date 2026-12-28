using System.Net;
using System.Text.RegularExpressions;
using Household.Web.Data;
using Household.Web.Extraction;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Household.Tests;

public sealed class HomeCalendarTests : IAsyncLifetime
{
    private readonly PostgresFixture _postgres = new();

    public ValueTask InitializeAsync() => _postgres.InitializeAsync();
    public ValueTask DisposeAsync() => _postgres.DisposeAsync();

    [Fact]
    public async Task MonthNavigationStartsInWarsawAndChangesEventsAcrossNewYear()
    {
        var ct = TestContext.Current.CancellationToken;
        using var host = CreateHost(new DateTimeOffset(2026, 12, 31, 23, 30, 0, TimeSpan.Zero),
            new("Przeglad licznika", new DateOnly(2026, 12, 31), null),
            new("Zebranie szkolne", new DateOnly(2027, 1, 15), null));
        using var client = host.CreateClient();
        var png = await File.ReadAllBytesAsync(HomeClient.FixturePath("image.png"), ct);
        var uploaded = WebUtility.HtmlDecode(await HomeClient.UploadAsync(client, png, "december.png", ct));
        var uploadedMonth = Section(uploaded, "month-label");
        Assert.Contains("grudzień", uploadedMonth, StringComparison.Ordinal);
        Assert.Contains("href=\"#event-new\"", uploaded, StringComparison.Ordinal);
        Assert.Contains("id=\"event-new\"", uploadedMonth, StringComparison.Ordinal);
        await HomeClient.UploadAsync(client, png, "january.png", ct);

        var january = await OpenHomeAsync(client, "/", ct);
        var month = Section(january, "month-label");
        Assert.Contains("styczeń", month, StringComparison.Ordinal);
        Assert.Contains("2027", month, StringComparison.Ordinal);
        Assert.Contains("Zebranie szkolne", month, StringComparison.Ordinal);
        Assert.DoesNotContain("Przeglad licznika", month, StringComparison.Ordinal);

        var december = await OpenHomeAsync(client, MonthLink(month, "Poprzedni miesiąc: grudzień 2026"), ct);
        month = Section(december, "month-label");
        Assert.Contains("grudzień", month, StringComparison.Ordinal);
        Assert.Contains("2026", month, StringComparison.Ordinal);
        Assert.Contains("Przeglad licznika", month, StringComparison.Ordinal);
        Assert.DoesNotContain("Zebranie szkolne", month, StringComparison.Ordinal);

        var backToJanuary = await OpenHomeAsync(client, MonthLink(month, "Następny miesiąc: styczeń 2027"), ct);
        Assert.Equal(Section(january, "month-label"), Section(backToJanuary, "month-label"));
    }

    [Fact]
    public async Task SevenWarsawDatesStayInOrderAndUnchangedWhileBrowsing()
    {
        var ct = TestContext.Current.CancellationToken;
        using var host = CreateHost(December29InWarsaw,
            new("Po oknie", new DateOnly(2027, 1, 5), null),
            new("Ostatni dzien", new DateOnly(2027, 1, 4), null),
            new("Pierwszy dzien", new DateOnly(2026, 12, 29), null),
            new("Przed oknem", new DateOnly(2026, 12, 28), null));
        using var client = host.CreateClient();
        var png = await File.ReadAllBytesAsync(HomeClient.FixturePath("image.png"), ct);
        foreach (var name in new[] { "after.png", "last.png", "first.png", "before.png" })
        {
            await HomeClient.UploadAsync(client, png, name, ct);
        }

        var december = await OpenHomeAsync(client, "/", ct);
        var week = Section(december, "week-label");
        Assert.Contains("Najbliższe 7 dni", week, StringComparison.Ordinal);
        Assert.Contains("29 grudnia – 4 stycznia", week, StringComparison.Ordinal);
        Assert.Matches("(?s)Pierwszy dzien.*Ostatni dzien", week);
        Assert.DoesNotContain("Przed oknem", week, StringComparison.Ordinal);
        Assert.DoesNotContain("Po oknie", week, StringComparison.Ordinal);

        var january = await OpenHomeAsync(client, MonthLink(Section(december, "month-label"), "Następny miesiąc: styczeń 2027"), ct);
        Assert.Equal(week, Section(january, "week-label"));
        Assert.Contains("Ostatni dzien", Section(january, "month-label"), StringComparison.Ordinal);
        Assert.Contains("Po oknie", Section(january, "month-label"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task BothViewsOpenTheSameSavedOriginalForAnOverlappingEvent()
    {
        var ct = TestContext.Current.CancellationToken;
        using var host = CreateHost(December29InWarsaw, new InventedEvent("Kontrola pieca", new DateOnly(2026, 12, 29), new TimeOnly(17, 0)));
        using var client = host.CreateClient();
        var png = await File.ReadAllBytesAsync(HomeClient.FixturePath("image.png"), ct);
        var submitted = await HomeClient.UploadAsync(client, png, "inspection.png", ct);
        var expectedSource = $"/sources/{HomeClient.SourceId(submitted):D}";
        Assert.Single(Regex.Matches(submitted, "id=\"event-new\"", RegexOptions.None, TimeSpan.FromSeconds(1)));
        Assert.Contains("id=\"event-new\"", Section(submitted, "week-label"), StringComparison.Ordinal);
        var home = await OpenHomeAsync(client, "/", ct);

        foreach (var label in new[] { "week-label", "month-label" })
        {
            var view = Section(home, label);
            Assert.Contains("Kontrola pieca", view, StringComparison.Ordinal);
            var source = Assert.Single(Regex.Matches(view, "href=\"(/sources/[^\"]+)\">Pokaż źródło", RegexOptions.None, TimeSpan.FromSeconds(1))).Groups[1].Value;
            Assert.Equal(expectedSource, source);
            using var original = await client.GetAsync(new Uri(source, UriKind.Relative), ct);
            original.EnsureSuccessStatusCode();
            Assert.Equal("image/png", original.Content.Headers.ContentType?.MediaType);
            Assert.Equal(png, await original.Content.ReadAsByteArrayAsync(ct));
        }
    }

    [Fact]
    public async Task EmptyPeriodsKeepOtherEventsAndMonthNavigationAvailable()
    {
        var ct = TestContext.Current.CancellationToken;
        using var host = CreateHost(December29InWarsaw,
            new("Pranie dywanu", new DateOnly(2026, 12, 28), null),
            new("Odbior okien", new DateOnly(2026, 12, 30), null));
        using var client = host.CreateClient();
        var png = await File.ReadAllBytesAsync(HomeClient.FixturePath("image.png"), ct);

        var first = await OpenHomeAsync(client, "/", ct);
        Assert.Contains("Nic jeszcze nie zapisano.", Section(first, "week-label"), StringComparison.Ordinal);
        Assert.Contains("W wybranym miesiącu nie ma wydarzeń.", Section(first, "month-label"), StringComparison.Ordinal);

        await HomeClient.UploadAsync(client, png, "past.png", ct);
        var quietWeek = await OpenHomeAsync(client, "/", ct);
        Assert.Contains("W tych dniach nie ma wydarzeń", Section(quietWeek, "week-label"), StringComparison.Ordinal);
        Assert.Contains("Pranie dywanu", Section(quietWeek, "month-label"), StringComparison.Ordinal);

        await HomeClient.UploadAsync(client, png, "this-week.png", ct);
        var december = await OpenHomeAsync(client, "/", ct);
        var quietMonth = await OpenHomeAsync(client, MonthLink(Section(december, "month-label"), "Następny miesiąc: styczeń 2027"), ct);
        Assert.Contains("Odbior okien", Section(quietMonth, "week-label"), StringComparison.Ordinal);
        var month = Section(quietMonth, "month-label");
        Assert.Contains("W wybranym miesiącu nie ma wydarzeń.", month, StringComparison.Ordinal);
        var back = await OpenHomeAsync(client, MonthLink(month, "Poprzedni miesiąc: grudzień 2026"), ct);
        Assert.Contains("Pranie dywanu", Section(back, "month-label"), StringComparison.Ordinal);
    }

    private static DateTimeOffset December29InWarsaw => new(2026, 12, 28, 23, 30, 0, TimeSpan.Zero);

    private IntakeHost CreateHost(DateTimeOffset now, params InventedEvent[] events) => new(_postgres.ConnectionString, services =>
    {
        services.AddSingleton<TimeProvider>(new FixedClock(now));
        services.AddSingleton<IEventExtractor>(new InventedExtractor(events));
    });

    private static async Task<string> OpenHomeAsync(HttpClient client, string path, CancellationToken ct) =>
        WebUtility.HtmlDecode(await client.GetStringAsync(new Uri(path, UriKind.Relative), ct));

    private static string Section(string html, string label) => Assert.Single(Regex.Matches(html,
        $"<section[^>]*aria-labelledby=\"{label}\"[^>]*>(.*?)</section>", RegexOptions.Singleline, TimeSpan.FromSeconds(1))).Groups[1].Value;

    private static string MonthLink(string html, string label) => Assert.Single(Regex.Matches(html,
        $"<a href=\"([^\"]+)\" aria-label=\"{label}\"", RegexOptions.None, TimeSpan.FromSeconds(1))).Groups[1].Value.Split('#')[0];

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed record InventedEvent(string Title, DateOnly Date, TimeOnly? Time);

    private sealed class InventedExtractor(IEnumerable<InventedEvent> events) : IEventExtractor
    {
        private readonly Queue<InventedEvent> _events = new(events);

        public Task<ExtractionResult> ExtractAsync(byte[] bytes, string mediaType, DateOnly intakeDay, CancellationToken cancellationToken)
        {
            var item = _events.Dequeue();
            return Task.FromResult(new ExtractionResult(SourceStatus.Succeeded, new ExtractedItem(null, null, item.Title, null,
                [], [], [], [new(item.Title, item.Date, item.Time, null)], [])));
        }
    }
}
