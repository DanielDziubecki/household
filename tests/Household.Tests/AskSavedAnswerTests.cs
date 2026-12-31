using System.Net;
using System.Text.RegularExpressions;
using Household.Web.Data;
using Household.Web.Extraction;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Household.Tests.PublicPageFetcherTests;

namespace Household.Tests;

[Trait("Category", "Integration")]
public sealed class AskSavedAnswerTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    internal const string Question = "O której jest przegląd komina?";
    internal const string SavePath = "/?handler=SaveAnswer";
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
        var saved = await SaveAsync(owner, Payload(result), new()
        {
            ["answer"] = "Podmieniona odpowiedź",
            ["citationIds"] = Guid.NewGuid().ToString(),
            ["url"] = "https://example.test/override",
        });

        Assert.Contains("id=\"ask-keep\"", saved, StringComparison.Ordinal);
        Assert.DoesNotContain("id=\"ask\"", saved, StringComparison.Ordinal);
        Assert.Contains("Zapisano jako notatkę", WebUtility.HtmlDecode(saved), StringComparison.Ordinal);
        var notePath = Match(saved, "href=\"(/notes/[^\"]+)\">Otwórz notatkę");
        var savedId = Guid.Parse(notePath["/notes/".Length..]);
        Assert.Contains($"href=\"/items/{savedId}\"", await owner.ReadAsync("/items"), StringComparison.Ordinal);
        var item = await owner.ReadAsync($"/items/{savedId}");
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
        using var result = await OwnerPrivacyTests.PostAsync(browser, "/?handler=Ask", "ask", new() { ["question"] = question });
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
