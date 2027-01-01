using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Household.Web.Data;
using Household.Web.Extraction;
using Microsoft.EntityFrameworkCore;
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
            Assert.Equal(OwnerPrivacyTests.Normalize(snapshot, null), OwnerPrivacyTests.Normalize(await ReadAsync(client, notePath), null));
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
        const string prose = "Proszę zapisać";
        const string note = prose + " " + Address;
        var firstFortyThousand = "Zachowany plan festynu ".PadRight(40_000, 'a');
        var pageText = firstFortyThousand + " zapisany koniec";
        var gate = new BrowserReviewHost.ReadingGate();
        await using var page = new PageServer((_, _) => Html($"<p>{pageText}</p>"));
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
        var intake = new DateTimeOffset(2027, 5, 1, 23, 30, 0, TimeSpan.Zero);
        await using (var first = LinkHost(page, new Reading(gate: pageSaved ? gate : null), network: network, clock: new FixedClock(intake)))
        {
            using var client = first.CreateClient();
            (item, _) = await SubmitAsync(client, note, enhanced: true);
            await gate.Started.Task.WaitAsync(Limit, Ct);
            if (pageSaved)
            {
                await AssertPendingAsync(client, item);
                var saved = WebUtility.HtmlDecode(await ReadAsync(client, Notes(item)));
                Assert.Contains(note, saved, StringComparison.Ordinal);
                Assert.Contains(pageText, saved, StringComparison.Ordinal);
            }
        }
        Assert.Equal(pageSaved ? 1 : 0, page.Accepted);

        var resumedReading = new Reading();
        await using (var restarted = LinkHost(page, resumedReading, clock: new FixedClock(intake.AddDays(7))))
        {
            using var client = restarted.CreateClient();
            var finished = await WaitForAsync(client, item, ReadTitle);
            Assert.Single(Regex.Matches(finished, "<h3>Próbne wydarzenie</h3>", RegexOptions.None, TimeSpan.FromSeconds(1)));
            Assert.Equal(($"{prose}\n\n{firstFortyThousand}", new DateOnly(2027, 5, 2), true), await resumedReading.Input.Task.WaitAsync(Limit, Ct));
            var saved = WebUtility.HtmlDecode(await ReadAsync(client, Notes(item)));
            Assert.Contains(note, saved, StringComparison.Ordinal);
            Assert.Contains(pageText, saved, StringComparison.Ordinal);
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

    [Theory]
    [InlineData(false, "facts")]
    [InlineData(true, "facts")]
    [InlineData(false, "empty")]
    [InlineData(false, "throw")]
    public async Task CompetingReadingsUseTheWinningPageAndKeepOnlyTheFirstFinalResult(bool failedPage, string lateResult)
    {
        const string prose = "Festyn przy szkole";
        const string note = prose + " " + Address;
        const string final = "http://festyn.example/zapisany-plan";
        const string pageText = "Wybrany plan festynu";
        var firstFetch = new BrowserReviewHost.ReadingGate();
        var secondFetch = new BrowserReviewHost.ReadingGate();
        var firstReading = new BrowserReviewHost.ReadingGate();
        var secondReading = new BrowserReviewHost.ReadingGate();
        var firstResult = FestivalResult("A", SourceStatus.Succeeded, new DateOnly(2027, 5, 1), 18m);
        var secondResult = FestivalResult("B", SourceStatus.Uncertain, new DateOnly(2027, 5, 2), 25m);
        var first = new Reading(gate: firstReading, result: () => firstResult);
        var second = new Reading(gate: secondReading, result: () => lateResult switch
        {
            "empty" => new(SourceStatus.InvalidOutput),
            "throw" => throw new InvalidOperationException("Invented late model failure"),
            _ => secondResult,
        });
        await using var winnerPage = new PageServer(async (request, stream, token) =>
        {
            await firstFetch.HoldAsync(token);
            var response = failedPage ? Html("", 404) : request.StartsWith("GET /a ", StringComparison.Ordinal)
                ? Reply(302, [], $"Location: {final}\r\n") : Html($"<p>{pageText}</p>");
            await stream.WriteAsync(response, token);
        });
        await using var loserPage = new PageServer(async (_, stream, token) =>
        {
            await secondFetch.HoldAsync(token);
            await stream.WriteAsync(Html("<p>Inny plan festynu</p>"), token);
        });
        await using var winner = LinkHost(winnerPage, first);
        await using var loser = LinkHost(loserPage, second);
        using var client = winner.CreateClient();
        await DrainQueueAsync(winner);
        await DrainQueueAsync(loser);

        var (item, _) = await SubmitAsync(client, note, enhanced: true);
        var id = Guid.Parse(item.Split('/')[^1]);
        await using var scope = winner.Services.CreateAsyncScope();
        await using var database = IntakeHost.OpenDatabaseAsInventedAccount(scope.ServiceProvider);
        var original = await ReadSourceAsync(database, id);
        loser.Services.GetRequiredService<LinkNoteJobs>().Add(new(id, original.OwnerKey));
        await firstFetch.Started.Task.WaitAsync(Limit, Ct);
        await secondFetch.Started.Task.WaitAsync(Limit, Ct);

        firstFetch.Release.SetResult();
        await firstReading.Started.Task.WaitAsync(Limit, Ct);
        secondFetch.Release.SetResult();
        var expected = failedPage ? prose : $"{prose}\n\n{pageText}";
        var firstInput = await first.Input.Task.WaitAsync(Limit, Ct);
        var secondInput = await second.Input.Task.WaitAsync(Limit, Ct);
        Assert.Equal((expected, !failedPage), (firstInput.Text, firstInput.FromPage));
        Assert.Equal((expected, !failedPage), (secondInput.Text, secondInput.FromPage));
        var stored = await ReadSourceAsync(database, id);
        Assert.Equal(SourceStatus.Pending, stored.Status);
        Assert.Equal(note, stored.Note);
        Assert.Equal(failedPage ? PageOutcome.Failed : PageOutcome.Read, stored.PageOutcome);
        Assert.Equal(failedPage ? Address : final, stored.LinkAddress);
        Assert.Equal(failedPage ? null : pageText, stored.PageText);
        Assert.Equal(failedPage ? nameof(PageFetchFailure.HttpError) : null, stored.PageFailure);
        Assert.Equal(failedPage ? 1 : 2, winnerPage.Accepted);
        Assert.Equal(1, loserPage.Accepted);

        // Losing the page save does not prevent this worker from committing the reading first.
        var loserFinishesFirst = !failedPage && lateResult == "facts";
        var (early, late, expectedResult) = loserFinishesFirst
            ? ((Host: loser, Gate: secondReading), (Host: winner, Gate: firstReading), secondResult)
            : ((Host: winner, Gate: firstReading), (Host: loser, Gate: secondReading), firstResult);
        early.Gate.Release.SetResult();
        await DrainQueueAsync(early.Host);
        Assert.Equal(expectedResult.Status, (await ReadSourceAsync(database, id)).Status);
        await AssertFactsAsync(database, id, expectedResult);

        // The late empty result has no rows to insert, so a duplicate-key error cannot hide a status overwrite.
        late.Gate.Release.SetResult();
        await DrainQueueAsync(late.Host);
        var finished = await ReadSourceAsync(database, id);
        Assert.Equal(expectedResult.Status, finished.Status);
        await AssertFactsAsync(database, id, expectedResult);
        Assert.Equal((stored.Note, stored.PageOutcome, stored.PageText, stored.PageFailure, stored.LinkAddress),
            (finished.Note, finished.PageOutcome, finished.PageText, finished.PageFailure, finished.LinkAddress));
        Assert.Equal(failedPage ? 1 : 2, winnerPage.Accepted);
        Assert.Equal(1, loserPage.Accepted);
    }

    private static ExtractionResult FestivalResult(string name, SourceStatus status, DateOnly date, decimal amount) => new(status,
        new ExtractedItem("Szkoła i przedszkole", null, $"Festyn {name}", $"Plan {name}", [$"Ola {name}"], [], [],
            [new($"Wydarzenie {name}", date, new TimeOnly(15, 0), null, date.AddDays(1))],
            [new($"Opłata {name}", date, null, amount, "PLN", null)]));

    private static async Task AssertFactsAsync(HouseholdDbContext database, Guid id, ExtractionResult result)
    {
        var expected = Assert.IsType<ExtractedItem>(result.Item);
        var item = Assert.Single(await database.Items.AsNoTracking().Where(row => row.SourceId == id).ToListAsync(Ct));
        Assert.Equal((expected.TypeName, expected.TypeRejection, expected.Title, expected.Summary),
            (item.TypeName, item.TypeRejection, item.Title, item.Summary));
        var other = item.ReadOtherFacts();
        Assert.Equal(expected.People, other.People);
        Assert.Equal(expected.Dates, other.Dates);
        Assert.Equal(expected.Amounts, other.Amounts);
        Assert.Equal(expected.PeopleReasons, other.PeopleReasons);
        var calendar = Assert.Single(await database.Events.AsNoTracking().Where(row => row.SourceId == id).ToListAsync(Ct));
        Assert.Equal(Assert.Single(expected.Events), new ExtractedEvent(calendar.Title, calendar.Date, calendar.Time, calendar.DateReason, calendar.EndDate));
        var payment = Assert.Single(await database.Payments.AsNoTracking().Where(row => row.SourceId == id).ToListAsync(Ct));
        Assert.Equal(Assert.Single(expected.Payments), new ExtractedPayment(payment.Title, payment.Date, payment.DateReason, payment.Amount, payment.Currency, payment.AmountReason));
        Assert.False(payment.IsPaid);
    }

    private static Task<StoredSource> ReadSourceAsync(HouseholdDbContext database, Guid id) =>
        database.Sources.AsNoTracking().SingleAsync(source => source.Id == id, Ct);

    // A later bare link with a saved failure goes through this worker's queue without using the page or model.
    private static async Task DrainQueueAsync(IntakeHost host)
    {
        await using var scope = host.Services.CreateAsyncScope();
        await using var database = IntakeHost.OpenDatabaseAsInventedAccount(scope.ServiceProvider);
        var barrier = await SaveBareLinkWithPageFailureAsync(database);
        host.Services.GetRequiredService<LinkNoteJobs>().Add(new(barrier.Id, barrier.OwnerKey));
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        limit.CancelAfter(Limit);
        while ((await ReadSourceAsync(database, barrier.Id)).Status != SourceStatus.InvalidOutput)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(20), limit.Token);
        }
    }

    private static async Task<StoredSource> SaveBareLinkWithPageFailureAsync(HouseholdDbContext database, PageFetchFailure reason = PageFetchFailure.HttpError)
    {
        var note = new StoredSource
        {
            Id = Guid.NewGuid(),
            Note = Address,
            LinkAddress = Address,
            PageOutcome = PageOutcome.Failed,
            PageFailure = reason.ToString(),
            IntakeAt = DateTimeOffset.UtcNow,
        };
        database.Sources.Add(note);
        await database.SaveChangesAsync(Ct);
        return note;
    }

    [Fact]
    public async Task ARequeuedFailedBareLinkFinishesWithoutFetchingOrExtractingAndReplayDoesNothing()
    {
        var reading = new Reading();
        await using var page = new PageServer((_, _) => Html("<p>Nowy plan festynu</p>"));
        await using var host = LinkHost(page, reading);
        using var client = host.CreateClient();
        await DrainQueueAsync(host);
        await using var scope = host.Services.CreateAsyncScope();
        await using var database = IntakeHost.OpenDatabaseAsInventedAccount(scope.ServiceProvider);
        var saved = await SaveBareLinkWithPageFailureAsync(database, PageFetchFailure.TimedOut);
        var item = $"/items/{saved.Id}";
        Assert.Contains(Pending, WebUtility.HtmlDecode(await ReadAsync(client, item)), StringComparison.Ordinal);
        var jobs = host.Services.GetRequiredService<LinkNoteJobs>();
        var job = new LinkNoteJob(saved.Id, saved.OwnerKey);

        for (var run = 0; run < 2; run++)
        {
            jobs.Add(job);
            await DrainQueueAsync(host);
            var detail = WebUtility.HtmlDecode(await ReadAsync(client, item));
            Assert.Contains(Failure, detail, StringComparison.Ordinal);
            Assert.DoesNotContain(Pending, detail, StringComparison.Ordinal);
            var finished = await ReadSourceAsync(database, saved.Id);
            Assert.Equal(SourceStatus.InvalidOutput, finished.Status);
            Assert.Equal((Address, Address, PageOutcome.Failed, nameof(PageFetchFailure.TimedOut), (string?)null),
                (finished.Note, finished.LinkAddress, finished.PageOutcome, finished.PageFailure, finished.PageText));
            Assert.Equal(0, page.Accepted);
            Assert.False(reading.Input.Task.IsCompleted);
            await AssertNoFactsAsync(database, saved.Id);
        }
    }

    [Fact]
    public async Task AQueuedJobCannotReadOrChangeASharedLinkForADifferentOwner()
    {
        var reading = new Reading();
        await using var page = new PageServer((_, _) => Html("<p>Prywatny plan festynu</p>"));
        await using var host = LinkHost(page, reading);
        await DrainQueueAsync(host);
        await using var scope = host.Services.CreateAsyncScope();
        await using var database = IntakeHost.OpenDatabaseAsInventedAccount(scope.ServiceProvider);
        var saved = new StoredSource
        {
            Id = Guid.NewGuid(),
            Note = "Festyn przy szkole " + Address,
            LinkAddress = Address,
            PageOutcome = PageOutcome.Pending,
            IntakeAt = DateTimeOffset.UtcNow,
            IsShared = true,
            OwnerKey = "fixture-source-owner",
        };
        database.Sources.Add(saved);
        await database.SaveChangesAsync(Ct);

        host.Services.GetRequiredService<LinkNoteJobs>().Add(new(saved.Id, "fixture-other-owner"));
        await DrainQueueAsync(host);

        var pending = await ReadSourceAsync(database, saved.Id);
        Assert.Equal((saved.Note, saved.LinkAddress, saved.OwnerKey, true, PageOutcome.Pending, SourceStatus.Pending),
            (pending.Note, pending.LinkAddress, pending.OwnerKey, pending.IsShared, pending.PageOutcome, pending.Status));
        Assert.Null(pending.PageText);
        Assert.Null(pending.PageFailure);
        Assert.Equal(0, page.Accepted);
        Assert.False(reading.Input.Task.IsCompleted);
        await AssertNoFactsAsync(database, saved.Id);
    }

    private static async Task AssertNoFactsAsync(HouseholdDbContext database, Guid id)
    {
        Assert.False(await database.Items.AnyAsync(row => row.SourceId == id, Ct));
        Assert.False(await database.Events.AnyAsync(row => row.SourceId == id, Ct));
        Assert.False(await database.Payments.AnyAsync(row => row.SourceId == id, Ct));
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
        await using var scope = host.Services.CreateAsyncScope();
        await using var database = IntakeHost.OpenDatabaseAsInventedAccount(scope.ServiceProvider);
        var id = Guid.Parse(broken.Split('/')[^1]);
        var saved = await ReadSourceAsync(database, id);
        Assert.Equal(SourceStatus.InvalidOutput, saved.Status);
        Assert.Equal((PageOutcome.Read, "Zachowany plan festynu", (string?)null, Address),
            (saved.PageOutcome, saved.PageText, saved.PageFailure, saved.LinkAddress));
        await AssertNoFactsAsync(database, id);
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

        Assert.Equal(prose + "\n\n" + new string('a', 39_999) + "b", (await reading.Input.Task.WaitAsync(Limit, Ct)).Text);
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

    private IntakeHost LinkHost(PageServer page, IEventExtractor extractor, TimeSpan? timeout = null, PageFetchNetwork? network = null,
        TimeProvider? clock = null) => new(_postgres.ConnectionString, services =>
    {
        services.AddSingleton(extractor);
        services.AddSingleton(new PublicPageFetcher(network ?? LocalNetwork(page), timeout ?? TimeSpan.FromMinutes(1)));
        if (clock is not null)
        {
            services.AddSingleton(clock);
        }
    });

    private sealed class FixedClock(DateTimeOffset intake) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => intake;
    }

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

    private sealed class Reading(bool uncertain = false, BrowserReviewHost.ReadingGate? gate = null, Func<ExtractionResult>? result = null) : IEventExtractor
    {
        public TaskCompletionSource<(string Text, DateOnly Day, bool FromPage)> Input { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<ExtractionResult> ExtractAsync(byte[] bytes, string mediaType, DateOnly intakeDay, TypeCatalog catalog, CancellationToken cancellationToken) =>
            ReadAsync(bytes, intakeDay, false, cancellationToken);

        public Task<ExtractionResult> ExtractPageAsync(byte[] text, DateOnly intakeDay, TypeCatalog catalog, CancellationToken cancellationToken) =>
            ReadAsync(text, intakeDay, true, cancellationToken);

        private async Task<ExtractionResult> ReadAsync(byte[] bytes, DateOnly intakeDay, bool fromPage, CancellationToken cancellationToken)
        {
            var text = Encoding.UTF8.GetString(bytes);
            if (text.StartsWith("Próbny błąd", StringComparison.Ordinal))
            {
                throw new InvalidOperationException("Invented model failure");
            }
            Input.TrySetResult((text, intakeDay, fromPage));
            if (gate is not null)
            {
                await gate.HoldAsync(cancellationToken);
            }
            return result?.Invoke() ?? new ExtractionResult(uncertain ? SourceStatus.Uncertain : SourceStatus.Succeeded,
                new ExtractedItem("Szkoła i przedszkole", null, "Próbny festyn", null, [], [], [],
                    [new("Próbne wydarzenie", uncertain ? null : intakeDay.AddDays(1), null, uncertain ? "Nie podano daty." : null)], []));
        }
    }
}
