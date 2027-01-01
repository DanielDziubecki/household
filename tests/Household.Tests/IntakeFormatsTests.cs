using System.Net;
using System.Text.RegularExpressions;
using Household.Web.Data;
using Household.Web.Extraction;
using Microsoft.Extensions.DependencyInjection;
using SkiaSharp;
using Xunit;

namespace Household.Tests;

public sealed class IntakeFormatsTests : IAsyncLifetime
{
    private const string Note = "  Przegląd roweru: 14 lutego 2027, 17:00\nZabrać <b>kartę</b> i https://example.test.  ";
    private const string FileFailure = "Plik jest zapisany, ale nie został odczytany. Możesz dodać go ponownie później albo otworzyć zapisaną pozycję, wybrać „Popraw dane” i dodać wydarzenie ręcznie.";
    private const string NoteFailure = "Notatka jest zapisana, ale nie została odczytana. Jej treść jest nadal w polu: możesz dodać ją ponownie później albo otworzyć zapisaną pozycję, wybrać „Popraw dane” i dodać wydarzenie ręcznie.";
    private readonly PostgresFixture _postgres = new();

    public ValueTask InitializeAsync() => _postgres.InitializeAsync();
    public ValueTask DisposeAsync() => _postgres.DisposeAsync();

    [Fact]
    public async Task DodajWithoutASubmissionShowsNoNoticeOutsideTheHiddenTemplate()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var host = CreateHost(SourceStatus.Succeeded);
        using var client = host.CreateClient();
        var home = await client.GetStringAsync(new Uri(HomeClient.AddPath, UriKind.Relative), ct);
        Assert.Contains("<template id=\"mixed-intake-problem\">", home, StringComparison.Ordinal);
        Assert.Contains("<template id=\"oversized-intake-problem\">", home, StringComparison.Ordinal);
        Assert.Contains("<template id=\"unconfirmed-intake-problem\">", home, StringComparison.Ordinal);

        Assert.DoesNotContain("class=\"privacy\"", home, StringComparison.Ordinal);
        foreach (var technical in new[] { "OpenRouter", "dostawc", "w bazie" })
        {
            Assert.DoesNotContain(technical, WebUtility.HtmlDecode(home), StringComparison.Ordinal);
        }

        var visible = WebUtility.HtmlDecode(HomeClient.WithoutIntakeTemplate(home));
        Assert.DoesNotContain("role=\"alert\"", visible, StringComparison.Ordinal);
        Assert.DoesNotContain("Nie dodano wydarzenia.", visible, StringComparison.Ordinal);
        Assert.DoesNotContain("Wybierz plik albo notatkę", visible, StringComparison.Ordinal);
        Assert.Contains("id=\"intake\"", visible, StringComparison.Ordinal);
        Assert.Contains("<textarea", visible, StringComparison.Ordinal);
        Assert.EndsWith("</html>", visible.TrimEnd(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("/", "Kalendarz")]
    [InlineData("/add", "Dodaj")]
    [InlineData("/ask", "Zapytaj")]
    [InlineData("/items", "Dokumenty")]
    public async Task EveryPageLinksToDodajAndZapytajAndMarksWhereTheMemberIs(string path, string current)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var host = CreateHost(SourceStatus.Succeeded);
        using var client = host.CreateClient();

        var page = WebUtility.HtmlDecode(await client.GetStringAsync(new Uri(path, UriKind.Relative), ct));

        var nav = Regex.Match(page, "<nav class=\"app-nav\".*?</nav>", RegexOptions.Singleline, TimeSpan.FromSeconds(1)).Value;
        var links = Regex.Matches(nav, "<a href=\"([^\"]+)\"( aria-current=\"page\")?>.*?</span>([^<]+)</a>", RegexOptions.Singleline, TimeSpan.FromSeconds(1));
        Assert.Equal(["/", "/payments", "/add", "/items", "/ask"], links.Select(link => link.Groups[1].Value));
        Assert.Equal(current, Assert.Single(links, link => link.Groups[2].Success).Groups[3].Value);
        Assert.Equal(path == "/add", page.Contains("id=\"intake\"", StringComparison.Ordinal));
        Assert.Equal(path == "/ask", page.Contains("id=\"ask\"", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SubmittingANoteShowsAnEventLinkedToTheOriginalLiteralNote()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var host = CreateHost(SourceStatus.Succeeded);
        using var client = host.CreateClient();
        var home = await HomeClient.SubmitAsync(client, Note, null, ct);
        Assert.Contains("Zapisano: Wymyślony termin", WebUtility.HtmlDecode(home), StringComparison.Ordinal);
        Assert.DoesNotContain("Przegląd roweru:", WebUtility.HtmlDecode(home), StringComparison.Ordinal);

        var calendar = await client.GetStringAsync(new Uri("/?month=2027-02&day=2027-02-01", UriKind.Relative), ct);
        Assert.Contains("<h3>Wymyślony termin</h3>", WebUtility.HtmlDecode(calendar), StringComparison.Ordinal);
        var link = Assert.Single(Regex.Matches(await HomeClient.DocumentsAsync(client, ct), "href=\"(/notes/[^\"]+)\"", RegexOptions.None, TimeSpan.FromSeconds(1))
            .Select(match => match.Groups[1].Value).Distinct());
        var source = await client.GetStringAsync(new Uri(link, UriKind.Relative), ct);
        var body = Regex.Match(source, "<p class=\"note-text\">([^<]*)</p>", RegexOptions.None, TimeSpan.FromSeconds(1));
        Assert.True(body.Success, "Expected the note card to contain text and no child markup.");
        Assert.Equal(Note, WebUtility.HtmlDecode(body.Groups[1].Value));
        Assert.Contains("<section class=\"card\" aria-labelledby=\"note-label\">", source, StringComparison.Ordinal);
        Assert.Contains("<h2 class=\"label\" id=\"note-label\">Treść notatki</h2>", source, StringComparison.Ordinal);
        Assert.DoesNotContain("<b>", source, StringComparison.Ordinal);
        Assert.DoesNotContain("href=\"https://example.test", source, StringComparison.Ordinal);
        Assert.DoesNotContain("Wymyślony termin", WebUtility.HtmlDecode(source), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("event-document.pdf", "application/pdf", null)]
    [InlineData("event-photo.jpg", "image/jpeg", null)]
    [InlineData("event-screenshot.png", "image/png", null)]
    [InlineData("event-screenshot.jpg", "image/jpeg", " \t ")]
    public async Task SubmittingAFileShowsAnEventLinkedToTheOriginalBytes(string fixture, string mediaType, string? note)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var host = CreateHost(SourceStatus.Succeeded);
        using var client = host.CreateClient();
        var bytes = await File.ReadAllBytesAsync(HomeClient.FixturePath(fixture), ct);
        var home = await HomeClient.SubmitAsync(client, note, (bytes, fixture), ct);
        Assert.Contains("Zapisano: Wymyślony termin", WebUtility.HtmlDecode(home), StringComparison.Ordinal);
        var calendar = await client.GetStringAsync(new Uri("/?month=2027-02&day=2027-02-01", UriKind.Relative), ct);
        Assert.Contains("<h3>Wymyślony termin</h3>", WebUtility.HtmlDecode(calendar), StringComparison.Ordinal);
        var link = HomeClient.ItemId(home);
        Assert.Contains($"href=\"/items/{link:D}\"", calendar, StringComparison.Ordinal);
        using var original = await client.GetAsync(new Uri($"/sources/{link:D}", UriKind.Relative), ct);
        original.EnsureSuccessStatusCode();
        Assert.Equal(mediaType, original.Content.Headers.ContentType?.MediaType);
        Assert.Equal(bytes, await original.Content.ReadAsByteArrayAsync(ct));
    }

    [Theory]
    [InlineData("unsupported.heic", null, "ma nieobsługiwany format")]
    [InlineData("protected.pdf", null, "zabezpieczony hasłem")]
    [InlineData(null, " \t \n", "Nie ma czego dodać")]
    [InlineData("image.png", Note, "Wybierz plik albo notatkę")]
    public async Task InvalidSubmissionExplainsWhyWithoutAddingAnEvent(string? fixture, string? note, string explanation)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var host = CreateHost(SourceStatus.Succeeded);
        using var client = host.CreateClient();
        var upload = fixture is null ? ((byte[], string)?)null : (await File.ReadAllBytesAsync(HomeClient.FixturePath(fixture), ct), fixture);
        var home = await HomeClient.SubmitAsync(client, note, upload, ct);
        var visible = WebUtility.HtmlDecode(HomeClient.WithoutIntakeTemplate(home));
        Assert.Contains("role=\"alert\"", visible, StringComparison.Ordinal);
        Assert.Contains(explanation, visible, StringComparison.Ordinal);
        Assert.Contains("Nie dodano wydarzenia.", visible, StringComparison.Ordinal);
        Assert.DoesNotContain("Pokaż zapisany", WebUtility.HtmlDecode(home), StringComparison.Ordinal);
        Assert.DoesNotContain("Otwórz zapisaną pozycję", WebUtility.HtmlDecode(home), StringComparison.Ordinal);
        if (note == Note)
        {
            AssertNoteRetained(home);
        }
        await AssertEmptyCalendarAsync(client, ct);
    }

    [Fact]
    public async Task KeylessPdfReviewShowsTheSharedFailureWithoutAddingAnEvent()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var host = BrowserReviewHost.Create(_postgres.ConnectionString, SourceStatus.NoEligibleRoute);
        using var client = host.CreateClient();
        var bytes = await File.ReadAllBytesAsync(HomeClient.FixturePath("event-document.pdf"), ct);
        var home = await HomeClient.UploadAsync(client, bytes, "event-document.pdf", ct);
        var visible = WebUtility.HtmlDecode(HomeClient.WithoutIntakeTemplate(home));
        Assert.Contains("role=\"alert\"", visible, StringComparison.Ordinal);
        Assert.Contains("Nie udało się odczytać danych", visible, StringComparison.Ordinal);
        Assert.Contains(FileFailure, visible, StringComparison.Ordinal);
        Assert.Contains("Pokaż zapisany plik", WebUtility.HtmlDecode(home), StringComparison.Ordinal);
        await AssertEmptyCalendarAsync(client, ct);
    }

    [Theory]
    [InlineData("event-document.pdf")]
    [InlineData("event-photo.jpg")]
    [InlineData("event-screenshot.png")]
    [InlineData("event-screenshot.jpg")]
    [InlineData("image.webp")]
    [InlineData(null)]
    public async Task RejectedExtractionKeepsTheSourceButDoesNotAddAnEvent(string? fixture)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var host = CreateHost(SourceStatus.InvalidOutput);
        using var client = host.CreateClient();
        var home = fixture is null
            ? await HomeClient.SubmitAsync(client, Note, null, ct)
            : await HomeClient.UploadAsync(client, await File.ReadAllBytesAsync(HomeClient.FixturePath(fixture), ct), fixture, ct);
        var page = WebUtility.HtmlDecode(home);
        var visible = WebUtility.HtmlDecode(HomeClient.WithoutIntakeTemplate(home));
        Assert.Contains("role=\"alert\"", visible, StringComparison.Ordinal);
        Assert.Contains("Nie udało się odczytać danych", visible, StringComparison.Ordinal);
        Assert.Contains(fixture is null ? NoteFailure : FileFailure, visible, StringComparison.Ordinal);
        Assert.Matches("<a href=\"/items/[0-9a-f-]{36}\">Otwórz zapisaną pozycję</a>", visible);
        Assert.Contains(fixture is null ? "Pokaż zapisaną notatkę" : "Pokaż zapisany plik", page, StringComparison.Ordinal);
        if (fixture is null)
        {
            Assert.Contains("href=\"/notes/", page, StringComparison.Ordinal);
            AssertNoteRetained(home);
        }
        await AssertEmptyCalendarAsync(client, ct);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MultipartIntakeRejectsInvalidTokensAndInputsBeforeSavingOrReading(bool enhanced)
    {
        var ct = TestContext.Current.CancellationToken;
        var extractor = new InventedExtractor(SourceStatus.Succeeded);
        await using var host = new IntakeHost(_postgres.ConnectionString, services => services.AddSingleton<IEventExtractor>(extractor),
            new Dictionary<string, string?> { ["LinkIntake:Enabled"] = "false" });
        using var client = host.CreateClient();
        var home = await client.GetStringAsync(new Uri(HomeClient.AddPath, UriKind.Relative), ct);
        foreach (var omit in new[] { true, false })
        {
            using var request = HomeClient.IntakeRequest(home, Note, null, enhanced, token: "invalid", omitToken: omit);
            using var response = await client.SendAsync(request, ct);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }

        var image = await File.ReadAllBytesAsync(HomeClient.FixturePath("image.png"), ct);
        var damaged = await File.ReadAllBytesAsync(HomeClient.FixturePath("damaged.pdf"), ct);
        var unsupported = await File.ReadAllBytesAsync(HomeClient.FixturePath("unsupported.heic"), ct);
        var wide = OverPixelLimitPng();
        Assert.InRange(wide.Length, 1, 10 * 1024 * 1024);
        (string? Note, (byte[], string)? File, string Reason)[] cases =
        [
            (Note, (image, "image.png"), "Wybierz plik albo notatkę"),
            ("   ", null, "Nie ma czego dodać"),
            (null, ([], "empty.pdf"), "Nie można odczytać pliku"),
            (null, (new byte[10 * 1024 * 1024 + 1], "oversized.pdf"), "Plik przekracza 10 MiB."),
            (null, (unsupported, "image.heic"), "ma nieobsługiwany format"),
            (null, (damaged, "damaged.pdf"), "jest uszkodzony"),
            (null, (wide, "wide.png"), "Zdjęcie przekracza 20 megapikseli."),
        ];
        foreach (var (note, file, reason) in cases)
        {
            using var request = HomeClient.IntakeRequest(home, note, file, enhanced);
            using var response = await client.SendAsync(request, ct);
            response.EnsureSuccessStatusCode();
            var html = await response.Content.ReadAsStringAsync(ct);
            Assert.Equal(enhanced, html.TrimStart().StartsWith("<div id=\"intake-feedback\"", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(reason, WebUtility.HtmlDecode(enhanced ? html : HomeClient.WithoutIntakeTemplate(html)), StringComparison.Ordinal);
            Assert.DoesNotContain("Otwórz zapisaną pozycję", WebUtility.HtmlDecode(html), StringComparison.Ordinal);
            if (note == Note)
            {
                if (enhanced)
                {
                    Assert.Contains("data-keep-note=\"true\"", html, StringComparison.Ordinal);
                }
                else
                {
                    AssertNoteRetained(html);
                }
            }
        }
        Assert.Equal(0, extractor.Readings);
        var list = await client.GetStringAsync(new Uri("/items", UriKind.Relative), ct);
        Assert.DoesNotContain("href=\"/items/", list, StringComparison.Ordinal);

        using var valid = HomeClient.IntakeRequest(home, Note, null, enhanced);
        using var saved = await client.SendAsync(valid, ct);
        saved.EnsureSuccessStatusCode();
        var outcome = await saved.Content.ReadAsStringAsync(ct);
        Assert.Contains("Zapisano: Wymyślony termin", WebUtility.HtmlDecode(outcome), StringComparison.Ordinal);
        Assert.Equal(1, extractor.Readings);
    }

    [Fact]
    public async Task EnhancedFailureShowsTheSavedOriginalAndRetainsTheNote()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var host = CreateHost(SourceStatus.InvalidOutput);
        using var client = host.CreateClient();
        var home = await client.GetStringAsync(new Uri(HomeClient.AddPath, UriKind.Relative), ct);
        using var request = HomeClient.IntakeRequest(home, Note, null, enhanced: true);
        using var response = await client.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        var feedback = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync(ct));
        Assert.Contains("data-keep-note=\"true\"", feedback, StringComparison.Ordinal);
        Assert.Contains("Nie udało się odczytać danych", feedback, StringComparison.Ordinal);
        Assert.Contains(NoteFailure, feedback, StringComparison.Ordinal);
        var original = Assert.Single(Regex.Matches(feedback, "href=\"(/notes/[^\"]+)\"", RegexOptions.None, TimeSpan.FromSeconds(1))).Groups[1].Value;
        var item = Assert.Single(Regex.Matches(feedback, "href=\"(/items/[^\"]+)\">Otwórz zapisaną pozycję</a>", RegexOptions.None, TimeSpan.FromSeconds(1))).Groups[1].Value;
        Assert.Equal(original.Split('/')[^1], item.Split('/')[^1]);
        Assert.Contains("Popraw dane", WebUtility.HtmlDecode(await client.GetStringAsync(new Uri(item, UriKind.Relative), ct)), StringComparison.Ordinal);
        Assert.Contains(Note, WebUtility.HtmlDecode(await client.GetStringAsync(new Uri(original, UriKind.Relative), ct)), StringComparison.Ordinal);
    }

    internal static byte[] OverPixelLimitPng()
    {
        using var wide = new SKBitmap(5000, 4001);
        wide.Erase(SKColors.White);
        using var encoded = wide.Encode(SKEncodedImageFormat.Png, 100);
        return encoded.ToArray();
    }

    private static void AssertNoteRetained(string home)
    {
        var field = Regex.Match(home, "<textarea[^>]*>\\r?\\n([^<]*)</textarea>", RegexOptions.None, TimeSpan.FromSeconds(1));
        Assert.True(field.Success, "Expected the note field to contain text and no child markup.");
        Assert.Equal(Note, WebUtility.HtmlDecode(field.Groups[1].Value));
    }

    private static async Task AssertEmptyCalendarAsync(HttpClient client, CancellationToken ct)
    {
        var calendar = WebUtility.HtmlDecode(await client.GetStringAsync(new Uri("/", UriKind.Relative), ct));
        Assert.Contains("Nie ma jeszcze żadnych wydarzeń.", calendar, StringComparison.Ordinal);
        Assert.DoesNotContain("Pokaż źródło", calendar, StringComparison.Ordinal);
    }

    private IntakeHost CreateHost(SourceStatus outcome) => new(_postgres.ConnectionString, services =>
        services.AddSingleton<IEventExtractor>(new InventedExtractor(outcome)), new Dictionary<string, string?> { ["LinkIntake:Enabled"] = "false" });

    private sealed class InventedExtractor(SourceStatus outcome) : IEventExtractor
    {
        public int Readings { get; private set; }

        public Task<ExtractionResult> ExtractAsync(byte[] bytes, string mediaType, DateOnly intakeDay, TypeCatalog catalog, CancellationToken cancellationToken)
        {
            Readings++;
            return Task.FromResult(outcome == SourceStatus.Succeeded
                ? new ExtractionResult(outcome, new ExtractedItem(null, null, "Wymyślony termin", null, [], [], [],
                    [new("Wymyślony termin", new DateOnly(2027, 2, 14), new TimeOnly(17, 0), null)], []))
                : new ExtractionResult(outcome));
        }
    }
}
