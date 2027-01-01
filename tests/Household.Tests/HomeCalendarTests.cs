using System.Globalization;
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
    public async Task DistantEventLeadsTheTimelineEvenWhenTheShownMonthIsEmpty()
    {
        var ct = TestContext.Current.CancellationToken;
        using var host = CreateHost(December29InWarsaw,
            new InventedEvent("Wyjazd nad morze", new DateOnly(2027, 9, 8), new TimeOnly(11, 30)));
        using var client = host.CreateClient();
        await AddSourceAsync(client, ct);

        var home = await OpenHomeAsync(client, "/", ct);
        var timeline = Section(home, "month-label");
        Assert.Contains("Wydarzenia od dzisiaj", timeline, StringComparison.Ordinal);
        Assert.Matches("(?s)<li class=\"row lead\"[^>]*>.*?Wyjazd nad morze.*?8 września 2027.*?11:30.*?</a>\\s*</li>", timeline);
    }

    [Theory]
    [InlineData(10, "invalid")]
    [InlineData(20, "2")]
    [InlineData(23, "10")]
    public async Task MoreLinkKeepsDateOrderAcrossSameDayBatchesAndArrows(int total, string requested)
    {
        var ct = TestContext.Current.CancellationToken;
        var titles = Enumerable.Range(0, total).Select(hour => $"Spotkanie {hour:00}").ToArray();
        var events = titles.Select((title, hour) => new InventedEvent(title, new DateOnly(2027, 2, 1), new TimeOnly(hour, 0))).Reverse().ToArray();
        using var host = CreateHostWithSources(December29InWarsaw, events);
        using var client = host.CreateClient();
        await AddSourceAsync(client, ct);

        var home = await OpenHomeAsync(client, $"/?month=2026-12&day=2026-12-30&shown={requested}", ct);
        for (var shown = 10; ; shown += 10)
        {
            Assert.Equal(titles.Take(shown), Titles(home));
            var month = Section(home, "month-label");
            var links = Regex.Matches(month, "class=\"more\" href=\"([^\"]+)\"", RegexOptions.None, TimeSpan.FromSeconds(1));
            if (shown >= total)
            {
                Assert.Empty(links);
                break;
            }
            home = await OpenHomeAsync(client, Assert.Single(links).Groups[1].Value, ct);
            if (shown == 10)
            {
                var arrow = MonthLink(home, "Następny miesiąc: styczeń 2027");
                Assert.Contains("day=2026-12-30", arrow, StringComparison.Ordinal);
                Assert.Contains("shown=20", arrow, StringComparison.Ordinal);
                home = await OpenHomeAsync(client, arrow, ct);
                AssertMonth(home, "styczeń", 2027);
            }
        }
    }

    [Fact]
    public async Task MonthNavigationStartsInWarsawAndKeepsTheTimelineAcrossNewYear()
    {
        var ct = TestContext.Current.CancellationToken;
        using var host = CreateHost(new DateTimeOffset(2026, 12, 31, 23, 30, 0, TimeSpan.Zero),
            new("Przeglad licznika", new DateOnly(2026, 12, 31), null),
            new("Zebranie szkolne", new DateOnly(2027, 1, 15), null));
        using var client = host.CreateClient();
        var png = await File.ReadAllBytesAsync(HomeClient.FixturePath("image.png"), ct);
        var receipt = WebUtility.HtmlDecode(await HomeClient.UploadAsync(client, png, "december.png", ct));
        var uploaded = await OpenHomeAsync(client, NoticeLink(receipt), ct);
        var uploadedMonth = Section(uploaded, "month-label");
        Assert.Contains("grudzień", uploadedMonth, StringComparison.Ordinal);
        Assert.Contains("month=2026-12", NoticeLink(receipt), StringComparison.Ordinal);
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
        Assert.DoesNotContain("Przeglad licznika", month, StringComparison.Ordinal);
        Assert.Contains("Zebranie szkolne", month, StringComparison.Ordinal);

        var backToJanuary = await OpenHomeAsync(client, MonthLink(month, "Następny miesiąc: styczeń 2027"), ct);
        Assert.Equal(Section(january, "month-label"), Section(backToJanuary, "month-label"));
    }

    [Fact]
    public async Task OneCalendarListsEachEventOnceInOrderFromTheWarsawDayWithNoSevenDayCutoff()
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
        string[] expected = ["Pierwszy dzien", "Ostatni dzien", "Po oknie"];
        Assert.Equal(expected, Titles(december));
        foreach (var title in expected)
        {
            Assert.Single(Regex.Matches(december, $"<h3>{title}</h3>", RegexOptions.None, TimeSpan.FromSeconds(1)));
        }
        Assert.DoesNotContain("7 dni", december, StringComparison.Ordinal);
        Assert.DoesNotContain("week", december, StringComparison.Ordinal);
        Assert.Matches("(?s)<table class=\"days\">.*</table>.*<ul class=\"timeline\">", Section(december, "month-label"));

        var january = await OpenHomeAsync(client, MonthLink(Section(december, "month-label"), "Następny miesiąc: styczeń 2027"), ct);
        AssertMonth(january, "styczeń", 2027);
        Assert.Equal(expected, Titles(january));
    }

    [Fact]
    public async Task TheWholeEventRowOpensDetailsWithItsSourceAndIntakeDate()
    {
        var ct = TestContext.Current.CancellationToken;
        using var host = CreateHost(December29InWarsaw, new InventedEvent("Kontrola pieca", new DateOnly(2026, 12, 29), new TimeOnly(17, 0)));
        using var client = host.CreateClient();
        var png = await File.ReadAllBytesAsync(HomeClient.FixturePath("image.png"), ct);
        var submitted = await HomeClient.UploadAsync(client, png, "inspection.png", ct);
        var id = HomeClient.ItemId(submitted);
        var opened = await OpenHomeAsync(client, NoticeLink(WebUtility.HtmlDecode(submitted)), ct);
        Assert.Single(Regex.Matches(opened, "id=\"event-new\"", RegexOptions.None, TimeSpan.FromSeconds(1)));
        Assert.Contains("id=\"event-new\"", Section(opened, "month-label"), StringComparison.Ordinal);
        var home = await OpenHomeAsync(client, "/", ct);

        Assert.Equal(["Kontrola pieca"], Titles(home));
        var row = EventRow(home, "month-label", "Kontrola pieca");
        var details = Assert.Single(Regex.Matches(row, "href=\"(/items/[^\"]+)\"", RegexOptions.None, TimeSpan.FromSeconds(1))).Groups[1].Value;
        Assert.Equal($"/items/{id:D}", details);
        Assert.DoesNotContain("Pokaż źródło", row, StringComparison.Ordinal);
        Assert.DoesNotContain("Dodano", row, StringComparison.Ordinal);
        var detail = await client.GetStringAsync(new Uri(details, UriKind.Relative), ct);
        var source = $"/sources/{HomeClient.SourceId(detail):D}";
        Assert.Equal($"/sources/{id:D}", source);
        Assert.Contains("dodano", detail, StringComparison.OrdinalIgnoreCase);
        using var original = await client.GetAsync(new Uri(source, UriKind.Relative), ct);
        original.EnsureSuccessStatusCode();
        Assert.Equal("image/png", original.Content.Headers.ContentType?.MediaType);
        Assert.Equal(png, await original.Content.ReadAsByteArrayAsync(ct));
    }

    [Fact]
    public async Task EmptyTimelineKeepsMonthNavigationAndEarlierDayMarkers()
    {
        var ct = TestContext.Current.CancellationToken;
        using var host = CreateHost(December29InWarsaw,
            new("Pranie dywanu", new DateOnly(2026, 12, 28), null),
            new("Odbior okien", new DateOnly(2026, 12, 30), null));
        using var client = host.CreateClient();
        var png = await File.ReadAllBytesAsync(HomeClient.FixturePath("image.png"), ct);

        var first = await OpenHomeAsync(client, "/", ct);
        var empty = Section(first, "month-label");
        Assert.Contains("Nie ma jeszcze żadnych wydarzeń.", empty, StringComparison.Ordinal);
        Assert.Contains("Wpisz notatkę albo dodaj PDF", empty, StringComparison.Ordinal);
        Assert.DoesNotContain("Od wybranego dnia nie ma wydarzeń.", empty, StringComparison.Ordinal);
        Assert.Contains("<span>Dziś</span>", empty, StringComparison.Ordinal);
        Assert.Contains("month=2027-01", MonthLink(empty, "Następny miesiąc: styczeń 2027"), StringComparison.Ordinal);

        await HomeClient.UploadAsync(client, png, "past.png", ct);
        var onlyPast = Section(await OpenHomeAsync(client, "/", ct), "month-label");
        Assert.Contains("Od wybranego dnia nie ma wydarzeń.", onlyPast, StringComparison.Ordinal);
        Assert.DoesNotContain("Wpisz notatkę albo dodaj PDF", onlyPast, StringComparison.Ordinal);
        Assert.DoesNotContain("Pranie dywanu", onlyPast, StringComparison.Ordinal);
        Assert.Contains("28 grudnia, pokaż wydarzenia", onlyPast, StringComparison.Ordinal);

        await HomeClient.UploadAsync(client, png, "this-week.png", ct);
        var december = await OpenHomeAsync(client, "/", ct);
        var quietMonth = await OpenHomeAsync(client, MonthLink(Section(december, "month-label"), "Następny miesiąc: styczeń 2027"), ct);
        var month = Section(quietMonth, "month-label");
        Assert.Contains("Odbior okien", month, StringComparison.Ordinal);
        var back = await OpenHomeAsync(client, MonthLink(month, "Poprzedni miesiąc: grudzień 2026"), ct);
        Assert.Contains("28 grudnia, pokaż wydarzenia", Section(back, "month-label"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task NoticeLinkLoadsAPastEventEvenAfterMoreThanABatchOnItsDate()
    {
        var ct = TestContext.Current.CancellationToken;
        var date = new DateOnly(2026, 11, 10);
        var earlier = Enumerable.Range(0, 12).Select(hour => new InventedEvent($"Warsztat {hour:00}", date, new TimeOnly(hour, 0))).ToArray();
        using var host = CreateHostWithSources(December29InWarsaw, earlier, [new("Kurs wieczorny", date, new TimeOnly(20, 0))]);
        using var client = host.CreateClient();
        await AddSourceAsync(client, ct);
        var receipt = await AddSourceAsync(client, ct);
        var submitted = NoticeLink(receipt).Split("submitted=", StringSplitOptions.None)[1].Split('#')[0];
        var away = await OpenHomeAsync(client, $"/?month=2026-12&day=2026-12-29&shown=20&submitted={submitted}", ct);
        Assert.DoesNotContain("id=\"event-new\"", away, StringComparison.Ordinal);

        var link = NoticeLink(receipt);
        Assert.EndsWith("#event-new", link, StringComparison.Ordinal);
        var opened = await OpenHomeAsync(client, link, ct);
        AssertMonth(opened, "listopad", 2026);
        Assert.Equal(["2026-11-10"], SelectedDays(opened));
        var row = LinkedEvent(opened, "month-label");
        Assert.Contains("Kurs wieczorny", row, StringComparison.Ordinal);
        Assert.Contains("Nowe", row, StringComparison.Ordinal);
        Assert.Equal(13, Titles(opened).Length);
    }

    [Fact]
    public async Task AddedSourceWithPastAndFutureEventsJumpsToTheFutureOneRegardlessOfTheGrid()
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

        var destination = NoticeLink(added);
        Assert.EndsWith("#event-new", destination, StringComparison.Ordinal);
        Assert.Contains($"submitted={HomeClient.ItemId(added):D}", destination, StringComparison.Ordinal);
        Assert.Contains("month=2027-01", destination, StringComparison.Ordinal);
        var reopened = await OpenHomeAsync(client, destination, ct);
        AssertMonth(reopened, "styczeń", 2027);
        Assert.Contains("Zebranie zimowe", LinkedEvent(reopened, "month-label"), StringComparison.Ordinal);

        var requested = await OpenHomeAsync(client, $"/?submitted={HomeClient.ItemId(added):D}&month=2026-11", ct);
        AssertMonth(requested, "listopad", 2026);
        Assert.DoesNotContain("Zebranie jesienne", Section(requested, "month-label"), StringComparison.Ordinal);
        Assert.Contains("Zebranie zimowe", LinkedEvent(requested, "month-label"), StringComparison.Ordinal);
        var selected = await OpenHomeAsync(client, $"/?submitted={HomeClient.ItemId(added):D}&day=2026-11-10", ct);
        Assert.Contains("class=\"new\">Nowe<", EventRow(selected, "month-label", "Zebranie jesienne"), StringComparison.Ordinal);
        Assert.Contains("Zebranie zimowe", LinkedEvent(selected, "month-label"), StringComparison.Ordinal);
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

        Assert.Contains("Nocny dyzur", LinkedEvent(await OpenHomeAsync(client, NoticeLink(added), ct), "month-label"), StringComparison.Ordinal);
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

        var opened = await OpenHomeAsync(client, NoticeLink(added), ct);
        AssertMonth(opened, "luty", 2027);
        Assert.Contains("Wizyta lutowa", LinkedEvent(opened, "month-label"), StringComparison.Ordinal);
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

        var opened = await OpenHomeAsync(client, NoticeLink(added), ct);
        AssertMonth(opened, "wrzesień", 2026);
        Assert.Contains("Kurs wrzesniowy", LinkedEvent(opened, "month-label"), StringComparison.Ordinal);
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

        var opened = await OpenHomeAsync(client, NoticeLink(added), ct);
        AssertMonth(opened, "styczeń", 2027);
        Assert.Contains("Wlasny przyszly", LinkedEvent(opened, "month-label"), StringComparison.Ordinal);
        var submitted = NoticeLink(added).Split("submitted=", StringSplitOptions.None)[1].Split('#')[0];
        var fromToday = await OpenHomeAsync(client, $"/?submitted={submitted}&day=2026-12-29", ct);
        Assert.DoesNotContain("Nowe", EventRow(fromToday, "month-label", "Obcy przeglad"), StringComparison.Ordinal);
        Assert.Contains("Wlasny przyszly", LinkedEvent(fromToday, "month-label"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReceiptWithoutADatedEventOffersNoJump()
    {
        var ct = TestContext.Current.CancellationToken;
        using var host = CreateHost(December29InWarsaw, new InventedEvent("Wizyta bez daty", null, null));
        using var client = host.CreateClient();

        var receipt = await AddSourceAsync(client, ct);

        Assert.Contains("Zapisano: Wizyta bez daty", receipt, StringComparison.Ordinal);
        Assert.DoesNotContain("Przejdź do wydarzenia", receipt, StringComparison.Ordinal);
    }

    [Fact]
    public async Task OnlyAnEventWithADoubtfulDateIsMarkedInTheList()
    {
        var ct = TestContext.Current.CancellationToken;
        using var host = CreateHost(December29InWarsaw,
            new InventedEvent("Zamazany termin", new DateOnly(2026, 12, 30), null, "Pieczątka zasłania dzień."),
            new InventedEvent("Czytelny termin", new DateOnly(2026, 12, 31), null));
        using var client = host.CreateClient();
        await AddSourceAsync(client, ct);
        await AddSourceAsync(client, ct);

        var home = await OpenHomeAsync(client, "/", ct);

        Assert.Contains("Niepewny termin", EventRow(home, "month-label", "Zamazany termin"), StringComparison.Ordinal);
        Assert.DoesNotContain("Niepewny termin", EventRow(home, "month-label", "Czytelny termin"), StringComparison.Ordinal);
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

        var opened = await OpenHomeAsync(client, NoticeLink(added), ct);
        AssertMonth(opened, "październik", 2026);
        Assert.Contains("Wlasny najwczesniejszy", LinkedEvent(opened, "month-label"), StringComparison.Ordinal);
        Assert.DoesNotContain("Nowe", EventRow(opened, "month-label", "Obcy przeglad"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task EveryDayOfTheMonthSelectsItselfAndEventDaysKeepTheirMarkers()
    {
        var ct = TestContext.Current.CancellationToken;
        using var host = CreateHost(December29InWarsaw, new InventedEvent("Kontrola pieca", new DateOnly(2026, 12, 29), null), new InventedEvent("Pranie dywanu", new DateOnly(2026, 12, 3), null));
        using var client = host.CreateClient();
        var empty = Section(await OpenHomeAsync(client, "/?month=2027-02", ct), "month-label");
        Assert.Equal(Enumerable.Range(1, 28).Select(day => $"/?month=2027-02&day=2027-02-{day:00}#month"), DayCells(empty).Select(cell => cell.Href));
        Assert.DoesNotContain("pokaż wydarzenia", empty, StringComparison.Ordinal);
        Assert.DoesNotContain("has-events", empty, StringComparison.Ordinal);
        await AddSourceAsync(client, ct);
        await AddSourceAsync(client, ct);

        var month = Section(await OpenHomeAsync(client, "/?month=2026-12&day=2026-12-29", ct), "month-label");

        var days = DayCells(month);
        Assert.Equal(Enumerable.Range(1, 31).Select(day => $"/?month=2026-12&day=2026-12-{day:00}#month"), days.Select(cell => cell.Href));
        Assert.Equal(4, Regex.Count(month, "<td[^>]*>\\s*</td>", RegexOptions.None, TimeSpan.FromSeconds(1)));
        Assert.Equal("3 grudnia, pokaż wydarzenia", days[2].Name);
        Assert.Equal("4 grudnia", days[3].Name);
        Assert.Equal("29 grudnia, dzisiaj, wybrany, pokaż wydarzenia", days[28].Name);
        Assert.Equal([3, 29], days.Where(cell => cell.Classes.Contains("has-events", StringComparison.Ordinal)).Select(cell => cell.Day));
        Assert.Equal([29], days.Where(cell => cell.Classes.Contains("selected", StringComparison.Ordinal)).Select(cell => cell.Day));
        Assert.Single(Regex.Matches(month, "aria-current=\"date\"", RegexOptions.None, TimeSpan.FromSeconds(1)));
    }

    [Theory]
    [InlineData("2026-12-20", new[] { "Kontrola pieca", "Odbior okien", "Zebranie szkolne", "Wizyta kominiarza" })]
    [InlineData("2026-12-29", new[] { "Kontrola pieca", "Odbior okien", "Zebranie szkolne", "Wizyta kominiarza" })]
    [InlineData("2026-12-03", new[] { "Pranie dywanu", "Kontrola pieca", "Odbior okien", "Zebranie szkolne", "Wizyta kominiarza" })]
    [InlineData("2026-12-30", new[] { "Odbior okien", "Zebranie szkolne", "Wizyta kominiarza" })]
    public async Task TimelineStartsAtTheSelectedDayAndContinuesAcrossMonths(string day, string[] expected)
    {
        var ct = TestContext.Current.CancellationToken;
        using var host = await CreateBusyDecemberAsync(ct);
        using var client = host.CreateClient();
        var home = await OpenHomeAsync(client, $"/?month=2026-12&day={day}", ct);

        Assert.Equal(expected, Titles(home));
        Assert.Equal([day], SelectedDays(home));
    }

    [Fact]
    public async Task SelectedDayWithNothingAfterItSaysSoAndKeepsEarlierMarkers()
    {
        var ct = TestContext.Current.CancellationToken;
        using var host = await CreateBusyDecemberAsync(ct);
        using var client = host.CreateClient();

        var home = await OpenHomeAsync(client, "/?month=2027-01&day=2027-01-31", ct);
        Assert.Empty(Titles(home));
        var month = Section(home, "month-label");
        Assert.Contains("Wydarzenia od 31 stycznia 2027", month, StringComparison.Ordinal);
        Assert.Contains("Od wybranego dnia nie ma wydarzeń.", month, StringComparison.Ordinal);
        Assert.DoesNotContain("Pokaż więcej", month, StringComparison.Ordinal);
        Assert.Equal([5, 15], DayCells(month).Where(cell => cell.Name.EndsWith(", pokaż wydarzenia", StringComparison.Ordinal)).Select(cell => cell.Day));
        Assert.Equal(["2027-01-31"], SelectedDays(home));
        Assert.Contains("month=2027-02", MonthLink(month, "Następny miesiąc: luty 2027"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ArrowsKeepTheSameTimelineWhileBrowsingAnotherMonth()
    {
        var ct = TestContext.Current.CancellationToken;
        using var host = await CreateBusyDecemberAsync(ct);
        using var client = host.CreateClient();
        var december = await OpenHomeAsync(client, "/?month=2026-12&day=2026-12-29", ct);

        var next = MonthLink(december, "Następny miesiąc: styczeń 2027");
        Assert.Equal("/?month=2027-01&day=2026-12-29", next);
        var january = await OpenHomeAsync(client, next, ct);
        AssertMonth(january, "styczeń", 2027);
        Assert.Equal(Titles(december), Titles(january));
        Assert.Empty(SelectedDays(january));

        var back = await OpenHomeAsync(client, MonthLink(january, "Poprzedni miesiąc: grudzień 2026"), ct);
        Assert.Equal(Section(december, "month-label"), Section(back, "month-label"));
        Assert.Equal(["2026-12-29"], SelectedDays(back));
    }

    [Fact]
    public async Task TodayLinkSelectsTheWarsawDateWhenUtcIsStillInThePreviousYear()
    {
        var ct = TestContext.Current.CancellationToken;
        using var host = CreateHost(new DateTimeOffset(2026, 12, 31, 23, 30, 0, TimeSpan.Zero), new InventedEvent("Spacer noworoczny", new DateOnly(2027, 1, 1), null));
        using var client = host.CreateClient();
        await AddSourceAsync(client, ct);

        foreach (var path in new[] { "/", "/?month=2026-10&day=2026-10-05", "/?month=2027-01&day=2027-01-01" })
        {
            var home = await OpenHomeAsync(client, await TodayLinkAsync(path), ct);
            AssertMonth(home, "styczeń", 2027);
            Assert.Equal(["2027-01-01"], SelectedDays(home));
            Assert.Equal(["Spacer noworoczny"], Titles(home));
        }

        async Task<string> TodayLinkAsync(string path) => Assert.Single(Regex.Matches(await OpenHomeAsync(client, path, ct),
            "<a [^>]*href=\"([^\"]+)\"[^>]*><span>Dziś</span></a>", RegexOptions.None, TimeSpan.FromSeconds(1))).Groups[1].Value.Split('#')[0];
    }

    [Theory]
    [InlineData("2026-02-30")]
    [InlineData("abc")]
    [InlineData("2026-12")]
    [InlineData("29.12.2026")]
    [InlineData("")]
    public async Task InvalidDaySelectsNothingAndStartsTheTimelineToday(string day)
    {
        var ct = TestContext.Current.CancellationToken;
        using var host = await CreateBusyDecemberAsync(ct);
        using var client = host.CreateClient();

        var home = await OpenHomeAsync(client, $"/?month=2026-12&day={day}", ct);

        AssertMonth(home, "grudzień", 2026);
        Assert.Empty(SelectedDays(home));
        Assert.Equal(["Kontrola pieca", "Odbior okien", "Zebranie szkolne", "Wizyta kominiarza"], Titles(home));
        Assert.Equal(Titles(await OpenHomeAsync(client, "/", ct)), Titles(home));
    }

    [Theory]
    [InlineData("/?day=2027-01-10")]
    [InlineData("/?month=2027-13&day=2027-01-10")]
    public async Task ValidDayWithoutAValidMonthOpensItsOwnMonth(string path)
    {
        var ct = TestContext.Current.CancellationToken;
        using var host = await CreateBusyDecemberAsync(ct);
        using var client = host.CreateClient();

        var home = await OpenHomeAsync(client, path, ct);

        AssertMonth(home, "styczeń", 2027);
        Assert.Equal(["2027-01-10"], SelectedDays(home));
        Assert.Equal(["Wizyta kominiarza"], Titles(home));
    }

    [Theory]
    [InlineData(20, true)]
    [InlineData(10, false)]
    public async Task CalendarRefreshKeepsTheSelectedDayAndMarksTheNewEventOnlyWhenItIsShown(int eventDay, bool isShown)
    {
        var ct = TestContext.Current.CancellationToken;
        using var host = CreateHost(December29InWarsaw, new InventedEvent("Nowe zebranie", new DateOnly(2026, 12, eventDay), null));
        using var client = host.CreateClient();
        var source = HomeClient.ItemId(await AddSourceAsync(client, ct));
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri($"/?month=2026-12&submitted={source:D}&day=2026-12-15", UriKind.Relative));
        request.Headers.Add("X-Household-Region", "month");

        using var response = await client.SendAsync(request, ct);
        var home = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync(ct));

        AssertMonth(home, "grudzień", 2026);
        Assert.Equal(["2026-12-15"], SelectedDays(home));
        Assert.Equal(isShown ? ["Nowe zebranie"] : [], Titles(home));
        Assert.Equal(isShown, home.Contains("id=\"event-new\"", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SavedRangeIsMarkedOnEachOfItsDaysAndNoOther()
    {
        var ct = TestContext.Current.CancellationToken;
        using var host = CreateHost(December29InWarsaw, new InventedEvent("Wyjazd na narty", new DateOnly(2027, 1, 7), new TimeOnly(16, 30)));
        using var client = host.CreateClient();
        await SaveLastDayAsync(client, await AddSourceAsync(client, ct), "10.01.2027", ct);

        var january = Section(await OpenHomeAsync(client, "/?month=2027-01", ct), "month-label");

        Assert.Equal([7, 8, 9, 10], MarkedDays(january));
        Assert.Equal("7 stycznia, pokaż wydarzenia", DayCells(january)[6].Name);
        Assert.Equal("6 stycznia", DayCells(january)[5].Name);
        Assert.Equal("11 stycznia", DayCells(january)[10].Name);
    }

    [Fact]
    public async Task RangeIsListedOnceWithItsFullLabelUntilItsLastDayAndLooksPastOnlyAfterIt()
    {
        var ct = TestContext.Current.CancellationToken;
        const string trip = "Wyjazd na narty";
        using (var host = CreateHost(December29InWarsaw,
            new("Badania kontrolne", new DateOnly(2027, 1, 7), new TimeOnly(8, 15)), new(trip, new DateOnly(2027, 1, 7), new TimeOnly(16, 30))))
        {
            using var client = host.CreateClient();
            await AddSourceAsync(client, ct);
            await SaveLastDayAsync(client, await AddSourceAsync(client, ct), "10.01.2027", ct);
        }

        foreach (var today in new[] { 7, 9, 10, 11 })
        {
            using var host = CreateHost(new DateTimeOffset(2027, 1, today, 11, 0, 0, TimeSpan.Zero));
            using var client = host.CreateClient();
            var home = await OpenHomeAsync(client, "/", ct);
            if (today == 11)
            {
                Assert.Empty(Titles(home));
            }
            else
            {
                AssertTrip(home, isPast: false);
            }

            // The first day also lists the other event before the trip, so the trip isn't the leading row there.
            var firstDay = await OpenHomeAsync(client, "/?day=2027-01-07", ct);
            Assert.Equal(["Badania kontrolne", trip], Titles(firstDay));
            Assert.Contains("class=\"day\"", EventRow(firstDay, "month-label", trip), StringComparison.Ordinal);
            AssertTrip(firstDay, isPast: today == 11);
            foreach (var day in new[] { 9, 10 })
            {
                var selected = await OpenHomeAsync(client, $"/?day=2027-01-{day:00}", ct);
                Assert.Equal([trip], Titles(selected));
                AssertTrip(selected, isPast: today == 11);
            }
            Assert.Empty(Titles(await OpenHomeAsync(client, "/?day=2027-01-11", ct)));
        }

        static void AssertTrip(string home, bool isPast)
        {
            var row = EventRow(home, "month-label", trip);
            Assert.Contains(">7–10 stycznia 2027</p>", row, StringComparison.Ordinal);
            Assert.Contains("Początek: <time datetime=\"2027-01-07T16:30\">czwartek, 16:30</time>", row, StringComparison.Ordinal);
            Assert.Equal(isPast, Regex.IsMatch(row, "^<li class=\"[^\"]*\\bgone\\b", RegexOptions.None, TimeSpan.FromSeconds(1)));
        }
    }

    [Theory]
    [InlineData("2027-01-30", "02.02.2027", "2027-02-01", "30 stycznia – 2 lutego 2027", "luty 2027")]
    [InlineData("2026-12-30", "02.01.2027", "2027-01-01", "30 grudnia 2026 – 2 stycznia 2027", "styczeń 2027")]
    public async Task RangeAcrossMonthsMarksItsDaysInBothAndKeepsBothDatesInTheList(string first, string last, string secondMonthDay, string label, string secondMonth)
    {
        var ct = TestContext.Current.CancellationToken;
        using var host = CreateHost(December29InWarsaw, new InventedEvent("Pobyt u dziadków", DateOnly.Parse(first, CultureInfo.InvariantCulture), null));
        using var client = host.CreateClient();
        await SaveLastDayAsync(client, await AddSourceAsync(client, ct), last, ct);

        var firstMonth = await OpenHomeAsync(client, $"/?month={first[..7]}", ct);
        Assert.Equal([30, 31], MarkedDays(Section(firstMonth, "month-label")));
        var browsed = await OpenHomeAsync(client, MonthLink(firstMonth, $"Następny miesiąc: {secondMonth}"), ct);
        Assert.Equal([1, 2], MarkedDays(Section(browsed, "month-label")));
        Assert.Contains("Wydarzenia od dzisiaj", browsed, StringComparison.Ordinal);
        Assert.Equal(Titles(firstMonth), Titles(browsed));

        var link = Assert.Single(DayCells(Section(browsed, "month-label")), cell => cell.Href.Contains(secondMonthDay, StringComparison.Ordinal)).Href;
        var selected = await OpenHomeAsync(client, link.Split('#')[0], ct);
        Assert.Equal(["Pobyt u dziadków"], Titles(selected));
        Assert.Contains($">{label}</p>", EventRow(selected, "month-label", "Pobyt u dziadków"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task OngoingRangesAndLaterEventsArePagedTogetherInStartOrder()
    {
        var ct = TestContext.Current.CancellationToken;
        var later = Enumerable.Range(1, 9).Select(day => $"Trening {day}").ToArray();
        using var host = CreateHost(December29InWarsaw,
            new("Jeden dzień", new DateOnly(2026, 12, 31), new TimeOnly(9, 0)),
            new("Równy ostatni dzień", new DateOnly(2027, 1, 2), new TimeOnly(9, 0)),
            new("Remont", new DateOnly(2026, 12, 20), null),
            new("Zakończony kurs", new DateOnly(2026, 12, 20), null));
        using var client = host.CreateClient();
        await AddSourceAsync(client, ct);
        await SaveLastDayAsync(client, await AddSourceAsync(client, ct), "02.01.2027", ct);
        var ongoing = await AddSourceAsync(client, ct);
        await SaveLastDayAsync(client, ongoing, "05.01.2027", ct);
        await SaveLastDayAsync(client, await AddSourceAsync(client, ct), "29.12.2026", ct);
        await SeedAsync(host, [.. later.Select((title, i) => new SeededEvent(title, new DateOnly(2027, 1, 3 + i), i == 0 ? new DateOnly(2027, 1, 20) : null))]);
        string[] expected = ["Remont", "Jeden dzień", "Równy ostatni dzień", .. later];

        var home = await OpenHomeAsync(client, "/?month=2026-12&day=2026-12-30&shared=hidden", ct);
        Assert.Equal(expected.Take(10), Titles(home));
        var more = Assert.Single(Regex.Matches(Section(home, "month-label"), "class=\"more\" href=\"([^\"]+)\"", RegexOptions.None, TimeSpan.FromSeconds(1))).Groups[1].Value;
        Assert.Equal("/?month=2026-12&day=2026-12-30&shown=20&shared=hidden#month", more);
        var all = await OpenHomeAsync(client, more, ct);
        Assert.Equal(expected, Titles(all));
        Assert.DoesNotContain("Pokaż więcej", Section(all, "month-label"), StringComparison.Ordinal);

        var range = EventRow(all, "month-label", "Remont");
        Assert.Contains($"href=\"/items/{Submitted(ongoing)}\"", range, StringComparison.Ordinal);
        foreach (var (title, day, time) in new[] { ("Jeden dzień", "31 grudnia", "czwartek, 09:00"), ("Równy ostatni dzień", "2 stycznia", "sobota, 09:00") })
        {
            var row = EventRow(all, "month-label", title);
            Assert.StartsWith("<li class=\"row\"", row, StringComparison.Ordinal);
            Assert.Matches($"<p class=\"day\"[^>]*>{day}\\s", row);
            Assert.Matches($"<p class=\"time\"><time [^>]*>{time}</time></p>", row);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReceiptLinkCountsEveryRangeThatStillCoversTheNewEventsDay(bool enhanced)
    {
        var ct = TestContext.Current.CancellationToken;
        var day = new DateOnly(2027, 1, 15);
        using var host = CreateHost(December29InWarsaw, new InventedEvent("Nowe szkolenie", day, new TimeOnly(12, 0)));
        using var client = host.CreateClient();
        await SeedAsync(host,
        [
            .. Enumerable.Range(1, 11).Select(i => new SeededEvent($"Zakres {i:00}", new DateOnly(2027, 1, i), day.AddDays(i - 1))),
            new("Zakres drugiej osoby", new DateOnly(2027, 1, 12), day.AddDays(2), SharedByOther: true),
            new("Zakres zakończony", new DateOnly(2027, 1, 12), day.AddDays(-1)),
            new("Tego samego dnia rano", day, null, Time: new TimeOnly(8, 0)),
            new("Później", day.AddDays(1), null),
        ]);
        string[] expected = [.. Enumerable.Range(1, 11).Select(i => $"Zakres {i:00}"), "Zakres drugiej osoby", "Tego samego dnia rano", "Nowe szkolenie"];

        string receipt;
        if (enhanced)
        {
            using var request = HomeClient.IntakeRequest(await client.GetStringAsync(new Uri(HomeClient.AddPath, UriKind.Relative), ct), "Wymyślona notatka", null, enhanced: true);
            using var response = await client.SendAsync(request, ct);
            receipt = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync(ct));
        }
        else
        {
            receipt = await AddSourceAsync(client, ct);
            var withoutShared = await OpenHomeAsync(client, $"/?submitted={Submitted(receipt)}&shared=hidden", ct);
            Assert.Equal(expected.Where(title => title != "Zakres drugiej osoby"), Titles(withoutShared));
        }

        var link = NoticeLink(receipt);
        Assert.Contains("&shown=14&", link, StringComparison.Ordinal);
        var opened = await OpenHomeAsync(client, link, ct);
        Assert.Equal(["2027-01-15"], SelectedDays(opened));
        Assert.Equal(expected, Titles(opened));
        Assert.Contains("Nowe szkolenie", LinkedEvent(opened, "month-label"), StringComparison.Ordinal);
    }

    /// <summary>Events before, on and after 29 December 2026 and in January, each from its own source.</summary>
    private async Task<IntakeHost> CreateBusyDecemberAsync(CancellationToken ct)
    {
        InventedEvent[] events =
        [
            new("Odbior okien", new DateOnly(2026, 12, 30), null),
            new("Zebranie szkolne", new DateOnly(2027, 1, 5), null),
            new("Pranie dywanu", new DateOnly(2026, 12, 3), null),
            new("Wizyta kominiarza", new DateOnly(2027, 1, 15), null),
            new("Kontrola pieca", new DateOnly(2026, 12, 29), null),
        ];
        var host = CreateHost(December29InWarsaw, events);
        using var client = host.CreateClient();
        for (var i = 0; i < events.Length; i++)
        {
            await AddSourceAsync(client, ct);
        }
        return host;
    }

    private static int[] MarkedDays(string month)
    {
        var cells = DayCells(month);
        var marked = cells.Where(cell => cell.Classes.Contains("has-events", StringComparison.Ordinal)).Select(cell => cell.Day).ToArray();
        Assert.Equal(marked, cells.Where(cell => cell.Name.EndsWith(", pokaż wydarzenia", StringComparison.Ordinal)).Select(cell => cell.Day));
        return marked;
    }

    private static string Submitted(string receipt) => NoticeLink(receipt).Split("submitted=", StringSplitOptions.None)[1].Split('#')[0];

    /// <summary>Saves the last day of the just added source's only event through "Popraw dane".</summary>
    private static async Task SaveLastDayAsync(HttpClient client, string receipt, string lastDay, CancellationToken ct)
    {
        var path = $"/items/{Submitted(receipt)}/edit";
        using var saved = await HomeClient.PostCorrectionAsync(client, path, await client.GetStringAsync(new Uri(path, UriKind.Relative), ct),
            new() { ["event-1-end-date"] = lastDay }, ct);
        saved.EnsureSuccessStatusCode();
        Assert.DoesNotContain("Nie zapisano poprawek", WebUtility.HtmlDecode(await saved.Content.ReadAsStringAsync(ct)), StringComparison.Ordinal);
    }

    private static async Task SeedAsync(IntakeHost host, SeededEvent[] events)
    {
        using var scope = host.Services.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<HouseholdDbContext>();
        foreach (var item in events)
        {
            var source = new StoredSource
            {
                Id = Guid.NewGuid(),
                Note = item.Title,
                IntakeAt = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero),
                OwnerKey = item.SharedByOther ? "invented-other-account" : new StoredSource().OwnerKey,
                IsShared = item.SharedByOther,
            };
            store.Sources.Add(source);
            store.Events.Add(new CalendarEvent(Guid.NewGuid(), source.Id, item.Title, item.Date, item.Time, null) { EndDate = item.LastDay });
        }
        await store.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private sealed record SeededEvent(string Title, DateOnly Date, DateOnly? LastDay, TimeOnly? Time = null, bool SharedByOther = false);

    private static (int Day, string Href, string Name, string Classes)[] DayCells(string month) =>
        [.. Regex.Matches(month, "<td[^>]*>\\s*<a([^>]*)>(\\d+)</a>\\s*</td>", RegexOptions.None, TimeSpan.FromSeconds(1)).Select(cell =>
            (int.Parse(cell.Groups[2].Value, CultureInfo.InvariantCulture), Attribute(cell, "href"), Attribute(cell, "aria-label"), Attribute(cell, "class")))];

    private static string Attribute(Match cell, string name) =>
        Regex.Match(cell.Groups[1].Value, $" {name}=\"([^\"]*)\"", RegexOptions.None, TimeSpan.FromSeconds(1)).Groups[1].Value;

    /// <summary>The ISO dates of the days announced as selected.</summary>
    private static string[] SelectedDays(string home) => [.. DayCells(Section(home, "month-label"))
        .Where(cell => cell.Name.Contains(", wybrany", StringComparison.Ordinal)).Select(cell => cell.Href.Split("day=")[1].Split('#')[0])];

    private static string[] Titles(string home) => [.. Regex.Matches(Section(home, "month-label"), "<h3>([^<]*)</h3>",
        RegexOptions.None, TimeSpan.FromSeconds(1)).Select(title => title.Groups[1].Value)];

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

    private sealed record InventedEvent(string Title, DateOnly? Date, TimeOnly? Time, string? DateReason = null);

    private sealed class InventedExtractor(IEnumerable<InventedEvent[]> sources) : IEventExtractor
    {
        private readonly Queue<InventedEvent[]> _sources = new(sources);

        public Task<ExtractionResult> ExtractAsync(byte[] bytes, string mediaType, DateOnly intakeDay, TypeCatalog catalog, CancellationToken cancellationToken)
        {
            var events = _sources.Dequeue();
            return Task.FromResult(new ExtractionResult(SourceStatus.Succeeded, new ExtractedItem(null, null, events[0].Title, null,
                [], [], [], [.. events.Select(item => new ExtractedEvent(item.Title, item.Date, item.Time, item.DateReason))], [])));
        }
    }
}
