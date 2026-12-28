using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Household.Tests;

public sealed class ItemCorrectionTests : IAsyncLifetime
{
    private const string Policy = """
        {
          "typeMatches": ["Ubezpieczenia"], "isKeepsakePhoto": false,
          "title": "Polisa auta", "summary": "Roczna ochrona.", "people": ["Marta Testowa", "Tomasz Próbny"],
          "dates": [{ "label": "Wystawienie", "date": "2026-01-12", "time": null, "dateReason": null }],
          "amounts": [{ "label": "Składka roczna", "amount": 1284, "currency": "PLN", "amountReason": null }],
          "events": [{ "label": "Oględziny", "date": "2026-01-16", "time": "10:30", "dateReason": null }],
          "payments": [
            { "label": "Pierwsza rata", "date": "2026-01-20", "dateReason": null, "amount": 642, "currency": "PLN", "amountReason": null },
            { "label": "Druga rata", "date": "2026-07-20", "dateReason": null, "amount": 512, "currency": "PLN", "amountReason": null }
          ]
        }
        """;
    private readonly PostgresFixture _postgres = new();

    public ValueTask InitializeAsync() => _postgres.InitializeAsync();
    public ValueTask DisposeAsync() => _postgres.DisposeAsync();

    [Fact]
    public async Task DetailLinksToAnEditFormPrefilledWithTheSavedFactsAndTypes()
    {
        var ct = TestContext.Current.CancellationToken;
        using var provider = new InventedProvider(Policy);
        using var app = CreateHost(provider);
        using var client = app.CreateClient();
        var path = await AddNoteAsync(client, ct);

        var detail = await ReadPageAsync(client, path, ct);
        Assert.Contains($"href=\"{path}/edit\"", detail, StringComparison.Ordinal);
        var edit = await ReadPageAsync(client, path + "/edit", ct);
        AssertContains(edit, "Bez typu", "Popraw dane", "Polisa auta", "Roczna ochrona.", "Marta Testowa", "Tomasz Próbny",
            "Wystawienie", "12.01.2026", "Składka roczna", "1 284,00", "Oględziny", "16.01.2026", "10:30",
            "Pierwsza rata", "20.01.2026", "642,00", "Druga rata", "20.07.2026", "512,00", "PLN");
        foreach (var type in new[] { "Rachunki i płatności", "Umowy", "Ubezpieczenia", "Gwarancje i zakupy", "Zdrowie",
            "Szkoła i przedszkole", "Samochód", "Dom i naprawy", "Urzędy i podatki", "Podróże", "Zdjęcia i pamiątki" })
        {
            Assert.Contains($"value=\"{type}\"", edit, StringComparison.Ordinal);
        }
        Assert.Contains("value=\"Ubezpieczenia\" selected", edit, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SelectingAnApprovedTypeKeepsOtherFacts()
    {
        const string approved = "Zwierzęta domowe";
        var ct = TestContext.Current.CancellationToken;
        using var provider = new InventedProvider(Policy.Replace("[\"Ubezpieczenia\"]",
            "[], \"typeSuggestion\": {\"name\": \"Zwierzęta domowe\", \"description\": \"Sprawy zwierząt.\"}", StringComparison.Ordinal), Policy);
        using var app = CreateHost(provider);
        using var client = app.CreateClient();
        var first = await HomeClient.UploadAsync(client, await File.ReadAllBytesAsync(HomeClient.FixturePath("image.png"), ct), "type.png", ct);
        Assert.Contains("Przypisano typ: " + approved, WebUtility.HtmlDecode(await HomeClient.PostTypeFormAsync(client, first, "Accept", HomeClient.SourceId(first), [], ct)), StringComparison.Ordinal);
        var path = await AddNoteAsync(client, ct);

        var edit = await client.GetStringAsync(new Uri(path + "/edit", UriKind.Relative), ct);
        Assert.Contains($"value=\"{approved}\"", WebUtility.HtmlDecode(edit), StringComparison.Ordinal);
        await SaveAsync(client, path, new() { ["type"] = approved }, ct);

        AssertContains(await ReadPageAsync(client, path, ct), approved, "Polisa auta", "Roczna ochrona.", "Marta Testowa", "Tomasz Próbny",
            "Wystawienie", "12 stycznia 2026", "Składka roczna", "1\u00a0284,00\u00a0zł", "Oględziny", "2026-01-16T10:30",
            "Pierwsza rata", "642,00\u00a0zł", "Druga rata", "512,00\u00a0zł");
    }

    [Fact]
    public async Task CorrectedFactsAndRelatedRowsSurviveRestartWithoutChangingTheOriginalsOrRowIds()
    {
        var ct = TestContext.Current.CancellationToken;
        var bytes = await File.ReadAllBytesAsync(HomeClient.FixturePath("image.png"), ct);
        string path;
        string notePath;
        string originalPath;
        string[] eventIds;
        string[] paymentIds;
        using (var provider = new InventedProvider(Policy, Policy))
        using (var app = CreateHost(provider))
        using (var client = app.CreateClient())
        {
            var home = await HomeClient.UploadAsync(client, bytes, "policy.png", ct);
            path = DetailPath(home);
            originalPath = $"/sources/{HomeClient.SourceId(home):D}";
            var before = await ReadPageAsync(client, path, ct);
            eventIds = RowIds(before, "event");
            paymentIds = RowIds(before, "payment");
            Assert.Single(eventIds);
            Assert.Equal(2, paymentIds.Length);
            await SaveAsync(client, path, new()
            {
                ["title"] = "Poprawiona\r\npolisa",
                ["summary"] = "Skorygowana ochrona.",
                ["people"] = "Iga Przykładowa\r\n\r\nJan Przykładowy",
                ["date-1"] = "13.01.2026",
                ["date-1-time"] = "09:15",
                ["amount-1"] = "1 287,35",
                ["event-1-date"] = "17.01.2026",
                ["event-1-time"] = "12:15",
                ["payment-1-amount"] = "642,50",
            }, ct);

            var noteItem = await AddNoteAsync(client, ct);
            notePath = "/notes/" + noteItem["/items/".Length..];
            var originalNote = await ReadPageAsync(client, notePath, ct);
            Assert.Contains("Wymyślona polisa do poprawy.", originalNote, StringComparison.Ordinal);
            await SaveAsync(client, noteItem, new() { ["title"] = "Nowy tytuł notatki" }, ct);
            Assert.Contains($"href=\"{notePath}\">Pokaż źródło", await ReadPageAsync(client, noteItem, ct), StringComparison.Ordinal);
            Assert.Equal(originalNote, await ReadPageAsync(client, notePath, ct));
        }

        using var restarted = CreateHost();
        using var reader = restarted.CreateClient();
        var detail = await ReadPageAsync(reader, path, ct);
        AssertContains(detail, "Poprawiona polisa", "Skorygowana ochrona.", "Iga Przykładowa", "Jan Przykładowy", "13 stycznia 2026, 09:15", "1\u00a0287,35\u00a0zł",
            "2026-01-17T12:15", $"href=\"{originalPath}\">Pokaż źródło");
        string[] replaced = ["Polisa auta", "Roczna ochrona.", "Marta Testowa", "Tomasz Próbny", "12 stycznia 2026", "1\u00a0284,00\u00a0zł", "2026-01-16T10:30"];
        Assert.All(replaced, old => Assert.DoesNotContain(old, detail, StringComparison.Ordinal));
        Assert.Equal(eventIds, RowIds(detail, "event"));
        Assert.Equal(paymentIds, RowIds(detail, "payment"));
        var calendar = await ReadPageAsync(reader, "/", ct);
        AssertContains(Row(calendar, "event", eventIds[0]), "Oględziny", "2026-01-17T12:15");
        Assert.DoesNotContain("2026-01-16T10:30", Row(calendar, "event", eventIds[0]), StringComparison.Ordinal);
        foreach (var row in new[] { Row(detail, "payment", paymentIds[0]), PaymentWidgetRow(calendar, paymentIds[0]) })
        {
            Assert.Contains("642,50\u00a0zł", row, StringComparison.Ordinal);
            Assert.DoesNotContain("642,00\u00a0zł", row, StringComparison.Ordinal);
        }
        using var source = await reader.GetAsync(new Uri(originalPath, UriKind.Relative), ct);
        source.EnsureSuccessStatusCode();
        Assert.Equal("image/png", source.Content.Headers.ContentType?.MediaType);
        Assert.Equal(bytes, await source.Content.ReadAsByteArrayAsync(ct));
    }

    [Fact]
    public async Task ChangingOnlyOnePaidAmountUnmarksOnlyThatPayment()
    {
        var ct = TestContext.Current.CancellationToken;
        using var provider = new InventedProvider(Policy);
        using var app = CreateHost(provider);
        using var client = app.CreateClient();
        var path = await AddNoteAsync(client, ct);
        var ids = RowIds(await ReadPageAsync(client, path, ct), "payment");
        foreach (var id in ids)
        {
            await HomeClient.MarkPaidAsync(client, PaymentWidgetRow(await ReadPageAsync(client, "/", ct), id), ct);
        }
        var edit = await ReadPageAsync(client, path + "/edit", ct);
        AssertContains(edit, "id=\"payment-1-paid\"", "id=\"payment-2-paid\"");

        await SaveAsync(client, path, new() { ["payment-2-amount"] = "520,50" }, ct);

        var detail = await ReadPageAsync(client, path, ct);
        Assert.Equal(ids, RowIds(detail, "payment"));
        AssertContains(Row(detail, "payment", ids[0]), "2026-01-20", "642,00\u00a0zł");
        AssertContains(Row(detail, "payment", ids[1]), "520,50\u00a0zł");
        var home = await ReadPageAsync(client, "/", ct);
        Assert.DoesNotContain("Pierwsza rata", home, StringComparison.Ordinal);
        AssertContains(PaymentWidgetRow(home, ids[1]), "520,50\u00a0zł");
        edit = await ReadPageAsync(client, path + "/edit", ct);
        AssertContains(edit, "id=\"payment-1-paid\"");
        Assert.DoesNotContain("id=\"payment-2-paid\"", edit, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CorrectingAnEventAndTitleLeavesPaidStatusDateAmountAndIdUnchanged()
    {
        var ct = TestContext.Current.CancellationToken;
        using var provider = new InventedProvider(Policy);
        using var app = CreateHost(provider);
        using var client = app.CreateClient();
        var path = await AddNoteAsync(client, ct);
        var id = RowIds(await ReadPageAsync(client, path, ct), "payment")[0];
        await HomeClient.MarkPaidAsync(client, PaymentWidgetRow(await ReadPageAsync(client, "/", ct), id), ct);

        await SaveAsync(client, path, new() { ["title"] = "Ubezpieczenie", ["event-1-date"] = "17.01.2026" }, ct);

        var detail = await ReadPageAsync(client, path, ct);
        AssertContains(detail, "Ubezpieczenie", "2026-01-17T10:30");
        AssertContains(Row(detail, "payment", id), "2026-01-20", "642,00\u00a0zł");
        Assert.DoesNotContain("Pierwsza rata", await ReadPageAsync(client, "/", ct), StringComparison.Ordinal);
        AssertContains(await ReadPageAsync(client, path + "/edit", ct), "id=\"payment-1-paid\"");
    }

    [Fact]
    public async Task RenamingAPaidPaymentDoesNotUnmarkItOrRoundItsPrefilledAmount()
    {
        var ct = TestContext.Current.CancellationToken;
        using var provider = new InventedProvider(Policy.Replace("\"amount\": 642,", "\"amount\": 642.0123,", StringComparison.Ordinal)
            .Replace("\"amount\": 1284,", "\"amount\": 1284.000031,", StringComparison.Ordinal));
        using var app = CreateHost(provider);
        using var client = app.CreateClient();
        var path = await AddNoteAsync(client, ct);
        var id = RowIds(await ReadPageAsync(client, path, ct), "payment")[0];
        await HomeClient.MarkPaidAsync(client, PaymentWidgetRow(await ReadPageAsync(client, "/", ct), id), ct);

        await SaveAsync(client, path, new() { ["payment-1-name"] = "Rata styczniowa" }, ct);

        var detail = await ReadPageAsync(client, path, ct);
        AssertContains(Row(detail, "payment", id), "Rata styczniowa", "642,0123\u00a0zł");
        AssertContains(detail, "1\u00a0284,000031\u00a0zł");
        Assert.DoesNotContain("Rata styczniowa", await ReadPageAsync(client, "/", ct), StringComparison.Ordinal);
        AssertContains(await ReadPageAsync(client, path + "/edit", ct), "id=\"payment-1-paid\"");
    }

    [Theory]
    [InlineData("642,50", "642,50")]
    [InlineData("642.50", "642,50")]
    [InlineData("1 284,50", "1\u00a0284,50")]
    [InlineData("-1\u00a0284,50", "-1\u00a0284,50")]
    public async Task AmountFactsAndPaymentsReadPolishAndDotDecimals(string typed, string formatted)
    {
        var ct = TestContext.Current.CancellationToken;
        using var provider = new InventedProvider(Policy);
        using var app = CreateHost(provider);
        using var client = app.CreateClient();
        var path = await AddNoteAsync(client, ct);

        await SaveAsync(client, path, new() { ["amount-1"] = typed, ["payment-1-amount"] = typed }, ct);

        var detail = await ReadPageAsync(client, path, ct);
        var id = RowIds(detail, "payment")[0];
        AssertContains(Row(detail, "payment", id), formatted + "\u00a0zł");
        AssertContains(detail, $"{formatted}\u00a0zł</span> <span class=\"what\">Składka roczna");
        AssertContains(PaymentWidgetRow(await ReadPageAsync(client, "/", ct), id), formatted + "\u00a0zł");
    }

    [Theory]
    [InlineData("event-1-date", "30.02.2026", "nie istnieje", "event-1-date")]
    [InlineData("amount-1", "abc", "Nie można odczytać kwoty", "amount-1")]
    [InlineData("payment-1-amount", "1.284,50", "Nie można odczytać kwoty", "payment-1-amount")]
    [InlineData("amount-1", "1.284", "Nie można odczytać kwoty", "amount-1")]
    [InlineData("payment-1-currency", "", "Wpisz walutę", "payment-1-currency")]
    [InlineData("amount-1", "", "Wpisz kwotę albo usuń walutę", "amount-1")]
    [InlineData("payment-1-currency", "pln", "Waluta to trzy wielkie litery", "payment-1-currency")]
    [InlineData("event-1-date", "", "Wpisz datę albo usuń godzinę", "event-1-time")]
    [InlineData("event-1-time", "25:00", "Wpisz godzinę", "event-1-time")]
    [InlineData("event-1-name", "", "Wpisz nazwę", "event-1-name")]
    [InlineData("payment-1-name", "", "Wpisz nazwę", "payment-1-name")]
    [InlineData("event-1-name", null, "Nazwa może mieć najwyżej 300 znaków", "event-1-name")]
    [InlineData("type", "Zmyślony typ", "Tego typu nie ma na liście", "type")]
    [InlineData("type", "Zdjęcia i pamiątki", "tylko dla zdjęć bez wydarzeń i płatności", "type")]
    public async Task InvalidFieldRetainsInputWithoutChangingTheItemCalendarOrPayments(string key, string? value, string error, string errorKey)
    {
        var ct = TestContext.Current.CancellationToken;
        value ??= new string('A', 301);
        using var provider = new InventedProvider(Policy);
        using var app = CreateHost(provider);
        using var client = app.CreateClient();
        var path = await AddNoteAsync(client, ct);
        var detail = await ReadPageAsync(client, path, ct);
        var home = await ReadPageAsync(client, "/", ct);
        var editPath = path + "/edit";
        var edit = await client.GetStringAsync(new Uri(editPath, UriKind.Relative), ct);

        using var response = await HomeClient.PostCorrectionAsync(client, editPath, edit, new()
        {
            [key] = value,
            ["title"] = "Nie zapisz tego tytułu",
            ["summary"] = "Nie zapisz tego podsumowania",
        }, ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var returned = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync(ct));
        AssertContains(returned, "Nie zapisano poprawek", $"href=\"#{errorKey}\"", error, "Nie zapisz tego tytułu", "Nie zapisz tego podsumowania");
        var field = key == "type" ? $"value=\"{value}\" selected" : $"name=\"{key}\" value=\"{value}\"";
        AssertContains(returned, field);
        Assert.Equal(detail, await ReadPageAsync(client, path, ct));
        var after = await ReadPageAsync(client, "/", ct);
        foreach (var id in RowIds(detail, "event"))
        {
            Assert.Equal(Row(home, "event", id), Row(after, "event", id));
        }
        foreach (var id in RowIds(detail, "payment"))
        {
            Assert.Equal(WithoutRequestToken(PaymentWidgetRow(home, id)), WithoutRequestToken(PaymentWidgetRow(after, id)));
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task ASourceMustBeAnImageAndHaveNoEventsOrPaymentsToBecomeAKeepsake(bool image, bool hasRelatedRows)
    {
        const string noRelatedRows = """
            {
              "typeMatches": ["Ubezpieczenia"], "isKeepsakePhoto": false,
              "title": "Polisa auta", "summary": null, "people": [], "dates": [], "amounts": [], "events": [], "payments": []
            }
            """;
        var ct = TestContext.Current.CancellationToken;
        using var provider = new InventedProvider(hasRelatedRows ? Policy : noRelatedRows);
        using var app = CreateHost(provider);
        using var client = app.CreateClient();
        var path = image
            ? DetailPath(await HomeClient.UploadAsync(client, await File.ReadAllBytesAsync(HomeClient.FixturePath("image.png"), ct), "policy.png", ct))
            : await AddNoteAsync(client, ct);
        var before = await ReadPageAsync(client, path, ct);
        var editPath = path + "/edit";
        var edit = await client.GetStringAsync(new Uri(editPath, UriKind.Relative), ct);

        using var response = await HomeClient.PostCorrectionAsync(client, editPath, edit, new() { ["type"] = "Zdjęcia i pamiątki" }, ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        AssertContains(WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync(ct)), "tylko dla zdjęć bez wydarzeń i płatności");
        Assert.Equal(before, await ReadPageAsync(client, path, ct));
    }

    [Theory]
    [InlineData("event")]
    [InlineData("payment")]
    public async Task ForeignRowIdRefusesTheWholeCorrection(string kind)
    {
        var ct = TestContext.Current.CancellationToken;
        using var provider = new InventedProvider(Policy, Policy);
        using var app = CreateHost(provider);
        using var client = app.CreateClient();
        var path = await AddNoteAsync(client, ct);
        var other = await AddNoteAsync(client, ct);
        var detail = await ReadPageAsync(client, path, ct);
        var otherDetail = await ReadPageAsync(client, other, ct);
        var editPath = path + "/edit";
        var edit = await client.GetStringAsync(new Uri(editPath, UriKind.Relative), ct);

        using var response = await HomeClient.PostCorrectionAsync(client, editPath, edit, new()
        {
            [$"{kind}-1-id"] = RowIds(otherDetail, kind)[0],
            ["title"] = "Nie zapisuj",
        }, ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        AssertContains(WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync(ct)), "Formularz zawiera wpis z innej pozycji.");
        Assert.Equal(detail, await ReadPageAsync(client, path, ct));
        Assert.Equal(otherDetail, await ReadPageAsync(client, other, ct));
    }

    [Fact]
    public async Task UnknownItemHasNoEditForm()
    {
        var ct = TestContext.Current.CancellationToken;
        using var app = CreateHost();
        using var client = app.CreateClient();
        using var response = await client.GetAsync(new Uri($"/items/{Guid.NewGuid():D}/edit", UriKind.Relative), ct);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [InlineData("Zdrowie", false, false)]
    [InlineData("", false, false)]
    [InlineData(null, false, false)]
    [InlineData(null, true, true)]
    public async Task ConfirmingAnUncertainEventUpdatesTheCalendarAndKeepsOnlyRemainingReasons(string? type, bool otherReason, bool noticeRemains)
    {
        var ct = TestContext.Current.CancellationToken;
        var reply = Policy.Replace("[\"Ubezpieczenia\"]", "[\"Nieznany typ\"]", StringComparison.Ordinal)
            .Replace("\"2026-01-16\", \"time\": \"10:30\", \"dateReason\": null", "null, \"time\": null, \"dateReason\": \"Pieczątka zasłania dzień.\"", StringComparison.Ordinal);
        if (otherReason)
        {
            reply = reply.Replace("1284, \"currency\": \"PLN\", \"amountReason\": null", "null, \"currency\": null, \"amountReason\": \"Nie widać składki.\"", StringComparison.Ordinal);
        }
        using var provider = new InventedProvider(reply);
        using var app = CreateHost(provider);
        using var client = app.CreateClient();
        var path = await AddNoteAsync(client, ct);
        var detail = await ReadPageAsync(client, path, ct);
        AssertContains(detail, "Typ odrzucony", "Część danych jest niepewna", "Pieczątka zasłania dzień.");
        var id = RowIds(detail, "event")[0];
        Assert.DoesNotContain($"id=\"event-{id}\"", await ReadPageAsync(client, "/", ct), StringComparison.Ordinal);
        var edit = await ReadPageAsync(client, path + "/edit", ct);
        Assert.Matches("selected(?:=\"selected\")?>Zostaw jako odrzucony", edit);

        var changes = new Dictionary<string, string> { ["event-1-date"] = "17.01.2026" };
        if (type is not null)
        {
            changes["type"] = type;
        }
        await SaveAsync(client, path, changes, ct);

        var after = await ReadPageAsync(client, path, ct);
        AssertContains(after, "2026-01-17");
        Assert.DoesNotContain("Pieczątka zasłania dzień.", after, StringComparison.Ordinal);
        Assert.Equal(noticeRemains, after.Contains("Część danych jest niepewna", StringComparison.Ordinal));
        if (noticeRemains)
        {
            AssertContains(after, "Nie widać składki.");
        }
        if (type is null)
        {
            AssertContains(after, "Typ odrzucony", "Model podał typ „Nieznany typ”, którego nie ma na liście.");
        }
        else
        {
            Assert.DoesNotContain("Typ odrzucony", after, StringComparison.Ordinal);
            AssertContains(after, type.Length == 0 ? "Bez typu" : $"</span>{type}</p>");
        }
        AssertContains(Row(await ReadPageAsync(client, "/", ct), "event", id), "2026-01-17");
    }

    private static string WithoutRequestToken(string html) => Regex.Replace(html, "name=\"__RequestVerificationToken\"[^>]*", "", RegexOptions.None, TimeSpan.FromSeconds(1));

    private static async Task SaveAsync(HttpClient client, string path, Dictionary<string, string> changes, CancellationToken ct)
    {
        var editPath = path + "/edit";
        var edit = await client.GetStringAsync(new Uri(editPath, UriKind.Relative), ct);
        using var response = await HomeClient.PostCorrectionAsync(client, editPath, edit, changes, ct);
        response.EnsureSuccessStatusCode();
        Assert.Equal(path, response.RequestMessage?.RequestUri?.AbsolutePath);
    }

    private static string[] RowIds(string detail, string kind) => Regex.Matches(detail, $"id=\"{kind}-([0-9a-f-]{{36}})\"", RegexOptions.None, TimeSpan.FromSeconds(1))
        .Select(match => match.Groups[1].Value).ToArray();

    private static string Row(string html, string kind, string id) => Assert.Single(Regex.Matches(html,
        $"<li[^>]* id=\"{kind}-{id}\"[^>]*>.*?</li>", RegexOptions.Singleline, TimeSpan.FromSeconds(1))).Value;

    private static string PaymentWidgetRow(string home, string id) => Assert.Single(Regex.Matches(home,
        $"<li[^>]*>((?!<li).)*name=\"id\"[^>]*value=\"{id}\".*?</li>", RegexOptions.Singleline, TimeSpan.FromSeconds(1))).Value;

    private static async Task<string> AddNoteAsync(HttpClient client, CancellationToken ct)
    {
        var home = await HomeClient.SubmitAsync(client, "Wymyślona polisa do poprawy.", null, ct);
        return DetailPath(home);
    }

    private static string DetailPath(string home)
    {
        var link = Regex.Match(home, "href=\"(/items/[0-9a-f-]{36})\">Zobacz odczytane dane", RegexOptions.None, TimeSpan.FromSeconds(1));
        Assert.True(link.Success, "Home should link to the saved item's extracted facts.");
        return link.Groups[1].Value;
    }

    private static async Task<string> ReadPageAsync(HttpClient client, string path, CancellationToken ct) =>
        WebUtility.HtmlDecode(await client.GetStringAsync(new Uri(path, UriKind.Relative), ct));

    private static void AssertContains(string html, params string[] phrases) =>
        Assert.All(phrases, phrase => Assert.Contains(phrase, html, StringComparison.Ordinal));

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

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 1, 14, 8, 0, 0, TimeSpan.Zero);
    }

    private sealed class InventedProvider(params string[] replies) : HttpMessageHandler
    {
        private readonly Queue<string> _replies = new(replies);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(new
                {
                    choices = new[] { new { finish_reason = "stop", message = new { content = _replies.Dequeue() } } },
                })),
            });
    }
}
