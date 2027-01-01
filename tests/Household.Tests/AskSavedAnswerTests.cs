using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Household.Web.Data;
using Household.Web.Extraction;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Household.Tests.PublicPageFetcherTests;

namespace Household.Tests;

[Trait("Category", "Integration")]
public sealed class AskSavedAnswerTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    internal const string Question = "O której jest przegląd komina?";
    private const string CampQuestion = "co zabrać na obóz";
    private const string CampNote = "Na obóz trzeba zabrać śpiwór i kalosze.";
    internal const string SavePath = "/ask?handler=SaveAnswer";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task VerifiedAnswerSavesAsACompletedLiteralNoteWithInternalLinksAndNoIntake()
    {
        const string answer = "Przegląd komina jest o 10:30. <b>Plan</b> http://workshop.example/test";
        var google = new AuthTests.FakeGoogle();
        var database = postgres.NewDatabase();
        var extractor = new CountReading();
        await using var page = new PageServer((_, _) => Reply(200, "<p>Workshop page</p>"u8.ToArray(), "Content-Type: text/html\r\n"));
        var router = new AskTransport();
        await using var app = Host(database, google, router, services =>
        {
            services.AddSingleton<IEventExtractor>(extractor);
            services.AddSingleton(LocalNetwork(page));
        });
        using var owner = new AuthTests.Browser(app);
        await SignInOwnerAsync(google, owner);
        var note = await HomeAskTests.SeedAsync(database, OwnerPrivacyTests.OwnerSubject, false, answer);
        const string workshop = "Na przegląd komina trzeba przynieść protokół.";
        var snapshot = await HomeAskTests.SeedAsync(database, OwnerPrivacyTests.OwnerSubject, false, "Wskazówki serwisu", workshop);
        router.Respond = (data, _) => Task.FromResult(AskTransport.Completion(answer, null,
            (AskTransport.Reference(data, answer), "o 10:30"), (AskTransport.Reference(data, workshop), workshop)));

        var result = await AskAsync(owner);
        Assert.Contains("Wszystkie zapisane: 2", await owner.ReadAsync("/items"), StringComparison.Ordinal);
        Assert.Contains("Zapisz jako notatkę", WebUtility.HtmlDecode(result), StringComparison.Ordinal);
        var aiRequests = router.Requests.Count;
        var saved = await SaveAsync(owner, Payload(result), new()
        {
            ["title"] = "Podmieniony tytuł",
            ["question"] = "Podmienione pytanie?",
            ["answer"] = "Podmieniona odpowiedź",
            ["citationIds"] = Guid.NewGuid().ToString(),
            ["url"] = "https://example.test/override",
        });

        Assert.Equal(aiRequests, router.Requests.Count);
        Assert.Contains("id=\"ask-keep\"", saved, StringComparison.Ordinal);
        Assert.DoesNotContain("id=\"ask\"", saved, StringComparison.Ordinal);
        Assert.Contains("Zapisano jako notatkę", WebUtility.HtmlDecode(saved), StringComparison.Ordinal);
        var notePath = Match(saved, "href=\"(/notes/[^\"]+)\">Otwórz notatkę");
        var savedId = Guid.Parse(notePath["/notes/".Length..]);
        await AssertShownAsAnswerAsync(owner, savedId, Question);
        var item = await owner.ReadAsync($"/items/{savedId}");
        Assert.DoesNotContain("Podmieni", item, StringComparison.Ordinal);
        Assert.DoesNotContain("Podmieni", await owner.ReadAsync("/items"), StringComparison.Ordinal);
        Assert.Equal(notePath, Match(item, "href=\"(/notes/[^\"]+)\">Pokaż źródło"));
        using var noteResponse = await owner.GetAsync(notePath);
        Assert.Equal(HttpStatusCode.OK, noteResponse.StatusCode);
        var reopened = await noteResponse.Content.ReadAsStringAsync(Ct);
        Assert.Contains("&lt;b&gt;Plan&lt;/b&gt; http://workshop.example/test", reopened, StringComparison.Ordinal);
        Assert.DoesNotContain("href=\"http://workshop.example/test\"", reopened, StringComparison.Ordinal);
        Assert.DoesNotContain("Podmieniona", reopened, StringComparison.Ordinal);
        Assert.Contains($"href=\"/notes/{note}\"", reopened, StringComparison.Ordinal);
        Assert.Contains($"href=\"/notes/{snapshot}#page-label\"", reopened, StringComparison.Ordinal);
        Assert.Contains("Wskazówki serwisu", WebUtility.HtmlDecode(await owner.ReadAsync($"/notes/{snapshot}")), StringComparison.Ordinal);
        Assert.Contains("Plan", WebUtility.HtmlDecode(await owner.ReadAsync($"/notes/{note}")), StringComparison.Ordinal);

        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HouseholdDbContext>();
        var source = await db.Sources.IgnoreQueryFilters().SingleAsync(row => row.Id == savedId, Ct);
        Assert.Equal(answer, source.Note);
        Assert.Equal(SourceStatus.Succeeded, source.Status);
        Assert.Null(source.LinkAddress);
        Assert.Null(source.PageOutcome);
        Assert.Empty(await db.Events.IgnoreQueryFilters().ToArrayAsync(Ct));
        Assert.Empty(await db.Payments.IgnoreQueryFilters().ToArrayAsync(Ct));
        Assert.Equal(0, extractor.Calls);
        Assert.Equal(0, page.Accepted);
    }

    [Fact]
    public async Task WithoutScriptsTheAnswerAndTheSaveOutcomeShowTheWholePage()
    {
        var google = new AuthTests.FakeGoogle();
        var database = postgres.NewDatabase();
        var router = new AskTransport();
        await using var app = Host(database, google, router);
        using var owner = new AuthTests.Browser(app);
        await SignInOwnerAsync(google, owner);
        var source = await HomeAskTests.SeedAsync(database, OwnerPrivacyTests.OwnerSubject, false, HomeAskTests.Fact);

        var answered = await PostNativelyAsync("/ask?handler=Ask", new() { ["question"] = Question });
        Assert.Contains($"<p class=\"said\">{HomeAskTests.Fact}</p>", answered, StringComparison.Ordinal);
        Assert.Contains($"href=\"/notes/{source}\"", answered, StringComparison.Ordinal);
        var asked = router.Requests.Count;

        var saved = await PostNativelyAsync(SavePath, new() { ["payload"] = Payload(answered) });
        Assert.Contains("Zapisano jako notatkę", saved, StringComparison.Ordinal);
        Assert.Contains(HomeAskTests.Fact, WebUtility.HtmlDecode(await owner.ReadAsync($"/notes/{SavedId(saved)}")), StringComparison.Ordinal);

        var refused = await PostNativelyAsync(SavePath, new() { ["payload"] = "podmienione" });
        Assert.Contains("Tej odpowiedzi nie można zapisać", refused, StringComparison.Ordinal);
        Assert.Contains("Wszystkie zapisane: 2", await owner.ReadAsync("/items"), StringComparison.Ordinal);
        Assert.Equal(asked, router.Requests.Count);

        async Task<string> PostNativelyAsync(string path, Dictionary<string, string> fields)
        {
            using var response = await OwnerPrivacyTests.PostAsync(owner, path, fields: fields);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.True(response.Headers.CacheControl?.NoStore);
            var html = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync(Ct));
            Assert.Contains("<h1>Zapytaj</h1>", html, StringComparison.Ordinal);
            Assert.Contains("aria-label=\"Główna nawigacja\"", html, StringComparison.Ordinal);
            Assert.Single(Regex.Matches(html, "id=\"ask-keep\"", RegexOptions.None, TimeSpan.FromSeconds(1)));
            return html;
        }
    }

    [Fact]
    public async Task AskingAndSavingWithoutAValidTokenAreRejected()
    {
        var google = new AuthTests.FakeGoogle();
        var router = new AskTransport();
        var database = postgres.NewDatabase();
        await using var app = Host(database, google, router);
        using var owner = new AuthTests.Browser(app);
        await SignInOwnerAsync(google, owner);
        await HomeAskTests.SeedAsync(database, OwnerPrivacyTests.OwnerSubject, false, HomeAskTests.Fact);
        var payload = Payload(await AskAsync(owner));
        var asked = router.Requests.Count;

        foreach (var path in new[] { "/ask?handler=Ask", SavePath })
        {
            foreach (var token in new[] { null, "invalid" })
            {
                var fields = new Dictionary<string, string> { ["question"] = Question, ["payload"] = payload };
                if (token is not null)
                {
                    fields["__RequestVerificationToken"] = token;
                }
                using var response = await owner.PostAsync(path, fields);
                Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            }
        }

        Assert.Equal(asked, router.Requests.Count);
        Assert.Contains("Wszystkie zapisane: 1", await owner.ReadAsync("/items"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReopenedAnswerLinksToItemDetailsWhenTheQuoteCameFromCurrentSavedFields()
    {
        const string title = "Doroczny przegląd komina";
        var google = new AuthTests.FakeGoogle();
        var database = postgres.NewDatabase();
        var router = new AskTransport
        {
            Respond = (data, _) => Task.FromResult(AskTransport.Completion(title, null,
                (AskTransport.Reference(data, $"Tytuł: {title}"), title))),
        };
        await using var app = Host(database, google, router, services => services.AddSingleton<IEventExtractor, TitledNoteReading>());
        using var owner = new AuthTests.Browser(app);
        await SignInOwnerAsync(google, owner);
        var original = await OwnerPrivacyTests.SaveAsync(owner, HomeAskTests.Fact);
        var edit = $"/items/{original}/edit";
        using var corrected = await owner.SendAsync(HomeClient.CorrectionRequest(edit, await owner.ReadAsync(edit), new() { ["title"] = title }));
        Assert.Equal(HttpStatusCode.Redirect, corrected.StatusCode);

        var result = await AskAsync(owner);
        var citation = $"href=\"/items/{original}\"";
        Assert.Contains(citation, result, StringComparison.Ordinal);
        var saved = SavedId(await SaveAsync(owner, Payload(result)));

        Assert.Contains(citation, await owner.ReadAsync($"/notes/{saved}"), StringComparison.Ordinal);
        Assert.Contains(title, WebUtility.HtmlDecode(await owner.ReadAsync($"/items/{original}")), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("co zabrać na obóz", "co zabrać na obóz")]
    [InlineData("  co zabrać\r\nna obóz ", "co zabrać na obóz")]
    [InlineData("Czy na <b>obóz</b> zabrać śpiwór?", "Czy na <b>obóz</b> zabrać śpiwór?")]
    public async Task SavedAnswerIsTitledWithItsQuestionAsOneLineOfPlainText(string question, string title)
    {
        var google = new AuthTests.FakeGoogle();
        await using var app = Host(postgres.NewDatabase(), google, new AskTransport());
        using var owner = new AuthTests.Browser(app);
        await SignInOwnerAsync(google, owner);

        var saved = await SaveCampAnswerAsync(app, owner, question);

        await AssertShownAsAnswerAsync(owner, saved, title);
        foreach (var path in new[] { "/items", $"/items/{saved}", $"/items/{saved}/edit" })
        {
            var html = await ReadRawAsync(owner, path);
            Assert.Contains(title, WebUtility.HtmlDecode(html), StringComparison.Ordinal);
            Assert.DoesNotContain("<b>", html, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task RenamedAnswerShowsOnlyItsNewTitleAndKeepsItsLabelAndNote()
    {
        var google = new AuthTests.FakeGoogle();
        await using var app = Host(postgres.NewDatabase(), google, new AskTransport());
        using var owner = new AuthTests.Browser(app);
        await SignInOwnerAsync(google, owner);
        var saved = await SaveCampAnswerAsync(app, owner);

        await CorrectAsync(owner, saved, new() { ["title"] = "Pakowanie Zosi" });

        await AssertShownAsAnswerAsync(owner, saved, "Pakowanie Zosi");
        Assert.DoesNotContain(CampQuestion, await owner.ReadAsync("/items"), StringComparison.Ordinal);
        Assert.DoesNotContain(CampQuestion, await owner.ReadAsync($"/items/{saved}"), StringComparison.Ordinal);
        Assert.Contains(CampNote, await owner.ReadAsync($"/notes/{saved}"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnswerItemPageShowsOnlySectionsThatHaveContent()
    {
        var google = new AuthTests.FakeGoogle();
        await using var app = Host(postgres.NewDatabase(), google, new AskTransport());
        using var owner = new AuthTests.Browser(app);
        await SignInOwnerAsync(google, owner);
        var saved = await SaveCampAnswerAsync(app, owner);
        string[] sections = ["events-label", "payments-label", "facts-label", "people-label", "dates-label", "amounts-label"];

        var item = await owner.ReadAsync($"/items/{saved}");
        foreach (var text in new[] { "Pokaż źródło", "Popraw dane", "Usuń", "Widzisz to tylko Ty", "page reading" })
        {
            Assert.Contains(text, item, StringComparison.Ordinal);
        }
        Assert.DoesNotContain("Żaden z dostępnych typów nie pasuje", item, StringComparison.Ordinal);
        AssertSections();

        await CorrectAsync(owner, saved, new() { ["people"] = "Zosia" });
        item = await owner.ReadAsync($"/items/{saved}");
        AssertSections("facts-label", "people-label");
        Assert.Contains("Zosia", item, StringComparison.Ordinal);

        await CorrectAsync(owner, saved, new()
        {
            ["event-1-id"] = "",
            ["event-1-name"] = "Wyjazd na obóz",
            ["event-1-date"] = "03.07.2027",
            ["event-1-time"] = "08:00",
            ["event-1-end-date"] = "",
        });
        item = await owner.ReadAsync($"/items/{saved}");
        AssertSections("events-label", "facts-label", "people-label");
        Assert.Contains("Wyjazd na obóz", item, StringComparison.Ordinal);

        await CorrectAsync(owner, saved, new()
        {
            ["people"] = "",
            ["payment-1-id"] = "",
            ["payment-1-name"] = "Zaliczka za obóz",
            ["payment-1-date"] = "01.06.2027",
            ["payment-1-amount"] = "250,00",
            ["payment-1-currency"] = "PLN",
        });
        item = await owner.ReadAsync($"/items/{saved}");
        AssertSections("events-label", "payments-label");
        Assert.Contains("Zaliczka za obóz", item, StringComparison.Ordinal);

        void AssertSections(params string[] shown)
        {
            Assert.Equal(shown, sections.Where(id => item.Contains($"id=\"{id}\"", StringComparison.Ordinal)));
            Assert.DoesNotContain("Nie znaleziono", item, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task ChoosingATypeIsAskedOnlyForOrdinaryItemsAndTheirPagesStayAsTheyWere()
    {
        var google = new AuthTests.FakeGoogle();
        await using var app = Host(postgres.NewDatabase(), google, new AskTransport(),
            services => services.AddSingleton<IEventExtractor, UntypedNoteReading>());
        using var owner = new AuthTests.Browser(app);
        await SignInOwnerAsync(google, owner);
        var saved = await SaveCampAnswerAsync(app, owner);
        Assert.DoesNotContain("untyped-label", await owner.ReadAsync("/items"), StringComparison.Ordinal);

        var ordinary = await OwnerPrivacyTests.SaveAsync(owner, "Kod do domofonu się zmienił.");

        var documents = await owner.ReadAsync("/items");
        var waiting = documents[documents.IndexOf("id=\"untyped\"", StringComparison.Ordinal)..documents.IndexOf("id=\"found\"", StringComparison.Ordinal)];
        Assert.Contains($"/notes/{ordinary}", waiting, StringComparison.Ordinal);
        Assert.DoesNotContain(saved.ToString(), waiting, StringComparison.Ordinal);
        Assert.Contains(", bez typu: 1<", documents, StringComparison.Ordinal);
        var row = await RowAsync(owner, ordinary);
        Assert.Contains("kind kind-none", row, StringComparison.Ordinal);
        Assert.Contains("Bez typu", row, StringComparison.Ordinal);
        var item = await owner.ReadAsync($"/items/{ordinary}");
        foreach (var text in new[]
        {
            "<p class=\"type type-none\">Bez typu</p>", "Żaden z dostępnych typów nie pasuje do tej notatki.", "Nie znaleziono wydarzeń.",
            "Nie znaleziono płatności.", "Nie znaleziono osób.", "Nie znaleziono dat.", "Nie znaleziono kwot.",
        })
        {
            Assert.Contains(text, item, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task AnswerSavedBeforeTitlesExistedStillOpensWithoutATitle()
    {
        var google = new AuthTests.FakeGoogle();
        await using var app = Host(postgres.NewDatabase(), google, new AskTransport());
        using var owner = new AuthTests.Browser(app);
        await SignInOwnerAsync(google, owner);
        var saved = await SaveCampAnswerAsync(app, owner);
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HouseholdDbContext>();
        Assert.Equal(1, await db.Items.IgnoreQueryFilters().Where(item => item.SourceId == saved).ExecuteDeleteAsync(Ct));

        await AssertShownAsAnswerAsync(owner, saved, "Bez tytułu");
        Assert.Contains(CampNote, await owner.ReadAsync($"/notes/{saved}"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("verified", "Przegląd komina jest o 10:30.")]
    [InlineData("failed", "Nie udało się uzyskać odpowiedzi")]
    [InlineData("unverified", "Nie wiem")]
    [InlineData("unsourced", "Nie wiem")]
    [InlineData("unknown", "Nie wiem")]
    public async Task AskingNeverCreatesANoteAndOnlyACheckedCitedAnswerOffersSaving(string scenario, string expected)
    {
        var google = new AuthTests.FakeGoogle();
        var database = postgres.NewDatabase();
        var router = new AskTransport
        {
            Respond = (data, _) => Task.FromResult(scenario switch
            {
                "verified" => AskTransport.QuoteFirst(data),
                "failed" => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable),
                "unverified" => AskTransport.Completion(HomeAskTests.Fact, null, (AskTransport.Reference(data, HomeAskTests.Fact), "Cytat spoza notatki")),
                "unsourced" => AskTransport.Completion(HomeAskTests.Fact, null),
                _ => AskTransport.Completion(null, null),
            }),
        };
        await using var app = Host(database, google, router);
        using var owner = new AuthTests.Browser(app);
        await SignInOwnerAsync(google, owner);
        await HomeAskTests.SeedAsync(database, OwnerPrivacyTests.OwnerSubject, false, HomeAskTests.Fact);

        var result = WebUtility.HtmlDecode(await AskAsync(owner));

        Assert.Contains(expected, result, StringComparison.Ordinal);
        Assert.Equal(scenario == "verified", result.Contains("Zapisz jako notatkę", StringComparison.Ordinal));
        Assert.Equal(scenario == "verified", result.Contains("name=\"payload\"", StringComparison.Ordinal));
        await AssertNoSavedAnswerAsync(app, 1);
    }

    [Theory]
    [InlineData("missing", "Tej odpowiedzi nie można zapisać")]
    [InlineData("changed", "Tej odpowiedzi nie można zapisać")]
    [InlineData("without a question", "Tej odpowiedzi nie można zapisać")]
    [InlineData("expired", "Odpowiedź można zapisać przez 10 minut")]
    [InlineData("delete", "Nie wszystkie źródła tej odpowiedzi są nadal dostępne")]
    [InlineData("unshare", "Nie wszystkie źródła tej odpowiedzi są nadal dostępne")]
    public async Task RefusedSaveDoesNotWriteTheNoteOrCitations(string scenario, string detail)
    {
        const string shared = "Na przegląd komina zabierz protokół.";
        var google = new AuthTests.FakeGoogle();
        var database = postgres.NewDatabase();
        var clock = new SaveClock();
        var router = new AskTransport
        {
            Respond = (data, _) => Task.FromResult(AskTransport.Completion(HomeAskTests.Fact, null,
                (AskTransport.Reference(data, HomeAskTests.Fact), HomeAskTests.Fact), (AskTransport.Reference(data, shared), shared))),
        };
        await using var app = Host(database, google, router, services => services.AddSingleton<TimeProvider>(clock));
        using var owner = new AuthTests.Browser(app);
        using var second = new AuthTests.Browser(app);
        await SignInOwnerAsync(google, owner);
        await OwnerPrivacyTests.SignInAsync(google, second, OwnerPrivacyTests.SecondSubject, OwnerPrivacyTests.SecondEmail);
        var visible = await HomeAskTests.SeedAsync(database, OwnerPrivacyTests.OwnerSubject, false, HomeAskTests.Fact);
        var original = await HomeAskTests.SeedAsync(database, OwnerPrivacyTests.SecondSubject, true, shared);
        var payload = Payload(await AskAsync(owner));
        switch (scenario)
        {
            case "delete":
                using (var deleted = await OwnerPrivacyTests.PostAsync(second, $"/items/{original}/delete"))
                {
                    Assert.Equal(HttpStatusCode.Redirect, deleted.StatusCode);
                }
                break;
            case "unshare":
                using (var unshared = await OwnerPrivacyTests.PostAsync(second, $"/items/{original}?handler=Share", fields: new() { ["shared"] = "false" }))
                {
                    Assert.Equal(HttpStatusCode.Redirect, unshared.StatusCode);
                }
                break;
            case "expired":
                clock.Advance(TimeSpan.FromMinutes(10));
                break;
        }
        var submitted = scenario switch
        {
            "missing" => null,
            "changed" => payload[..16] + (payload[16] == 'A' ? 'B' : 'A') + payload[17..],
            "without a question" => WithoutQuestion(payload),
            _ => payload,
        };

        var refusal = WebUtility.HtmlDecode(await SaveAsync(owner, submitted));

        Assert.Contains("Nie zapisano notatki", refusal, StringComparison.Ordinal);
        Assert.Contains(detail, refusal, StringComparison.Ordinal);
        Assert.Contains("role=\"alert\"", refusal, StringComparison.Ordinal);
        Assert.DoesNotContain("Zapisz jako notatkę", refusal, StringComparison.Ordinal);
        Assert.DoesNotContain(original.ToString(), refusal, StringComparison.Ordinal);
        Assert.DoesNotContain(shared, refusal, StringComparison.Ordinal);
        Assert.Equal(HomeAskTests.Fact, await owner.ReadAsync($"/sources/{visible}"));
        await AssertNoSavedAnswerAsync(app, scenario == "delete" ? 1 : 2);

        // What the app issued before the question was part of the payload.
        string WithoutQuestion(string issued)
        {
            var protector = app.Services.GetRequiredService<IDataProtectionProvider>().CreateProtector("Household.Ask.SaveAnswer.v1");
            var fields = Assert.IsType<JsonObject>(JsonNode.Parse(protector.Unprotect(issued)));
            Assert.True(fields.Remove("Question"));
            return protector.Protect(fields.ToJsonString());
        }
    }

    [Fact]
    public async Task SavingWithAValidResultStillRequiresAntiforgery()
    {
        var google = new AuthTests.FakeGoogle();
        var database = postgres.NewDatabase();
        await using var app = Host(database, google, new AskTransport());
        using var owner = new AuthTests.Browser(app);
        await SignInOwnerAsync(google, owner);
        await HomeAskTests.SeedAsync(database, OwnerPrivacyTests.OwnerSubject, false, HomeAskTests.Fact);
        var payload = Payload(await AskAsync(owner));

        using var response = await owner.PostAsync(SavePath, new() { ["payload"] = payload });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        await AssertNoSavedAnswerAsync(app, 1);
    }

    private static async Task AssertNoSavedAnswerAsync(IntakeHost app, int originalCount)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HouseholdDbContext>();
        Assert.Equal(originalCount, await db.Sources.IgnoreQueryFilters().CountAsync(Ct));
        Assert.Empty(await db.Set<SavedAnswerCitation>().ToArrayAsync(Ct));
        Assert.Empty(await db.Items.IgnoreQueryFilters().ToArrayAsync(Ct));
    }

    private static async Task<Guid> SaveCampAnswerAsync(IntakeHost app, AuthTests.Browser owner, string question = CampQuestion)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<IConfiguration>().GetConnectionString("Household") ?? "";
        await HomeAskTests.SeedAsync(database, OwnerPrivacyTests.OwnerSubject, false, CampNote);
        return SavedId(await SaveAsync(owner, Payload(await AskAsync(owner, question))));
    }

    internal static async Task CorrectAsync(AuthTests.Browser browser, Guid id, Dictionary<string, string> changes)
    {
        var edit = $"/items/{id}/edit";
        using var corrected = await browser.SendAsync(HomeClient.CorrectionRequest(edit, await ReadRawAsync(browser, edit), changes));
        Assert.Equal(HttpStatusCode.Redirect, corrected.StatusCode);
    }

    private static async Task AssertShownAsAnswerAsync(AuthTests.Browser browser, Guid id, string title)
    {
        var row = await RowAsync(browser, id);
        Assert.Contains($">{title}</a></h3>", row, StringComparison.Ordinal);
        Assert.Contains("<p class=\"kind\"><span class=\"vh\">Typ: </span>Zapisana odpowiedź</p>", row, StringComparison.Ordinal);
        var item = await browser.ReadAsync($"/items/{id}");
        Assert.Contains($"<h1 id=\"item-title\">{title}</h1>", item, StringComparison.Ordinal);
        Assert.Contains("<p class=\"type\"><span class=\"vh\">Typ: </span>Zapisana odpowiedź</p>", item, StringComparison.Ordinal);
        Assert.DoesNotContain("Bez typu", row + item, StringComparison.Ordinal);
    }

    private static async Task<string> RowAsync(AuthTests.Browser browser, Guid id) =>
        Assert.Single(Regex.Matches(await browser.ReadAsync("/items"), "<li class=\"entry\">.*?</li>", RegexOptions.Singleline, TimeSpan.FromSeconds(1)),
            row => row.Value.Contains($"href=\"/items/{id}\"", StringComparison.Ordinal)).Value;

    private static async Task<string> ReadRawAsync(AuthTests.Browser browser, string path)
    {
        using var response = await browser.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStringAsync(Ct);
    }

    internal static IntakeHost Host(string database, AuthTests.FakeGoogle google, AskTransport router,
        Action<IServiceCollection>? replace = null)
    {
        var settings = HomeAskTests.RouterSettings();
        settings["LinkIntake:Enabled"] = "true";
        return OwnerPrivacyTests.CreateHost(database, google, services =>
        {
            services.AddHttpClient("OpenRouter").ConfigurePrimaryHttpMessageHandler(() => router);
            replace?.Invoke(services);
        }, settings);
    }

    internal static Task SignInOwnerAsync(AuthTests.FakeGoogle google, AuthTests.Browser browser) =>
        OwnerPrivacyTests.SignInAsync(google, browser, OwnerPrivacyTests.OwnerSubject, IntakeHost.AllowedEmail);

    internal static async Task<string> AskAsync(AuthTests.Browser browser, string question = Question)
    {
        using var result = await OwnerPrivacyTests.PostAsync(browser, "/ask?handler=Ask", "ask", new() { ["question"] = question });
        Assert.Equal(HttpStatusCode.OK, result.StatusCode);
        return await result.Content.ReadAsStringAsync(Ct);
    }

    internal static async Task<string> SaveAsync(AuthTests.Browser browser, string? payload, Dictionary<string, string>? fields = null)
    {
        fields ??= [];
        if (payload is not null)
        {
            fields.Add("payload", payload);
        }
        using var result = await OwnerPrivacyTests.PostAsync(browser, SavePath, "ask-keep", fields);
        Assert.Equal(HttpStatusCode.OK, result.StatusCode);
        Assert.True(result.Headers.CacheControl?.NoStore);
        return await result.Content.ReadAsStringAsync(Ct);
    }

    internal static string Payload(string html) => Match(html, "name=\"payload\" value=\"([^\"]+)\"");
    internal static Guid SavedId(string html) => Guid.Parse(Match(html, "href=\"/notes/([^\"]+)\">Otwórz notatkę"));

    private static string Match(string html, string pattern)
    {
        var match = Regex.Match(WebUtility.HtmlDecode(html), pattern, RegexOptions.None, TimeSpan.FromSeconds(1));
        Assert.True(match.Success, $"Expected markup matching {pattern}.");
        return match.Groups[1].Value;
    }

    internal sealed class TitledNoteReading : IEventExtractor
    {
        public Task<ExtractionResult> ExtractAsync(byte[] bytes, string mediaType, DateOnly intakeDay, TypeCatalog catalog, CancellationToken cancellationToken) =>
            Task.FromResult(new ExtractionResult(SourceStatus.Succeeded, new ExtractedItem("Dom i naprawy", null, "Przegląd komina", null, [], [], [], [], [])));
    }

    private sealed class UntypedNoteReading : IEventExtractor
    {
        public Task<ExtractionResult> ExtractAsync(byte[] bytes, string mediaType, DateOnly intakeDay, TypeCatalog catalog, CancellationToken cancellationToken) =>
            Task.FromResult(new ExtractionResult(SourceStatus.Succeeded, new ExtractedItem(null, null, "Kod do domofonu", null, [], [], [], [], [])));
    }

    private sealed class SaveClock : TimeProvider
    {
        private long _elapsed;
        private static readonly DateTimeOffset Start = new(2027, 1, 4, 10, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Start.AddTicks(Interlocked.Read(ref _elapsed));
        public void Advance(TimeSpan by) => Interlocked.Add(ref _elapsed, by.Ticks);
    }

    private sealed class CountReading : IEventExtractor
    {
        private int _calls;
        public int Calls => Volatile.Read(ref _calls);

        public Task<ExtractionResult> ExtractAsync(byte[] bytes, string mediaType, DateOnly intakeDay, TypeCatalog catalog, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _calls);
            return Task.FromResult(new ExtractionResult(SourceStatus.InvalidOutput));
        }
    }
}
