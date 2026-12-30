using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Household.Web.Data;
using Household.Web.Extraction;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Household.Tests.PublicPageFetcherTests;

namespace Household.Tests;

public sealed class LinkNoteViewTests : IAsyncLifetime
{
    private const string Address = "http://festyn.example/a";
    private const string Failure = "Nie udało się odczytać strony. Wklej jej treść albo dodaj zrzut ekranu.";
    private const string Pending = "Odczyt jeszcze trwa";
    private const string ReadTitle = "<h1 id=\"item-title\">Próbny festyn</h1>";
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private readonly PostgresFixture _postgres = new();

    public ValueTask InitializeAsync() => _postgres.InitializeAsync();
    public ValueTask DisposeAsync() => _postgres.DisposeAsync();

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheSavedNoteOpensAnEscapedSnapshotWithoutContactingThePageAgain(bool enhanced)
    {
        const string note = "Festyn <b>x</b> " + Address;
        const string final = "http://festyn.example/plan";
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reply = Html("<p>Pierwotny plan</p><p>&lt;script&gt;alert(1)&lt;/script&gt;</p>");
        await using var page = new PageServer(async (request, stream, token) =>
        {
            await release.Task.WaitAsync(token);
            await stream.WriteAsync(request.StartsWith("GET /a ", StringComparison.Ordinal)
                ? Reply(302, [], $"Location: {final}\r\n") : Volatile.Read(ref reply), token);
        });
        await using var host = LinkHost(page, new Reading());
        using var client = host.CreateClient();

        var (item, receipt) = await SubmitAsync(client, note, enhanced);
        Assert.Contains("Notatka zapisana", receipt, StringComparison.Ordinal);
        Assert.Contains("Strona z linku jest jeszcze odczytywana", receipt, StringComparison.Ordinal);
        Assert.Contains("Otwórz zapisaną pozycję", WebUtility.HtmlDecode(receipt), StringComparison.Ordinal);
        Assert.DoesNotContain("data-keep-note=\"true\"", receipt, StringComparison.Ordinal);
        Assert.DoesNotContain(note, WebUtility.HtmlDecode(receipt), StringComparison.Ordinal);
        var pendingNote = WebUtility.HtmlDecode(await ReadAsync(client, Notes(item)));
        Assert.Contains(Pending, pendingNote, StringComparison.Ordinal);
        Assert.Contains(note, pendingNote, StringComparison.Ordinal);
        Assert.DoesNotContain("Zapisana treść strony", pendingNote, StringComparison.Ordinal);
        Assert.DoesNotContain($"href=\"{Address}\"", pendingNote, StringComparison.Ordinal);

        release.SetResult();
        var finished = await WaitForAsync(client, item, ReadTitle);
        var notePath = Match(finished, "href=\"(/notes/[^\"]+)\">Pokaż źródło");
        var snapshot = await ReadAsync(client, notePath);
        Assert.Contains("Festyn &lt;b&gt;x&lt;/b&gt; " + Address, snapshot, StringComparison.Ordinal);
        Assert.Contains("Zapisana treść strony", WebUtility.HtmlDecode(snapshot), StringComparison.Ordinal);
        Assert.Contains("<p>Pierwotny plan</p>", snapshot, StringComparison.Ordinal);
        Assert.Contains("<p>&lt;script&gt;alert(1)&lt;/script&gt;</p>", snapshot, StringComparison.Ordinal);
        Assert.DoesNotContain("<script>alert(1)</script>", snapshot, StringComparison.Ordinal);
        Assert.Contains($"href=\"{final}\" target=\"_blank\" rel=\"noopener noreferrer\"", snapshot, StringComparison.Ordinal);
        var accepted = page.Accepted;
        foreach (var changed in new[] { Html("<p>Nowy plan</p>"), Html("", 404) })
        {
            Volatile.Write(ref reply, changed);
            Assert.Equal(snapshot, await ReadAsync(client, notePath));
            Assert.Equal(accepted, page.Accepted);
        }
    }

    [Theory]
    [InlineData("sign-in")]
    [InlineData("missing")]
    [InlineData("timeout")]
    [InlineData("large")]
    [InlineData("pdf")]
    public async Task AnUnreadablePageLeavesAVisibleSavedNoteWithoutRefillingTheField(string scenario)
    {
        await using var page = new PageServer(async (_, stream, token) =>
        {
            if (scenario == "timeout")
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
            }
            var reply = scenario switch
            {
                "sign-in" => Html("<p>Zaloguj się</p><form><input type='password'></form>"),
                "missing" => Html("", 404),
                "large" => Html(new string('x', 2 * 1024 * 1024 + 1)),
                _ => Reply(200, "%PDF"u8.ToArray(), "Content-Type: application/pdf\r\n"),
            };
            await stream.WriteAsync(reply, token);
        });
        await using var host = LinkHost(page, new Reading(), scenario == "timeout" ? TimeSpan.FromMilliseconds(250) : null);
        using var client = host.CreateClient();
        var (item, _) = await SubmitAsync(client, Address, enhanced: true);

        var detail = await WaitForAsync(client, item, "Nie udało się odczytać");
        Assert.Contains(Failure, detail, StringComparison.Ordinal);
        Assert.Contains("Notatka jest zapisana", detail, StringComparison.Ordinal);
        var note = Notes(item);
        var saved = WebUtility.HtmlDecode(await ReadAsync(client, note));
        Assert.Contains(Address, saved, StringComparison.Ordinal);
        Assert.Contains(Failure, saved, StringComparison.Ordinal);
        Assert.DoesNotContain("Zapisana treść strony", saved, StringComparison.Ordinal);
        Assert.DoesNotContain($"href=\"{Address}\"", saved, StringComparison.Ordinal);
        var home = await ReadHomeReceiptAsync(client, item);
        Assert.Contains(Failure, home, StringComparison.Ordinal);
        Assert.Contains("Notatka jest zapisana. Nie dodano wydarzenia.", home, StringComparison.Ordinal);
        Assert.Contains($"href=\"{note}\">Pokaż zapisaną notatkę", home, StringComparison.Ordinal);
        Assert.Contains($"href=\"{item}\">Otwórz zapisaną pozycję", home, StringComparison.Ordinal);
        Assert.DoesNotContain("Nie udało się odczytać danych", home, StringComparison.Ordinal);
        Assert.DoesNotContain(Address, home, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AFailedPageStaysVisibleWithFactsAndWaitsForTheNotesOwnWords(bool uncertain)
    {
        var gate = new BrowserReviewHost.ReadingGate();
        var extractor = new Reading(uncertain, gate);
        await using var page = new PageServer((_, _) => Html("", 404));
        await using var host = LinkHost(page, extractor);
        using var client = host.CreateClient();
        var (item, _) = await SubmitAsync(client, "Festyn w sobotę " + Address, enhanced: true);
        await gate.Started.Task.WaitAsync(Limit, Ct);
        try
        {
            await AssertPendingAsync(client, item);
            var pendingNote = WebUtility.HtmlDecode(await ReadAsync(client, Notes(item)));
            Assert.Contains(Address, pendingNote, StringComparison.Ordinal);
            Assert.DoesNotContain("Zapisana treść strony", pendingNote, StringComparison.Ordinal);
            Assert.DoesNotContain($"href=\"{Address}\"", pendingNote, StringComparison.Ordinal);
        }
        finally
        {
            gate.Release.TrySetResult();
        }

        var finished = await WaitForAsync(client, item, ReadTitle);
        var home = await ReadHomeReceiptAsync(client, item);
        foreach (var html in new[] { finished, home })
        {
            Assert.Contains(Failure, html, StringComparison.Ordinal);
            Assert.Contains("Notatka jest zapisana", html, StringComparison.Ordinal);
            if (uncertain)
            {
                Assert.Contains("Część danych jest niepewna.", html, StringComparison.Ordinal);
            }
        }
        Assert.Contains("Próbne wydarzenie", finished, StringComparison.Ordinal);
        Assert.DoesNotContain("nadal w polu", home, StringComparison.Ordinal);
        Assert.DoesNotContain(Address, home, StringComparison.Ordinal);
        var list = WebUtility.HtmlDecode(await ReadAsync(client, "/items"));
        Assert.Contains(">Nie udało się odczytać strony</p>", list, StringComparison.Ordinal);
        Assert.DoesNotContain("Część danych jest niepewna", list, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RestartFinishesAnUnfinishedNoteWithoutRefetchingASavedPageOrDuplicatingFacts(bool pageSaved)
    {
        var gate = new BrowserReviewHost.ReadingGate();
        await using var page = new PageServer((_, _) => Html("<p>Zachowany plan festynu</p>"));
        var network = LocalNetwork(page);
        if (!pageSaved)
        {
            network = network with
            {
                Resolve = async (_, token) =>
                {
                    await gate.HoldAsync(token);
                    return [IPAddress.Loopback];
                }
            };
        }
        string item;
        await using (var first = LinkHost(page, new Reading(gate: pageSaved ? gate : null), network: network))
        {
            using var client = first.CreateClient();
            (item, _) = await SubmitAsync(client, "Proszę zapisać " + Address, enhanced: true);
            await gate.Started.Task.WaitAsync(Limit, Ct);
            if (pageSaved)
            {
                await AssertPendingAsync(client, item);
                Assert.Contains("Zachowany plan festynu", await ReadAsync(client, Notes(item)), StringComparison.Ordinal);
            }
        }
        Assert.Equal(pageSaved ? 1 : 0, page.Accepted);

        await using (var restarted = LinkHost(page, new Reading()))
        {
            using var client = restarted.CreateClient();
            var finished = await WaitForAsync(client, item, ReadTitle);
            Assert.Single(Regex.Matches(finished, "<h3>Próbne wydarzenie</h3>", RegexOptions.None, TimeSpan.FromSeconds(1)));
            Assert.Contains("Zachowany plan festynu", await ReadAsync(client, Notes(item)), StringComparison.Ordinal);
            Assert.Equal(1, page.Accepted);
        }
        // A further launch must skip completed work as it drains the queue for a later note.
        await using var again = LinkHost(page, new Reading());
        using var later = again.CreateClient();
        var (newItem, _) = await SubmitAsync(later, "Drugi festyn " + Address, enhanced: true);
        await WaitForAsync(later, newItem, ReadTitle);
        Assert.Equal(2, page.Accepted);
        var original = WebUtility.HtmlDecode(await ReadAsync(later, item));
        Assert.Single(Regex.Matches(original, "<h3>Próbne wydarzenie</h3>", RegexOptions.None, TimeSpan.FromSeconds(1)));
    }

    [Fact]
    public async Task AnUnexpectedExtractionErrorEndsTheReadingAndKeepsTheSnapshot()
    {
        await using var page = new PageServer((_, _) => Html("<p>Zachowany plan festynu</p>"));
        await using var host = LinkHost(page, new Reading());
        using var client = host.CreateClient();
        var (broken, _) = await SubmitAsync(client, "Próbny błąd " + Address, enhanced: true);
        var (later, _) = await SubmitAsync(client, "Drugi festyn " + Address, enhanced: true);
        await WaitForAsync(client, later, ReadTitle);
        var detail = WebUtility.HtmlDecode(await ReadAsync(client, broken));
        Assert.Contains("Nie udało się odczytać danych", detail, StringComparison.Ordinal);
        Assert.DoesNotContain(Pending, detail, StringComparison.Ordinal);
        Assert.Contains("Zachowany plan festynu", await ReadAsync(client, Notes(broken)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheModelReceivesTheWholeProseAndOnlyTheFirstFortyThousandPageCharacters()
    {
        var prose = new string('n', 42_000) + " koniec notatki";
        var pageText = new string('a', 39_999) + "bsaved-tail";
        var reading = new Reading();
        await using var page = new PageServer((_, _) => Html($"<p>{pageText}</p>"));
        await using var host = LinkHost(page, reading);
        using var client = host.CreateClient();
        var (item, _) = await SubmitAsync(client, prose + " " + Address, enhanced: true);
        await WaitForAsync(client, item, ReadTitle);

        Assert.Equal(prose + "\n\n" + new string('a', 39_999) + "b", await reading.Input.Task.WaitAsync(Limit, Ct));
        Assert.Contains(pageText, await ReadAsync(client, Notes(item)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task APrivateSnapshotIsMissingToAnotherAccountUntilTheOwnerSharesIt()
    {
        var google = new AuthTests.FakeGoogle();
        await using var page = new PageServer((_, _) => Html("<p>Prywatny program festynu</p>"));
        await using var host = OwnerPrivacyTests.CreateHost(_postgres.ConnectionString, google, services =>
        {
            services.AddSingleton<IEventExtractor>(new Reading());
            services.AddSingleton(LocalNetwork(page));
        }, new() { ["LinkIntake:Enabled"] = "true" });
        using var owner = new AuthTests.Browser(host);
        using var other = new AuthTests.Browser(host);
        await OwnerPrivacyTests.SignInAsync(google, owner, OwnerPrivacyTests.OwnerSubject, IntakeHost.AllowedEmail);
        await OwnerPrivacyTests.SignInAsync(google, other, OwnerPrivacyTests.SecondSubject, OwnerPrivacyTests.SecondEmail);
        const string text = "Notatka dla Oli " + Address;
        var id = await OwnerPrivacyTests.SaveAsync(owner, text);
        var item = $"/items/{id}";
        await WaitForAsync(() => owner.ReadAsync(item), ReadTitle);

        foreach (var route in new[] { "/notes/", "/items/" })
        {
            await OwnerPrivacyTests.AssertMissingEquivalentAsync(target => other.GetAsync(route + target), id, Guid.NewGuid());
            using var missing = await other.GetAsync(route + id);
            var body = await missing.Content.ReadAsStringAsync(Ct);
            Assert.DoesNotContain("Prywatny program festynu", body, StringComparison.Ordinal);
            Assert.DoesNotContain(Address, body, StringComparison.Ordinal);
        }
        using var shared = await OwnerPrivacyTests.PostAsync(owner, item + "?handler=Share", "sharing", new() { ["shared"] = "true" });
        shared.EnsureSuccessStatusCode();
        var sharedItem = WebUtility.HtmlDecode(await other.ReadAsync(item));
        var note = Match(sharedItem, "href=\"(/notes/[^\"]+)\">Pokaż źródło");
        var snapshot = await other.ReadAsync(note);
        Assert.Contains(text, snapshot, StringComparison.Ordinal);
        Assert.Contains("Prywatny program festynu", snapshot, StringComparison.Ordinal);
        Assert.Contains($"href=\"{Address}\"", snapshot, StringComparison.Ordinal);
    }

    [Fact]
    public async Task APlainNoteHasOnlyItsOriginalTextAndNoPageSection()
    {
        await using var host = new IntakeHost(_postgres.ConnectionString, services => services.AddSingleton<IEventExtractor>(new Reading()));
        using var client = host.CreateClient();
        const string text = "Festyn przy szkole";
        var (item, _) = await SubmitAsync(client, text);
        var note = WebUtility.HtmlDecode(await ReadAsync(client, Notes(item)));
        Assert.Contains(text, note, StringComparison.Ordinal);
        Assert.DoesNotContain("page-label", note, StringComparison.Ordinal);
        Assert.DoesNotContain(Pending, note, StringComparison.Ordinal);
        Assert.DoesNotContain(Failure, note, StringComparison.Ordinal);
    }

    private static async Task AssertPendingAsync(HttpClient client, string item)
    {
        var home = await ReadHomeReceiptAsync(client, item);
        Assert.Contains("Notatka zapisana", home, StringComparison.Ordinal);
        Assert.DoesNotContain("Nie dodano wydarzenia", home, StringComparison.Ordinal);
        Assert.DoesNotContain("data-keep-note=\"true\"", home, StringComparison.Ordinal);
        foreach (var path in new[] { item, Notes(item), "/items" })
        {
            var html = WebUtility.HtmlDecode(await ReadAsync(client, path));
            Assert.Contains(Pending, html, StringComparison.Ordinal);
            Assert.DoesNotContain(Failure, html, StringComparison.Ordinal);
        }
    }

    private static string Notes(string item) => item.Replace("/items/", "/notes/", StringComparison.Ordinal);
    private static async Task<string> ReadHomeReceiptAsync(HttpClient client, string item) =>
        WebUtility.HtmlDecode(HomeClient.WithoutIntakeTemplate(await ReadAsync(client, "/?submitted=" + item.Split('/')[^1])));

    private IntakeHost LinkHost(PageServer page, IEventExtractor extractor, TimeSpan? timeout = null, PageFetchNetwork? network = null) => new(_postgres.ConnectionString, services =>
    {
        services.AddSingleton(extractor);
        services.AddSingleton(new PublicPageFetcher(network ?? LocalNetwork(page), timeout ?? TimeSpan.FromMinutes(1)));
    });

    private static byte[] Html(string body, int status = 200) => Reply(status, Encoding.UTF8.GetBytes(body), "Content-Type: text/html; charset=utf-8\r\n");

    private static async Task<(string Item, string Receipt)> SubmitAsync(HttpClient client, string note, bool enhanced = false)
    {
        string receipt;
        if (enhanced)
        {
            using var request = HomeClient.IntakeRequest(await ReadAsync(client, "/"), note, null, enhanced: true);
            using var response = await client.SendAsync(request, Ct);
            response.EnsureSuccessStatusCode();
            receipt = await response.Content.ReadAsStringAsync(Ct);
        }
        else
        {
            receipt = await HomeClient.SubmitAsync(client, note, null, Ct);
        }
        var feedback = Match(receipt, "(<div id=\"intake-feedback\".*?)(?:</section>|\\z)");
        return (Match(feedback, "href=\"(/items/[0-9a-f-]{36})\""), receipt);
    }

    private static string Match(string html, string pattern)
    {
        var match = Regex.Match(html, pattern, RegexOptions.Singleline, TimeSpan.FromSeconds(1));
        Assert.True(match.Success, $"No match for {pattern}");
        return match.Groups[1].Value;
    }

    private static Task<string> ReadAsync(HttpClient client, string path) => client.GetStringAsync(new Uri(path, UriKind.Relative), Ct);

    private static Task<string> WaitForAsync(HttpClient client, string path, string expected) => WaitForAsync(() => ReadAsync(client, path), expected);

    private static async Task<string> WaitForAsync(Func<Task<string>> read, string expected)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        limit.CancelAfter(Limit);
        while (true)
        {
            var html = WebUtility.HtmlDecode(await read());
            if (html.Contains(expected, StringComparison.Ordinal))
            {
                return html;
            }
            await Task.Delay(TimeSpan.FromMilliseconds(20), limit.Token);
        }
    }

    private sealed class Reading(bool uncertain = false, BrowserReviewHost.ReadingGate? gate = null) : IEventExtractor
    {
        public TaskCompletionSource<string> Input { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<ExtractionResult> ExtractAsync(byte[] bytes, string mediaType, DateOnly intakeDay, TypeCatalog catalog, CancellationToken cancellationToken)
        {
            var text = Encoding.UTF8.GetString(bytes);
            if (text.StartsWith("Próbny błąd", StringComparison.Ordinal))
            {
                throw new InvalidOperationException("Invented model failure");
            }
            Input.TrySetResult(text);
            if (gate is not null)
            {
                await gate.HoldAsync(cancellationToken);
            }
            return new ExtractionResult(uncertain ? SourceStatus.Uncertain : SourceStatus.Succeeded,
                new ExtractedItem("Szkoła i przedszkole", null, "Próbny festyn", null, [], [], [],
                    [new("Próbne wydarzenie", uncertain ? null : intakeDay.AddDays(1), null, uncertain ? "Nie podano daty." : null)], []));
        }
    }
}
