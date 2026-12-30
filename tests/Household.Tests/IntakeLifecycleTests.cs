using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Household.Web.Data;
using Household.Web.Extraction;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;
using static Household.Tests.PublicPageFetcherTests;

namespace Household.Tests;

public sealed class IntakeLifecycleTests : IAsyncLifetime
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);
    private readonly PostgresFixture _postgres = new();
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync() => _postgres.InitializeAsync();
    public ValueTask DisposeAsync() => _postgres.DisposeAsync();

    [Theory]
    [InlineData(SourceStatus.Succeeded, "Próbny festyn")]
    [InlineData(SourceStatus.Uncertain, "Część danych jest niepewna")]
    [InlineData(SourceStatus.InvalidOutput, "Nie udało się odczytać danych")]
    public async Task DisconnectAfterSavingStillPersistsTheReading(SourceStatus outcome, string expected)
    {
        var extraction = new HeldReading(outcome);
        var request = new ObserveIntake();
        await using var host = BrowserReviewHost.Create(_postgres.ConnectionString, outcome, extractor: extraction, observer: request);
        using var owner = host.CreateClient();
        using var reader = host.CreateClient();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var bytes = await File.ReadAllBytesAsync(HomeClient.FixturePath("image.png"), Ct);
        using var post = HomeClient.IntakeRequest(await ReadAsync(owner, "/"), null, (bytes, "festyn.png"), enhanced: true);
        var reading = owner.SendAsync(post, stop.Token);
        string detail;
        string original;
        try
        {
            await extraction.Started.Task.WaitAsync(Limit, Ct);
            detail = SavedItemLink(await ReadAsync(reader, "/items"));
            original = $"/sources/{detail.Split('/')[^1]}";
            Assert.Equal(bytes, await reader.GetByteArrayAsync(new Uri(original, UriKind.Relative), Ct));
            Assert.Contains("Odczyt nie został dokończony", await ReadAsync(reader, detail), StringComparison.Ordinal);
            await stop.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await reading.WaitAsync(Limit, Ct));
            await request.Aborted.Task.WaitAsync(Limit, Ct);
            Assert.False(request.Finished.Task.IsCompleted);
        }
        finally
        {
            extraction.Release.TrySetResult();
        }
        await request.Finished.Task.WaitAsync(Limit, Ct);
        Assert.Equal(bytes, await reader.GetByteArrayAsync(new Uri(original, UriKind.Relative), Ct));
        var list = await ReadAsync(reader, "/items");
        Assert.Equal(detail, SavedItemLink(list));
        Assert.Contains(expected, list, StringComparison.Ordinal);
        var item = await ReadAsync(reader, detail);
        Assert.Contains(expected, item, StringComparison.Ordinal);
        Assert.DoesNotContain("Odczyt nie został dokończony", item, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(SourceStatus.Succeeded)]
    [InlineData(SourceStatus.InvalidOutput)]
    public async Task DeletingTheOriginalWhileReadingSettlesQuietlyWithoutRestoringIt(SourceStatus outcome)
    {
        var extraction = new HeldReading(outcome);
        using var logs = new CaptureLogs();
        await using var host = new IntakeHost(_postgres.ConnectionString, services =>
        {
            services.AddSingleton<IEventExtractor>(extraction);
            services.AddSingleton<ILoggerProvider>(logs);
        });
        using var owner = host.CreateClient();
        using var otherTab = host.CreateClient();
        using var post = HomeClient.IntakeRequest(await ReadAsync(owner, "/"), "Festyn sąsiedzki", null, enhanced: true);
        var reading = owner.SendAsync(post, Ct);
        string detail;
        try
        {
            await extraction.Started.Task.WaitAsync(Limit, Ct);
            detail = SavedItemLink(await ReadAsync(otherTab, "/items"));
            var confirmation = await ReadAsync(otherTab, detail + "/delete");
            var form = Assert.Single(Regex.Matches(confirmation, "<form[^>]*action=\"([^\"]+)\"[^>]*>(.*?)</form>",
                RegexOptions.Singleline, TimeSpan.FromSeconds(1)));
            using var body = new FormUrlEncodedContent([new("__RequestVerificationToken", HomeClient.IntakeToken(form.Groups[2].Value))]);
            using var deleted = await otherTab.PostAsync(new Uri(form.Groups[1].Value, UriKind.Relative), body, Ct);
            deleted.EnsureSuccessStatusCode();
            await AssertMissingAsync(otherTab, detail);
        }
        finally
        {
            extraction.Release.TrySetResult();
        }
        using var result = await reading.WaitAsync(Limit, Ct);
        result.EnsureSuccessStatusCode();
        if (outcome == SourceStatus.InvalidOutput)
        {
            logs.AssertOneFailedReading(outcome);
        }
        else
        {
            logs.AssertNoFailedReading();
        }
        var feedback = await result.Content.ReadAsStringAsync(Ct);
        Assert.StartsWith("<div id=\"intake-feedback\"", feedback.TrimStart(), StringComparison.Ordinal);
        Assert.DoesNotContain("Zapisano:", feedback, StringComparison.Ordinal);
        Assert.DoesNotContain("role=\"alert\"", feedback, StringComparison.Ordinal);
        await AssertMissingAsync(otherTab, detail);
        await AssertMissingAsync(otherTab, $"/sources/{detail.Split('/')[^1]}");
        Assert.DoesNotContain(detail, await ReadAsync(otherTab, "/items"), StringComparison.Ordinal);
        var home = await ReadAsync(otherTab, "/");
        Assert.DoesNotContain("Próbny festyn", home, StringComparison.Ordinal);
        Assert.DoesNotContain("Próbna wpłata", home, StringComparison.Ordinal);
        Assert.DoesNotContain("Wybierz typ", home, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ALinkNoteIsConfirmedAtOnceByBothFormsAndGetsItsFactsAfterThePageAnswers()
    {
        const string enhancedNote = "Festyn <b>szkolny</b> http://festyn.example/a";
        const string nativeNote = "Drugi festyn http://festyn.example/b";
        var answer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var page = new PageServer(async (_, stream, token) =>
        {
            await answer.Task.WaitAsync(token);
            await stream.WriteAsync(HtmlPage("<p>Festyn przy szkole</p>"), token);
        });
        await using var host = LinkHost(page, new NoteReading());
        using var client = host.CreateClient();
        var home = await ReadAsync(client, "/");

        using var enhancedPost = HomeClient.IntakeRequest(home, enhancedNote, null, enhanced: true);
        using var enhancedAnswer = await client.SendAsync(enhancedPost, Ct);
        var enhanced = WebUtility.HtmlDecode(await enhancedAnswer.Content.ReadAsStringAsync(Ct));
        var native = WebUtility.HtmlDecode(await HomeClient.SubmitAsync(client, nativeNote, null, Ct));

        Assert.False(answer.Task.IsCompleted);
        var receipts = new[] { enhanced, Feedback(native) };
        foreach (var receipt in receipts)
        {
            Assert.Contains("<h2>Notatka zapisana</h2>", receipt, StringComparison.Ordinal);
            Assert.Contains("Strona z linku jest jeszcze odczytywana. Wynik pojawi się w zapisanej pozycji.", receipt, StringComparison.Ordinal);
            Assert.Contains(">Otwórz zapisaną pozycję</a>", receipt, StringComparison.Ordinal);
            foreach (var premature in new[] { "Zapisano:", "Wydarzenia:", "data-keep-note=\"true\"", "data-calendar=\"true\"", "data-payments=\"true\"", "data-untyped=\"true\"", "role=\"alert\"" })
            {
                Assert.DoesNotContain(premature, receipt, StringComparison.Ordinal);
            }
        }
        Assert.DoesNotContain(nativeNote, native, StringComparison.Ordinal);
        var items = receipts.Select(SavedItemLink).ToArray();
        Assert.Equal(items.Order(), ItemLinks(await ReadAsync(client, "/items")).Order());
        Assert.Equal(enhancedNote, await client.GetStringAsync(new Uri(Original(items[0]), UriKind.Relative), Ct));
        Assert.Equal(nativeNote, await client.GetStringAsync(new Uri(Original(items[1]), UriKind.Relative), Ct));
        var pending = await ReadAsync(client, items[0]);
        Assert.Contains("Odczyt jeszcze trwa", pending, StringComparison.Ordinal);
        Assert.Contains("Notatka jest zapisana. Odśwież za chwilę, aby sprawdzić wynik.", pending, StringComparison.Ordinal);

        answer.SetResult();
        foreach (var item in items)
        {
            var read = await WaitForItemAsync(client, item, ReadHeading);
            foreach (var fact in new[] { "Szkoła i przedszkole", "Streszczenie festynu", "Próbna wpłata" })
            {
                Assert.Contains(fact, read, StringComparison.Ordinal);
            }
            Assert.DoesNotContain("notice problem", read, StringComparison.Ordinal);
        }
        var fresh = await ReadAsync(client, "/");
        foreach (var item in items)
        {
            Assert.Contains($"href=\"{item}\"", fresh, StringComparison.Ordinal);
            Assert.Contains($"href=\"{item.Replace("/items/", "/notes/", StringComparison.Ordinal)}\"",
                fresh[fresh.IndexOf("id=\"payments\"", StringComparison.Ordinal)..], StringComparison.Ordinal);
        }
        Assert.Contains("Zapisano: Próbny festyn", Feedback(await ReadAsync(client, $"/?submitted={items[0].Split('/')[^1]}")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ThePageSnapshotIsSavedBeforeTheModelAnswersAndSurvivesItsFailure()
    {
        const string note = "Zapisać się http://festyn.example/a?z=1";
        // The escaped NUL can't be stored in PostgreSQL text.
        await using var page = new PageServer((_, _) => HtmlPage("""<script type="application/ld+json">{"name":"Fes\u0000tyn"}</script><p>Start o świcie</p>"""));
        var extraction = new HeldReading(SourceStatus.InvalidOutput);
        await using var host = LinkHost(page, extraction);
        using var client = host.CreateClient();
        var item = SavedItemLink(Feedback(WebUtility.HtmlDecode(await HomeClient.SubmitAsync(client, note, null, Ct))));
        try
        {
            await extraction.Started.Task.WaitAsync(Limit, Ct);
            AssertSnapshot(await StoredAsync(host, item), SourceStatus.Pending);
        }
        finally
        {
            extraction.Release.TrySetResult();
        }

        var read = await WaitForItemAsync(client, item, "Nie udało się odczytać danych");

        AssertSnapshot(await StoredAsync(host, item), SourceStatus.InvalidOutput);
        Assert.Contains("nie ma z niej żadnych odczytanych danych", read, StringComparison.Ordinal);
        await AssertNoFactsAsync(host);

        static void AssertSnapshot(StoredSource source, SourceStatus status)
        {
            Assert.Equal((note, "http://festyn.example/a?z=1", PageOutcome.Read, "name: Festyn\nStart o świcie", null, status),
                (source.Note, source.LinkAddress, source.PageOutcome, source.PageText, source.PageFailure, source.Status));
        }
    }

    [Theory]
    [InlineData("http://intranet/strona", 200, "<p>Festyn</p>", "RejectedUrl")]
    [InlineData("http://festyn.example/a", 404, "<p>Festyn</p>", "HttpError")]
    [InlineData("http://festyn.example/a", 200, "<img src='festyn.png'>", "NoUsableContent")]
    public async Task AnUnreadPageIsReportedEverywhereAndOnlyTheNotesOwnWordsAreExtracted(string address, int status, string body, string failure)
    {
        await using var page = new PageServer((_, _) => HtmlPage(body, status));
        var extraction = new NoteReading();
        await using var host = LinkHost(page, extraction);
        using var client = host.CreateClient();

        var bare = SavedItemLink(Feedback(WebUtility.HtmlDecode(await HomeClient.SubmitAsync(client, address, null, Ct))));
        var described = SavedItemLink(Feedback(WebUtility.HtmlDecode(await HomeClient.SubmitAsync(client, $"Festyn w sobotę {address}", null, Ct))));
        var withFacts = await WaitForItemAsync(client, described, ReadHeading);

        Assert.Equal(["Festyn w sobotę"], extraction.Texts);
        foreach (var item in new[] { bare, described })
        {
            var source = await StoredAsync(host, item);
            Assert.Equal((address, PageOutcome.Failed, failure, null), (source.LinkAddress, source.PageOutcome, source.PageFailure, source.PageText));
        }
        const string pageFailure = "Nie udało się odczytać strony. Wklej jej treść albo dodaj zrzut ekranu.";
        Assert.Contains(pageFailure, withFacts, StringComparison.Ordinal);
        Assert.Contains("Notatka jest zapisana. Poniżej jest tylko to, co odczytano z jej treści.", withFacts, StringComparison.Ordinal);
        Assert.Contains("Próbna wpłata", withFacts, StringComparison.Ordinal);
        var withoutFacts = await ReadAsync(client, bare);
        Assert.Contains(pageFailure, withoutFacts, StringComparison.Ordinal);
        Assert.Contains("Notatka jest zapisana, ale nie ma z niej żadnych odczytanych danych.", withoutFacts, StringComparison.Ordinal);
        Assert.DoesNotContain("Próbn", withoutFacts, StringComparison.Ordinal);
        var list = await ReadAsync(client, "/items");
        Assert.Equal(2, Regex.Count(list, "Nie udało się odczytać strony", RegexOptions.None, TimeSpan.FromSeconds(1)));
        Assert.DoesNotContain("Odczyt jeszcze trwa", list, StringComparison.Ordinal);

        var home = await ReadAsync(client, $"/?submitted={described.Split('/')[^1]}");
        var feedback = Feedback(home);
        foreach (var text in new[] { pageFailure, "Notatka jest zapisana. Dodano tylko to, co jest w jej treści.", "Typ: Szkoła i przedszkole. Wydarzenia: 1. Płatności: 1.",
            "Zobacz odczytane dane", "Przejdź do wydarzenia" })
        {
            Assert.Contains(text, feedback, StringComparison.Ordinal);
        }
        Assert.DoesNotContain("Nie dodano wydarzenia.", feedback, StringComparison.Ordinal);
        Assert.Contains("<h3>Próbny festyn</h3>", home, StringComparison.Ordinal);
        var emptyHome = await ReadAsync(client, $"/?submitted={bare.Split('/')[^1]}");
        var emptyFeedback = Feedback(emptyHome);
        foreach (var text in new[] { pageFailure, "Notatka jest zapisana. Nie dodano wydarzenia.", "Pokaż zapisaną notatkę", "Otwórz zapisaną pozycję" })
        {
            Assert.Contains(text, emptyFeedback, StringComparison.Ordinal);
        }
        // Neither note returns to the field, where it could be sent twice.
        Assert.DoesNotContain(address, home, StringComparison.Ordinal);
        Assert.DoesNotContain(address, emptyHome, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeletingALinkNoteDuringTheFetchOrTheModelCallLeavesNothingBehind(bool duringModelCall)
    {
        var fetching = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var answer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var page = new PageServer(async (_, stream, token) =>
        {
            fetching.TrySetResult();
            await answer.Task.WaitAsync(token);
            await stream.WriteAsync(HtmlPage("<p>Festyn</p>"), token);
        });
        var extraction = new HeldReading(SourceStatus.Succeeded);
        await using var host = LinkHost(page, extraction);
        using var client = host.CreateClient();
        string item;
        try
        {
            item = SavedItemLink(Feedback(WebUtility.HtmlDecode(await HomeClient.SubmitAsync(client, "Festyn http://festyn.example/a", null, Ct))));
            await fetching.Task.WaitAsync(Limit, Ct);
            if (duringModelCall)
            {
                answer.SetResult();
                await extraction.Started.Task.WaitAsync(Limit, Ct);
            }
            var token = HomeClient.IntakeToken(await ReadAsync(client, item + "/delete"));
            using var body = new FormUrlEncodedContent([new("__RequestVerificationToken", token)]);
            using var deleted = await client.PostAsync(new Uri(item + "/delete", UriKind.Relative), body, Ct);
            deleted.EnsureSuccessStatusCode();
        }
        finally
        {
            answer.TrySetResult();
            extraction.Release.TrySetResult();
        }

        // The worker takes one note at a time, so when it has read a later one it has finished the deleted one.
        var later = SavedItemLink(Feedback(WebUtility.HtmlDecode(await HomeClient.SubmitAsync(client, "Później http://festyn.example/b", null, Ct))));
        await WaitForItemAsync(client, later, ReadHeading);

        Assert.Equal(duringModelCall ? 2 : 1, extraction.Calls);
        await AssertMissingAsync(client, item);
        await AssertMissingAsync(client, Original(item));
        await using var scope = host.Services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<HouseholdDbContext>();
        var remaining = Guid.Parse(later.Split('/')[^1]);
        Assert.Equal([remaining], await database.Sources.IgnoreQueryFilters().Select(row => row.Id).ToListAsync(Ct));
        Assert.Equal([remaining], await database.Items.IgnoreQueryFilters().Select(row => row.SourceId).ToListAsync(Ct));
        Assert.Equal([remaining], await database.TypeSuggestions.IgnoreQueryFilters().Select(row => row.SourceId).ToListAsync(Ct));
        Assert.Equal([remaining], await database.Events.IgnoreQueryFilters().Select(row => row.SourceId).ToListAsync(Ct));
        Assert.Equal([remaining], await database.Payments.IgnoreQueryFilters().Select(row => row.SourceId).ToListAsync(Ct));
    }

    [Theory]
    [InlineData(false, "Festyn http://festyn.example/a")]
    [InlineData(true, "Festyn w sobotę")]
    [InlineData(true, null)]
    public async Task WithoutLinkIntakeOrWithoutALinkTheSubmissionIsReadAtOnceAndNothingIsFetched(bool enabled, string? note)
    {
        await using var page = new PageServer((_, _) => HtmlPage("<p>Festyn</p>"));
        var extraction = new NoteReading();
        await using var host = LinkHost(page, extraction, enabled);
        using var client = host.CreateClient();
        var image = (await File.ReadAllBytesAsync(HomeClient.FixturePath("image.png"), Ct), "festyn.png");

        var home = WebUtility.HtmlDecode(await HomeClient.SubmitAsync(client, note, note is null ? image : null, Ct));

        Assert.Contains("Zapisano: Próbny festyn", Feedback(home), StringComparison.Ordinal);
        Assert.Single(extraction.Texts);
        var source = await StoredAsync(host, SavedItemLink(Feedback(home)));
        Assert.Equal((null, null), (source.LinkAddress, source.PageOutcome));

        const string linkNote = "Festyn http://festyn.example/a";
        using var mixed = HomeClient.IntakeRequest(home, linkNote, image, enhanced: true);
        using var refused = await client.SendAsync(mixed, Ct);
        Assert.Contains("Wybierz plik albo notatkę", WebUtility.HtmlDecode(await refused.Content.ReadAsStringAsync(Ct)), StringComparison.Ordinal);
        Assert.Single(ItemLinks(await ReadAsync(client, "/items")));
        Assert.Single(extraction.Texts);
        Assert.Equal(0, page.Accepted);
    }

    private IntakeHost LinkHost(PageServer page, IEventExtractor extractor, bool enabled = true) => new(_postgres.ConnectionString, services =>
    {
        services.AddSingleton(extractor);
        // A held page must outlast a busy test machine.
        services.AddSingleton(new PublicPageFetcher(LocalNetwork(page), TimeSpan.FromMinutes(1)));
    }, new Dictionary<string, string?> { ["LinkIntake:Enabled"] = enabled ? "true" : "false" });

    private static byte[] HtmlPage(string body, int status = 200) => Reply(status, Encoding.UTF8.GetBytes(body), "Content-Type: text/html; charset=utf-8\r\n");

    private static string Feedback(string home) => Regex.Match(HomeClient.WithoutIntakeTemplate(home), "<div id=\"intake-feedback\".*?</section>", RegexOptions.Singleline, TimeSpan.FromSeconds(1)).Value;

    private static string Original(string item) => item.Replace("/items/", "/sources/", StringComparison.Ordinal);

    private static IEnumerable<string> ItemLinks(string page) => Regex.Matches(page, "href=\"(/items/[0-9a-f-]{36})\"",
        RegexOptions.None, TimeSpan.FromSeconds(1)).Select(match => match.Groups[1].Value);

    // Only saved facts give the item its title. An event's name alone can show up in a page read halfway through that save.
    private const string ReadHeading = "<h1 id=\"item-title\">Próbny festyn</h1>";

    private static async Task<string> WaitForItemAsync(HttpClient client, string item, string expected)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        limit.CancelAfter(Limit);
        while (true)
        {
            var page = await ReadAsync(client, item);
            if (page.Contains(expected, StringComparison.Ordinal))
            {
                return page;
            }
            await Task.Delay(TimeSpan.FromMilliseconds(20), limit.Token);
        }
    }

    private static async Task<StoredSource> StoredAsync(IntakeHost host, string item)
    {
        var id = Guid.Parse(item.Split('/')[^1]);
        await using var scope = host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HouseholdDbContext>().Sources.IgnoreQueryFilters().SingleAsync(source => source.Id == id, Ct);
    }

    private static async Task AssertNoFactsAsync(IntakeHost host)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<HouseholdDbContext>();
        Assert.False(await database.Items.IgnoreQueryFilters().AnyAsync(Ct));
        Assert.False(await database.Events.IgnoreQueryFilters().AnyAsync(Ct));
        Assert.False(await database.Payments.IgnoreQueryFilters().AnyAsync(Ct));
    }

    private static string SavedItemLink(string page) => Assert.Single(Regex.Matches(page, "href=\"(/items/[0-9a-f-]{36})\"",
        RegexOptions.None, TimeSpan.FromSeconds(1))).Groups[1].Value;

    private static async Task<string> ReadAsync(HttpClient client, string path) =>
        WebUtility.HtmlDecode(await client.GetStringAsync(new Uri(path, UriKind.Relative), Ct));

    private static async Task AssertMissingAsync(HttpClient client, string path)
    {
        using var response = await client.GetAsync(new Uri(path, UriKind.Relative), Ct);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    /// <summary>Answers at once and keeps the texts it was given.</summary>
    private sealed class NoteReading : IEventExtractor
    {
        public System.Collections.Concurrent.ConcurrentQueue<string> Texts { get; } = [];

        public Task<ExtractionResult> ExtractAsync(byte[] bytes, string mediaType, DateOnly intakeDay, TypeCatalog catalog, CancellationToken cancellationToken)
        {
            Texts.Enqueue(Encoding.UTF8.GetString(bytes));
            return Task.FromResult(new ExtractionResult(SourceStatus.Succeeded, new ExtractedItem("Szkoła i przedszkole", null, "Próbny festyn", "Streszczenie festynu", [], [], [],
                [new("Próbny festyn", intakeDay.AddDays(1), null, null)], [new("Próbna wpłata", intakeDay.AddDays(2), null, 45, "PLN", null)])));
        }
    }

    private sealed class HeldReading(SourceStatus outcome) : IEventExtractor
    {
        private int _calls;
        public int Calls => Volatile.Read(ref _calls);
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<ExtractionResult> ExtractAsync(byte[] bytes, string mediaType, DateOnly intakeDay, TypeCatalog catalog, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _calls);
            Started.TrySetResult();
            await Release.Task;
            cancellationToken.ThrowIfCancellationRequested();
            return outcome == SourceStatus.InvalidOutput ? new(outcome) : new(outcome,
                new ExtractedItem(null, null, "Próbny festyn", null, [], [], [],
                    [new("Próbny festyn", intakeDay.AddDays(1), null, null)],
                    [new("Próbna wpłata", intakeDay.AddDays(2), null, 45, "PLN", null)],
                    TypeSuggestion: new ItemType("Sąsiedzi", "Spotkania sąsiedzkie.")));
        }
    }

    private sealed class ObserveIntake : IStartupFilter
    {
        public TaskCompletionSource Aborted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Finished { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (context, following) =>
            {
                if (context.Request.Method != "POST" || context.Request.Path != "/" || context.Request.QueryString.HasValue)
                {
                    await following(context);
                    return;
                }
                using var observed = context.RequestAborted.Register(() => Aborted.TrySetResult());
                try
                {
                    await following(context);
                }
                finally
                {
                    Finished.TrySetResult();
                }
            });
            next(app);
        };
    }
}
