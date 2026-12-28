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
            Assert.Equal(2, Regex.Count(MonthSection(home), "<span class=\"new\">Nowe</span>", RegexOptions.None, TimeSpan.FromSeconds(1)));
            detailPath = DetailPath(home);
            sourceId = HomeClient.SourceId(home);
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
        Assert.Equal(2, Regex.Count(month, $"href=\"/sources/{sourceId:D}\"", RegexOptions.None, TimeSpan.FromSeconds(1)));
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
        Assert.Contains("Today in Warsaw is Wednesday 2026-01-14.", prompt, StringComparison.Ordinal);
        Assert.Contains("Friday 2026-01-16", prompt, StringComparison.Ordinal);
        Assert.Equal($"data:image/png;base64,{Convert.ToBase64String(bytes)}",
            messages[1].GetProperty("content")[0].GetProperty("image_url").GetProperty("url").GetString());

        var detail = await ReadPageAsync(client, DetailPath(home), ct);
        Assert.Contains("Zdrowie", detail, StringComparison.Ordinal);
        Assert.DoesNotContain("Zdjęcia i pamiątki", detail, StringComparison.Ordinal);
        Assert.Contains("Zabrać skierowanie.", detail, StringComparison.Ordinal);
        Assert.Contains("Nie znaleziono płatności.", detail, StringComparison.Ordinal);
        Assert.Contains("datetime=\"2026-01-16T17:00\">piątek, 16 stycznia <span>17:00</span>", home, StringComparison.Ordinal);
        Assert.Equal(HomeClient.SourceId(home), HomeClient.SourceId(detail));
    }

    [Theory]
    [InlineData("[\"Sport i rekreacja <em>\"]", "Model podał typ „Sport i rekreacja <em>”, którego nie ma na liście.")]
    [InlineData("[\"Zdrowie\", \"Podróże\"]", "Model podał więcej niż jeden typ (2): „Zdrowie”, „Podróże”.")]
    [InlineData("null", "Model nie podał listy dopasowań typu.")]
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
        Assert.DoesNotContain("<em>", rawDetail, StringComparison.Ordinal);
        Assert.DoesNotContain("class=\"type\"", detail, StringComparison.Ordinal);
        Assert.DoesNotContain("Bez typu", detail, StringComparison.Ordinal);
        Assert.Contains("Pierwsze wejście", home, StringComparison.Ordinal);
        Assert.Contains("Pierwsze wejście", detail, StringComparison.Ordinal);
        Assert.Equal(HomeClient.SourceId(home), HomeClient.SourceId(detail));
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
        Assert.Contains("Pierwsze zajęcia", home, StringComparison.Ordinal);
        Assert.Contains("Wpłata za kurs", detail, StringComparison.Ordinal);
        Assert.Contains("240,00\u00a0zł", detail, StringComparison.Ordinal);
        var id = HomeClient.SourceId(home);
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
            Assert.Equal(sourceId, HomeClient.SourceId(calendar));
            Assert.DoesNotContain("Szczegóły", calendar, StringComparison.Ordinal);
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

    private static string DetailPath(string home)
    {
        var match = Regex.Match(home, "href=\"(/items/[0-9a-f-]{36})\">Zobacz odczytane dane", RegexOptions.None, TimeSpan.FromSeconds(1));
        Assert.True(match.Success, "Home should link to the saved item's extracted facts.");
        return match.Groups[1].Value;
    }

    private static async Task<string> ReadPageAsync(HttpClient client, string path, CancellationToken ct) =>
        WebUtility.HtmlDecode(await client.GetStringAsync(new Uri(path, UriKind.Relative), ct));

    private static string MonthSection(string home) => Assert.Single(Regex.Matches(home,
        "<section[^>]*aria-labelledby=\"month-label\"[^>]*>(.*?)</section>", RegexOptions.Singleline, TimeSpan.FromSeconds(1))).Groups[1].Value;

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
