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
        Assert.Contains("month=2026-12", NoticeLink(uploaded), StringComparison.Ordinal);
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

    [Fact]
    public async Task AddedSourceWithPastAndFutureEventsOpensTheFutureOneUnlessAMonthIsRequested()
    {
        var ct = TestContext.Current.CancellationToken;
        using var host = CreateHostWithSources(December29InWarsaw,
        new InventedEvent[]
        {
            new("Zebranie jesienne", new DateOnly(2026, 11, 10), null),
            new("Zebranie zimowe", new DateOnly(2027, 1, 15), null),
        });
        using var client = host.CreateClient();

        var added = await AddSourceAsync(client, ct);

        AssertMonth(added, "styczeń", 2027);
        var destination = NoticeLink(added);
        Assert.EndsWith("#event-new", destination, StringComparison.Ordinal);
        Assert.Contains($"submitted={HomeClient.SourceId(added):D}", destination, StringComparison.Ordinal);
        Assert.Contains("month=2027-01", destination, StringComparison.Ordinal);
        var reopened = await OpenHomeAsync(client, destination, ct);
        AssertMonth(reopened, "styczeń", 2027);
        Assert.Contains("Zebranie zimowe", LinkedEvent(reopened, "month-label"), StringComparison.Ordinal);

        var requested = await OpenHomeAsync(client, $"/?submitted={HomeClient.SourceId(added):D}&month=2026-11", ct);
        AssertMonth(requested, "listopad", 2026);
        Assert.Contains("class=\"new\">Nowe<", EventRow(requested, "month-label", "Zebranie jesienne"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task EventEarlierTodayInWarsawCountsAsUpcomingJustAfterMidnight()
    {
        var ct = TestContext.Current.CancellationToken;
        using var host = CreateHostWithSources(December29InWarsaw,
        new InventedEvent[]
        {
            new("Wczorajszy dyzur", new DateOnly(2026, 12, 28), null),
            new("Nocny dyzur", new DateOnly(2026, 12, 29), new TimeOnly(0, 10)),
            new("Jutrzejszy dyzur", new DateOnly(2026, 12, 30), null),
        });
        using var client = host.CreateClient();

        var added = await AddSourceAsync(client, ct);

        Assert.Contains("Nocny dyzur", LinkedEvent(added, "week-label"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AddedSourceWithSeveralUpcomingEventsOpensTheEarliestOfThem()
    {
        var ct = TestContext.Current.CancellationToken;
        using var host = CreateHostWithSources(December29InWarsaw,
        new InventedEvent[]
        {
            new("Wizyta marcowa", new DateOnly(2027, 3, 3), null),
            new("Wizyta lutowa", new DateOnly(2027, 2, 2), null),
            new("Wizyta listopadowa", new DateOnly(2026, 11, 10), null),
            new("Wizyta kwietniowa", new DateOnly(2027, 4, 4), null),
        });
        using var client = host.CreateClient();

        var added = await AddSourceAsync(client, ct);

        AssertMonth(added, "luty", 2027);
        Assert.Contains("Wizyta lutowa", LinkedEvent(added, "month-label"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AddedSourceWithOnlyPastEventsOpensTheEarliestOfThem()
    {
        var ct = TestContext.Current.CancellationToken;
        using var host = CreateHostWithSources(December29InWarsaw,
        new InventedEvent[]
        {
            new("Kurs listopadowy", new DateOnly(2026, 11, 10), null),
            new("Kurs wrzesniowy", new DateOnly(2026, 9, 8), null),
            new("Kurs grudniowy", new DateOnly(2026, 12, 28), null),
        });
        using var client = host.CreateClient();

        var added = await AddSourceAsync(client, ct);

        AssertMonth(added, "wrzesień", 2026);
        Assert.Contains("Kurs wrzesniowy", LinkedEvent(added, "month-label"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task EarlierUpcomingEventOfAnotherSourceIsNotChosenOverTheAddedSourcesOwn()
    {
        var ct = TestContext.Current.CancellationToken;
        using var host = CreateHostWithSources(December29InWarsaw,
            [new("Obcy przeglad", new DateOnly(2026, 12, 30), null)],
            [
                new("Wlasny miniony", new DateOnly(2026, 11, 10), null),
                new("Wlasny przyszly", new DateOnly(2027, 1, 15), null),
            ]);
        using var client = host.CreateClient();
        await AddSourceAsync(client, ct);

        var added = await AddSourceAsync(client, ct);

        AssertMonth(added, "styczeń", 2027);
        Assert.Contains("Wlasny przyszly", LinkedEvent(added, "month-label"), StringComparison.Ordinal);
        var week = Section(added, "week-label");
        Assert.Contains("Obcy przeglad", week, StringComparison.Ordinal);
        Assert.DoesNotContain("Nowe", week, StringComparison.Ordinal);
    }

    [Fact]
    public async Task UpcomingEventOfAnotherSourceIsNotChosenWhenTheAddedSourceHasOnlyPastEvents()
    {
        var ct = TestContext.Current.CancellationToken;
        using var host = CreateHostWithSources(December29InWarsaw,
            [new("Obcy przeglad", new DateOnly(2026, 12, 30), null)],
            [
                new("Wlasny pozniejszy", new DateOnly(2026, 11, 10), null),
                new("Wlasny najwczesniejszy", new DateOnly(2026, 10, 6), null),
            ]);
        using var client = host.CreateClient();
        await AddSourceAsync(client, ct);

        var added = await AddSourceAsync(client, ct);

        AssertMonth(added, "październik", 2026);
        Assert.Contains("Wlasny najwczesniejszy", LinkedEvent(added, "month-label"), StringComparison.Ordinal);
        var week = Section(added, "week-label");
        Assert.Contains("Obcy przeglad", week, StringComparison.Ordinal);
        Assert.DoesNotContain("Nowe", week, StringComparison.Ordinal);
    }

    private static string NoticeLink(string html) =>
        Assert.Single(Regex.Matches(html, "<a href=\"([^\"]+)\"[^>]*>Przejdź do wydarzenia</a>", RegexOptions.None, TimeSpan.FromSeconds(1))).Groups[1].Value;

    private static DateTimeOffset December29InWarsaw => new(2026, 12, 28, 23, 30, 0, TimeSpan.Zero);

    private IntakeHost CreateHost(DateTimeOffset now, params InventedEvent[] events) =>
        CreateHostWithSources(now, [.. events.Select(item => new[] { item })]);

    private IntakeHost CreateHostWithSources(DateTimeOffset now, params InventedEvent[][] sources) => new(_postgres.ConnectionString, services =>
    {
        services.AddSingleton<TimeProvider>(new FixedClock(now));
        services.AddSingleton<IEventExtractor>(new InventedExtractor(sources));
    });

    private static async Task<string> AddSourceAsync(HttpClient client, CancellationToken ct)
    {
        var png = await File.ReadAllBytesAsync(HomeClient.FixturePath("image.png"), ct);
        return WebUtility.HtmlDecode(await HomeClient.UploadAsync(client, png, "document.png", ct));
    }

    private static async Task<string> OpenHomeAsync(HttpClient client, string path, CancellationToken ct) =>
        WebUtility.HtmlDecode(await client.GetStringAsync(new Uri(path, UriKind.Relative), ct));

    private static string Section(string html, string label) => Assert.Single(Regex.Matches(html,
        $"<section[^>]*aria-labelledby=\"{label}\"[^>]*>(.*?)</section>", RegexOptions.Singleline, TimeSpan.FromSeconds(1))).Groups[1].Value;

    private static void AssertMonth(string html, string month, int year) =>
        Assert.Matches($"<h2\\b[^>]*\\bid=\"month-label\"[^>]*>{Regex.Escape(month)} <span>{year}</span></h2>", html);

    /// <summary>The only element on the page that "Przejdź do wydarzenia" can lead to; it must be in the given section.</summary>
    private static string LinkedEvent(string html, string label)
    {
        Assert.Single(Regex.Matches(html, "id=\"event-new\"", RegexOptions.None, TimeSpan.FromSeconds(1)));
        return Assert.Single(Regex.Matches(Section(html, label),
            "<(?:li|div)[^>]* id=\"event-new\">(.*?)</div>", RegexOptions.Singleline, TimeSpan.FromSeconds(1))).Groups[1].Value;
    }

    private static string EventRow(string html, string label, string title) => Assert.Single(Regex.Matches(Section(html, label),
        "<li [^>]*>.*?</li>", RegexOptions.Singleline, TimeSpan.FromSeconds(1)), row => row.Value.Contains(title, StringComparison.Ordinal)).Value;

    private static string MonthLink(string html, string label) => Assert.Single(Regex.Matches(html,
        $"<a href=\"([^\"]+)\" aria-label=\"{label}\"", RegexOptions.None, TimeSpan.FromSeconds(1))).Groups[1].Value.Split('#')[0];

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed record InventedEvent(string Title, DateOnly Date, TimeOnly? Time);

    private sealed class InventedExtractor(IEnumerable<InventedEvent[]> sources) : IEventExtractor
    {
        private readonly Queue<InventedEvent[]> _sources = new(sources);

        public Task<ExtractionResult> ExtractAsync(byte[] bytes, string mediaType, DateOnly intakeDay, TypeCatalog catalog, CancellationToken cancellationToken)
        {
            var events = _sources.Dequeue();
            return Task.FromResult(new ExtractionResult(SourceStatus.Succeeded, new ExtractedItem(null, null, events[0].Title, null,
                [], [], [], [.. events.Select(item => new ExtractedDate(item.Title, item.Date, item.Time, null))], [])));
        }
    }
}
