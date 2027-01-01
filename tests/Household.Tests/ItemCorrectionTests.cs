using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Household.Web.Data;
using Microsoft.EntityFrameworkCore;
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
        Assert.Contains("Przypisano typ: " + approved, WebUtility.HtmlDecode(await HomeClient.PostTypeFormAsync(client, await client.GetStringAsync(new Uri("/", UriKind.Relative), ct), "Accept", HomeClient.ItemId(first), [], ct)), StringComparison.Ordinal);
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
            originalPath = $"/sources/{HomeClient.ItemId(home):D}";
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
            Assert.Equal(OwnerPrivacyTests.Normalize(originalNote, null), OwnerPrivacyTests.Normalize(await ReadPageAsync(client, notePath, ct), null));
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
        foreach (var row in new[] { Row(detail, "payment", paymentIds[0]), PaymentWidgetRow(await ReadPageAsync(reader, "/payments", ct), paymentIds[0]) })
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
    public async Task MixedCorrectionAddsEditsAndRemovesRowsThenCanRemoveTheLastRows()
    {
        var ct = TestContext.Current.CancellationToken;
        using var provider = new InventedProvider(Policy, Policy);
        using var app = CreateHost(provider);
        using var client = app.CreateClient();
        var path = await AddNoteAsync(client, ct);
        var other = await AddNoteAsync(client, ct);
        var otherBefore = await ReadPageAsync(client, other, ct);
        var notePath = "/notes/" + path["/items/".Length..];
        var original = await ReadPageAsync(client, notePath, ct);
        var before = await ReadPageAsync(client, path, ct);
        var oldEvent = Assert.Single(RowIds(before, "event"));
        var oldPayments = RowIds(before, "payment");

        await SaveAsync(client, path, new()
        {
            ["event-1-remove"] = oldEvent,
            ["event-2-id"] = "",
            ["event-2-name"] = "Odbiór roweru",
            ["event-2-date"] = "18.01.2026",
            ["event-2-time"] = "",
            ["event-2-end-date"] = "",
            ["payment-1-name"] = "Zaliczka",
            ["payment-2-remove"] = oldPayments[1],
            ["payment-3-id"] = "",
            ["payment-3-name"] = "Etui",
            ["payment-3-date"] = "22.01.2026",
            ["payment-3-amount"] = "12,50",
            ["payment-3-currency"] = "PLN",
        }, ct, ["event-1-id", "payment-2-id"]);

        var detail = await ReadPageAsync(client, path, ct);
        var newEvent = Assert.Single(RowIds(detail, "event"));
        var payments = RowIds(detail, "payment");
        Assert.NotEqual(oldEvent, newEvent);
        Assert.Equal(2, payments.Length);
        Assert.Equal(oldPayments[0], payments[0]);
        Assert.DoesNotContain(payments[1], oldPayments);
        AssertContains(Row(detail, "payment", payments[0]), "Zaliczka");
        AssertContains(Row(detail, "payment", payments[1]), "Etui", "Nie zapłacono");
        var home = await ReadPageAsync(client, "/?month=2026-01", ct);
        var paymentList = await ReadPageAsync(client, "/payments", ct);
        AssertContains(PaymentWidgetRow(paymentList, payments[1]), "Etui");
        Assert.DoesNotContain(oldEvent, home, StringComparison.Ordinal);
        Assert.DoesNotContain(oldPayments[1], paymentList, StringComparison.Ordinal);

        await SaveAsync(client, path, new()
        {
            ["event-1-remove"] = newEvent,
            ["payment-1-remove"] = payments[0],
            ["payment-2-remove"] = payments[1],
        }, ct, ["event-1-id", "payment-1-id", "payment-2-id"]);

        detail = await ReadPageAsync(client, path, ct);
        Assert.Empty(RowIds(detail, "event"));
        Assert.Empty(RowIds(detail, "payment"));
        AssertContains(detail, $"href=\"{path}/edit\"");
        home = await ReadPageAsync(client, "/?month=2026-01", ct);
        Assert.DoesNotContain(newEvent, home, StringComparison.Ordinal);
        paymentList = await ReadPageAsync(client, "/payments", ct);
        Assert.All(payments, id => Assert.DoesNotContain(id, paymentList, StringComparison.Ordinal));
        Assert.Equal(WithoutRequestToken(otherBefore), WithoutRequestToken(await ReadPageAsync(client, other, ct)));
        Assert.Equal(WithoutRequestToken(original), WithoutRequestToken(await ReadPageAsync(client, notePath, ct)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ManualRowsFromEmptyListsAppearUnderTheExistingCalendarAndPaymentRules(bool hasFacts)
    {
        const string noRows = """
            {
              "typeMatches": ["Samochód"], "isKeepsakePhoto": false, "title": "Karta pojazdu", "summary": null,
              "people": [], "dates": [], "amounts": [], "events": [], "payments": []
            }
            """;
        var ct = TestContext.Current.CancellationToken;
        using var provider = new InventedProvider(noRows);
        using var app = CreateHost(hasFacts ? provider : null);
        using var client = app.CreateClient();
        var bytes = await File.ReadAllBytesAsync(HomeClient.FixturePath("image.png"), ct);
        var intake = await HomeClient.UploadAsync(client, bytes, "karta.png", ct);
        var id = hasFacts ? Guid.Parse(DetailPath(intake)["/items/".Length..]) : HomeClient.ItemId(intake);
        var path = $"/items/{id:D}";
        var original = $"/sources/{id:D}";
        var before = await ReadPageAsync(client, path, ct);
        AssertContains(before, $"href=\"{path}/edit\"", $"href=\"{original}\">Pokaż źródło");
        Assert.Empty(RowIds(before, "event"));
        Assert.Empty(RowIds(before, "payment"));
        AssertContains(await ReadPageAsync(client, path + "/edit", ct), "Brak wydarzeń.", "Brak płatności.");

        await SaveAsync(client, path, new()
        {
            ["event-1-id"] = "",
            ["event-1-name"] = "Odbiór kluczy",
            ["event-1-date"] = "15.01.2026",
            ["event-1-time"] = "09:30",
            ["event-1-end-date"] = "",
            ["event-2-id"] = "",
            ["event-2-name"] = "Odbiór tablic",
            ["event-2-date"] = "27.01.2026",
            ["event-2-time"] = "",
            ["event-2-end-date"] = "",
            ["event-3-id"] = "",
            ["event-3-name"] = "Przegląd nadwozia",
            ["event-3-date"] = "",
            ["event-3-time"] = "",
            ["event-3-end-date"] = "",
            ["payment-1-id"] = "",
            ["payment-1-name"] = "Opłata warsztatu",
            ["payment-1-date"] = "22.01.2026",
            ["payment-1-amount"] = "90",
            ["payment-1-currency"] = "PLN",
            ["payment-2-id"] = "",
            ["payment-2-name"] = "Opłata za tablice",
            ["payment-2-date"] = "10.01.2026",
            ["payment-2-amount"] = "",
            ["payment-2-currency"] = "",
            ["payment-3-id"] = "",
            ["payment-3-name"] = "Opłata za klucze",
            ["payment-3-date"] = "",
            ["payment-3-amount"] = "",
            ["payment-3-currency"] = "",
        }, ct);

        var detail = await ReadPageAsync(client, path, ct);
        AssertContains(detail, "Odbiór kluczy", "Odbiór tablic", "Przegląd nadwozia", "Niepewna data", "Niepewna kwota", "Opłata za klucze",
            $"href=\"{original}\">Pokaż źródło");
        if (hasFacts)
        {
            AssertContains(before, "Karta pojazdu", "Odczytane dane");
            AssertContains(detail, "Karta pojazdu", "Odczytane dane");
        }
        else
        {
            AssertContains(before, "Nie udało się odczytać danych");
            AssertContains(detail, "Nie udało się odczytać danych", "nie ma z niego żadnych odczytanych danych");
            Assert.DoesNotContain("Odczytane dane", detail, StringComparison.Ordinal);
        }
        var home = await ReadPageAsync(client, "/?month=2026-01&day=2026-01-15", ct);
        var month = CalendarSection(home);
        var paymentList = await ReadPageAsync(client, "/payments", ct);
        await CheckLinkAsync(month, "Odbiór kluczy");
        await CheckLinkAsync(month, "Odbiór tablic");
        Assert.DoesNotContain("Przegląd nadwozia", home, StringComparison.Ordinal);
        Assert.DoesNotContain("Opłata za klucze", paymentList, StringComparison.Ordinal);
        var paymentId = RowIds(detail, "payment")[0];
        var widgetRow = PaymentWidgetRow(paymentList, paymentId);
        AssertContains(widgetRow, "Opłata za tablice", "Nie ustalono", "po terminie");
        Assert.True(paymentList.IndexOf("Opłata za tablice", StringComparison.Ordinal) < paymentList.IndexOf("Opłata warsztatu", StringComparison.Ordinal));
        AssertContains(paymentList, "Opłata warsztatu");
        Assert.Equal(bytes, await client.GetByteArrayAsync(new Uri(original, UriKind.Relative), ct));

        await HomeClient.MarkPaidAsync(client, widgetRow, ct);
        var paidRow = Row(await ReadPageAsync(client, path, ct), "payment", paymentId);
        AssertContains(paidRow, ">Zapłacono", "Cofnij");
        Assert.DoesNotContain("Opłata za tablice", await ReadPageAsync(client, "/payments", ct), StringComparison.Ordinal);
        await HomeClient.UndoPaidAsync(client, paidRow, ct);
        AssertContains(Row(await ReadPageAsync(client, path, ct), "payment", paymentId), "Nie zapłacono");
        AssertContains(PaymentWidgetRow(await ReadPageAsync(client, "/payments", ct), paymentId), "Opłata za tablice");

        async Task CheckLinkAsync(string section, string label)
        {
            var link = Assert.Single(Regex.Matches(section, $"href=\"(/items/[0-9a-f-]{{36}})\">(?:(?!</a>).)*<h3>{label}</h3>",
                RegexOptions.Singleline, TimeSpan.FromSeconds(1)));
            Assert.Equal(path, link.Groups[1].Value);
            AssertContains(await ReadPageAsync(client, link.Groups[1].Value, ct), label, $"href=\"{original}\"");
        }
    }

    [Theory]
    [InlineData("payment-2-amount", "520,50", "520,50\u00a0zł")]
    [InlineData("payment-2-date", "22.07.2026", "2026-07-22")]
    [InlineData("payment-2-currency", "EUR", "512,00\u00a0EUR")]
    public async Task ChangingAPaidPaymentsDateAmountOrCurrencyUnmarksOnlyThatPayment(string field, string change, string expected)
    {
        var ct = TestContext.Current.CancellationToken;
        using var provider = new InventedProvider(Policy);
        using var app = CreateHost(provider);
        using var client = app.CreateClient();
        var path = await AddNoteAsync(client, ct);
        var ids = RowIds(await ReadPageAsync(client, path, ct), "payment");
        foreach (var id in ids)
        {
            await HomeClient.MarkPaidAsync(client, PaymentWidgetRow(await ReadPageAsync(client, "/payments", ct), id), ct);
        }
        var edit = await ReadPageAsync(client, path + "/edit", ct);
        AssertContains(edit, "id=\"payment-1-paid\"", "id=\"payment-2-paid\"");

        await SaveAsync(client, path, new() { [field] = change }, ct);

        var detail = await ReadPageAsync(client, path, ct);
        Assert.Equal(ids, RowIds(detail, "payment"));
        AssertContains(Row(detail, "payment", ids[0]), "2026-01-20", "642,00\u00a0zł");
        AssertContains(Row(detail, "payment", ids[1]), expected, "Nie zapłacono");
        var paymentList = await ReadPageAsync(client, "/payments", ct);
        Assert.DoesNotContain("Pierwsza rata", paymentList, StringComparison.Ordinal);
        AssertContains(PaymentWidgetRow(paymentList, ids[1]), expected);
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
        await HomeClient.MarkPaidAsync(client, PaymentWidgetRow(await ReadPageAsync(client, "/payments", ct), id), ct);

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
        await HomeClient.MarkPaidAsync(client, PaymentWidgetRow(await ReadPageAsync(client, "/payments", ct), id), ct);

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
        AssertContains(PaymentWidgetRow(await ReadPageAsync(client, "/payments", ct), id), formatted + "\u00a0zł");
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
        var beforePayments = await ReadPageAsync(client, "/payments", ct);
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
        Assert.Equal(WithoutRequestToken(detail), WithoutRequestToken(await ReadPageAsync(client, path, ct)));
        var after = await ReadPageAsync(client, "/", ct);
        foreach (var id in RowIds(detail, "event"))
        {
            Assert.Equal(Row(home, "event", id), Row(after, "event", id));
        }
        var afterPayments = await ReadPageAsync(client, "/payments", ct);
        foreach (var id in RowIds(detail, "payment"))
        {
            Assert.Equal(WithoutRequestToken(PaymentWidgetRow(beforePayments, id)), WithoutRequestToken(PaymentWidgetRow(afterPayments, id)));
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
        Assert.Equal(WithoutRequestToken(before), WithoutRequestToken(await ReadPageAsync(client, path, ct)));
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
        Assert.Equal(WithoutRequestToken(detail), WithoutRequestToken(await ReadPageAsync(client, path, ct)));
        Assert.Equal(WithoutRequestToken(otherDetail), WithoutRequestToken(await ReadPageAsync(client, other, ct)));
    }

    [Theory]
    [InlineData("event", false)]
    [InlineData("event", true)]
    [InlineData("payment", false)]
    [InlineData("payment", true)]
    public async Task RemovalOfAForeignOrWrongKindIdRefusesValidChangesAndRemovals(string kind, bool wrongKind)
    {
        var ct = TestContext.Current.CancellationToken;
        using var provider = new InventedProvider(Policy, Policy);
        using var app = CreateHost(provider);
        using var client = app.CreateClient();
        var path = await AddNoteAsync(client, ct);
        var other = await AddNoteAsync(client, ct);
        foreach (var item in new[] { path, other })
        {
            var paid = RowIds(await ReadPageAsync(client, item, ct), "payment")[0];
            await HomeClient.MarkPaidAsync(client, PaymentWidgetRow(await ReadPageAsync(client, "/payments", ct), paid), ct);
        }
        var detail = await ReadPageAsync(client, path, ct);
        var otherDetail = await ReadPageAsync(client, other, ct);
        var home = WithoutRequestToken(await ReadPageAsync(client, "/?month=2026-01", ct));
        var opposite = kind == "event" ? "payment" : "event";
        var target = wrongKind ? RowIds(detail, opposite)[0] : RowIds(otherDetail, kind)[0];
        var slot = kind == "event" ? "event-2" : "payment-3";
        var editPath = path + "/edit";
        var edit = await client.GetStringAsync(new Uri(editPath, UriKind.Relative), ct);

        using var response = await HomeClient.PostCorrectionAsync(client, editPath, edit, new()
        {
            [$"{slot}-remove"] = target,
            ["payment-1-amount"] = "22,50",
            ["payment-2-remove"] = RowIds(detail, "payment")[1],
            ["payment-4-id"] = "",
            ["payment-4-name"] = "Nie zapisuj opłaty",
            ["payment-4-date"] = "15.01.2026",
            ["payment-4-amount"] = "",
            ["payment-4-currency"] = "",
            ["event-1-name"] = "Nie zapisuj wydarzenia",
            ["title"] = "Nie zapisuj tytułu",
        }, ct, omit: ["payment-2-id"]);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        AssertContains(WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync(ct)), "Nie zapisano poprawek", "Formularz zawiera wpis z innej pozycji.");
        Assert.Equal(WithoutRequestToken(detail), WithoutRequestToken(await ReadPageAsync(client, path, ct)));
        Assert.Equal(WithoutRequestToken(otherDetail), WithoutRequestToken(await ReadPageAsync(client, other, ct)));
        Assert.Equal(home, WithoutRequestToken(await ReadPageAsync(client, "/?month=2026-01", ct)));
    }

    [Theory]
    [InlineData("malformed")]
    [InlineData("unknown")]
    [InlineData("repeat")]
    [InlineData("retain-and-remove")]
    [InlineData("omitted")]
    public async Task EveryExistingRowMustBeIdentifiedExactlyOnce(string problem)
    {
        var ct = TestContext.Current.CancellationToken;
        using var provider = new InventedProvider(Policy);
        using var app = CreateHost(provider);
        using var client = app.CreateClient();
        var path = await AddNoteAsync(client, ct);
        var before = await ReadPageAsync(client, path, ct);
        var id = Assert.Single(RowIds(before, "event"));
        var editPath = path + "/edit";
        var edit = await client.GetStringAsync(new Uri(editPath, UriKind.Relative), ct);
        var changes = new Dictionary<string, string> { ["title"] = "Tytuł bez zapisu", ["payment-1-name"] = "Rata bez zapisu" };
        string[] omit = [];
        KeyValuePair<string, string>[] repeat = [];
        switch (problem)
        {
            case "malformed": changes["event-1-id"] = "niepoprawny"; break;
            case "unknown": changes["event-1-id"] = Guid.NewGuid().ToString("D"); break;
            case "repeat": repeat = [new("event-1-id", id)]; break;
            case "retain-and-remove": changes["event-2-remove"] = id; break;
            case "omitted": omit = ["event-1-id", "event-1-name", "event-1-date", "event-1-time", "event-1-end-date"]; break;
        }

        using var response = await HomeClient.PostCorrectionAsync(client, editPath, edit, changes, ct, omit, repeat);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        AssertContains(WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync(ct)), "Formularz zawiera wpis z innej pozycji.");
        Assert.Equal(WithoutRequestToken(before), WithoutRequestToken(await ReadPageAsync(client, path, ct)));
    }

    [Theory]
    [InlineData(false, "event-1-name", "", "Wpisz nazwę.")]
    [InlineData(true, "event-2-time", "10:15", "Wpisz datę albo usuń godzinę.")]
    [InlineData(true, "payment-3-name", "", "Wpisz nazwę.")]
    [InlineData(true, "payment-3-currency", "", "Wpisz walutę, na przykład PLN.")]
    [InlineData(true, "payment-3-amount", "", "Wpisz kwotę albo usuń walutę.")]
    public async Task InvalidDraftFieldsKeepNewRowsAndPendingRemovalsForRetry(bool newRow, string key, string badValue, string error)
    {
        var ct = TestContext.Current.CancellationToken;
        using var provider = new InventedProvider(Policy);
        using var app = CreateHost(provider);
        using var client = app.CreateClient();
        var path = await AddNoteAsync(client, ct);
        var before = await ReadPageAsync(client, path, ct);
        var payment = RowIds(before, "payment")[1];
        var home = WithoutRequestToken(await ReadPageAsync(client, "/?month=2026-01", ct));
        var editPath = path + "/edit";
        var edit = await client.GetStringAsync(new Uri(editPath, UriKind.Relative), ct);
        var changes = new Dictionary<string, string>
        {
            ["event-2-id"] = "",
            ["event-2-name"] = "Nowe oględziny",
            ["event-2-date"] = "",
            ["event-2-time"] = "",
            ["event-2-end-date"] = "",
            ["payment-3-id"] = "",
            ["payment-3-name"] = "Nowa opłata",
            ["payment-3-date"] = "18.01.2026",
            ["payment-3-amount"] = "12",
            ["payment-3-currency"] = "PLN",
            ["payment-2-remove"] = payment,
            ["payment-2-name"] = "Zachowana nazwa robocza",
            ["title"] = "Zachowany tytuł roboczy",
        };
        var validValue = newRow ? changes[key] : "Poprawione oględziny";
        changes[key] = badValue;

        using var response = await HomeClient.PostCorrectionAsync(client, editPath, edit, changes, ct, omit: ["payment-2-id"]);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var returned = await response.Content.ReadAsStringAsync(ct);
        AssertContains(WebUtility.HtmlDecode(returned), "Nie zapisano poprawek", $"href=\"#{key}\"", $"id=\"{key}-wrong\">{error}",
            $"name=\"payment-2-remove\" value=\"{payment}\"", "Do usunięcia po zapisaniu:", "Zachowana nazwa robocza", "Zachowany tytuł roboczy");
        Assert.Equal(WithoutRequestToken(before), WithoutRequestToken(await ReadPageAsync(client, path, ct)));
        Assert.Equal(home, WithoutRequestToken(await ReadPageAsync(client, "/?month=2026-01", ct)));
        using var retry = await HomeClient.PostCorrectionAsync(client, editPath, returned, new() { [key] = validValue }, ct);
        Assert.Equal(path, retry.RequestMessage?.RequestUri?.AbsolutePath);
        var after = await ReadPageAsync(client, path, ct);
        AssertContains(after, "Nowe oględziny", "Nowa opłata", "Zachowany tytuł roboczy");
        Assert.DoesNotContain("Druga rata", after, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ACorrectionWithoutAValidAntiforgeryTokenIsRefusedAndChangesNothing(bool omitToken)
    {
        const string token = "__RequestVerificationToken";
        var ct = TestContext.Current.CancellationToken;
        using var provider = new InventedProvider(Policy);
        using var app = CreateHost(provider);
        using var client = app.CreateClient();
        var path = await AddNoteAsync(client, ct);
        var before = await ReadPageAsync(client, path, ct);
        var edit = await client.GetStringAsync(new Uri(path + "/edit", UriKind.Relative), ct);

        using var response = await HomeClient.PostCorrectionAsync(client, path + "/edit", edit,
            new() { ["title"] = "Niechciany tytuł", [token] = "invalid" }, ct, omit: omitToken ? [token] : null);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(WithoutRequestToken(before), WithoutRequestToken(await ReadPageAsync(client, path, ct)));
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
            AssertContains(after, "Typ odrzucony", "Odczytano typ „Nieznany typ”, którego nie ma na liście.");
        }
        else
        {
            Assert.DoesNotContain("Typ odrzucony", after, StringComparison.Ordinal);
            AssertContains(after, type.Length == 0 ? "Bez typu" : $"</span>{type}</p>");
        }
        AssertContains(Row(await ReadPageAsync(client, "/", ct), "event", id), "2026-01-17");
    }

    [Fact]
    public async Task TheLastDayReasonIsShownAtItsOwnFieldApartFromTheOtherReasons()
    {
        var ct = TestContext.Current.CancellationToken;
        using var provider = new InventedProvider(UnusableLastDay(invalidTime: true));
        using var app = CreateHost(provider);
        using var client = app.CreateClient();
        var path = await AddNoteAsync(client, ct);

        AssertContains(await ReadPageAsync(client, path, ct), $"<p class=\"reason\">{TimeReason}</p>", $"<p class=\"reason\">{LastDayReason}</p>");
        var edit = await ReadPageAsync(client, path + "/edit", ct);
        AssertContains(edit, $"id=\"event-1-date-doubt\"><span class=\"uncertain\">Niepewna data</span> {TimeReason}</p>",
            $"<span class=\"uncertain\">Niepewny ostatni dzień</span> {LastDayDoubt}</p>");
        Assert.Single(Regex.Matches(edit, "id=\"event-1-end-date-doubt\"", RegexOptions.None, TimeSpan.FromSeconds(1)));
        Assert.Equal("events-hint event-1-date-doubt", DescribedBy(edit, "event-1-date"));
        Assert.Equal("events-hint event-1-end-date-doubt", DescribedBy(edit, "event-1-end-date"));
    }

    [Theory]
    [InlineData("18.01.2026", "16–18 stycznia 2026")]
    [InlineData("16.01.2026", ">16 stycznia</p>")]
    public async Task CorrectingOnlyTheLastDayClearsItsReasonAndKeepsTheOthers(string lastDay, string shown)
    {
        var ct = TestContext.Current.CancellationToken;
        using var provider = new InventedProvider(UnusableLastDay(invalidTime: true));
        using var app = CreateHost(provider);
        using var client = app.CreateClient();
        var path = await AddNoteAsync(client, ct);

        await SaveAsync(client, path, new() { ["event-1-end-date"] = lastDay }, ct);

        var detail = await ReadPageAsync(client, path, ct);
        AssertContains(detail, shown, TimeReason, "Część danych jest niepewna");
        Assert.DoesNotContain("Ostatni dzień:", detail, StringComparison.Ordinal);
        var edit = await ReadPageAsync(client, path + "/edit", ct);
        AssertContains(edit, $"name=\"event-1-end-date\" value=\"{lastDay}\"", TimeReason);
        Assert.DoesNotContain("Niepewny ostatni dzień", edit, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("18.01.2026")]
    [InlineData("16.01.2026")]
    public async Task CorrectingTheLastDayAsTheOnlyDoubtMakesTheItemCertain(string lastDay)
    {
        var ct = TestContext.Current.CancellationToken;
        using var provider = new InventedProvider(UnusableLastDay(invalidTime: false));
        using var app = CreateHost(provider);
        using var client = app.CreateClient();
        var path = await AddNoteAsync(client, ct);
        AssertContains(await ReadPageAsync(client, path, ct), "Część danych jest niepewna", LastDayReason);
        Assert.DoesNotContain("Niepewna data", await ReadPageAsync(client, path + "/edit", ct), StringComparison.Ordinal);

        await SaveAsync(client, path, new() { ["event-1-end-date"] = lastDay }, ct);

        Assert.DoesNotContain("Część danych jest niepewna", await ReadPageAsync(client, path, ct), StringComparison.Ordinal);
        using var scope = app.Services.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<HouseholdDbContext>();
        Assert.Null((await database.Events.IgnoreQueryFilters().SingleAsync(ct)).DateReason);
        Assert.Equal(SourceStatus.Succeeded, await database.Sources.IgnoreQueryFilters().Select(row => row.Status).SingleAsync(ct));
    }

    [Theory]
    [InlineData("event-1-time", "11:15")]
    [InlineData("event-1-name", "Oględziny auta")]
    public async Task CorrectingTheNameOrTimeKeepsTheLastDayReason(string field, string value)
    {
        var ct = TestContext.Current.CancellationToken;
        using var provider = new InventedProvider(UnusableLastDay(invalidTime: true));
        using var app = CreateHost(provider);
        using var client = app.CreateClient();
        var path = await AddNoteAsync(client, ct);

        await SaveAsync(client, path, new() { [field] = value }, ct);

        var detail = await ReadPageAsync(client, path, ct);
        AssertContains(detail, value, $"<p class=\"reason\">{LastDayReason}</p>", "Część danych jest niepewna");
        Assert.DoesNotContain(TimeReason, detail, StringComparison.Ordinal);
        var edit = await ReadPageAsync(client, path + "/edit", ct);
        AssertContains(edit, "Niepewny ostatni dzień", LastDayDoubt);
        Assert.DoesNotContain("Niepewna data", edit, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ARefusedLastDayKeepsItsReasonInTheFormAndOnTheItem()
    {
        var ct = TestContext.Current.CancellationToken;
        using var provider = new InventedProvider(UnusableLastDay(invalidTime: true));
        using var app = CreateHost(provider);
        using var client = app.CreateClient();
        var path = await AddNoteAsync(client, ct);
        var before = await ReadPageAsync(client, path, ct);
        var editPath = path + "/edit";
        var edit = await client.GetStringAsync(new Uri(editPath, UriKind.Relative), ct);

        using var response = await HomeClient.PostCorrectionAsync(client, editPath, edit, new() { ["event-1-end-date"] = "15.01.2026" }, ct);

        var returned = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync(ct));
        AssertContains(returned, "Nie zapisano poprawek", "name=\"event-1-end-date\" value=\"15.01.2026\"", "Niepewny ostatni dzień", LastDayDoubt);
        Assert.Equal("event-1-end-date-wrong events-hint event-1-end-date-doubt", DescribedBy(returned, "event-1-end-date"));
        AssertContains(before, LastDayReason);
        Assert.Equal(WithoutRequestToken(before), WithoutRequestToken(await ReadPageAsync(client, path, ct)));
    }

    [Fact]
    public async Task KeepsakeEligibilityUsesTheRowsThatWouldRemainAfterSave()
    {
        var ct = TestContext.Current.CancellationToken;
        using var provider = new InventedProvider(Policy);
        using var app = CreateHost(provider);
        using var client = app.CreateClient();
        var path = DetailPath(await HomeClient.UploadAsync(client, await File.ReadAllBytesAsync(HomeClient.FixturePath("image.png"), ct), "polisa.png", ct));
        var detail = await ReadPageAsync(client, path, ct);
        var eventId = Assert.Single(RowIds(detail, "event"));
        var paymentIds = RowIds(detail, "payment");

        await SaveAsync(client, path, new()
        {
            ["type"] = "Zdjęcia i pamiątki",
            ["event-1-remove"] = eventId,
            ["payment-1-remove"] = paymentIds[0],
            ["payment-2-remove"] = paymentIds[1],
        }, ct, ["event-1-id", "payment-1-id", "payment-2-id"]);

        detail = await ReadPageAsync(client, path, ct);
        AssertContains(detail, "Zdjęcia i pamiątki");
        Assert.Empty(RowIds(detail, "event"));
        Assert.Empty(RowIds(detail, "payment"));
        var editPath = path + "/edit";
        var edit = await client.GetStringAsync(new Uri(editPath, UriKind.Relative), ct);
        using var response = await HomeClient.PostCorrectionAsync(client, editPath, edit, new()
        {
            ["event-1-id"] = "",
            ["event-1-name"] = "Przegląd zdjęć",
            ["event-1-date"] = "19.01.2026",
            ["event-1-time"] = "",
            ["event-1-end-date"] = "",
        }, ct);
        AssertContains(WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync(ct)), "Nie zapisano poprawek", "tylko dla zdjęć bez wydarzeń i płatności");
        Assert.Equal(WithoutRequestToken(detail), WithoutRequestToken(await ReadPageAsync(client, path, ct)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RemovingAnUncertainRowClearsOnlyItsOwnReason(bool anotherReason)
    {
        var ct = TestContext.Current.CancellationToken;
        var reply = Policy.Replace("\"2026-01-16\", \"time\": \"10:30\", \"dateReason\": null",
            "null, \"time\": null, \"dateReason\": \"Rozmazana data przeglądu.\"", StringComparison.Ordinal);
        if (anotherReason)
        {
            reply = reply.Replace("\"amount\": 512, \"currency\": \"PLN\", \"amountReason\": null",
                "\"amount\": null, \"currency\": null, \"amountReason\": \"Nie widać drugiej raty.\"", StringComparison.Ordinal);
        }
        using var provider = new InventedProvider(reply);
        using var app = CreateHost(provider);
        using var client = app.CreateClient();
        var path = await AddNoteAsync(client, ct);
        var before = await ReadPageAsync(client, path, ct);
        AssertContains(before, "Część danych jest niepewna", "Rozmazana data przeglądu.");

        await SaveAsync(client, path, new()
        {
            ["event-1-remove"] = Assert.Single(RowIds(before, "event")),
            ["event-1-time"] = "To pole nie jest już sprawdzane",
        }, ct, ["event-1-id"]);

        var detail = await ReadPageAsync(client, path, ct);
        Assert.Empty(RowIds(detail, "event"));
        Assert.DoesNotContain("Rozmazana data przeglądu.", detail, StringComparison.Ordinal);
        Assert.Equal(anotherReason, detail.Contains("Część danych jest niepewna", StringComparison.Ordinal));
        Assert.Equal(anotherReason, detail.Contains("Nie widać drugiej raty.", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ANewEventWithALastDayIsOneRowWithBothDatesAndPrefillsBothDays(bool hasFacts)
    {
        var ct = TestContext.Current.CancellationToken;
        using var provider = new InventedProvider(Policy);
        using var app = CreateHost(hasFacts ? provider : null);
        using var client = app.CreateClient();
        var path = hasFacts
            ? await AddNoteAsync(client, ct)
            : $"/items/{HomeClient.ItemId(await HomeClient.UploadAsync(client, await File.ReadAllBytesAsync(HomeClient.FixturePath("image.png"), ct), "obóz.png", ct)):D}";
        var saved = RowIds(await ReadPageAsync(client, path, ct), "event");

        await SaveAsync(client, path, new()
        {
            ["event-2-id"] = "",
            ["event-2-name"] = "Zimowisko",
            ["event-2-date"] = "30.12.2026",
            ["event-2-time"] = "07:45",
            ["event-2-end-date"] = "02.01.2027",
        }, ct);

        var detail = await ReadPageAsync(client, path, ct);
        var id = Assert.Single(RowIds(detail, "event").Except(saved));
        AssertContains(Row(detail, "event", id), "Zimowisko", "30 grudnia 2026 – 2 stycznia 2027", "Początek:", "2026-12-30T07:45", "środa, 07:45");
        var edit = await ReadPageAsync(client, path + "/edit", ct);
        var slot = hasFacts ? "event-2" : "event-1";
        AssertContains(edit, $"name=\"{slot}-date\" value=\"30.12.2026\"", $"name=\"{slot}-end-date\" value=\"02.01.2027\"");
    }

    [Fact]
    public async Task AddingChangingAndClearingOnlyTheLastDayKeepsTheSameEvent()
    {
        var ct = TestContext.Current.CancellationToken;
        using var provider = new InventedProvider(Policy);
        using var app = CreateHost(provider);
        using var client = app.CreateClient();
        var path = await AddNoteAsync(client, ct);
        var before = await ReadPageAsync(client, path, ct);
        var id = Assert.Single(RowIds(before, "event"));

        foreach (var (typed, range) in new[] { ("18.01.2026", "16–18 stycznia 2026"), ("03.02.2026", "16 stycznia – 3 lutego 2026") })
        {
            await SaveAsync(client, path, new() { ["event-1-end-date"] = typed }, ct);

            var detail = await ReadPageAsync(client, path, ct);
            Assert.Equal(id, Assert.Single(RowIds(detail, "event")));
            AssertContains(Row(detail, "event", id), range, "<h3>Oględziny</h3>", "2026-01-16T10:30");
            AssertContains(await ReadPageAsync(client, path + "/edit", ct), $"name=\"event-1-end-date\" value=\"{typed}\"");
        }

        await SaveAsync(client, path, new() { ["event-1-end-date"] = "" }, ct);

        Assert.Equal(Row(before, "event", id), Row(await ReadPageAsync(client, path, ct), "event", id));
        AssertContains(await ReadPageAsync(client, path + "/edit", ct), "name=\"event-1-end-date\" value=\"\"");
    }

    [Fact]
    public async Task ALastDayEqualToTheFirstDayIsKeptInTheFormButShownAsOneDay()
    {
        var ct = TestContext.Current.CancellationToken;
        using var provider = new InventedProvider(Policy);
        using var app = CreateHost(provider);
        using var client = app.CreateClient();
        var path = await AddNoteAsync(client, ct);
        var before = await ReadPageAsync(client, path, ct);
        var id = Assert.Single(RowIds(before, "event"));

        await SaveAsync(client, path, new() { ["event-1-end-date"] = "16.01.2026" }, ct);

        Assert.Equal(Row(before, "event", id), Row(await ReadPageAsync(client, path, ct), "event", id));
        AssertContains(await ReadPageAsync(client, path + "/edit", ct), "name=\"event-1-end-date\" value=\"16.01.2026\"");
    }

    [Theory]
    [InlineData("event-1", "16.01.2026", "31.06.2026", "Data „31.06.2026” nie istnieje.")]
    [InlineData("event-1", "16.01.2026", "15.01.2026", "Ostatni dzień nie może być przed datą wydarzenia (16.01.2026).")]
    [InlineData("event-1", "", "18.01.2026", "Wpisz datę wydarzenia albo usuń ostatni dzień.")]
    [InlineData("event-2", "16.01.2026", "31.06.2026", "Data „31.06.2026” nie istnieje.")]
    [InlineData("event-2", "16.01.2026", "15.01.2026", "Ostatni dzień nie może być przed datą wydarzenia (16.01.2026).")]
    [InlineData("event-2", "", "18.01.2026", "Wpisz datę wydarzenia albo usuń ostatni dzień.")]
    public async Task AWrongLastDayIsExplainedAtItsFieldAndNothingIsSaved(string slot, string date, string lastDay, string error)
    {
        var ct = TestContext.Current.CancellationToken;
        using var provider = new InventedProvider(Policy);
        using var app = CreateHost(provider);
        using var client = app.CreateClient();
        var path = await AddNoteAsync(client, ct);
        await SaveAsync(client, path, new() { ["event-1-end-date"] = "17.01.2026" }, ct);
        var before = await ReadPageAsync(client, path, ct);
        var editPath = path + "/edit";
        var edit = await client.GetStringAsync(new Uri(editPath, UriKind.Relative), ct);
        var changes = new Dictionary<string, string>
        {
            [slot + "-name"] = "Zimowisko",
            [slot + "-date"] = date,
            [slot + "-time"] = "",
            [slot + "-end-date"] = lastDay,
            ["title"] = "Nie zapisuj tytułu",
        };
        if (slot == "event-2")
        {
            changes["event-2-id"] = "";
        }

        using var response = await HomeClient.PostCorrectionAsync(client, editPath, edit, changes, ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var returned = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync(ct));
        AssertContains(returned, "Nie zapisano poprawek", $"<a href=\"#{slot}-end-date\">Wydarzenie {slot[^1]}: ostatni dzień</a>",
            $"id=\"{slot}-end-date-wrong\">{error}", $"name=\"{slot}-date\" value=\"{date}\"", $"name=\"{slot}-end-date\" value=\"{lastDay}\"",
            "Zimowisko", "Nie zapisuj tytułu");
        Assert.Equal(WithoutRequestToken(before), WithoutRequestToken(await ReadPageAsync(client, path, ct)));
    }

    [Theory]
    [InlineData("event-1", false)]
    [InlineData("event-1", true)]
    [InlineData("event-2", false)]
    [InlineData("event-2", true)]
    public async Task AMissingOrRepeatedLastDayFieldRefusesTheWholeCorrection(string slot, bool repeated)
    {
        var ct = TestContext.Current.CancellationToken;
        using var provider = new InventedProvider(Policy);
        using var app = CreateHost(provider);
        using var client = app.CreateClient();
        var path = await AddNoteAsync(client, ct);
        var before = await ReadPageAsync(client, path, ct);
        var editPath = path + "/edit";
        var edit = await client.GetStringAsync(new Uri(editPath, UriKind.Relative), ct);
        var field = slot + "-end-date";

        using var response = await HomeClient.PostCorrectionAsync(client, editPath, edit, new()
        {
            ["event-2-id"] = "",
            ["event-2-name"] = "Zimowisko",
            ["event-2-date"] = "18.01.2026",
            ["event-2-time"] = "",
            ["event-2-end-date"] = "",
            ["title"] = "Nie zapisuj tytułu",
        }, ct, repeated ? null : [field], repeated ? [new(field, "19.01.2026")] : null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        AssertContains(WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync(ct)), "Formularz zawiera wpis z innej pozycji.");
        Assert.Equal(WithoutRequestToken(before), WithoutRequestToken(await ReadPageAsync(client, path, ct)));
    }

    [Fact]
    public async Task ARemovedEventIsDeletedWithoutCheckingItsLastDay()
    {
        var ct = TestContext.Current.CancellationToken;
        using var provider = new InventedProvider(Policy);
        using var app = CreateHost(provider);
        using var client = app.CreateClient();
        var path = await AddNoteAsync(client, ct);
        var id = Assert.Single(RowIds(await ReadPageAsync(client, path, ct), "event"));

        await SaveAsync(client, path, new() { ["event-1-remove"] = id, ["event-1-end-date"] = "31.06.2026" }, ct, ["event-1-id"]);

        Assert.Empty(RowIds(await ReadPageAsync(client, path, ct), "event"));
    }

    private const string TimeReason = "Odczytano nieprawidłową godzinę.";
    private const string LastDayReason = "Ostatni dzień: odczytano nieprawidłową datę.";
    private const string LastDayDoubt = "Odczytano nieprawidłową datę.";

    /// <summary>The policy with an event whose last day, and optionally time, can't be used.</summary>
    private static string UnusableLastDay(bool invalidTime) => Policy.Replace("\"time\": \"10:30\", \"dateReason\": null",
        $"\"time\": \"{(invalidTime ? "25:00" : "10:30")}\", \"dateReason\": null, \"endDate\": \"2026-01-32\", \"endDateReason\": null", StringComparison.Ordinal);

    private static string DescribedBy(string edit, string field) => Assert.Single(Regex.Matches(edit,
        $"<input id=\"{field}\"[^>]* aria-describedby=\"([^\"]*)\"", RegexOptions.None, TimeSpan.FromSeconds(1))).Groups[1].Value;

    private static string WithoutRequestToken(string html) => Regex.Replace(html, "name=\"__RequestVerificationToken\"[^>]*", "", RegexOptions.None, TimeSpan.FromSeconds(1));

    private static async Task SaveAsync(HttpClient client, string path, Dictionary<string, string> changes, CancellationToken ct, string[]? omit = null)
    {
        var editPath = path + "/edit";
        var edit = await client.GetStringAsync(new Uri(editPath, UriKind.Relative), ct);
        using var response = await HomeClient.PostCorrectionAsync(client, editPath, edit, changes, ct, omit);
        response.EnsureSuccessStatusCode();
        if (response.RequestMessage?.RequestUri?.AbsolutePath != path)
        {
            var returned = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync(ct));
            var notice = Regex.Match(returned, "<section class=\"notice problem\".*?</section>", RegexOptions.Singleline, TimeSpan.FromSeconds(1));
            Assert.Fail($"Expected a redirect to {path}. {notice.Value}");
        }
    }

    private static string CalendarSection(string home) => Assert.Single(Regex.Matches(home,
        "<section class=\"calendar\".*?</section>", RegexOptions.Singleline, TimeSpan.FromSeconds(1))).Value;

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
