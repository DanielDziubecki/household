using System.Net;
using System.Text.RegularExpressions;
using Household.Web.Data;
using Household.Web.Extraction;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace Household.Tests;

public sealed class TypeSuggestionTests : IAsyncLifetime
{
    private const string PetName = "Zwierzęta domowe";
    private const string PetDescription = "Wizyty u weterynarza, szkolenia i wydatki na zwierzęta.";
    private readonly PostgresFixture _postgres = new();

    public ValueTask InitializeAsync() => _postgres.InitializeAsync();
    public ValueTask DisposeAsync() => _postgres.DisposeAsync();

    [Fact]
    public async Task AcceptingTheSuggestionAddsTheTypeAndKeepsTheSourceEventAndPayment()
    {
        var ct = TestContext.Current.CancellationToken;
        var bytes = await File.ReadAllBytesAsync(HomeClient.FixturePath("image.png"), ct);
        var extractor = new InventedExtractor(DogCourse());
        using var app = CreateHost(extractor);
        using var client = app.CreateClient();
        var id = HomeClient.ItemId(await HomeClient.UploadAsync(client, bytes, "course.png", ct));
        var home = await HomeClient.DocumentsAsync(client, ct);
        var card = Card(home);
        Assert.Contains("Wydarzenia: 1. Płatności: 1.", card, StringComparison.Ordinal);
        Assert.Contains(PetName, card, StringComparison.Ordinal);
        Assert.Contains(PetDescription, card, StringComparison.Ordinal);
        Assert.Contains($"href=\"/sources/{id:D}\"", card, StringComparison.Ordinal);
        Assert.DoesNotContain(PetName, Options(card));
        await AssertFactsAsync();

        var confirmed = Decode(await HomeClient.PostTypeFormAsync(client, home, "Accept", id, [], ct));

        Assert.Contains($"Przypisano typ: {PetName}", confirmed, StringComparison.Ordinal);
        Assert.Contains("Nowy typ jest na liście", confirmed, StringComparison.Ordinal);
        Assert.DoesNotContain("untyped-label", confirmed, StringComparison.Ordinal);
        await AssertFactsAsync();
        var detail = Decode(await GetAsync(client, $"/items/{id:D}", ct));
        Assert.Contains($"</span>{PetName}</p>", detail, StringComparison.Ordinal);
        Assert.Equal(1, extractor.Calls);
        Assert.Equal([new ItemType(PetName, PetDescription)], await ApprovedAsync(app, ct));

        async Task AssertFactsAsync()
        {
            using var original = await client.GetAsync(new Uri($"/sources/{id:D}", UriKind.Relative), ct);
            Assert.Equal(bytes, await original.Content.ReadAsByteArrayAsync(ct));
            var page = await GetAsync(client, $"/items/{id:D}", ct);
            foreach (var (kind, title) in new[] { ("event", "Pierwsze zajęcia"), ("payment", "Wpłata za kurs") })
            {
                Assert.Matches($"id=\"{kind}-[0-9a-f-]{{36}}\" data-source=\"/sources/{id:D}\"", page);
                Assert.Contains(title, Decode(page), StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public async Task ItemWithoutEventsOrPaymentsWaitsInDokumentyWithEveryWayToDecide()
    {
        var ct = TestContext.Current.CancellationToken;
        using var app = CreateHost(new InventedExtractor(Untyped("Regulamin altany", new ItemType("Ogródek działkowy", "Regulaminy i prace na działce."))));
        using var client = app.CreateClient();
        await HomeClient.SubmitAsync(client, "Regulamin altany", null, ct);

        var home = await GetAsync(client, "/items", ct);

        var card = Card(home);
        Assert.Contains("Regulamin altany", card, StringComparison.Ordinal);
        Assert.Contains("Ogródek działkowy", card, StringComparison.Ordinal);
        Assert.Contains("Wydarzenia: 0. Płatności: 0.", card, StringComparison.Ordinal);
        Assert.Contains("Zaakceptuj typ", card, StringComparison.Ordinal);
        Assert.Contains("<summary class=\"button\">Popraw</summary>", card, StringComparison.Ordinal);
        Assert.Contains("<summary class=\"button\">Wybierz istniejący typ</summary>", card, StringComparison.Ordinal);
        var notePath = Regex.Match(card, "href=\"(/notes/[0-9a-f-]{36})\"", RegexOptions.None, TimeSpan.FromSeconds(1)).Groups[1].Value;
        Assert.Contains("Regulamin altany", Decode(await GetAsync(client, notePath, ct)), StringComparison.Ordinal);
        var calendar = Decode(await GetAsync(client, "/", ct));
        Assert.DoesNotContain("untyped-label", calendar, StringComparison.Ordinal);
        Assert.Contains("Nie ma jeszcze żadnych wydarzeń.", calendar, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PendingRefreshMarksOnlyTheSubmittedDocumentAsNew()
    {
        var ct = TestContext.Current.CancellationToken;
        using var app = CreateHost(new InventedExtractor(Untyped("Przegląd komina", null), Untyped("Czyszczenie komina", null)));
        using var client = app.CreateClient();
        var first = HomeClient.ItemId(await HomeClient.SubmitAsync(client, "Notatka o pierwszym przeglądzie", null, ct));
        var second = HomeClient.ItemId(await HomeClient.SubmitAsync(client, "Notatka o drugim przeglądzie", null, ct));

        var pending = Card(await HomeClient.DocumentsAsync(client, ct, $"?submitted={second:D}"));

        var rows = pending.Split("<details class=\"pending\"", StringSplitOptions.None);
        var submitted = Assert.Single(rows, row => row.Contains($"data-type-item=\"{second:D}\"", StringComparison.Ordinal));
        var earlier = Assert.Single(rows, row => row.Contains($"data-type-item=\"{first:D}\"", StringComparison.Ordinal));
        Assert.Contains(">Nowe</span>", submitted, StringComparison.Ordinal);
        Assert.DoesNotContain(">Nowe</span>", earlier, StringComparison.Ordinal);
        Assert.DoesNotContain(">Nowe</span>", Card(await HomeClient.DocumentsAsync(client, ct)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task EditedSuggestionAddsOnlyTheEditedNameAndDescription()
    {
        var ct = TestContext.Current.CancellationToken;
        using var app = CreateHost(new InventedExtractor(DogCourse()));
        using var client = app.CreateClient();
        var (home, id) = await UploadAsync(client, ct);

        var confirmed = await HomeClient.PostTypeFormAsync(client, home, "Approve", id,
            new() { ["name"] = "  Pies i kot ", ["description"] = "Weterynarz,\r\nkarma i szkolenia." }, ct);

        Assert.Contains("Przypisano typ: Pies i kot", Decode(confirmed), StringComparison.Ordinal);
        Assert.Equal([new ItemType("Pies i kot", "Weterynarz, karma i szkolenia.")], await ApprovedAsync(app, ct));
    }

    [Fact]
    public async Task NameWithDistinctInternalSpacingCanBeApprovedAndPicked()
    {
        const string name = "Dom  i naprawy";
        const string description = "Sprawy wspólnoty mieszkaniowej.";
        var ct = TestContext.Current.CancellationToken;
        using var app = CreateHost(new InventedExtractor(DogCourse(), Untyped("Uchwała wspólnoty", null)));
        using var client = app.CreateClient();
        var (home, id) = await UploadAsync(client, ct);

        var confirmed = await HomeClient.PostTypeFormAsync(client, home, "Approve", id,
            new() { ["name"] = $" {name} ", ["description"] = description }, ct);

        Assert.Contains($"Przypisano typ: {name}", Decode(confirmed), StringComparison.Ordinal);
        Assert.Equal([new ItemType(name, description)], await ApprovedAsync(app, ct));
        var (next, nextId) = await UploadAsync(client, ct);
        var picker = Card(next);
        Assert.Contains("Dom i naprawy", Options(picker));
        var option = Assert.Single(Regex.Matches(picker, $"<option value=\"([^\"]+)\">{name}</option>", RegexOptions.None, TimeSpan.FromSeconds(1)));
        var picked = await HomeClient.PostTypeFormAsync(client, next, "Pick", nextId, new() { ["chosenType"] = option.Groups[1].Value }, ct);
        Assert.Contains($"Przypisano typ: {name}", Decode(picked), StringComparison.Ordinal);
        Assert.Equal([new ItemType(name, description)], await ApprovedAsync(app, ct));
    }

    [Theory]
    [InlineData("Accept")]
    [InlineData("Approve")]
    public async Task NameWithControlCharactersIsSavedAsSpacesAndCanBePicked(string handler)
    {
        const string suppliedName = "  Zajęcia\npoza\tszkołą  ";
        const string displayName = "Zajęcia poza szkołą";
        const string description = "Zajęcia dodatkowe i wycieczki.";
        var ct = TestContext.Current.CancellationToken;
        using var app = CreateHost(new InventedExtractor(
            Untyped("Wycieczka", new ItemType(handler == "Accept" ? suppliedName : "Wycieczki", description)),
            Untyped("Warsztaty", null)));
        using var client = app.CreateClient();
        var (home, id) = await UploadAsync(client, ct);

        var confirmed = await HomeClient.PostTypeFormAsync(client, home, handler, id,
            handler == "Accept" ? [] : new() { ["name"] = suppliedName, ["description"] = description }, ct);

        Assert.Contains($"Przypisano typ: {displayName}", Decode(confirmed), StringComparison.Ordinal);
        var (next, nextId) = await UploadAsync(client, ct);
        var option = Assert.Single(Regex.Matches(Card(next), $"<option value=\"([^\"]+)\">{displayName}</option>", RegexOptions.None, TimeSpan.FromSeconds(1)));
        var picked = await HomeClient.PostTypeFormAsync(client, next, "Pick", nextId, new() { ["chosenType"] = option.Groups[1].Value }, ct);
        Assert.Contains($"Przypisano typ: {displayName}", Decode(picked), StringComparison.Ordinal);
        Assert.DoesNotContain("untyped-label", Decode(picked), StringComparison.Ordinal);
    }

    [Fact]
    public async Task PickingAnExistingTypeResolvesOnlyThatItemAndAddsNoType()
    {
        var ct = TestContext.Current.CancellationToken;
        using var app = CreateHost(new InventedExtractor(DogCourse(), Untyped("Próba chóru", new ItemType("Hobby", "Zajęcia domowników."))));
        using var client = app.CreateClient();
        var (_, dogId) = await UploadAsync(client, ct);
        var (home, choirId) = await UploadAsync(client, ct);
        Assert.NotEqual(dogId, choirId);

        var confirmed = await HomeClient.PostTypeFormAsync(client, home, "Pick", choirId, new() { ["chosenType"] = "Umowy" }, ct);

        Assert.Contains("Przypisano typ: Umowy", Decode(confirmed), StringComparison.Ordinal);
        Assert.DoesNotContain("Nowy typ jest na liście", Decode(confirmed), StringComparison.Ordinal);
        Assert.Contains("Kurs dla psa", Card(confirmed), StringComparison.Ordinal);
        Assert.DoesNotContain("Próba chóru", Card(confirmed), StringComparison.Ordinal);
        Assert.Empty(await ApprovedAsync(app, ct));
    }

    [Theory]
    [InlineData("Nieistniejący typ")]
    [InlineData("")]
    public async Task UnknownChoiceIsRefusedInPolishAndTheItemStaysUntyped(string choice)
    {
        var ct = TestContext.Current.CancellationToken;
        using var app = CreateHost(new InventedExtractor(DogCourse()));
        using var client = app.CreateClient();
        var (home, id) = await UploadAsync(client, ct);

        var refused = await HomeClient.PostTypeFormAsync(client, home, "Pick", id, new() { ["chosenType"] = choice }, ct);

        Assert.Contains("Tego typu nie ma na liście. Wybierz inny.", Card(refused), StringComparison.Ordinal);
        Assert.Contains("Kurs dla psa", Card(await GetAsync(client, "/items", ct)), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("", "Opis.", "Wpisz nazwę typu.")]
    [InlineData("Pies", " ", "Wpisz krótki opis.")]
    [InlineData("bez typu", "Opis.", "Nazwy „Bez typu” nie można użyć.")]
    [InlineData(" INNE ", "Opis.", "Nazwy „Inne” nie można użyć.")]
    [InlineData("other", "Opis.", "Nazwy „Other” nie można użyć.")]
    [InlineData(" zdrowie ", "Opis.", "Typ „Zdrowie” już istnieje.")]
    public async Task InvalidApprovalExplainsWhyKeepsTheTextAndChangesNothing(string name, string description, string reason)
    {
        var ct = TestContext.Current.CancellationToken;
        using var app = CreateHost(new InventedExtractor(DogCourse()));
        using var client = app.CreateClient();
        var (home, id) = await UploadAsync(client, ct);

        var refused = Card(await HomeClient.PostTypeFormAsync(client, home, "Approve", id,
            new() { ["name"] = name, ["description"] = description }, ct));

        Assert.Contains(reason, refused, StringComparison.Ordinal);
        Assert.Contains($"value=\"{name}\"", refused, StringComparison.Ordinal);
        Assert.Contains("aria-invalid=\"true\"", refused, StringComparison.Ordinal);
        Assert.Empty(await ApprovedAsync(app, ct));
        Assert.Contains("Kurs dla psa", Card(await GetAsync(client, "/items", ct)), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Accept")]
    [InlineData("Approve")]
    public async Task NameApprovedForAnotherItemAfterTheFormOpenedIsRefused(string handler)
    {
        var ct = TestContext.Current.CancellationToken;
        using var app = CreateHost(new InventedExtractor(DogCourse(), Untyped("Szczepienie kota", new ItemType(PetName.ToUpperInvariant(), "Szczepienia."))));
        using var client = app.CreateClient();
        var (_, firstId) = await UploadAsync(client, ct);
        var (openedForm, secondId) = await UploadAsync(client, ct);
        await HomeClient.PostTypeFormAsync(client, openedForm, "Accept", firstId, [], ct);

        var refused = Card(await HomeClient.PostTypeFormAsync(client, openedForm, handler, secondId,
            handler == "Accept" ? [] : new() { ["name"] = PetName.ToUpperInvariant(), ["description"] = "Szczepienia." }, ct));

        Assert.Contains($"Typ „{PetName}” już istnieje.", refused, StringComparison.Ordinal);
        Assert.Contains("Szczepienie kota", refused, StringComparison.Ordinal);
        Assert.Contains(PetName, Options(refused));
        Assert.Equal([new ItemType(PetName, PetDescription)], await ApprovedAsync(app, ct));

        var resolved = await HomeClient.PostTypeFormAsync(client, await GetAsync(client, "/items", ct), "Pick", secondId, new() { ["chosenType"] = PetName }, ct);
        Assert.Contains($"Przypisano typ: {PetName}", Decode(resolved), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Accept", PetName, PetDescription)]
    [InlineData("Approve", "Opieka nad psem", "Szkolenia i leczenie.")]
    [InlineData("Pick", "Zdrowie", null)]
    public async Task EnhancedAssignmentConfirmsTheTypeEvenAfterTheLastItem(string handler, string type, string? description)
    {
        var ct = TestContext.Current.CancellationToken;
        using var app = CreateHost(new InventedExtractor(DogCourse(), Untyped("Kolejna wizyta", null)));
        using var client = app.CreateClient();
        var (home, id) = await UploadAsync(client, ct);
        var before = Options(Card(home));
        var fields = handler switch
        {
            "Approve" => new Dictionary<string, string> { ["name"] = type, ["description"] = description ?? "" },
            "Pick" => new() { ["chosenType"] = type },
            _ => [],
        };

        var assigned = Decode(await HomeClient.PostTypeFormAsync(client, home, handler, id, fields, ct, enhanced: true));

        Assert.Contains("id=\"types\" data-type-outcome=\"assigned\"", assigned, StringComparison.Ordinal);
        Assert.Contains($"Przypisano typ: {type}", assigned, StringComparison.Ordinal);
        Assert.Contains($"href=\"/items/{id:D}\">Zobacz odczytane dane", assigned, StringComparison.Ordinal);
        Assert.DoesNotContain("untyped-label", assigned, StringComparison.Ordinal);
        Assert.Contains($"</span>{type}</p>", Decode(await GetAsync(client, $"/items/{id:D}", ct)), StringComparison.Ordinal);
        var (nextHome, _) = await UploadAsync(client, ct);
        var expected = handler == "Pick" ? before : before.Append(type);
        Assert.Equal(expected.Order(), Options(Card(nextHome)).Order());
    }

    [Theory]
    [InlineData("Approve")]
    [InlineData("Pick")]
    [InlineData("Accept")]
    public async Task EnhancedRefusalKeepsTheItemUntypedAndShowsTheReasonBesideTheAction(string handler)
    {
        var ct = TestContext.Current.CancellationToken;
        using var app = CreateHost(new InventedExtractor(DogCourse(), Untyped("Szczepienie kota", new ItemType(PetName, "Szczepienia."))));
        using var client = app.CreateClient();
        var (_, firstId) = await UploadAsync(client, ct);
        var (beforeApproval, id) = await UploadAsync(client, ct);
        await HomeClient.PostTypeFormAsync(client, beforeApproval, "Accept", firstId, [], ct);
        var afterApproval = await GetAsync(client, "/items", ct);
        Assert.Matches($"<option[^>]*selected[^>]*>{PetName}</option>", Decode(afterApproval));
        var fields = handler switch
        {
            "Approve" => new Dictionary<string, string> { ["name"] = "Inne", ["description"] = "Szczepienia i wydatki." },
            "Pick" => new() { ["chosenType"] = "" },
            _ => [],
        };

        var refused = Decode(await HomeClient.PostTypeFormAsync(client, handler == "Accept" ? beforeApproval : afterApproval, handler, id, fields, ct, enhanced: true));

        Assert.Contains("id=\"types\" data-type-outcome=\"refused\"", refused, StringComparison.Ordinal);
        Assert.DoesNotContain("Przypisano typ:", refused, StringComparison.Ordinal);
        var card = Card(refused);
        var key = id.ToString("N");
        if (handler == "Approve")
        {
            Assert.Contains("value=\"Inne\"", card, StringComparison.Ordinal);
            Assert.Contains("Szczepienia i wydatki.</textarea>", card, StringComparison.Ordinal);
            Assert.Contains($"aria-describedby=\"name-{key}-wrong\"", card, StringComparison.Ordinal);
            Assert.Contains("Nazwy „Inne” nie można użyć.", card, StringComparison.Ordinal);
        }
        else if (handler == "Pick")
        {
            Assert.DoesNotMatch($"<option[^>]*selected[^>]*>{PetName}</option>", card);
            Assert.Contains("<option value=\"\" selected=\"selected\">Wybierz z listy", card, StringComparison.Ordinal);
            Assert.Contains($"aria-describedby=\"pick-{key}-wrong\"", card, StringComparison.Ordinal);
            Assert.Contains("Tego typu nie ma na liście. Wybierz inny.", card, StringComparison.Ordinal);
        }
        else
        {
            Assert.Contains($"Typ „{PetName}” już istnieje.", card, StringComparison.Ordinal);
        }
        var readback = Card(await GetAsync(client, "/items", ct));
        Assert.Contains("Szczepienie kota", readback, StringComparison.Ordinal);
        Assert.Equal(Options(Card(afterApproval)), Options(readback));
    }

    [Fact]
    public async Task ApprovalWithoutAnAntiforgeryTokenChangesNothing()
    {
        var ct = TestContext.Current.CancellationToken;
        using var app = CreateHost(new InventedExtractor(DogCourse()));
        using var client = app.CreateClient();
        var (home, id) = await UploadAsync(client, ct);

        using var empty = new FormUrlEncodedContent([]);
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri($"/items?id={id:D}&handler=Accept", UriKind.Relative)) { Content = empty };
        request.Headers.Add("X-Household-Region", "types");
        using var response = await client.SendAsync(request, ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var readback = Card(await GetAsync(client, "/items", ct));
        Assert.Contains("Kurs dla psa", readback, StringComparison.Ordinal);
        Assert.Equal(Options(Card(home)), Options(readback));
    }

    [Fact]
    public async Task ItemsAfterTheSecondWaitInAGroupThatOpensWhenOneIsRefused()
    {
        var ct = TestContext.Current.CancellationToken;
        using var app = CreateHost(new InventedExtractor(Untyped("Najstarszy", null), Untyped("Środkowy", null), Untyped("Najnowszy", null)));
        using var client = app.CreateClient();
        var (_, oldestId) = await UploadAsync(client, ct);
        await UploadAsync(client, ct);
        var (home, _) = await UploadAsync(client, ct);
        var card = Card(home);
        Assert.Matches("(?s)Najnowszy.*Środkowy.*<details class=\"rest\">\\s*<summary>Pozostałe bez typu: 1<.*Najstarszy", card);

        var refused = Card(await HomeClient.PostTypeFormAsync(client, home, "Approve", oldestId, new() { ["name"] = "", ["description"] = "" }, ct));

        Assert.Matches("<details class=\"rest\" open(=\"open\")?>", refused);
    }

    [Theory]
    [InlineData("Accept")]
    [InlineData("Approve")]
    [InlineData("Pick")]
    public async Task NativeDecisionReturnsToTheSameFilteredListEvenWhenTheChosenTypeDiffers(string handler)
    {
        var ct = TestContext.Current.CancellationToken;
        using var app = CreateHost(new InventedExtractor(HealthVisit(), DogCourse()));
        using var client = app.CreateClient();
        await UploadAsync(client, ct);
        var (_, id) = await UploadAsync(client, ct);
        var filtered = await HomeClient.DocumentsAsync(client, ct, HealthFilters);

        var confirmed = Decode(await HomeClient.PostTypeFormAsync(client, filtered, handler, id, Decision(handler, "Umowy"), ct));

        Assert.Contains("Przypisano typ: ", confirmed, StringComparison.Ordinal);
        Assert.Contains($"href=\"/items/{id:D}\">Zobacz odczytane dane", confirmed, StringComparison.Ordinal);
        AssertHealthList(confirmed);
        Assert.Equal(0, WaitingCount(confirmed));
    }

    [Theory]
    [InlineData("Accept")]
    [InlineData("Approve")]
    [InlineData("Pick")]
    public async Task NativeRefusalReopensTheRowInTheSameFilteredListWithTheSubmittedFields(string handler)
    {
        var ct = TestContext.Current.CancellationToken;
        using var app = CreateHost(new InventedExtractor(HealthVisit(), DogCourse(), DogCourse()));
        using var client = app.CreateClient();
        await UploadAsync(client, ct);
        var (_, firstId) = await UploadAsync(client, ct);
        var (_, id) = await UploadAsync(client, ct);
        var filtered = await HomeClient.DocumentsAsync(client, ct, HealthFilters);
        // The suggested name is taken by the time the second form is sent.
        await HomeClient.PostTypeFormAsync(client, filtered, "Accept", firstId, [], ct);

        var refused = Decode(await HomeClient.PostTypeFormAsync(client, filtered, handler, id, Decision(handler, "Nieznany typ"), ct));

        var row = Regex.Match(refused, $"<details class=\"pending\"[^>]*data-type-item=\"{id:D}\"[^>]*>", RegexOptions.None, TimeSpan.FromSeconds(1)).Value;
        Assert.Contains(" open", row, StringComparison.Ordinal);
        Assert.Contains("class=\"wrong\"", Card(refused), StringComparison.Ordinal);
        if (handler == "Approve")
        {
            Assert.Contains($"value=\"{PetName}\"", Card(refused), StringComparison.Ordinal);
            Assert.Contains("Poprawiony opis.</textarea>", Card(refused), StringComparison.Ordinal);
        }
        else if (handler == "Pick")
        {
            Assert.Contains("<option value=\"Nieznany typ\" selected", Card(refused), StringComparison.Ordinal);
        }
        AssertHealthList(refused);
        Assert.Equal(1, WaitingCount(refused));
        Assert.Matches("action=\"/items\\?[^\"]*q=wizyta[^\"]*type=Zdrowie", refused);
    }

    [Fact]
    public async Task EnhancedAnswerBringsTheRowsTheFilteredListAndTheCountTogether()
    {
        var ct = TestContext.Current.CancellationToken;
        using var app = CreateHost(new InventedExtractor(HealthVisit(), DogCourse()));
        using var client = app.CreateClient();
        await UploadAsync(client, ct);
        var (_, id) = await UploadAsync(client, ct);
        var filtered = await HomeClient.DocumentsAsync(client, ct, HealthFilters);

        var refused = Decode(await HomeClient.PostTypeFormAsync(client, filtered, "Pick", id, new() { ["chosenType"] = "" }, ct, enhanced: true));
        AssertHealthList(refused);
        Assert.Equal(1, WaitingCount(refused));

        var assigned = Decode(await HomeClient.PostTypeFormAsync(client, filtered, "Pick", id, new() { ["chosenType"] = "Umowy" }, ct, enhanced: true));
        AssertHealthList(assigned);
        Assert.Equal(0, WaitingCount(assigned));
        Assert.DoesNotContain("class=\"assigned\" role", assigned, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheCountOnEveryPageIncludesCollapsedItemsAndIgnoresFiltersAndItemsThatWaitForNothing()
    {
        var ct = TestContext.Current.CancellationToken;
        using var app = CreateHost(new InventedExtractor(HealthVisit(), Untyped("Pierwszy", null), Untyped("Drugi", null), Untyped("Trzeci", null)));
        using var client = app.CreateClient();
        var (empty, typedId) = await UploadAsync(client, ct);
        Assert.Equal(0, WaitingCount(empty));
        for (var i = 0; i < 3; i++)
        {
            await UploadAsync(client, ct);
        }
        using (var scope = app.Services.CreateScope())
        {
            var database = scope.ServiceProvider.GetRequiredService<HouseholdDbContext>();
            var rejected = new StoredSource { Id = Guid.NewGuid(), Note = "Odrzucony typ", IntakeAt = DateTimeOffset.UtcNow };
            database.Sources.AddRange(rejected, new StoredSource { Id = Guid.NewGuid(), Note = "Bez danych", IntakeAt = DateTimeOffset.UtcNow });
            database.Items.Add(new ItemFacts(rejected.Id, null, "Typ spoza listy", "Odrzucony", null, """{"People":[],"Dates":[],"Amounts":[]}"""));
            await database.SaveChangesAsync(ct);
        }

        foreach (var path in new[] { "/", "/payments", "/items", "/items" + HealthFilters, "/items?q=nic-takiego", $"/items/{typedId:D}", $"/items/{typedId:D}/edit" })
        {
            Assert.Equal(3, WaitingCount(Decode(await GetAsync(client, path, ct))));
        }
        var documents = await HomeClient.DocumentsAsync(client, ct);
        Assert.Equal(3, Regex.Count(documents, "<details class=\"pending\"", RegexOptions.None, TimeSpan.FromSeconds(1)));
        Assert.DoesNotContain("Odrzucony", Card(documents), StringComparison.Ordinal);
    }

    [Fact]
    public async Task SuggestionMarkupIsShownAsText()
    {
        var ct = TestContext.Current.CancellationToken;
        using var app = CreateHost(new InventedExtractor(Untyped("Notatka", new ItemType("<b>Pies</b>", "<script>alert(1)</script>"))));
        using var client = app.CreateClient();

        var (home, _) = await UploadAsync(client, ct);

        Assert.DoesNotContain("<b>Pies</b>", home, StringComparison.Ordinal);
        Assert.DoesNotContain("<script>alert", home, StringComparison.Ordinal);
        Assert.Contains("<b>Pies</b>", Card(home), StringComparison.Ordinal);
    }

    [Fact]
    public async Task UpgradeKeepsSourcesFactsAndBuiltInAssignmentsAndNeedsNoSetup()
    {
        var ct = TestContext.Current.CancellationToken;
        var typedId = Guid.NewGuid();
        var untypedId = Guid.NewGuid();
        var options = new DbContextOptionsBuilder<HouseholdDbContext>().UseNpgsql(_postgres.ConnectionString).Options;
        await using (var oldDatabase = new HouseholdDbContext(options))
        {
            await oldDatabase.GetService<IMigrator>().MigrateAsync("20261228093452_AddExtractedItemFacts", ct);
        }
        await using (var connection = new NpgsqlConnection(_postgres.ConnectionString))
        {
            await connection.OpenAsync(ct);
            using var seed = new NpgsqlCommand("""
                INSERT INTO sources ("Id", "Note", "IntakeAt", "Status") VALUES
                    (@typed, 'Stara polisa', '2026-01-13 10:00:00+00', 'Succeeded'), (@untyped, 'Stary kurs', '2026-01-13 11:00:00+00', 'Succeeded');
                INSERT INTO item_facts ("SourceId", "TypeName", "Title", "OtherFactsJson") VALUES
                    (@typed, 'Ubezpieczenia', 'Polisa auta', '{"People":["Marta Testowa"],"Dates":[],"Amounts":[]}'),
                    (@untyped, NULL, 'Kurs sprzed zmiany', '{"People":[],"Dates":[],"Amounts":[]}');
                INSERT INTO events ("Id", "SourceId", "Title", "Date") VALUES (gen_random_uuid(), @typed, 'Stare oględziny', '2026-01-17');
                INSERT INTO payments ("Id", "SourceId", "Title", "Date", "Amount", "Currency")
                    VALUES (gen_random_uuid(), @typed, 'Stara rata', '2026-01-20', 642, 'PLN');
                """, connection);
            seed.Parameters.AddWithValue("typed", typedId);
            seed.Parameters.AddWithValue("untyped", untypedId);
            await seed.ExecuteNonQueryAsync(ct);
        }

        using var app = CreateHost(new InventedExtractor());
        using var client = app.CreateClient();
        var home = await GetAsync(client, "/items", ct);

        Assert.Contains("Dodaj do kalendarza", await GetAsync(client, HomeClient.AddPath, ct), StringComparison.Ordinal);
        var card = Card(home);
        Assert.Contains("Kurs sprzed zmiany", card, StringComparison.Ordinal);
        Assert.Contains("Brak propozycji", card, StringComparison.Ordinal);
        Assert.DoesNotContain("Polisa auta", card, StringComparison.Ordinal);
        Assert.DoesNotContain("Zaakceptuj typ", card, StringComparison.Ordinal);
        Assert.Equal(
            ["Rachunki i płatności", "Umowy", "Ubezpieczenia", "Gwarancje i zakupy", "Zdrowie", "Szkoła i przedszkole",
             "Samochód", "Dom i naprawy", "Urzędy i podatki", "Podróże", "Zdjęcia i pamiątki"], Options(card));
        var detail = Decode(await GetAsync(client, $"/items/{typedId:D}", ct));
        foreach (var fact in new[] { "Ubezpieczenia", "Polisa auta", "Marta Testowa", "Stare oględziny", "Stara rata", "642,00\u00a0zł" })
        {
            Assert.Contains(fact, detail, StringComparison.Ordinal);
        }
        Assert.Contains("Stara polisa", Decode(await GetAsync(client, $"/notes/{typedId:D}", ct)), StringComparison.Ordinal);
    }

    private const string HealthFilters = "?q=wizyta&type=Zdrowie";

    private static ExtractedItem HealthVisit() => new("Zdrowie", null, "Wizyta kontrolna", null, [], [], [], [], []);

    private static Dictionary<string, string> Decision(string handler, string choice) => handler switch
    {
        "Approve" => new() { ["name"] = PetName, ["description"] = "Poprawiony opis." },
        "Pick" => new() { ["chosenType"] = choice },
        _ => [],
    };

    private static void AssertHealthList(string documents)
    {
        Assert.Contains("name=\"q\" value=\"wizyta\"", documents, StringComparison.Ordinal);
        Assert.Contains("<option value=\"Zdrowie\" selected=\"selected\">Zdrowie</option>", documents, StringComparison.Ordinal);
        Assert.Contains("Znaleziono: 1", documents, StringComparison.Ordinal);
        Assert.Contains("Wizyta kontrolna</a></h3>", documents, StringComparison.Ordinal);
    }

    /// <summary>The number on Dokumenty in the shared navigation; no element means none.</summary>
    private static int WaitingCount(string page)
    {
        var count = Regex.Match(page, "<span class=\"count\"><span aria-hidden=\"true\">(\\d+)</span><span class=\"vh\">, bez typu: (\\d+)</span>", RegexOptions.None, TimeSpan.FromSeconds(1));
        Assert.Equal(count.Groups[1].Value, count.Groups[2].Value);
        return count.Success ? int.Parse(count.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) : 0;
    }

    private static ExtractedItem DogCourse() => new(null, null, "Kurs dla psa", null, [], [], [],
        [new("Pierwsze zajęcia", new DateOnly(2027, 1, 9), new TimeOnly(10, 0), null)],
        [new("Wpłata za kurs", new DateOnly(2027, 1, 5), null, 240, "PLN", null)],
        TypeSuggestion: new ItemType(PetName, PetDescription));

    private static ExtractedItem Untyped(string title, ItemType? suggestion) => new(null, null, title, null, [], [], [], [], [], TypeSuggestion: suggestion);

    private IntakeHost CreateHost(InventedExtractor extractor) => new(_postgres.ConnectionString, services =>
        services.AddSingleton<IEventExtractor>(extractor));

    /// <summary>Saves an item on Dodaj, then opens the page that lists the types to decide.</summary>
    private static async Task<(string Home, Guid Id)> UploadAsync(HttpClient client, CancellationToken ct)
    {
        var receipt = await HomeClient.UploadAsync(client, await File.ReadAllBytesAsync(HomeClient.FixturePath("image.png"), ct), "item.png", ct);
        return (await HomeClient.DocumentsAsync(client, ct), HomeClient.ItemId(receipt));
    }

    private static Task<string> GetAsync(HttpClient client, string path, CancellationToken ct) =>
        client.GetStringAsync(new Uri(path, UriKind.Relative), ct);

    private static string Decode(string html) => WebUtility.HtmlDecode(html);

    private static string Card(string home) => Decode(Assert.Single(Regex.Matches(home,
        "<section[^>]*aria-labelledby=\"untyped-label\"[^>]*>(.*?)</section>", RegexOptions.Singleline, TimeSpan.FromSeconds(1))).Groups[1].Value);

    /// <summary>The types offered by the first picker in the card.</summary>
    private static string[] Options(string card) => Regex.Matches(card[..card.IndexOf("</select>", StringComparison.Ordinal)],
        "<option(?! value=\"\")[^>]*>([^<]+)</option>", RegexOptions.None, TimeSpan.FromSeconds(1)).Select(match => match.Groups[1].Value).ToArray();

    private static async Task<ItemType[]> ApprovedAsync(IntakeHost app, CancellationToken ct)
    {
        using var scope = app.Services.CreateScope();
        var catalog = await scope.ServiceProvider.GetRequiredService<ItemTypeStore>().LoadCatalogAsync(ct);
        return catalog.Types.Skip(new TypeCatalog([]).Types.Count).ToArray();
    }

    private sealed class InventedExtractor(params ExtractedItem[] items) : IEventExtractor
    {
        public int Calls { get; private set; }

        public Task<ExtractionResult> ExtractAsync(byte[] bytes, string mediaType, DateOnly intakeDay, TypeCatalog catalog, CancellationToken cancellationToken) =>
            Task.FromResult(new ExtractionResult(SourceStatus.Succeeded, items[Calls++]));
    }
}
