using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Household.Web.Data;
using Household.Web.Extraction;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Household.Tests;

public sealed class ItemListTests : IAsyncLifetime
{
    private readonly PostgresFixture _postgres = new();
    private static readonly DateTimeOffset Intake = new(2026, 1, 31, 23, 30, 0, TimeSpan.Zero);

    public ValueTask InitializeAsync() => _postgres.InitializeAsync();
    public ValueTask DisposeAsync() => _postgres.DisposeAsync();

    [Fact]
    public async Task HomeOpensEverySavedSourceOnceInIntakeOrder()
    {
        using var app = new IntakeHost(_postgres.ConnectionString);
        using var client = app.CreateClient();
        var file = await SaveAsync(app, Intake.AddDays(-2), title: "Polisa auta", type: "Ubezpieczenia");
        var note = await SaveAsync(app, Intake, SourceStatus.Uncertain, note: "Próba", title: "Wizyta");
        var failed = await SaveAsync(app, Intake.AddMinutes(-31), SourceStatus.InvalidOutput);

        var home = await ReadAsync(client, "/");
        Assert.Contains("href=\"/items\"", home, StringComparison.Ordinal);
        var page = WebUtility.HtmlDecode(await ReadAsync(client, "/items"));

        Assert.Equal([note, failed, file], ListedIds(page));
        foreach (var label in new[] { "Wizyta", "Polisa auta", "Bez tytułu", "Ubezpieczenia", "Bez typu", "Notatka", "Plik", "23:59", "0:30", "Luty", "Styczeń" })
        {
            Assert.Contains(label, page, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task FindsLiteralPhrasesInEachSearchableFieldIgnoringCase()
    {
        using var app = new IntakeHost(_postgres.ConnectionString);
        using var client = app.CreateClient();
        var title = await SaveAsync(app, Intake, title: "Mały żółw lądowy");
        var summary = await SaveAsync(app, Intake, summary: "Uwaga: źrebak czeka.");
        var person = await SaveAsync(app, Intake, person: "Zofia Łącka");
        var note = await SaveAsync(app, Intake, note: "Kupić świeże jabłka jutro.");

        foreach (var (phrase, expected) in new[] { ("  ŻÓŁW LĄDOWY  ", title), ("ŹREBAK", summary), ("ŁĄCKA", person), ("ŚWIEŻE JABŁKA", note) })
        {
            Assert.Equal(expected, Assert.Single(ListedIds(await ReadAsync(client, Query(phrase)))));
        }
        foreach (var nonmatch in new[] { "%", "_", "Amounts", "zolw", "lądowy żółw" })
        {
            Assert.Empty(ListedIds(await ReadAsync(client, Query(nonmatch))));
        }
    }

    [Fact]
    public async Task DisplaysMarkupInTheTitleAndSearchBoxAsLiteralText()
    {
        using var app = new IntakeHost(_postgres.ConnectionString);
        using var client = app.CreateClient();
        var id = await SaveAsync(app, Intake, title: "<b>x</b>");

        var page = await ReadAsync(client, Query("<b>x</b>"));

        Assert.Equal(id, Assert.Single(ListedIds(page)));
        Assert.DoesNotContain("<b>x</b>", page, StringComparison.Ordinal);
        Assert.Contains("value=\"&lt;b&gt;x&lt;/b&gt;\"", page, StringComparison.Ordinal);
        Assert.Contains("&gt;x&lt;/b&gt;</a>", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task OffersStoredTypesAndFiltersApprovedAndUntypedItems()
    {
        using var app = new IntakeHost(_postgres.ConnectionString);
        using var client = app.CreateClient();
        await SaveAsync(app, Intake, type: "Zdrowie");
        var approved = await SaveAsync(app, Intake, type: "Świat zwierząt");
        var unmatched = await SaveAsync(app, Intake, title: "Nowa sprawa");
        var rejected = await SaveAsync(app, Intake, title: "Trening", rejection: "Typ spoza listy");
        var failed = await SaveAsync(app, Intake, SourceStatus.InvalidOutput);

        var typed = WebUtility.HtmlDecode(await ReadAsync(client, Query("", "Świat zwierząt")));
        var options = Regex.Matches(ListFilter(typed), "<option[^>]*>([^<]*)</option>", RegexOptions.None, TimeSpan.FromSeconds(1));
        Assert.Equal(["Wszystkie typy", "Świat zwierząt", "Zdrowie", "Bez typu"], options.Select(option => option.Groups[1].Value));
        Assert.Equal(approved, Assert.Single(ListedIds(typed)));

        var untyped = WebUtility.HtmlDecode(await ReadAsync(client, Query("", "Bez typu")));
        Assert.Equal(new[] { unmatched, rejected, failed }.Order(), ListedIds(untyped).Order());
        Assert.Contains("Typ odrzucony", untyped, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ATypeWithNoItemsLeftStaysSelectedWithTheSearchText(bool otherItemsRemain)
    {
        using var app = new IntakeHost(_postgres.ConnectionString);
        using var client = app.CreateClient();
        if (otherItemsRemain)
        {
            await SaveAsync(app, Intake, title: "Polisa roweru", type: "Ubezpieczenia");
        }

        var page = WebUtility.HtmlDecode(await ReadAsync(client, Query("rower", "Zdrowie")));

        var selected = Assert.Single(Regex.Matches(ListFilter(page), "<option[^>]*selected[^>]*>([^<]*)</option>", RegexOptions.None, TimeSpan.FromSeconds(1)));
        Assert.Equal("Zdrowie", selected.Groups[1].Value);
        Assert.Matches("<input[^>]* name=\"q\" value=\"rower\"", page);
        Assert.Contains("Nic nie pasuje", page, StringComparison.Ordinal);
        Assert.Contains("Znaleziono: 0", page, StringComparison.Ordinal);
        Assert.Empty(ListedIds(page));
    }

    [Fact]
    public async Task CombinesSearchAndTypeAndClearsBothWhenFollowingClearLink()
    {
        using var app = new IntakeHost(_postgres.ConnectionString);
        using var client = app.CreateClient();
        var match = await SaveAsync(app, Intake.AddMinutes(3), title: "Wizyta Figi", type: "Zwierzęta domowe");
        var uncertain = await SaveAsync(app, Intake.AddMinutes(2), SourceStatus.Uncertain, title: "Podróż Figi", type: "Podróże");
        var other = await SaveAsync(app, Intake.AddMinutes(1), title: "Spotkanie", type: "Zwierzęta domowe");
        var failed = await SaveAsync(app, Intake, SourceStatus.InvalidOutput);

        foreach (var (query, type, ids) in new (string, string, Guid[])[]
        {
            ("figi", "", [match, uncertain]),
            ("", "Zwierzęta domowe", [match, other]),
            ("figi", "Zwierzęta domowe", [match]),
        })
        {
            var view = WebUtility.HtmlDecode(await ReadAsync(client, Query(query, type)));
            Assert.Equal(ids, ListedIds(view));
            Assert.Contains($"name=\"q\" value=\"{query}\"", view, StringComparison.Ordinal);
            Assert.Matches($"<option[^>]*selected[^>]*>{(type.Length == 0 ? "Wszystkie typy" : type)}</option>", view);
            Assert.Contains($"Znaleziono: {ids.Length}", view, StringComparison.Ordinal);
        }

        var filtered = WebUtility.HtmlDecode(await ReadAsync(client, Query("figi", "Zwierzęta domowe")));
        Assert.Equal(match, Assert.Single(ListedIds(filtered)));
        Assert.Contains("value=\"figi\"", filtered, StringComparison.Ordinal);
        Assert.Matches("<option[^>]*selected[^>]*>Zwierzęta domowe</option>", filtered);
        var clear = Assert.Single(Regex.Matches(filtered, "href=\"([^\"]+)\"[^>]*>(?:<span>)?Wyczyść(?:</span>)?</a>", RegexOptions.None, TimeSpan.FromSeconds(1)));
        Assert.Equal("/items", clear.Groups[1].Value);

        var cleared = WebUtility.HtmlDecode(await ReadAsync(client, clear.Groups[1].Value));
        Assert.Equal([match, uncertain, other, failed], ListedIds(cleared));
        Assert.Contains("Wszystkie zapisane: 4", cleared, StringComparison.Ordinal);
        Assert.Contains("name=\"q\" value=\"\"", cleared, StringComparison.Ordinal);
        Assert.Matches("<option[^>]*selected[^>]*>Wszystkie typy</option>", cleared);
    }

    [Fact]
    public async Task DistinguishesAnEmptyArchiveFromFiltersWithNoMatches()
    {
        using var app = new IntakeHost(_postgres.ConnectionString);
        using var client = app.CreateClient();
        var empty = WebUtility.HtmlDecode(await ReadAsync(client, "/items"));
        Assert.Contains("Nic jeszcze nie zapisano", empty, StringComparison.Ordinal);
        Assert.Contains("href=\"/add\"", empty, StringComparison.Ordinal);
        Assert.DoesNotContain("name=\"q\"", empty, StringComparison.Ordinal);

        await SaveAsync(app, Intake, title: "Polisa auta", type: "Ubezpieczenia");
        var noMatch = WebUtility.HtmlDecode(await ReadAsync(client, Query("rower", "Ubezpieczenia")));
        Assert.Empty(ListedIds(noMatch));
        Assert.Contains("Nic nie pasuje", noMatch, StringComparison.Ordinal);
        Assert.Contains("Szukany tekst: „rower”. Typ: Ubezpieczenia.", noMatch, StringComparison.Ordinal);
        Assert.Matches("href=\"/items\"[^>]*>(?:<span>)?Wyczyść i pokaż wszystkie", noMatch);
        Assert.Contains("Znaleziono: 0", noMatch, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RowsExplainUncertainFailedAndUnfinishedReadingInPolish()
    {
        using var app = new IntakeHost(_postgres.ConnectionString);
        using var client = app.CreateClient();
        var uncertain = await SaveAsync(app, Intake, SourceStatus.Uncertain, title: "Wizyta");
        var uncertainWithoutFacts = await SaveAsync(app, Intake, SourceStatus.Uncertain, note: "Niejasny termin");
        var failed = new List<Guid>();
        foreach (var status in new[]
        {
            SourceStatus.MissingKey, SourceStatus.NoEligibleRoute, SourceStatus.InvalidOutput, SourceStatus.OpenRouterUnauthorized,
            SourceStatus.OpenRouterInsufficientCredit, SourceStatus.OpenRouterRateLimited, SourceStatus.OpenRouterTimeout,
            SourceStatus.OpenRouterConnectionFailed,
        })
        {
            failed.Add(await SaveAsync(app, Intake, status));
            failed.Add(await SaveAsync(app, Intake, status, media: "application/pdf"));
            failed.Add(await SaveAsync(app, Intake, status, note: "Próba notatki"));
        }
        var pending = await SaveAsync(app, Intake, SourceStatus.Pending);

        var page = WebUtility.HtmlDecode(await ReadAsync(client, "/items"));

        foreach (var (id, expected) in new[]
        {
            (uncertain, "Część danych jest niepewna"), (uncertainWithoutFacts, "Nie ma pewności co do wydarzenia"),
            (pending, "Odczyt nie został dokończony"),
        }.Concat(failed.Select(id => (id, "Nie udało się odczytać danych"))))
        {
            var row = Regex.Match(page, $"<h3><a href=\"/items/{id:D}\"[\\s\\S]*?(?=</li>)", RegexOptions.None, TimeSpan.FromSeconds(1));
            Assert.Contains(expected, row.Value, StringComparison.Ordinal);
            var detail = WebUtility.HtmlDecode(await ReadAsync(client, $"/items/{id:D}"));
            Assert.Contains(expected, detail, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task OpensFailedFilesAndNotesFromTheListAndPreservesBothOriginals()
    {
        var ct = TestContext.Current.CancellationToken;
        using var app = new IntakeHost(_postgres.ConnectionString,
            services => services.AddSingleton<IEventExtractor>(new FixedExtractor(new(SourceStatus.InvalidOutput))));
        using var client = app.CreateClient();
        var bytes = await File.ReadAllBytesAsync(HomeClient.FixturePath("image.png"), ct);
        const string text = "Invented note with <em>literal markup</em>.";
        var fileHome = await HomeClient.UploadAsync(client, bytes, "invented.png", ct);
        var noteHome = await HomeClient.SubmitAsync(client, text, null, ct);
        var fileId = HomeClient.ItemId(fileHome);
        var noteOriginal = LinkTo(noteHome, "Pokaż zapisaną notatkę");
        var noteId = Guid.Parse(noteOriginal.Split('/')[^1]);
        var list = await ReadAsync(client, "/items");
        Assert.Equal(new[] { fileId, noteId }.Order(), ListedIds(list).Order());

        foreach (var id in ListedIds(list))
        {
            var detail = WebUtility.HtmlDecode(await ReadAsync(client, $"/items/{id:D}"));
            Assert.Contains("Nie udało się odczytać danych", detail, StringComparison.Ordinal);
            Assert.DoesNotContain("Żaden z dostępnych typów", detail, StringComparison.Ordinal);
            Assert.DoesNotContain("Nie znaleziono", detail, StringComparison.Ordinal);
            Assert.DoesNotContain("Odczytane dane", detail, StringComparison.Ordinal);
            var original = LinkTo(detail, "Pokaż źródło");
            if (id == noteId)
            {
                Assert.Equal(noteOriginal, original);
                var note = await ReadAsync(client, original);
                Assert.Contains(text, WebUtility.HtmlDecode(note), StringComparison.Ordinal);
                Assert.DoesNotContain("<em>literal markup</em>", note, StringComparison.Ordinal);
            }
            else
            {
                using var response = await client.GetAsync(new Uri(original, UriKind.Relative), ct);
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                Assert.Equal("image/png", response.Content.Headers.ContentType?.MediaType);
                Assert.Equal(bytes, await response.Content.ReadAsByteArrayAsync(ct));
            }
        }
    }

    [Fact]
    public async Task DetailFromTheFilteredListKeepsExtractedFactsAndTheOriginal()
    {
        var ct = TestContext.Current.CancellationToken;
        var facts = new ExtractedItem("Zdrowie", null, "Wizyta kontrolna", "Zabrać wyniki", ["Ola Próbna"], [], [], [], []);
        using var app = new IntakeHost(_postgres.ConnectionString,
            services => services.AddSingleton<IEventExtractor>(new FixedExtractor(new(SourceStatus.Succeeded, facts))));
        using var client = app.CreateClient();
        var bytes = await File.ReadAllBytesAsync(HomeClient.FixturePath("image.png"), ct);
        var home = await HomeClient.UploadAsync(client, bytes, "invented.png", ct);
        var list = await ReadAsync(client, Query("Wizyta", "Zdrowie"));
        var id = Assert.Single(ListedIds(list));
        Assert.Equal($"/items/{id:D}", LinkTo(home, "Zobacz odczytane dane"));

        var detail = WebUtility.HtmlDecode(await ReadAsync(client, $"/items/{id:D}"));
        Assert.Contains("Ola Próbna", detail, StringComparison.Ordinal);
        Assert.Contains("Zabrać wyniki", detail, StringComparison.Ordinal);
        var original = LinkTo(detail, "Pokaż źródło");
        Assert.Equal(bytes, await client.GetByteArrayAsync(new Uri(original, UriKind.Relative), ct));
    }

    [Fact]
    public async Task OlderSuccessfulSourceWithoutFactsStillShowsItsEventAndOriginalLink()
    {
        using var app = new IntakeHost(_postgres.ConnectionString);
        using var client = app.CreateClient();
        var id = await SaveAsync(app, Intake);
        using (var scope = app.Services.CreateScope())
        {
            var database = scope.ServiceProvider.GetRequiredService<HouseholdDbContext>();
            database.Events.Add(new CalendarEvent(Guid.NewGuid(), id, "Dawna wizyta", new DateOnly(2026, 2, 1), null, null));
            await database.SaveChangesAsync(TestContext.Current.CancellationToken);
        }
        var page = await ReadAsync(client, Query("", "Bez typu"));
        Assert.Equal(id, Assert.Single(ListedIds(page)));

        var detail = WebUtility.HtmlDecode(await ReadAsync(client, $"/items/{id:D}"));
        Assert.Contains("Dawna wizyta", detail, StringComparison.Ordinal);
        Assert.DoesNotContain("class=\"notice problem\"", detail, StringComparison.Ordinal);
        Assert.DoesNotContain("Żaden z dostępnych typów", detail, StringComparison.Ordinal);
        Assert.Equal($"/sources/{id:D}", LinkTo(detail, "Pokaż źródło"));
    }

    [Fact]
    public async Task UnknownItemAddressReturnsNotFound()
    {
        using var app = new IntakeHost(_postgres.ConnectionString);
        using var client = app.CreateClient();
        using var response = await client.GetAsync(new Uri($"/items/{Guid.NewGuid():D}", UriKind.Relative), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    private static string LinkTo(string html, string label) => Assert.Single(Regex.Matches(WebUtility.HtmlDecode(html),
        $"<a[^>]*href=\"([^\"]+)\"[^>]*>{Regex.Escape(label)}</a>", RegexOptions.None, TimeSpan.FromSeconds(1))).Groups[1].Value;

    private sealed class FixedExtractor(ExtractionResult result) : IEventExtractor
    {
        public Task<ExtractionResult> ExtractAsync(byte[] bytes, string mediaType, DateOnly intakeDay, TypeCatalog catalog, CancellationToken cancellationToken) =>
            Task.FromResult(result);
    }

    private static string Query(string text, string type = "") => $"/items?q={Uri.EscapeDataString(text)}&type={Uri.EscapeDataString(type)}";

    private static async Task<Guid> SaveAsync(IntakeHost app, DateTimeOffset intake, SourceStatus status = SourceStatus.Succeeded,
        string? note = null, string? title = null, string? summary = null, string? person = null, string? type = null,
        string? rejection = null, string media = "image/png")
    {
        using var scope = app.Services.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<HouseholdDbContext>();
        var source = new StoredSource
        {
            Id = Guid.NewGuid(),
            IntakeAt = intake,
            Note = note,
            MediaType = note is null ? media : null,
            Bytes = note is null ? [1] : null,
        };
        database.Sources.Add(source);
        database.Entry(source).Property(row => row.Status).CurrentValue = status;
        if (title is not null || summary is not null || person is not null || type is not null || rejection is not null)
        {
            database.Items.Add(new ItemFacts(source.Id, type, rejection, title, summary,
                JsonSerializer.Serialize(new OtherFacts(person is null ? [] : [person], [], []))));
        }
        await database.SaveChangesAsync(TestContext.Current.CancellationToken);
        return source.Id;
    }

    private static Task<string> ReadAsync(HttpClient client, string path) =>
        client.GetStringAsync(new Uri(path, UriKind.Relative), TestContext.Current.CancellationToken);

    /// <summary>The type filter of the list; a waiting item has a picker of its own.</summary>
    private static string ListFilter(string html) => Regex.Match(html, "<select id=\"type\".*?</select>", RegexOptions.Singleline, TimeSpan.FromSeconds(1)).Value;

    private static Guid[] ListedIds(string html) => Regex.Matches(html, "<h3><a href=\"/items/([0-9a-f-]{36})\"", RegexOptions.None, TimeSpan.FromSeconds(1))
        .Select(match => Guid.Parse(match.Groups[1].Value)).ToArray();
}
