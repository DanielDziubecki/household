using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Household.Web.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace Household.Tests;

public sealed class ItemExtractionTests : IAsyncLifetime
{
    private readonly PostgresFixture _postgres = new();
    private static readonly DateTimeOffset Intake = new(2026, 1, 13, 23, 30, 0, TimeSpan.Zero);

    public ValueTask InitializeAsync() => _postgres.InitializeAsync();
    public ValueTask DisposeAsync() => _postgres.DisposeAsync();

    [Fact]
    public async Task ItemAndCalendarKeepDistinctEventsAndPaymentsLinkedToTheSameOriginalAfterRestart()
    {
        var ct = TestContext.Current.CancellationToken;
        var bytes = await File.ReadAllBytesAsync(HomeClient.FixturePath("image.png"), ct);
        using var provider = new InventedProvider("""
            {
              "typeMatches": ["Ubezpieczenia"], "isKeepsakePhoto": false,
              "title": "Polisa auta", "summary": "Roczna ochrona ze składką w dwóch ratach.", "people": ["Marta Testowa", "Tomasz Próbny"],
              "dates": [{ "label": "Wystawienie", "date": "2026-01-12", "time": null, "dateReason": null }],
              "amounts": [{ "label": "Składka roczna", "amount": 1284, "currency": "PLN", "amountReason": null }],
              "events": [
                { "label": "Oględziny", "date": "2026-01-19", "time": "10:30", "dateReason": null },
                { "label": "Początek ochrony", "date": "2026-01-24", "time": null, "dateReason": null }
              ],
              "payments": [
                { "label": "Pierwsza rata", "date": "2026-01-20", "dateReason": null, "amount": 642, "currency": "PLN", "amountReason": null },
                { "label": "Druga rata", "date": "2026-07-20", "dateReason": null, "amount": 642, "currency": "PLN", "amountReason": null }
              ]
            }
            """);

        string detailPath;
        Guid sourceId;
        string[] eventIds;
        string[] paymentIds;
        using (var app = CreateHost(provider))
        using (var client = app.CreateClient())
        {
            var home = WebUtility.HtmlDecode(await HomeClient.UploadAsync(client, bytes, "insurance.png", ct));
            Assert.Contains("Zapisano: Polisa auta", home, StringComparison.Ordinal);
            Assert.Contains("Wydarzenia: 2. Płatności: 2.", home, StringComparison.Ordinal);
            Assert.Equal(2, Regex.Count(MonthSection(await OpenEventAsync(client, home, ct)), "<span class=\"new\">Nowe</span>", RegexOptions.None, TimeSpan.FromSeconds(1)));
            detailPath = DetailPath(home);
            sourceId = HomeClient.ItemId(home);
            var detail = await ReadPageAsync(client, detailPath, ct);
            foreach (var fact in new[]
            {
                "Ubezpieczenia", "Polisa auta", "Roczna ochrona ze składką w dwóch ratach.", "Marta Testowa", "Tomasz Próbny",
                "12 stycznia 2026", "Wystawienie", "1\u00a0284,00\u00a0zł", "Składka roczna", "Pierwsza rata", "Druga rata", "642,00\u00a0zł",
                "2026-01-19T10:30", "2026-01-24", "2026-01-20", "2026-07-20",
            })
            {
                Assert.Contains(fact, detail, StringComparison.Ordinal);
            }
            eventIds = RowIds(detail, "event", sourceId);
            paymentIds = RowIds(detail, "payment", sourceId);
            Assert.Equal(2, eventIds.Length);
            Assert.Equal(2, paymentIds.Length);
            Assert.Equal(4, eventIds.Concat(paymentIds).Distinct().Count());
            Assert.Single(provider.Requests);
        }

        using var restarted = CreateHost();
        using var restartedClient = restarted.CreateClient();
        var reread = await ReadPageAsync(restartedClient, detailPath, ct);
        Assert.Equal(eventIds, RowIds(reread, "event", sourceId));
        Assert.Equal(paymentIds, RowIds(reread, "payment", sourceId));
        Assert.Equal(sourceId, HomeClient.SourceId(reread));
        var calendar = await ReadPageAsync(restartedClient, "/", ct);
        var month = MonthSection(calendar);
        Assert.Contains("<h3>Oględziny</h3>", month, StringComparison.Ordinal);
        Assert.Contains("<h3>Początek ochrony</h3>", month, StringComparison.Ordinal);
        Assert.Equal(2, Regex.Count(month, $"href=\"/items/{sourceId:D}\"", RegexOptions.None, TimeSpan.FromSeconds(1)));
        Assert.All(eventIds, id => Assert.Contains($"id=\"event-{id}\"", month, StringComparison.Ordinal));
        using var original = await restartedClient.GetAsync(new Uri($"/sources/{sourceId:D}", UriKind.Relative), ct);
        original.EnsureSuccessStatusCode();
        Assert.Equal("image/png", original.Content.Headers.ContentType?.MediaType);
        Assert.Equal(bytes, await original.Content.ReadAsByteArrayAsync(ct));
    }

    [Fact]
    public async Task DentistPngUsesTheWarsawIntakeDayAndShowsFridayAtFiveAsHealth()
    {
        var ct = TestContext.Current.CancellationToken;
        var bytes = await File.ReadAllBytesAsync(HomeClient.FixturePath("dentist.png"), ct);
        using var provider = new InventedProvider("""
            {
              "typeMatches": ["Zdrowie"], "isKeepsakePhoto": false, "title": "Dentysta Oli", "summary": "Zabrać skierowanie.",
              "people": ["Ola"], "dates": [], "amounts": [], "payments": [],
              "events": [{ "label": "Dentysta Oli", "date": "2026-01-16", "time": "17:00", "dateReason": null }]
            }
            """);
        using var app = CreateHost(provider);
        using var client = app.CreateClient();
        var home = WebUtility.HtmlDecode(await HomeClient.UploadAsync(client, bytes, "dentist.png", ct));
        using var request = JsonDocument.Parse(Assert.Single(provider.Requests));
        var messages = request.RootElement.GetProperty("messages");
        var prompt = messages[0].GetProperty("content").GetString();
        Assert.DoesNotContain("\r", prompt, StringComparison.Ordinal);
        Assert.Contains("Today in Warsaw is Wednesday 2026-01-14.", prompt, StringComparison.Ordinal);
        Assert.Contains("Friday 2026-01-16", prompt, StringComparison.Ordinal);
        Assert.Equal($"data:image/png;base64,{Convert.ToBase64String(bytes)}",
            messages[1].GetProperty("content")[0].GetProperty("image_url").GetProperty("url").GetString());

        var detail = await ReadPageAsync(client, DetailPath(home), ct);
        Assert.Contains("Zdrowie", detail, StringComparison.Ordinal);
        Assert.DoesNotContain("Zdjęcia i pamiątki", detail, StringComparison.Ordinal);
        Assert.Contains("Zabrać skierowanie.", detail, StringComparison.Ordinal);
        Assert.Contains("Nie znaleziono płatności.", detail, StringComparison.Ordinal);
        Assert.Contains("datetime=\"2026-01-16T17:00\">piątek, 16 stycznia <span>17:00</span>", await OpenEventAsync(client, home, ct), StringComparison.Ordinal);
        Assert.Equal(DetailPath(home), $"/items/{HomeClient.SourceId(detail):D}");
    }

    [Theory]
    [InlineData("[\"Sport i rekreacja <em>\"]", "Odczytano typ „Sport i rekreacja <em>”, którego nie ma na liście.")]
    [InlineData("[\"Zdrowie\", \"Podróże\"]", "Odczytano więcej niż jeden typ (2): „Zdrowie”, „Podróże”.")]
    [InlineData("[7]", "Nie odczytano prawidłowej nazwy typu.")]
    [InlineData("null", "Nie odczytano dopasowania typu.")]
    public async Task RejectsInvalidTypeMatchesWithAReasonButKeepsValidFacts(string matches, string reason)
    {
        var ct = TestContext.Current.CancellationToken;
        var bytes = await File.ReadAllBytesAsync(HomeClient.FixturePath("image.png"), ct);
        using var provider = new InventedProvider($$"""
            {
              "typeMatches": {{matches}}, "isKeepsakePhoto": false, "title": "Karnet na basen", "summary": null,
              "people": [], "dates": [], "amounts": [], "payments": [],
              "events": [{ "label": "Pierwsze wejście", "date": "2026-01-19", "time": null, "dateReason": null }]
            }
            """);
        using var app = CreateHost(provider);
        using var client = app.CreateClient();
        var home = WebUtility.HtmlDecode(await HomeClient.UploadAsync(client, bytes, "swim.png", ct));
        Assert.Contains("Typ odrzucony", home, StringComparison.Ordinal);
        var rawDetail = await client.GetStringAsync(new Uri(DetailPath(home), UriKind.Relative), ct);
        var detail = WebUtility.HtmlDecode(rawDetail);
        Assert.Contains("<strong>Typ odrzucony</strong>", detail, StringComparison.Ordinal);
        Assert.Contains(reason, detail, StringComparison.Ordinal);
        Assert.Contains(reason, await ReadPageAsync(client, DetailPath(home) + "/edit", ct), StringComparison.Ordinal);
        Assert.DoesNotContain("<em>", rawDetail, StringComparison.Ordinal);
        Assert.DoesNotContain("class=\"type\"", detail, StringComparison.Ordinal);
        Assert.DoesNotContain("Bez typu", detail, StringComparison.Ordinal);
        Assert.Contains("Pierwsze wejście", await OpenEventAsync(client, home, ct), StringComparison.Ordinal);
        Assert.Contains("Pierwsze wejście", detail, StringComparison.Ordinal);
        Assert.Equal(DetailPath(home), $"/items/{HomeClient.SourceId(detail):D}");
        Assert.Single(provider.Requests);
    }

    [Fact]
    public async Task UncertainItemWithARejectedTypeDoesNotClaimTheRestWasReadWithoutReservations()
    {
        var ct = TestContext.Current.CancellationToken;
        var bytes = await File.ReadAllBytesAsync(HomeClient.FixturePath("image.png"), ct);
        using var provider = new InventedProvider("""
            {
              "typeMatches": ["Sport"], "isKeepsakePhoto": false, "title": "Karnet na basen", "summary": null,
              "people": [], "dates": [], "amounts": [], "payments": [],
              "events": [{ "label": "Pierwsze wejście", "date": null, "time": null, "dateReason": "Data jest zamazana." }]
            }
            """);
        using var app = CreateHost(provider);
        using var client = app.CreateClient();
        var home = WebUtility.HtmlDecode(await HomeClient.UploadAsync(client, bytes, "swim.png", ct));
        var detail = await ReadPageAsync(client, DetailPath(home), ct);
        Assert.Contains("Część danych jest niepewna", detail, StringComparison.Ordinal);
        Assert.Contains("Typ odrzucony", detail, StringComparison.Ordinal);
        Assert.DoesNotContain("bez zastrzeżeń", detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PhotoWithoutDocumentOrMatterCanBeAKeepsake()
    {
        var ct = TestContext.Current.CancellationToken;
        var bytes = await File.ReadAllBytesAsync(HomeClient.FixturePath("image.png"), ct);
        using var provider = new InventedProvider("""
            {
              "typeMatches": ["Zdjęcia i pamiątki"], "isKeepsakePhoto": true, "title": "Pamiątkowe zdjęcie", "summary": null,
              "people": [], "dates": [], "amounts": [], "events": [], "payments": []
            }
            """);
        using var app = CreateHost(provider);
        using var client = app.CreateClient();
        var home = WebUtility.HtmlDecode(await HomeClient.UploadAsync(client, bytes, "keepsake.png", ct));
        var detail = await ReadPageAsync(client, DetailPath(home), ct);
        Assert.Contains("Zdjęcia i pamiątki", detail, StringComparison.Ordinal);
        Assert.Contains("Nie znaleziono wydarzeń.", detail, StringComparison.Ordinal);
        Assert.DoesNotContain("Bez typu", detail, StringComparison.Ordinal);
        Assert.Single(provider.Requests);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("[\"Zdjęcia i pamiątki\"]")]
    public async Task OutOfCatalogPhotoStaysUntypedAndKeepsItsCalendarAndPaymentFacts(string matches)
    {
        var ct = TestContext.Current.CancellationToken;
        var bytes = await File.ReadAllBytesAsync(HomeClient.FixturePath("image.png"), ct);
        using var provider = new InventedProvider($$"""
            {
              "typeMatches": {{matches}}, "isKeepsakePhoto": false, "title": "Kurs dla psa", "summary": "Zajęcia w grupie.",
              "people": [], "dates": [], "amounts": [],
              "events": [{ "label": "Pierwsze zajęcia", "date": "2026-01-17", "time": "10:00", "dateReason": null }],
              "payments": [{ "label": "Wpłata za kurs", "date": "2026-01-16", "dateReason": null, "amount": 240, "currency": "PLN", "amountReason": null }]
            }
            """);
        using var app = CreateHost(provider);
        using var client = app.CreateClient();
        var home = WebUtility.HtmlDecode(await HomeClient.UploadAsync(client, bytes, "course.png", ct));
        var detail = await ReadPageAsync(client, DetailPath(home), ct);
        Assert.Contains("class=\"type type-none\">Bez typu", detail, StringComparison.Ordinal);
        Assert.DoesNotContain("Zdjęcia i pamiątki", detail, StringComparison.Ordinal);
        Assert.DoesNotContain("Typ odrzucony", detail, StringComparison.Ordinal);
        Assert.DoesNotContain("Proponowany typ", detail, StringComparison.Ordinal);
        Assert.Contains("Pierwsze zajęcia", await OpenEventAsync(client, home, ct), StringComparison.Ordinal);
        Assert.Contains("Wpłata za kurs", detail, StringComparison.Ordinal);
        Assert.Contains("240,00\u00a0zł", detail, StringComparison.Ordinal);
        var id = HomeClient.ItemId(home);
        Assert.Single(RowIds(detail, "event", id));
        Assert.Single(RowIds(detail, "payment", id));
        Assert.Single(provider.Requests);
    }

    [Fact]
    public async Task TypedNoteShowsItsFactsLinkedToTheNoteAndNeverBecomesAKeepsake()
    {
        var ct = TestContext.Current.CancellationToken;
        using var provider = new InventedProvider("""
            {
              "typeMatches": ["Zdjęcia i pamiątki"], "isKeepsakePhoto": true, "title": "Wspomnienie z wakacji", "summary": null,
              "people": ["Ola"], "dates": [], "amounts": [], "events": [], "payments": []
            }
            """);
        using var app = CreateHost(provider);
        using var client = app.CreateClient();
        var home = WebUtility.HtmlDecode(await HomeClient.SubmitAsync(client, "Ola i zachód słońca nad jeziorem", null, ct));
        var detailPath = DetailPath(home);
        var detail = await ReadPageAsync(client, detailPath, ct);
        Assert.Contains("class=\"type type-none\">Bez typu", detail, StringComparison.Ordinal);
        Assert.Contains("nie pasuje do tej notatki", detail, StringComparison.Ordinal);
        Assert.DoesNotContain("Zdjęcia i pamiątki", detail, StringComparison.Ordinal);
        Assert.Contains("<span class=\"value\">Ola</span>", detail, StringComparison.Ordinal);
        var notePath = detailPath.Replace("/items/", "/notes/", StringComparison.Ordinal);
        Assert.Contains($"href=\"{notePath}\"", detail, StringComparison.Ordinal);
        Assert.Contains("Ola i zachód słońca nad jeziorem", await ReadPageAsync(client, notePath, ct), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("null", "\"Nie podano dnia.\"", true)]
    [InlineData("\"2026-01-19\"", "null", false)]
    public async Task UncertainNoteStaysInTheFieldOnlyWhenNothingConfirmedWasAdded(string date, string reason, bool isRetained)
    {
        var ct = TestContext.Current.CancellationToken;
        const string note = "Dentysta Oli, dopytać o termin kontroli";
        using var provider = new InventedProvider($$"""
            {
              "typeMatches": ["Zdrowie"], "isKeepsakePhoto": false, "title": "Dentysta Oli", "summary": null,
              "people": [], "dates": [], "amounts": [], "payments": [],
              "events": [
                { "label": "Dentysta Oli", "date": {{date}}, "time": null, "dateReason": {{reason}} },
                { "label": "Kontrola", "date": null, "time": null, "dateReason": "Nie ustalono terminu." }
              ]
            }
            """);
        using var app = CreateHost(provider);
        using var client = app.CreateClient();
        var home = WebUtility.HtmlDecode(HomeClient.WithoutIntakeTemplate(await HomeClient.SubmitAsync(client, note, null, ct)));
        Assert.Contains("Część danych jest niepewna", home, StringComparison.Ordinal);
        Assert.Equal(isRetained, home.Contains(note, StringComparison.Ordinal));
        Assert.Equal(isRetained, home.Contains("Treść notatki jest nadal w polu", StringComparison.Ordinal));
    }

    [Fact]
    public async Task UncertainValuesShowReasonsButNeverBecomeConfirmedCalendarOrPaymentData()
    {
        var ct = TestContext.Current.CancellationToken;
        var bytes = await File.ReadAllBytesAsync(HomeClient.FixturePath("image.png"), ct);
        using var provider = new InventedProvider("""
            {
              "typeMatches": ["Szkoła i przedszkole"], "isKeepsakePhoto": false, "title": "Wycieczka klasy 4b", "summary": null, "people": [],
              "dates": [{ "label": "Termin wyjazdu", "date": null, "time": null, "dateReason": "Widać tylko miesiąc." }],
              "amounts": [{ "label": "Koszt całkowity", "amount": null, "currency": null, "amountReason": "Nie widać kwoty całkowitej." }],
              "events": [
                { "label": "Zebranie", "date": "2026-01-28", "time": "17:30", "dateReason": null },
                { "label": "Wyjazd do Torunia", "date": "2026-03-16", "time": "09:00", "dateReason": "Pieczątka zasłania dzień." }
              ],
              "payments": [
                { "label": "Zaliczka", "date": "2026-01-30", "dateReason": null, "amount": 150, "currency": "PLN", "amountReason": null },
                { "label": "Dopłata", "date": "2026-02-27", "dateReason": null, "amount": 840, "currency": "PLN", "amountReason": "Pierwsza cyfra jest rozmazana." },
                { "label": "Ubezpieczenie", "date": "2026-02-06", "dateReason": "W dokumencie są dwa różne terminy.", "amount": 18, "currency": "PLN", "amountReason": null }
              ]
            }
            """);
        string detailPath;
        using (var app = CreateHost(provider))
        using (var client = app.CreateClient())
        {
            var home = WebUtility.HtmlDecode(HomeClient.WithoutIntakeTemplate(await HomeClient.UploadAsync(client, bytes, "trip.png", ct)));
            Assert.Contains("Wydarzenia: 1. Płatności: 1.", home, StringComparison.Ordinal);
            Assert.Contains("role=\"alert\"", home, StringComparison.Ordinal);
            Assert.DoesNotContain("Nie dodano wydarzenia", home, StringComparison.Ordinal);
            detailPath = DetailPath(home);
        }

        using var restarted = CreateHost();
        using var reader = restarted.CreateClient();
        var detail = await ReadPageAsync(reader, detailPath, ct);
        foreach (var phrase in new[]
        {
            "Niepewna data", "Pieczątka zasłania dzień.", "Nie dodano do kalendarza.", "Niepewna kwota", "Pierwsza cyfra jest rozmazana.",
            "W dokumencie są dwa różne terminy.", "Płatność niepotwierdzona.", "Nie ustalono", "Widać tylko miesiąc.", "Nie widać kwoty całkowitej.",
            "150,00\u00a0zł", "18,00\u00a0zł", "datetime=\"2026-02-27\"", "datetime=\"2026-01-30\"",
        })
        {
            Assert.Contains(phrase, detail, StringComparison.Ordinal);
        }
        Assert.DoesNotContain("2026-03-16", detail, StringComparison.Ordinal);
        Assert.DoesNotContain("2026-02-06", detail, StringComparison.Ordinal);
        Assert.DoesNotContain("840,00", detail, StringComparison.Ordinal);
        var calendar = await ReadPageAsync(reader, "/", ct);
        Assert.Contains("<h3>Zebranie</h3>", calendar, StringComparison.Ordinal);
        Assert.DoesNotContain("Wyjazd do Torunia", calendar, StringComparison.Ordinal);
    }

    [Fact]
    public async Task EventWithAnImpossibleDateIsUncertainWhileTheValidEventStaysInTheCalendar()
    {
        var ct = TestContext.Current.CancellationToken;
        using var provider = new InventedProvider(Reply("""
            "events": [
              { "label": "Przegląd kotła", "date": "2026-02-31", "time": "10:00", "dateReason": null },
              { "label": "Wizyta kominiarza", "date": "2026-01-19", "time": "09:00", "dateReason": null }
            ]
            """));
        using var app = CreateHost(provider);
        using var client = app.CreateClient();

        var (home, detail) = await SubmitUncertainAsync(client, ct);

        var calendar = await OpenEventAsync(client, home, ct);
        Assert.Contains("<h3>Wizyta kominiarza</h3>", MonthSection(calendar), StringComparison.Ordinal);
        Assert.DoesNotContain("Przegląd kotła", calendar, StringComparison.Ordinal);
        Assert.Contains("Dom i naprawy", detail, StringComparison.Ordinal);
        Assert.Contains("<h1 id=\"item-title\">Sprawy domowe</h1>", detail, StringComparison.Ordinal);
        AssertContainsAll(Row(detail, "Przegląd kotła"), "Nie ustalono", "Niepewna data", "Odczytano nieprawidłową datę.", "Nie dodano do kalendarza.");
        var valid = Row(detail, "Wizyta kominiarza");
        Assert.Contains("datetime=\"2026-01-19T09:00\"", valid, StringComparison.Ordinal);
        Assert.DoesNotContain("class=\"reason\"", valid, StringComparison.Ordinal);
    }

    [Fact]
    public async Task EventWithAnImpossibleTimeStaysInTheCalendarOnItsDateWithoutATime()
    {
        var ct = TestContext.Current.CancellationToken;
        using var provider = new InventedProvider(Reply("""
            "events": [{ "label": "Wizyta kominiarza", "date": "2026-01-19", "time": "25:00", "dateReason": null }]
            """));
        using var app = CreateHost(provider);
        using var client = app.CreateClient();

        var (home, detail) = await SubmitUncertainAsync(client, ct);

        var calendarRow = Row(MonthSection(await OpenEventAsync(client, home, ct)), "Wizyta kominiarza");
        AssertContainsAll(calendarRow, "datetime=\"2026-01-19\"", "bez podanej godziny");
        AssertContainsAll(Row(detail, "Wizyta kominiarza"), "datetime=\"2026-01-19\"", "Odczytano nieprawidłową godzinę.");
        AssertContainsNone(detail, "Niepewna data", "Nie dodano do kalendarza", "25:00");
    }

    [Fact]
    public async Task ARangeStatedInTheSourceIsSavedAsOneEventWithBothDates()
    {
        var ct = TestContext.Current.CancellationToken;
        using var provider = new InventedProvider(Reply("""
            "events": [{ "label": "Ferie w górach", "date": "2027-01-07", "time": null, "dateReason": null, "endDate": "2027-01-10", "endDateReason": null }]
            """));
        using var app = CreateHost(provider);
        using var client = app.CreateClient();

        var home = WebUtility.HtmlDecode(HomeClient.WithoutIntakeTemplate(await HomeClient.SubmitAsync(client, "Ferie w górach 7–10 stycznia 2027", null, ct)));

        Assert.DoesNotContain("Część danych jest niepewna", home, StringComparison.Ordinal);
        var saved = await ReadEventAsync(app, ct);
        Assert.Equal(new DateOnly(2027, 1, 7), saved.Date);
        Assert.Equal(new DateOnly(2027, 1, 10), saved.EndDate);
        Assert.Null(saved.DateReason);
        Assert.Equal(SourceStatus.Succeeded, await ReadStatusAsync(app, ct));
        var row = Row(await ReadPageAsync(client, DetailPath(home), ct), "Ferie w górach");
        Assert.Contains("7–10 stycznia 2027", row, StringComparison.Ordinal);
        Assert.DoesNotContain("class=\"reason\"", row, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData(", \"endDate\": null, \"endDateReason\": null")]
    [InlineData(", \"endDate\": \"  \", \"endDateReason\": \" \"")]
    [InlineData(", \"endDate\": \"2027-01-07\", \"endDateReason\": null")]
    public async Task AnEventWithoutALaterLastDayIsSavedWithoutOneAndWithoutAWarning(string end)
    {
        var ct = TestContext.Current.CancellationToken;
        using var provider = new InventedProvider(Reply($$"""
            "events": [{ "label": "Zebranie", "date": "2027-01-07", "time": "18:00", "dateReason": null{{end}} }]
            """));
        using var app = CreateHost(provider);
        using var client = app.CreateClient();

        var home = WebUtility.HtmlDecode(await HomeClient.SubmitAsync(client, "Zebranie 7 stycznia 2027 o 18:00", null, ct));

        var saved = await ReadEventAsync(app, ct);
        Assert.Equal(new DateOnly(2027, 1, 7), saved.Date);
        Assert.Null(saved.EndDate);
        Assert.Null(saved.DateReason);
        Assert.Equal(SourceStatus.Succeeded, await ReadStatusAsync(app, ct));
        AssertContainsNone(await ReadPageAsync(client, DetailPath(home), ct), "Ostatni dzień", "Część danych jest niepewna");
    }

    [Theory]
    [InlineData("\"2027-01-32\"", "null", "Ostatni dzień: odczytano nieprawidłową datę.")]
    [InlineData("20270112", "null", "Ostatni dzień: odczytano nieprawidłową datę.")]
    [InlineData("\"2027-01-07\"", "null", "Ostatni dzień: odczytana data jest wcześniejsza niż początek.")]
    [InlineData("null", "\"Pieczątka zasłania dzień.\"", "Ostatni dzień: Pieczątka zasłania dzień.")]
    [InlineData("\"2027-01-12\"", "\"Pieczątka\\nzasłania dzień.\"", "Ostatni dzień: Pieczątka zasłania dzień.")]
    public async Task AnUnusableLastDayIsExplainedAndLeavesEveryOtherFact(string endDate, string endDateReason, string reason)
    {
        var ct = TestContext.Current.CancellationToken;
        using var provider = new InventedProvider(Reply($$"""
            "people": ["Marta Testowa"],
            "dates": [{ "label": "Koniec zapisów", "date": "2027-01-04", "time": null, "dateReason": null }],
            "amounts": [{ "label": "Koszt całkowity", "amount": 840, "currency": "PLN", "amountReason": null }],
            "events": [
              { "label": "Zimowisko", "date": "2027-01-10", "time": "09:00", "dateReason": null, "endDate": {{endDate}}, "endDateReason": {{endDateReason}} },
              { "label": "Zebranie", "date": "2027-01-05", "time": null, "dateReason": null, "endDate": null, "endDateReason": null }
            ],
            "payments": [{ "label": "Zaliczka", "date": "2027-01-03", "dateReason": null, "amount": 150, "currency": "PLN", "amountReason": null }]
            """));
        using var app = CreateHost(provider);
        using var client = app.CreateClient();

        var (_, detail) = await SubmitUncertainAsync(client, ct);

        var saved = await ReadEventAsync(app, ct, "Zimowisko");
        Assert.Equal(new DateOnly(2027, 1, 10), saved.Date);
        Assert.Equal(new TimeOnly(9, 0), saved.Time);
        Assert.Null(saved.EndDate);
        Assert.Equal(SourceStatus.Uncertain, await ReadStatusAsync(app, ct));
        AssertContainsAll(detail, "Część danych jest niepewna", "Marta Testowa", "Koniec zapisów", "840,00\u00a0zł");
        var row = Row(detail, "Zimowisko");
        AssertContainsAll(row, "datetime=\"2027-01-10T09:00\"", $"<p class=\"reason\">{reason}</p>");
        AssertContainsNone(row, "Niepewna data", "Nie dodano do kalendarza");
        Assert.DoesNotContain("class=\"reason\"", Row(detail, "Zebranie"), StringComparison.Ordinal);
        Assert.Contains("150,00\u00a0zł", Row(detail, "Zaliczka"), StringComparison.Ordinal);
        var calendar = Row(MonthSection(await ReadPageAsync(client, "/?month=2027-01", ct)), "Zimowisko");
        Assert.Contains("datetime=\"2027-01-10T09:00\"", calendar, StringComparison.Ordinal);
        Assert.DoesNotContain("Niepewna data", calendar, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("\"2027-01-10\"", "null")]
    [InlineData("\"2027-01-32\"", "null")]
    [InlineData("null", "\"Nie widać końca.\"")]
    public async Task AnUnresolvedFirstDayExplainsTheEventWithoutALastDayOrItsWarning(string endDate, string endDateReason)
    {
        var ct = TestContext.Current.CancellationToken;
        using var provider = new InventedProvider(Reply($$"""
            "events": [{ "label": "Zimowisko", "date": null, "time": null, "dateReason": "Ostatni dzień: widać tylko koniec.", "endDate": {{endDate}}, "endDateReason": {{endDateReason}} }]
            """));
        using var app = CreateHost(provider);
        using var client = app.CreateClient();

        var (_, detail) = await SubmitUncertainAsync(client, ct);

        var saved = await ReadEventAsync(app, ct);
        Assert.Null(saved.Date);
        Assert.Null(saved.EndDate);
        var row = Row(detail, "Zimowisko");
        AssertContainsAll(row, "<p class=\"reason\">Ostatni dzień: widać tylko koniec.</p>", "Nie dodano do kalendarza.");
        Assert.Single(Regex.Matches(row, "class=\"reason\"", RegexOptions.None, TimeSpan.FromSeconds(1)));
        // The model's own wording never turns a first-day reason into a last-day warning.
        var edit = await ReadPageAsync(client, $"/items/{saved.SourceId:D}/edit", ct);
        Assert.DoesNotContain("Niepewny ostatni dzień", edit, StringComparison.Ordinal);
    }

    [Fact]
    public async Task EventsWithInvalidLabelsStayInTheCalendarUnderAPlaceholderName()
    {
        var ct = TestContext.Current.CancellationToken;
        using var provider = new InventedProvider(Reply($$"""
            "events": [
              { "label": "  ", "date": "2026-01-19", "time": null, "dateReason": null },
              { "label": "{{new string('x', 301)}}", "date": "2026-01-20", "time": null, "dateReason": null },
              { "label": "Wizyta\u0000lekarska", "date": "2026-01-21", "time": "08:00", "dateReason": null }
            ]
            """));
        using var app = CreateHost(provider);
        using var client = app.CreateClient();

        var (home, detail) = await SubmitUncertainAsync(client, ct);

        var calendar = Rows(MonthSection(await OpenEventAsync(client, home, ct)), "Wydarzenie bez nazwy");
        var saved = Rows(detail, "Wydarzenie bez nazwy");
        Assert.Equal(3, calendar.Length);
        Assert.Equal(3, saved.Length);
        string[] dates = ["2026-01-19", "2026-01-20", "2026-01-21T08:00"];
        for (var index = 0; index < dates.Length; index++)
        {
            Assert.Contains($"datetime=\"{dates[index]}\"", calendar[index], StringComparison.Ordinal);
            AssertContainsAll(saved[index], $"datetime=\"{dates[index]}\"", "Odczytano nieprawidłową nazwę.");
        }
        AssertContainsNone(detail, "Niepewna data", "Nie dodano do kalendarza");
    }

    [Fact]
    public async Task EveryReasonForOneEventStaysVisible()
    {
        var ct = TestContext.Current.CancellationToken;
        using var provider = new InventedProvider(Reply("""
            "events": [
              { "label": "", "date": "2026-02-31", "time": null, "dateReason": null },
              { "label": "", "date": null, "time": null, "dateReason": "Data jest zamazana." },
              { "label": "", "date": "2026-01-19", "time": "25:00", "dateReason": null }
            ]
            """));
        using var app = CreateHost(provider);
        using var client = app.CreateClient();

        var (_, detail) = await SubmitUncertainAsync(client, ct);

        var rows = Rows(detail, "Wydarzenie bez nazwy");
        Assert.Equal(3, rows.Length);
        foreach (var reasons in new[]
        {
            "Odczytano nieprawidłową nazwę. Odczytano nieprawidłową datę.",
            "Odczytano nieprawidłową nazwę. Data jest zamazana.",
        })
        {
            var row = Assert.Single(rows, row => row.Contains(reasons, StringComparison.Ordinal));
            AssertContainsAll(row, "Niepewna data", "Nie dodano do kalendarza.");
        }
        Assert.Single(rows, row => row.Contains("Odczytano nieprawidłową nazwę. Odczytano nieprawidłową godzinę.", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("150", "\"zł\"", "Odczytano nieprawidłową walutę.")]
    [InlineData("\"12,50 zł\"", "\"PLN\"", "Odczytano nieprawidłową kwotę.")]
    [InlineData("\"12,50\"", "\"PLN\"", "Odczytano nieprawidłową kwotę.")]
    [InlineData("\"1 200\"", "\"PLN\"", "Odczytano nieprawidłową kwotę.")]
    [InlineData("\"abc\"", "\"PLN\"", "Odczytano nieprawidłową kwotę.")]
    [InlineData("1e40", "\"PLN\"", "Odczytano nieprawidłową kwotę.")]
    [InlineData("\"abc\"", "\"zł\"", "Odczytano nieprawidłową kwotę. Odczytano nieprawidłową walutę.")]
    [InlineData("null", "\"zł\"", "Odczytano nieprawidłową walutę.")]
    [InlineData("null", "\"PLN\"", "Nie odczytano kwoty lub waluty.")]
    public async Task UnusableAmountOrCurrencyIsNeverRepairedAndKeepsTheLabelAndDate(string amount, string currency, string reason)
    {
        var ct = TestContext.Current.CancellationToken;
        using var provider = new InventedProvider(Reply($$"""
            "payments": [{ "label": "Składka", "date": "2026-01-20", "dateReason": null, "amount": {{amount}}, "currency": {{currency}}, "amountReason": null }],
            "amounts": [{ "label": "Koszt całkowity", "amount": {{amount}}, "currency": {{currency}}, "amountReason": null }]
            """));
        using var app = CreateHost(provider);
        using var client = app.CreateClient();

        var (_, detail) = await SubmitUncertainAsync(client, ct);

        var row = Row(detail, "Składka");
        AssertContainsAll(row, "datetime=\"2026-01-20\"", "Nie ustalono", "Niepewna kwota", $"<p class=\"reason\">{reason}</p>", "Płatność niepotwierdzona.");
        Assert.DoesNotContain("Niepewna data", row, StringComparison.Ordinal);
        AssertContainsAll(Section(detail, "amounts-label"), "Koszt całkowity", "Nie ustalono", "Niepewna kwota", $"<p class=\"reason\">{reason}</p>");
        AssertContainsNone(detail, "12,50", "250,00", "150,00");
        var payment = await ReadPaymentAsync(app, ct);
        Assert.Null(payment.Amount);
        Assert.Null(payment.Currency);
        Assert.Equal(new DateOnly(2026, 1, 20), payment.Date);
    }

    [Fact]
    public async Task AmountTextWrittenAsAPlainNumberIsConfirmed()
    {
        var ct = TestContext.Current.CancellationToken;
        using var provider = new InventedProvider(Reply("""
            "payments": [{ "label": "Składka", "date": "2026-01-20", "dateReason": null, "amount": "12.50", "currency": "PLN", "amountReason": null }]
            """));
        using var app = CreateHost(provider);
        using var client = app.CreateClient();

        var home = WebUtility.HtmlDecode(await HomeClient.SubmitAsync(client, "Wymyślona notatka", null, ct));

        Assert.Contains("Zapisano: Sprawy domowe", home, StringComparison.Ordinal);
        var row = Row(await ReadPageAsync(client, DetailPath(home), ct), "Składka");
        Assert.Contains("12,50\u00a0zł", row, StringComparison.Ordinal);
        Assert.DoesNotContain("class=\"reason\"", row, StringComparison.Ordinal);
        Assert.Equal(12.50m, (await ReadPaymentAsync(app, ct)).Amount);
    }

    [Fact]
    public async Task ReasonNextToAPresentValueDoesNotClaimTheValueIsMissing()
    {
        var ct = TestContext.Current.CancellationToken;
        using var provider = new InventedProvider(Reply("""
            "payments": [{ "label": "", "date": "2026-01-20", "dateReason": null, "amount": 150, "currency": "PLN", "amountReason": null }],
            "amounts": [{ "label": "", "amount": 840, "currency": "PLN", "amountReason": null }],
            "dates": [
              { "label": "", "date": "2026-01-21", "time": null, "dateReason": null },
              { "label": "Wystawienie", "date": "2026-01-22", "time": "25:00", "dateReason": null }
            ]
            """));
        using var app = CreateHost(provider);
        using var client = app.CreateClient();

        var (_, detail) = await SubmitUncertainAsync(client, ct);

        AssertContainsAll(Row(detail, "Płatność bez nazwy"), "datetime=\"2026-01-20\"", "150,00\u00a0zł", "Odczytano nieprawidłową nazwę.");
        AssertContainsAll(Section(detail, "amounts-label"), "Kwota bez nazwy", "840,00\u00a0zł", "Odczytano nieprawidłową nazwę.");
        AssertContainsAll(Section(detail, "dates-label"), "Data bez nazwy", "21 stycznia 2026", "Odczytano nieprawidłową nazwę.",
            "Wystawienie", "22 stycznia 2026", "Odczytano nieprawidłową godzinę.");
        AssertContainsNone(detail, "Niepewna data", "Niepewna kwota", "Płatność niepotwierdzona", "Nie ustalono");
    }

    [Fact]
    public async Task InvalidPersonNameShowsAReasonAndKeepsTheOtherPeople()
    {
        var ct = TestContext.Current.CancellationToken;
        using var provider = new InventedProvider(Reply("""
            "people": ["Marta Testowa", "Jan\u0000", "Tomasz Próbny"]
            """));
        using var app = CreateHost(provider);
        using var client = app.CreateClient();

        var (_, detail) = await SubmitUncertainAsync(client, ct);

        var people = Regex.Matches(Section(detail, "people-label"), "<li>.*?</li>", RegexOptions.Singleline, TimeSpan.FromSeconds(1))
            .Select(match => match.Value).ToArray();
        Assert.Equal(3, people.Length);
        Assert.Contains("Marta Testowa", people[0], StringComparison.Ordinal);
        AssertContainsAll(people[1], "Nieustalona osoba", "Odczytano nieprawidłowe imię lub nazwisko.");
        Assert.Contains("Tomasz Próbny", people[2], StringComparison.Ordinal);
        Assert.DoesNotContain("class=\"reason\"", people[0] + people[2], StringComparison.Ordinal);
    }

    [Fact]
    public async Task FactsSavedBeforePeopleHadReasonsStillOpen()
    {
        var ct = TestContext.Current.CancellationToken;
        var sourceId = Guid.NewGuid();
        using var app = CreateHost();
        using var client = app.CreateClient();
        await using (var connection = new NpgsqlConnection(_postgres.ConnectionString))
        {
            await connection.OpenAsync(ct);
            using var seed = new NpgsqlCommand("""
                INSERT INTO sources ("Id", "Note", "IntakeAt", "Status") VALUES (@id, 'Stara notatka', '2026-01-13 23:30:00+00', 'Succeeded');
                INSERT INTO item_facts ("SourceId", "Title", "OtherFactsJson") VALUES (@id, 'Stara polisa', '{
                  "People": ["Marta Testowa"],
                  "Dates": [{ "Label": "Wystawienie", "Date": "2026-01-12", "Time": null, "DateReason": null }],
                  "Amounts": [{ "Label": "Składka roczna", "Amount": 1284, "Currency": "PLN", "AmountReason": null }]
                }');
                """, connection);
            seed.Parameters.AddWithValue("id", sourceId);
            await seed.ExecuteNonQueryAsync(ct);
        }

        var detail = await ReadPageAsync(client, $"/items/{sourceId:D}", ct);

        var people = Section(detail, "people-label");
        Assert.Contains("Marta Testowa", people, StringComparison.Ordinal);
        Assert.DoesNotContain("class=\"reason\"", people, StringComparison.Ordinal);
        AssertContainsAll(Section(detail, "dates-label"), "Wystawienie", "12 stycznia 2026");
        AssertContainsAll(Section(detail, "amounts-label"), "Składka roczna", "1\u00a0284,00\u00a0zł");
    }

    [Fact]
    public async Task UpgradingTheInitialDatabaseKeepsTheOriginalAndExistingCalendarIdentity()
    {
        var ct = TestContext.Current.CancellationToken;
        var bytes = await File.ReadAllBytesAsync(HomeClient.FixturePath("image.png"), ct);
        var sourceId = Guid.NewGuid();
        var options = new DbContextOptionsBuilder<HouseholdDbContext>().UseNpgsql(_postgres.ConnectionString).Options;
        await using var oldDatabase = new HouseholdDbContext(options);
        await oldDatabase.GetService<IMigrator>().MigrateAsync("20261228064955_Initial", ct);
        await using (var connection = new NpgsqlConnection(_postgres.ConnectionString))
        {
            await connection.OpenAsync(ct);
            using var seed = new NpgsqlCommand("""
                INSERT INTO sources ("Id", "Bytes", "MediaType", "IntakeAt", "Status")
                VALUES (@id, @bytes, 'image/png', '2026-01-13 23:30:00+00', 'Succeeded');
                INSERT INTO events ("SourceId", "Title", "Date", "Time")
                VALUES (@id, 'Stary przegląd', '2026-01-17', '09:15');
                """, connection);
            seed.Parameters.AddWithValue("id", sourceId);
            seed.Parameters.AddWithValue("bytes", bytes);
            await seed.ExecuteNonQueryAsync(ct);
        }

        await AssertLegacyReadbackAsync();
        await oldDatabase.GetService<IMigrator>().MigrateAsync("20261228064955_Initial", ct);
        await AssertLegacyReadbackAsync();

        async Task AssertLegacyReadbackAsync()
        {
            using var upgraded = CreateHost();
            using var client = upgraded.CreateClient();
            var calendar = await ReadPageAsync(client, "/", ct);
            Assert.Contains("<h3>Stary przegląd</h3>", calendar, StringComparison.Ordinal);
            Assert.Contains("datetime=\"2026-01-17T09:15\"", calendar, StringComparison.Ordinal);
            Assert.Contains($"id=\"event-{sourceId:D}\"", calendar, StringComparison.Ordinal);
            var detailsPath = $"/items/{sourceId:D}";
            Assert.Contains($"href=\"{detailsPath}\">", calendar, StringComparison.Ordinal);
            var detail = await ReadPageAsync(client, detailsPath, ct);
            Assert.Equal(sourceId, HomeClient.SourceId(detail));
            Assert.Contains($"id=\"event-{sourceId:D}\"", detail, StringComparison.Ordinal);
            Assert.Contains("Stary przegląd", detail, StringComparison.Ordinal);
            using var original = await client.GetAsync(new Uri($"/sources/{sourceId:D}", UriKind.Relative), ct);
            original.EnsureSuccessStatusCode();
            Assert.Equal("image/png", original.Content.Headers.ContentType?.MediaType);
            Assert.Equal(bytes, await original.Content.ReadAsByteArrayAsync(ct));
        }
    }

    private IntakeHost CreateHost(InventedProvider? provider = null) => new(_postgres.ConnectionString, services =>
    {
        services.AddSingleton<TimeProvider>(new FixedClock());
        if (provider is not null)
        {
            services.AddHttpClient("OpenRouter").ConfigurePrimaryHttpMessageHandler(() => provider);
        }
    }, provider is null ? null : new Dictionary<string, string?>
    {
        ["OpenRouter:Model"] = "example/model",
        ["OpenRouter:Provider"] = "example-provider",
        ["OpenRouter:ApiKey"] = string.Join('-', "invented", "test", "credential"),
    });

    /// <summary>A complete reply whose lists are empty, except those given as JSON properties.</summary>
    private static string Reply(string lists)
    {
        string[] names = ["people", "dates", "amounts", "events", "payments"];
        var empty = names
            .Where(name => !lists.Contains($"\"{name}\":", StringComparison.Ordinal)).Select(name => $"\"{name}\": [], ");
        return $$"""
            { "typeMatches": ["Dom i naprawy"], "isKeepsakePhoto": false, "title": "Sprawy domowe", "summary": null, {{string.Concat(empty)}}{{lists}} }
            """;
    }

    /// <summary>Submits a note, checks the uncertain notice on Dodaj and returns it and the item page.</summary>
    private static async Task<(string Home, string Detail)> SubmitUncertainAsync(HttpClient client, CancellationToken ct)
    {
        var home = WebUtility.HtmlDecode(HomeClient.WithoutIntakeTemplate(await HomeClient.SubmitAsync(client, "Wymyślona notatka", null, ct)));
        Assert.Contains("Część danych jest niepewna", home, StringComparison.Ordinal);
        Assert.DoesNotContain("Nie udało się odczytać danych", home, StringComparison.Ordinal);
        return (home, await ReadPageAsync(client, DetailPath(home), ct));
    }

    private static async Task<Payment> ReadPaymentAsync(IntakeHost app, CancellationToken ct)
    {
        using var scope = app.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<HouseholdDbContext>().Payments.IgnoreQueryFilters().SingleAsync(ct);
    }

    private static async Task<CalendarEvent> ReadEventAsync(IntakeHost app, CancellationToken ct, string? title = null)
    {
        using var scope = app.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<HouseholdDbContext>().Events.IgnoreQueryFilters()
            .SingleAsync(row => title == null || row.Title == title, ct);
    }

    private static async Task<SourceStatus> ReadStatusAsync(IntakeHost app, CancellationToken ct)
    {
        using var scope = app.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<HouseholdDbContext>().Sources.IgnoreQueryFilters()
            .Select(row => row.Status).SingleAsync(ct);
    }

    private static string[] Rows(string html, string title) =>
        Regex.Matches(html, "<li class=\"row[^\"]*\".*?</li>", RegexOptions.Singleline, TimeSpan.FromSeconds(1))
            .Select(match => match.Value).Where(row => row.Contains($"<h3>{title}</h3>", StringComparison.Ordinal)).ToArray();

    private static string Row(string html, string title) => Assert.Single(Rows(html, title));

    private static string Section(string html, string labelId) => Assert.Single(Regex.Matches(html,
        $"<section[^>]*aria-labelledby=\"{labelId}\"[^>]*>(.*?)</section>", RegexOptions.Singleline, TimeSpan.FromSeconds(1))).Groups[1].Value;

    private static void AssertContainsAll(string html, params string[] phrases) =>
        Assert.All(phrases, phrase => Assert.Contains(phrase, html, StringComparison.Ordinal));

    private static void AssertContainsNone(string html, params string[] phrases) =>
        Assert.All(phrases, phrase => Assert.DoesNotContain(phrase, html, StringComparison.Ordinal));

    private static string DetailPath(string home)
    {
        var match = Regex.Match(home, "href=\"(/items/[0-9a-f-]{36})\">Zobacz odczytane dane", RegexOptions.None, TimeSpan.FromSeconds(1));
        Assert.True(match.Success, "Dodaj should link to the saved item's extracted facts.");
        return match.Groups[1].Value;
    }

    private static async Task<string> ReadPageAsync(HttpClient client, string path, CancellationToken ct) =>
        WebUtility.HtmlDecode(await client.GetStringAsync(new Uri(path, UriKind.Relative), ct));

    /// <summary>Follows the receipt to the saved event on Kalendarz.</summary>
    private static Task<string> OpenEventAsync(HttpClient client, string receipt, CancellationToken ct) => ReadPageAsync(client, HomeClient.EventLink(receipt), ct);

    private static string MonthSection(string home) => Section(home, "month-label");

    private static string[] RowIds(string detail, string kind, Guid sourceId) =>
        Regex.Matches(detail, $"id=\"{kind}-([0-9a-f-]{{36}})\" data-source=\"/sources/{sourceId:D}\"", RegexOptions.None, TimeSpan.FromSeconds(1))
            .Select(match => Guid.Parse(match.Groups[1].Value).ToString("D")).ToArray();

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Intake;
    }

    private sealed class InventedProvider(string content) : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(await (request.Content ?? throw new InvalidOperationException("Missing request body.")).ReadAsStringAsync(cancellationToken));
            return new(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(new { choices = new[] { new { finish_reason = "stop", message = new { content } } } })),
            };
        }
    }
}
