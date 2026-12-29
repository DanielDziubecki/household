using System.Net;
using System.Text.RegularExpressions;
using Household.Web.Data;
using Household.Web.Extraction;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Household.Tests;

public sealed class IntakeLifecycleTests : IAsyncLifetime
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);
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

    private static string SavedItemLink(string page) => Assert.Single(Regex.Matches(page, "href=\"(/items/[0-9a-f-]{36})\"",
        RegexOptions.None, TimeSpan.FromSeconds(1))).Groups[1].Value;

    private static async Task<string> ReadAsync(HttpClient client, string path) =>
        WebUtility.HtmlDecode(await client.GetStringAsync(new Uri(path, UriKind.Relative), Ct));

    private static async Task AssertMissingAsync(HttpClient client, string path)
    {
        using var response = await client.GetAsync(new Uri(path, UriKind.Relative), Ct);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    private sealed class HeldReading(SourceStatus outcome) : IEventExtractor
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<ExtractionResult> ExtractAsync(byte[] bytes, string mediaType, DateOnly intakeDay, TypeCatalog catalog, CancellationToken cancellationToken)
        {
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
