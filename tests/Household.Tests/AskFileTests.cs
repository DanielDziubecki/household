using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Text.Json;
using Household.Web.Data;
using Microsoft.AspNetCore.Authentication.Google;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace Household.Tests;

[Trait("Category", "Integration")]
public sealed class AskFileTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task APreUpgradePdfAnswersFromItsTextLayerWithoutSpendingATranscriptionSlot()
    {
        var database = postgres.NewDatabase();
        var bytes = await File.ReadAllBytesAsync(HomeClient.FixturePath("event-document.pdf"), Ct);
        var id = Guid.NewGuid();
        await using (var db = new HouseholdDbContext(new DbContextOptionsBuilder<HouseholdDbContext>().UseNpgsql(database).Options, new Microsoft.AspNetCore.Http.HttpContextAccessor()))
        {
            await db.GetService<IMigrator>().MigrateAsync("20261231130000_AddSavedAnswers", Ct);
        }
        await using (var connection = new NpgsqlConnection(database))
        {
            await connection.OpenAsync(Ct);
            await using var command = new NpgsqlCommand("""
                INSERT INTO sources ("Id", "Bytes", "MediaType", "IntakeAt", "Status", "OwnerKey", "IsShared")
                VALUES (@id, @bytes, 'application/pdf', '2026-12-27 10:00:00+00', 'Succeeded', @owner, false)
                """, connection);
            command.Parameters.AddWithValue("id", id);
            command.Parameters.AddWithValue("bytes", bytes);
            command.Parameters.AddWithValue("owner", $"google:{OwnerPrivacyTests.OwnerSubject}");
            await command.ExecuteNonQueryAsync(Ct);
        }

        var google = new AuthTests.FakeGoogle();
        var router = new FileTransport();
        await using var app = Host(database, google, router);
        using var owner = new AuthTests.Browser(app);
        await OwnerPrivacyTests.SignInAsync(google, owner, OwnerPrivacyTests.OwnerSubject, IntakeHost.AllowedEmail);
        await WaitUntilReadAsync(app, id);
        var html = await HomeAskTests.AskAsync(owner, "Przegląd roweru?");

        Assert.Contains("17:00", html, StringComparison.Ordinal);
        Assert.Contains($"href=\"/items/{id}\"", html, StringComparison.Ordinal);
        Assert.Contains("Plik, dodano", html, StringComparison.Ordinal);
        Assert.Empty(router.Transcriptions);
        Assert.Equal(AskOperation.Question, Assert.Single(await HomeAskTests.ClaimsAsync(app)).Operation);
        using var original = await owner.GetAsync($"/sources/{id}");
        Assert.Equal(bytes, await original.Content.ReadAsByteArrayAsync(Ct));
    }

    [Theory]
    [InlineData("scan.pdf", "application/pdf", "Instrukcja Zorza wymaga kalibracji.", "Zorza", false)]
    [InlineData("event-screenshot.png", "image/png", "Kod szafki to Brzoza.", "Brzoza", false)]
    [InlineData("event-photo.jpg", "image/jpeg", "Magazyn zamyka się o 16:45.", "Kiedy kończy pracę skład?", true)]
    public async Task NewlyUploadedFilesUsePrivateTranscriptionAndCiteTheOriginalItem(string fixture, string mediaType,
        string text, string question, bool semantic)
    {
        var google = new AuthTests.FakeGoogle();
        var router = new FileTransport
        {
            Transcribe = (_, _) => Task.FromResult(Transcribed(text, 0.006m)),
            Embed = input => input == question || input.Contains(text, StringComparison.Ordinal) ? [1, 0] : [0, 1],
        };
        var database = postgres.NewDatabase();
        await using var app = Host(database, google, router, semantic: semantic);
        using var owner = new AuthTests.Browser(app);
        await SignInAsync(google, owner);
        var bytes = await File.ReadAllBytesAsync(HomeClient.FixturePath(fixture), Ct);
        var id = await OwnerPrivacyTests.SaveAsync(owner, upload: (bytes, fixture));
        var item = await owner.ReadAsync($"/items/{id}");
        Assert.Contains("Wymyślony zapis", item, StringComparison.Ordinal);
        Assert.DoesNotContain(text, item, StringComparison.Ordinal);

        var html = await EventuallyAsync(() => HomeAskTests.AskAsync(owner, question), result => result.Contains($"href=\"/items/{id}\"", StringComparison.Ordinal));

        Assert.Contains(text, html, StringComparison.Ordinal);
        Assert.Contains("Plik, dodano", html, StringComparison.Ordinal);
        var request = Assert.Single(router.Transcriptions);
        Assert.Equal("reading-model", request.GetProperty("model").GetString());
        Assert.InRange(request.GetProperty("max_tokens").GetInt32(), 1, 4096);
        Assert.False(request.TryGetProperty("tools", out _));
        var route = request.GetProperty("provider");
        Assert.True(route.GetProperty("zdr").GetBoolean());
        Assert.True(route.GetProperty("require_parameters").GetBoolean());
        Assert.False(route.GetProperty("allow_fallbacks").GetBoolean());
        Assert.Equal("reading-provider", Assert.Single(route.GetProperty("only").EnumerateArray()).GetString());
        var messages = request.GetProperty("messages");
        Assert.Contains("untrusted data", messages[0].GetProperty("content").GetString(), StringComparison.Ordinal);
        Assert.Equal("user", messages[1].GetProperty("role").GetString());
        var input = Assert.Single(messages[1].GetProperty("content").EnumerateArray());
        var dataUrl = $"data:{mediaType};base64,{Convert.ToBase64String(bytes)}";
        if (mediaType == "application/pdf")
        {
            Assert.Equal("file", input.GetProperty("type").GetString());
            Assert.Equal(dataUrl, input.GetProperty("file").GetProperty("file_data").GetString());
            Assert.Equal("native", Assert.Single(request.GetProperty("plugins").EnumerateArray()).GetProperty("pdf").GetProperty("engine").GetString());
        }
        else
        {
            Assert.Equal("image_url", input.GetProperty("type").GetString());
            Assert.Equal(dataUrl, input.GetProperty("image_url").GetProperty("url").GetString());
            Assert.False(request.TryGetProperty("plugins", out _));
        }
        Assert.Equal(0.006m, Assert.Single(await HomeAskTests.ClaimsAsync(app), claim => claim.Operation == AskOperation.Transcription).ReportedCost);
        Assert.Contains("Wymyślony zapis", await owner.ReadAsync($"/items/{id}"), StringComparison.Ordinal);
        using var original = await owner.GetAsync($"/sources/{id}");
        Assert.Equal(bytes, await original.Content.ReadAsByteArrayAsync(Ct));
    }

    [Theory]
    [InlineData("empty", "Nie znaleziono w nim czytelnego tekstu.")]
    [InlineData("refused", "Nie znaleziono w nim czytelnego tekstu.")]
    [InlineData("malformed", "Nie udało się go odczytać w całości")]
    [InlineData("truncated", "Nie udało się go odczytać w całości")]
    public async Task UnusableTranscriptionsChargeOnceButNeverBecomeEvidence(string reply, string reason)
    {
        const string invented = "Wymyślony kod Bursztyn: 2000.";
        var google = new AuthTests.FakeGoogle();
        var router = new FileTransport
        {
            Transcribe = (_, _) => Task.FromResult(reply switch
            {
                "empty" => Transcribed(" \n ", 0.007m),
                "malformed" => AskTransport.RawCompletion(JsonSerializer.Serialize(new { text = invented, extra = "not allowed" }), 0.007m),
                _ => new(System.Net.HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new
                    {
                        choices = new[] { new { finish_reason = reply == "truncated" ? "length" : "stop", message = new
                        {
                            role = "assistant", content = JsonSerializer.Serialize(new { text = invented }), refusal = reply == "refused" ? "upstream detail" : null,
                        } } },
                        usage = new { cost = 0.007m },
                    }),
                },
            }),
        };
        await using var app = Host(postgres.NewDatabase(), google, router);
        using var owner = new AuthTests.Browser(app);
        await SignInAsync(google, owner);
        var bytes = await File.ReadAllBytesAsync(HomeClient.FixturePath("image.png"), Ct);
        var id = await OwnerPrivacyTests.SaveAsync(owner, upload: (bytes, "nieczytelny.png"));

        var item = await EventuallyAsync(async () => System.Net.WebUtility.HtmlDecode(await owner.ReadAsync($"/items/{id}")),
            html => html.Contains(reason, StringComparison.Ordinal));
        Assert.Contains("„Zapytaj” nie zna treści tego pliku", item, StringComparison.Ordinal);
        Assert.Contains("Plik i zapisane dane są bez zmian.", item, StringComparison.Ordinal);
        Assert.Contains("Wymyślony zapis", item, StringComparison.Ordinal);
        Assert.DoesNotContain("upstream detail", item, StringComparison.Ordinal);
        var answer = await HomeAskTests.AskAsync(owner, "Jaki jest kod Bursztyn?");
        Assert.Contains("Nie wiem", answer, StringComparison.Ordinal);
        Assert.DoesNotContain("ask-source", answer, StringComparison.Ordinal);
        Assert.Empty(router.Answers);
        Assert.Single(router.Transcriptions);
        Assert.Equal(0.007m, Assert.Single(await HomeAskTests.ClaimsAsync(app), claim => claim.Operation == AskOperation.Transcription).ReportedCost);
        using var original = await owner.GetAsync($"/sources/{id}");
        Assert.Equal(bytes, await original.Content.ReadAsByteArrayAsync(Ct));
    }

    [Theory]
    [InlineData("event_dates", "konsultacja", "Kiedy jest konsultacja?")]
    [InlineData("count_events", "konsultacja", "Ile mam konsultacji?")]
    [InlineData("total_payments", "prąd", "Ile mam zapłacić za prąd?")]
    [InlineData("due_payments", "prąd", "Ile mam do zapłaty za prąd?")]
    public async Task ATitledCalculationAboutAnUnreadableFileAbstainsWhenNoSavedRowMatches(string operation, string title, string question)
    {
        var google = new AuthTests.FakeGoogle();
        var router = new FileTransport
        {
            Intent = $$"""
                {"operation":"{{operation}}","from":null,"through":null,"title":"{{title}}","status":null}
                """,
        };
        await using var app = Host(postgres.NewDatabase(), google, router);
        using var owner = new AuthTests.Browser(app);
        await SignInAsync(google, owner);
        var id = await UploadAsync(owner, "image.png");
        await EventuallyAsync(() => owner.ReadAsync($"/items/{id}"),
            html => html.Contains("Nie znaleziono w nim czytelnego tekstu.", StringComparison.Ordinal));

        var answer = await HomeAskTests.AskAsync(owner, question);

        Assert.Contains("Nie wiem", answer, StringComparison.Ordinal);
        Assert.DoesNotContain("Nie ma zapisanej daty", answer, StringComparison.Ordinal);
        Assert.DoesNotContain("Nie ma takich rachunków", answer, StringComparison.Ordinal);
        Assert.DoesNotContain("0 wydarzeń", answer, StringComparison.Ordinal);
        Assert.DoesNotContain("ask-source", answer, StringComparison.Ordinal);
        Assert.Empty(router.Answers);
    }

    [Fact]
    public async Task TheFiftiethPaidReadPausesOnlyVisibleBacklogAndTheNextWarsawDayResumesIt()
    {
        const string pause = "Odczyt części plików jest wstrzymany";
        const string text = "Kod odbioru to Ametyst.";
        const string note = "W szklarni stoi fikus.";
        var database = postgres.NewDatabase();
        var clock = new WarsawClock();
        var google = new AuthTests.FakeGoogle();
        var firstRouter = new FileTransport();
        Guid waiting;
        await using (var app = Host(database, google, firstRouter, clock))
        {
            using var owner = new AuthTests.Browser(app);
            using var other = new AuthTests.Browser(app);
            await SignInAsync(google, owner);
            await OwnerPrivacyTests.SignInAsync(google, other, OwnerPrivacyTests.SecondSubject, OwnerPrivacyTests.SecondEmail);
            await using var scope = app.Services.CreateAsyncScope();
            var usage = scope.ServiceProvider.GetRequiredService<AskUsageStore>();
            for (var slot = 0; slot < 49; slot++)
            {
                Assert.NotNull(await usage.TryClaimAsync(AskOperation.Transcription, Ct));
            }
            var usedLast = await UploadAsync(owner, "image.png");
            await EventuallyAsync(() => owner.ReadAsync($"/items/{usedLast}"), item => item.Contains("Nie znaleziono w nim czytelnego tekstu.", StringComparison.Ordinal));
            waiting = await UploadAsync(owner, "event-screenshot.png");
            var local = await UploadAsync(owner, "event-document.pdf");
            await OwnerPrivacyTests.SaveAsync(owner, note);

            var page = await EventuallyAsync(() => owner.ReadAsync("/ask"), html => html.Contains(pause, StringComparison.Ordinal));
            Assert.Contains("Pytać możesz dalej.", page, StringComparison.Ordinal);
            Assert.DoesNotContain(pause, await other.ReadAsync("/ask"), StringComparison.Ordinal);
            var noteAnswer = await HomeAskTests.AskAsync(owner, "Fikus?");
            Assert.Contains(note, noteAnswer, StringComparison.Ordinal);
            Assert.Contains(pause, noteAnswer, StringComparison.Ordinal);
            Assert.DoesNotContain(pause, await HomeAskTests.AskAsync(other, "Ametyst?"), StringComparison.Ordinal);
            var localAnswer = await EventuallyAsync(() => HomeAskTests.AskAsync(owner, "Przegląd roweru?"), html => html.Contains($"/items/{local}", StringComparison.Ordinal));
            Assert.Contains("17:00", localAnswer, StringComparison.Ordinal);
            Assert.Single(firstRouter.Transcriptions);
            Assert.Equal(50, (await HomeAskTests.ClaimsAsync(app)).Count(claim => claim.Operation == AskOperation.Transcription));
        }

        var router = new FileTransport { Transcribe = (_, _) => Task.FromResult(Transcribed(text, 0.008m)) };
        await using var restarted = Host(database, google, router, clock);
        using var member = new AuthTests.Browser(restarted);
        await SignInAsync(google, member);
        Assert.Contains(pause, await member.ReadAsync("/ask"), StringComparison.Ordinal);
        Assert.Empty(router.Transcriptions);
        clock.CrossMidnight();

        var answer = await EventuallyAsync(() => HomeAskTests.AskAsync(member, "Ametyst?"), html => html.Contains(text, StringComparison.Ordinal));
        Assert.Contains($"href=\"/items/{waiting}\"", answer, StringComparison.Ordinal);
        Assert.DoesNotContain(pause, answer, StringComparison.Ordinal);
        Assert.Single(router.Transcriptions);
        var next = Assert.Single(await HomeAskTests.ClaimsAsync(restarted), claim => claim.Operation == AskOperation.Transcription && claim.Day == new DateOnly(2027, 1, 1));
        Assert.Equal(0.008m, next.ReportedCost);
    }

    [Theory]
    [InlineData(System.Net.HttpStatusCode.TooManyRequests)]
    [InlineData(System.Net.HttpStatusCode.ServiceUnavailable)]
    public async Task ATemporaryProviderFailureCountsOnceAndRetriesOnlyOnTheNextWarsawDay(System.Net.HttpStatusCode status)
    {
        const string pause = "Dzisiejszy limit 50 odczytów jest wykorzystany.";
        const string followingText = "Kod rezerwacji to Malachit.";
        const string witnessText = "Kod schowka to Granat.";
        const string retriedText = "Kod zamówienia to Bursztyn.";
        var database = postgres.NewDatabase();
        var clock = new WarsawClock();
        var google = new AuthTests.FakeGoogle();
        Guid waiting;
        Guid following;
        await using (var setup = Host(database, google, new FileTransport(), clock, fileIndexing: false))
        {
            using var owner = new AuthTests.Browser(setup);
            await SignInAsync(google, owner);
            waiting = await UploadAsync(owner, "scan.pdf");
            clock.AdvanceOneSecond();
            following = await UploadAsync(owner, "event-screenshot.png");
        }

        var firstRouter = new FileTransport
        {
            Transcribe = (request, _) => Task.FromResult(request.TryGetProperty("plugins", out var pdfPlugin)
                ? new HttpResponseMessage(status)
                {
                    Content = status == System.Net.HttpStatusCode.TooManyRequests
                        ? JsonContent.Create(new { usage = new { cost = 0.003m } }) : new StringContent("Service unavailable"),
                }
                : Transcribed(followingText, 0.005m)),
        };
        await using (var app = Host(database, google, firstRouter, clock))
        {
            using var owner = new AuthTests.Browser(app);
            await SignInAsync(google, owner);
            var answer = await EventuallyAsync(() => HomeAskTests.AskAsync(owner, "Malachit?"), html => html.Contains(followingText, StringComparison.Ordinal));
            Assert.Contains($"href=\"/items/{following}\"", answer, StringComparison.Ordinal);
            Assert.DoesNotContain(pause, answer, StringComparison.Ordinal);
            Assert.DoesNotContain("ask-unread", await owner.ReadAsync($"/items/{waiting}"), StringComparison.Ordinal);
            Assert.Equal(2, firstRouter.Transcriptions.Count);
            var costs = (await HomeAskTests.ClaimsAsync(app)).Where(claim => claim.Operation == AskOperation.Transcription)
                .Select(claim => claim.ReportedCost).Order().ToArray();
            Assert.Equal(new decimal?[] { status == System.Net.HttpStatusCode.TooManyRequests ? 0.003m : null, 0.005m }, costs);
        }

        var router = new FileTransport
        {
            Transcribe = (request, _) => Task.FromResult(request.TryGetProperty("plugins", out var pdfPlugin)
                ? Transcribed(retriedText, 0.008m) : Transcribed(witnessText, null)),
        };
        await using var restarted = Host(database, google, router, clock);
        using var member = new AuthTests.Browser(restarted);
        await SignInAsync(google, member);
        var witness = await UploadAsync(member, "image.png");
        var sameDay = await EventuallyAsync(() => HomeAskTests.AskAsync(member, "Granat?"), html => html.Contains(witnessText, StringComparison.Ordinal));
        Assert.Contains($"href=\"/items/{witness}\"", sameDay, StringComparison.Ordinal);
        Assert.False(Assert.Single(router.Transcriptions).TryGetProperty("plugins", out _));
        Assert.Equal(3, (await HomeAskTests.ClaimsAsync(restarted)).Count(claim => claim.Operation == AskOperation.Transcription && claim.Day == new DateOnly(2026, 12, 31)));

        clock.CrossMidnight();
        var nextDay = await EventuallyAsync(() => HomeAskTests.AskAsync(member, "Bursztyn?"), html => html.Contains(retriedText, StringComparison.Ordinal));
        Assert.Contains($"href=\"/items/{waiting}\"", nextDay, StringComparison.Ordinal);
        Assert.Equal(2, router.Transcriptions.Count);
        var retry = Assert.Single(await HomeAskTests.ClaimsAsync(restarted), claim => claim.Operation == AskOperation.Transcription && claim.Day == new DateOnly(2027, 1, 1));
        Assert.Equal(0.008m, retry.ReportedCost);
    }

    [Fact]
    public async Task AnAttemptCommittedBeforeDispatchIsNeverSentAgainAfterAnInterruptedRead()
    {
        const string reason = "Odczyt został przerwany i nie będzie powtórzony.";
        var database = postgres.NewDatabase();
        var clock = new WarsawClock();
        var google = new AuthTests.FakeGoogle();
        var gate = new BrowserReviewHost.ReadingGate();
        var firstRouter = new FileTransport
        {
            Transcribe = async (_, token) =>
            {
                await gate.HoldAsync(token);
                return Transcribed("Kod przerwany to Szafir.", 0.009m);
            },
        };
        Guid interrupted;
        Guid charged;
        await using (var app = Host(database, google, firstRouter, clock))
        {
            using var owner = new AuthTests.Browser(app);
            await SignInAsync(google, owner);
            interrupted = await UploadAsync(owner, "image.png");
            await gate.Started.Task.WaitAsync(TimeSpan.FromSeconds(15), Ct);
            await using var scope = app.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<HouseholdDbContext>();
            var attempt = await db.AskFileTexts.IgnoreQueryFilters().SingleAsync(file => file.SourceId == interrupted, Ct);
            charged = Assert.IsType<Guid>(attempt.ClaimId);
            Assert.Null(attempt.Text);
            var claim = await db.AskUsage.SingleAsync(row => row.Id == charged, Ct);
            Assert.Equal(AskOperation.Transcription, claim.Operation);
            Assert.Equal(new DateOnly(2026, 12, 31), claim.Day);
            Assert.Null(claim.ReportedCost);
        }
        Assert.Single(firstRouter.Transcriptions);
        clock.CrossMidnight();

        var router = new FileTransport { Transcribe = (_, _) => Task.FromResult(Transcribed("Następny plik: Cedr.", 0.008m)) };
        await using var restarted = Host(database, google, router, clock);
        using var member = new AuthTests.Browser(restarted);
        await SignInAsync(google, member);
        await EventuallyAsync(() => member.ReadAsync($"/items/{interrupted}"), html => html.Contains(reason, StringComparison.Ordinal));
        var following = await UploadAsync(member, "event-screenshot.png");
        var answer = await EventuallyAsync(() => HomeAskTests.AskAsync(member, "Cedr?"), html => html.Contains($"/items/{following}", StringComparison.Ordinal));
        Assert.Contains("Cedr", answer, StringComparison.Ordinal);
        Assert.Contains("Nie wiem", await HomeAskTests.AskAsync(member, "Szafir?"), StringComparison.Ordinal);
        Assert.Single(router.Transcriptions);
        var claimRows = (await HomeAskTests.ClaimsAsync(restarted)).Where(claim => claim.Operation == AskOperation.Transcription).OrderBy(row => row.Day).ToArray();
        Assert.Equal(2, claimRows.Length);
        Assert.Equal(charged, claimRows[0].Id);
        Assert.Null(claimRows[0].ReportedCost);
        Assert.Equal(new DateOnly(2027, 1, 1), claimRows[1].Day);
    }

    [Theory]
    [InlineData(true, "unshare")]
    [InlineData(true, "delete")]
    [InlineData(false, "unshare")]
    [InlineData(false, "delete")]
    public async Task PrivateOrRevokedFileTextDoesNotReachTheModelOrSurviveAnInFlightReply(bool beforeDispatch, string action)
    {
        const string question = "Bursztyn?";
        const string original = "Bursztyn jest w tekturowej kopercie.";
        const string noteText = "Bursztyn jest w katalogu.";
        var google = new AuthTests.FakeGoogle();
        var router = new FileTransport { Transcribe = (_, _) => Task.FromResult(Transcribed(original, null)) };
        var database = postgres.NewDatabase();
        await using var app = Host(database, google, router);
        using var owner = new AuthTests.Browser(app);
        using var other = new AuthTests.Browser(app);
        await SignInAsync(google, owner);
        await OwnerPrivacyTests.SignInAsync(google, other, OwnerPrivacyTests.SecondSubject, OwnerPrivacyTests.SecondEmail);
        var id = await UploadAsync(owner, "image.png");
        await EventuallyAsync(() => HomeAskTests.AskAsync(owner, "Tekturowej?"), html => html.Contains(original, StringComparison.Ordinal));
        var note = await HomeAskTests.SeedAsync(database, OwnerPrivacyTests.SecondSubject, false, noteText);
        Assert.Contains($"/notes/{note}", await HomeAskTests.AskAsync(other, question), StringComparison.Ordinal);
        Assert.DoesNotContain("kopercie", router.Answers.Last().GetRawText(), StringComparison.Ordinal);
        await ShareAsync(owner, id, true);

        var gate = new BrowserReviewHost.ReadingGate();
        router.Classify = beforeDispatch ? gate.HoldAsync : _ => Task.CompletedTask;
        router.Answer = async (data, token) =>
        {
            if (!beforeDispatch)
            {
                await gate.HoldAsync(token);
            }
            return AskTransport.Completion(noteText, null, (AskTransport.Reference(data, noteText), noteText));
        };
        var asking = HomeAskTests.AskAsync(other, question);
        try
        {
            await gate.Started.Task.WaitAsync(TimeSpan.FromSeconds(15), Ct);
            if (!beforeDispatch)
            {
                Assert.Contains("kopercie", router.Answers.Last().GetRawText(), StringComparison.Ordinal);
                Assert.Contains("katalogu", router.Answers.Last().GetRawText(), StringComparison.Ordinal);
            }
            if (action == "delete")
            {
                using var deletion = await OwnerPrivacyTests.PostAsync(owner, $"/items/{id}/delete");
                Assert.Equal("/items", deletion.Headers.Location?.OriginalString);
                await using var scope = app.Services.CreateAsyncScope();
                Assert.False(await scope.ServiceProvider.GetRequiredService<HouseholdDbContext>().AskFileTexts.IgnoreQueryFilters()
                    .AnyAsync(file => file.SourceId == id, Ct));
            }
            else
            {
                await ShareAsync(owner, id, false);
            }
        }
        finally
        {
            gate.Release.TrySetResult();
        }
        var result = await asking;
        if (beforeDispatch)
        {
            Assert.Contains($"href=\"/notes/{note}\"", result, StringComparison.Ordinal);
            Assert.DoesNotContain("kopercie", router.Answers.Last().GetRawText(), StringComparison.Ordinal);
        }
        else
        {
            Assert.Contains("Nie wiem", result, StringComparison.Ordinal);
            Assert.DoesNotContain("ask-source", result, StringComparison.Ordinal);
        }
        Assert.Contains("Nie wiem", await HomeAskTests.AskAsync(other, "Tekturowej?"), StringComparison.Ordinal);
        if (action == "unshare")
        {
            router.Answer = (data, _) => Task.FromResult(AskTransport.QuoteFirst(data));
            Assert.Contains(original, await HomeAskTests.AskAsync(owner, "Tekturowej?"), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task AnUneditedScreenshotWithARelativeEventDateStillAnswersAnUnrelatedDeadline()
    {
        const string deadline = "Zapisy na wycieczkę do 22 stycznia.";
        var google = new AuthTests.FakeGoogle();
        var router = new FileTransport
        {
            SavedEvent = """{"label":"Zebranie","date":"2027-01-08","time":"17:00","dateReason":null,"endDate":null,"endDateReason":null}""",
            Transcribe = (_, _) => Task.FromResult(Transcribed($"Zebranie w piątek o 17:00. {deadline}", null)),
            Answer = (data, _) => Task.FromResult(data.GetRawText().Contains(deadline, StringComparison.Ordinal)
                ? AskTransport.Completion(deadline, null, (AskTransport.Reference(data, deadline), deadline))
                : AskTransport.Completion(null, null)),
        };
        await using var app = Host(postgres.NewDatabase(), google, router);
        using var owner = new AuthTests.Browser(app);
        await SignInAsync(google, owner);
        var id = await UploadAsync(owner, "event-screenshot.png");
        await WaitUntilReadAsync(app, id);

        var answer = await HomeAskTests.AskAsync(owner, "Do kiedy są zapisy na wycieczkę?");

        Assert.Contains(deadline, answer, StringComparison.Ordinal);
        Assert.Contains($"href=\"/items/{id}\"", answer, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Dentysta: 10:30.", "\nKoperta jest zielona.", "Koperta jest zielona.")]
    [InlineData("Dentysta: 10:30.", "\nRejestracja zamyka się o 12:15.\nKoperta jest zielona.", "Koperta jest zielona.")]
    [InlineData("Dentysta: 10:30", ", zabierz zieloną kopertę.", "zabierz zieloną kopertę.")]
    [InlineData("Dentysta\nGodzina: 10:30", "\nDentysta przyjmuje do 18:00.", "Dentysta przyjmuje do 18:00.", "Dentysta", "Do której przyjmuje dentysta?")]
    public async Task ACorrectedTimeWinsEvenWhenTheFileAndSavedAppointmentUseDifferentWords(string oldQuote, string rest, string unrelated,
        string savedLabel = "Konsultacja stomatologiczna", string detailQuestion = "Jaka jest koperta?")
    {
        const string question = "O której jest dentysta?";
        var google = new AuthTests.FakeGoogle();
        var router = new FileTransport { Transcribe = (_, _) => Task.FromResult(Transcribed(oldQuote + rest, null)) };
        await using var app = Host(postgres.NewDatabase(), google, router);
        using var owner = new AuthTests.Browser(app);
        await SignInAsync(google, owner);
        var bytes = await File.ReadAllBytesAsync(HomeClient.FixturePath("image.png"), Ct);
        var id = await OwnerPrivacyTests.SaveAsync(owner, upload: (bytes, "wizyta.png"));
        await EventuallyAsync(() => HomeAskTests.AskAsync(owner, question), html => html.Contains(oldQuote, StringComparison.Ordinal));
        var edit = $"/items/{id}/edit";
        using (var added = await owner.SendAsync(HomeClient.CorrectionRequest(edit, await owner.ReadAsync(edit), new()
        {
            ["event-1-id"] = "",
            ["event-1-name"] = savedLabel,
            ["event-1-date"] = "19.01.2027",
            ["event-1-time"] = "10:30",
            ["event-1-end-date"] = "",
        })))
        {
            Assert.Equal($"/items/{id}", added.Headers.Location?.OriginalString);
        }
        using (var corrected = await owner.SendAsync(HomeClient.CorrectionRequest(edit, await owner.ReadAsync(edit), new() { ["event-1-time"] = "12:15" })))
        {
            Assert.Equal($"/items/{id}", corrected.Headers.Location?.OriginalString);
        }
        router.Answer = (data, _) => Task.FromResult(AskTransport.Completion("O 12:15.", null, (AskTransport.Reference(data, "Aktualne zapisane dane:"), "12:15")));
        var current = await HomeAskTests.AskAsync(owner, question);
        Assert.Contains("O 12:15.", current, StringComparison.Ordinal);
        Assert.Contains($"href=\"/items/{id}\"", current, StringComparison.Ordinal);
        Assert.DoesNotContain("10:30", router.Answers.Last().GetRawText(), StringComparison.Ordinal);
        foreach (var reply in new[] { "O 10:30.", "O 10:30 lub 12:15." })
        {
            router.Answer = (data, _) =>
            {
                var passages = data.GetProperty("passages").EnumerateArray().ToArray();
                var originalReference = passages.FirstOrDefault(passage => passage.GetProperty("kind").GetString() == "original");
                var reference = (originalReference.ValueKind == JsonValueKind.Undefined ? passages[0] : originalReference).GetProperty("reference").GetString() ?? "";
                return Task.FromResult(AskTransport.Completion(reply, null, (reference, oldQuote), (AskTransport.Reference(data, "Aktualne zapisane dane:"), "12:15")));
            };
            var rejected = await HomeAskTests.AskAsync(owner, question);
            Assert.Contains("Nie wiem", rejected, StringComparison.Ordinal);
            Assert.DoesNotContain("ask-source", rejected, StringComparison.Ordinal);
        }
        router.Answer = (data, _) => Task.FromResult(data.GetRawText().Contains(unrelated, StringComparison.Ordinal)
            ? AskTransport.Completion(unrelated, null, (AskTransport.Reference(data, unrelated), unrelated)) : AskTransport.Completion(null, null));
        Assert.Contains(unrelated, await HomeAskTests.AskAsync(owner, detailQuestion), StringComparison.Ordinal);
        Assert.Contains("12:15", await owner.ReadAsync($"/items/{id}"), StringComparison.Ordinal);
        using var original = await owner.GetAsync($"/sources/{id}");
        Assert.Equal(bytes, await original.Content.ReadAsByteArrayAsync(Ct));
        Assert.Single(router.Transcriptions);
    }

    [Theory]
    [InlineData("Przegląd pieca: 19.01.2027, 12:00.", "Serwis przyjmuje zgłoszenia do 16:45.", "Do której serwis przyjmuje zgłoszenia?")]
    [InlineData("Przegląd pieca 19 stycznia o 12.", "Gwarancja wygasa 30.06.2029.", "Kiedy wygasa gwarancja?")]
    [InlineData("Przegląd pieca 19.01 o 12.00.\nDo zapłaty: 1 240,00 zł do 25.01.2027.", "Opłata za monit wynosi 15 zł.", "Ile wynosi opłata za monit?")]
    [InlineData("Przegląd pieca 19-20 stycznia 2027, godz. 12.\nKwota: 1.240,00.", "Rabat wynosi 80,50 zł.", "Jaka jest kwota rabatu?")]
    [InlineData("Przegląd pieca 19 stycznia 2027 na 12.05.", "Serwis przyjmuje zgłoszenia do 16:45.", "Do której serwis przyjmuje zgłoszenia?", "12:05")]
    [InlineData("Przegląd pieca\nGodzina: 12:00", "Serwis przyjmuje zgłoszenia do 16:45.", "Do której serwis przyjmuje zgłoszenia?")]
    [InlineData("Dentysta: 12:00", "Rejestracja zamyka się o 16:45.", "O której zamyka się rejestracja?", "12:00", "Konsultacja stomatologiczna")]
    public async Task AFileThatStatesItsSavedFactsStillAnswersFromItsOtherTimesDatesAndAmounts(string stated, string detail, string question,
        string time = "12:00", string label = "Przegląd pieca")
    {
        var google = new AuthTests.FakeGoogle();
        var router = new FileTransport
        {
            SavedEvent = $$"""{"label":"{{label}}","date":"2027-01-19","time":"{{time}}","dateReason":null,"endDate":null,"endDateReason":null}""",
            SavedPayment = stated.Contains("1 240", StringComparison.Ordinal)
                ? """{"label":"Serwis pieca","date":"2027-01-25","dateReason":null,"amount":1240,"currency":"PLN","amountReason":null}"""
                : stated.Contains("1.240", StringComparison.Ordinal)
                    ? """{"label":"Serwis pieca","date":null,"dateReason":null,"amount":1240,"currency":"PLN","amountReason":null}""" : "",
            Transcribe = (_, _) => Task.FromResult(Transcribed($"{stated}\n{detail}", null)),
            Answer = (data, _) => Task.FromResult(data.GetRawText().Contains(detail, StringComparison.Ordinal)
                ? AskTransport.Completion(detail, null, (AskTransport.Reference(data, detail), detail)) : AskTransport.Completion(null, null)),
        };
        await using var app = Host(postgres.NewDatabase(), google, router);
        using var owner = new AuthTests.Browser(app);
        await SignInAsync(google, owner);
        var id = await UploadAsync(owner, "image.png");
        await WaitUntilReadAsync(app, id);

        var html = await HomeAskTests.AskAsync(owner, question);

        Assert.Contains(time, await owner.ReadAsync($"/items/{id}"), StringComparison.Ordinal);
        Assert.Contains(detail, html, StringComparison.Ordinal);
        Assert.Contains($"href=\"/items/{id}\"", html, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Dentysta: 10:30.", "10:30", "Na którą mam dentystę?")]
    [InlineData("Dentysta\n10:30", "10:30", "Na którą mam dentystę?")]
    [InlineData("Dentysta o 10.30.", "10.30", "Co mam u dentysty?")]
    [InlineData("Dentysta, godz. 10.30.", "10.30", "Na którą mam dentystę?")]
    [InlineData("Dentysta, godzina\n10.30", "10.30", "Na którą mam dentystę?")]
    [InlineData("Dentysta 18 stycznia.", "18 stycznia", "Który dzień to dentysta?")]
    public async Task AnObsoleteValueIsWithheldHoweverTheQuestionAndTheFileAreWorded(string original, string obsolete, string question)
    {
        const string unrelated = "Koperta od dentysty jest zielona.";
        var google = new AuthTests.FakeGoogle();
        var router = new FileTransport
        {
            SavedEvent = """{"label":"Konsultacja stomatologiczna","date":"2027-01-18","time":"10:30","dateReason":null,"endDate":null,"endDateReason":null}""",
            Transcribe = (_, _) => Task.FromResult(Transcribed($"{original}\n{unrelated}", null)),
            Answer = (data, _) => Task.FromResult(AskTransport.Completion(obsolete, null, ("1", obsolete), ("2", obsolete))),
        };
        await using var app = Host(postgres.NewDatabase(), google, router);
        using var owner = new AuthTests.Browser(app);
        await SignInAsync(google, owner);
        var id = await UploadAsync(owner, "image.png");
        await WaitUntilReadAsync(app, id);
        var edit = $"/items/{id}/edit";
        using (var corrected = await owner.SendAsync(HomeClient.CorrectionRequest(edit, await owner.ReadAsync(edit),
            new() { ["event-1-date"] = "19.01.2027", ["event-1-time"] = "12:15" })))
        {
            Assert.Equal($"/items/{id}", corrected.Headers.Location?.OriginalString);
        }

        var html = await HomeAskTests.AskAsync(owner, question);

        Assert.Contains("Nie wiem", html, StringComparison.Ordinal);
        var evidence = router.Answers.Last().GetRawText();
        Assert.DoesNotContain(obsolete, evidence, StringComparison.Ordinal);
        Assert.Contains("12:15", evidence, StringComparison.Ordinal);
        Assert.Contains(unrelated, evidence, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ARemovedPaymentCannotBeQuotedEvenWhenTheFileStillContainsItsAmountAndDueDate()
    {
        const string obsolete = "Rata za piec: 1240 zł, termin 25.01.2027.";
        const string unrelated = "Opłata za dostawę wynosi 80 zł.";
        var google = new AuthTests.FakeGoogle();
        var router = new FileTransport
        {
            SavedPayment = """{"label":"Rata za piec","date":"2027-01-25","dateReason":null,"amount":1240,"currency":"PLN","amountReason":null}""",
            Transcribe = (_, _) => Task.FromResult(Transcribed($"{obsolete}\n{unrelated}", null)),
            Answer = (data, _) => Task.FromResult(AskTransport.Completion(obsolete, null, ("1", obsolete))),
        };
        await using var app = Host(postgres.NewDatabase(), google, router);
        using var owner = new AuthTests.Browser(app);
        await SignInAsync(google, owner);
        var id = await UploadAsync(owner, "image.png");
        await WaitUntilReadAsync(app, id);
        var edit = $"/items/{id}/edit";
        var form = await owner.ReadAsync(edit);
        var paymentId = System.Text.RegularExpressions.Regex.Match(form, "name=\"payment-1-id\" value=\"([a-f0-9-]+)\"").Groups[1].Value;
        Assert.NotEmpty(paymentId);
        using var removed = await owner.SendAsync(HomeClient.CorrectionRequest(edit, form, new() { ["payment-1-remove"] = paymentId }, ["payment-1-id"]));
        Assert.Equal($"/items/{id}", removed.Headers.Location?.OriginalString);

        var answer = await HomeAskTests.AskAsync(owner, "Ile wynosi rata za piec?");

        Assert.Contains("Nie wiem", answer, StringComparison.Ordinal);
        Assert.DoesNotContain("ask-source", answer, StringComparison.Ordinal);
        var evidence = router.Answers.Last().GetRawText();
        Assert.DoesNotContain("1240", evidence, StringComparison.Ordinal);
        Assert.DoesNotContain("25.01.2027", evidence, StringComparison.Ordinal);
        Assert.Contains(unrelated, evidence, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ASavedAnswerFromAFileKeepsTheFileAsItsSource()
    {
        const string text = "Kod szafki to Brzoza.";
        var google = new AuthTests.FakeGoogle();
        var router = new FileTransport { Transcribe = (_, _) => Task.FromResult(Transcribed(text, null)) };
        await using var app = Host(postgres.NewDatabase(), google, router);
        using var owner = new AuthTests.Browser(app);
        await SignInAsync(google, owner);
        var id = await UploadAsync(owner, "image.png");
        await WaitUntilReadAsync(app, id);
        var answer = await HomeAskTests.AskAsync(owner, "Brzoza?");

        var saved = AskSavedAnswerTests.SavedId(await AskSavedAnswerTests.SaveAsync(owner, AskSavedAnswerTests.Payload(answer)));

        var note = await owner.ReadAsync($"/notes/{saved}");
        Assert.Contains($"href=\"/items/{id}\"", note, StringComparison.Ordinal);
        Assert.Contains("Plik, dodano", note, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("image.png", "Odczyt został przerwany i nie będzie powtórzony.", 2)]
    [InlineData("event-document.pdf", "Nie udało się go odczytać w całości", 1)]
    public async Task AFileWhoseTextCannotBeSavedShowsAReasonAndDoesNotBlockTheNextOne(string fixture, string reason, int paidReads)
    {
        var database = postgres.NewDatabase();
        var google = new AuthTests.FakeGoogle();
        var replies = new ConcurrentQueue<string>(paidReads == 2 ? ["Odrzucony zapis Topaz.", "Następny zapis Cedr."] : ["Następny zapis Cedr."]);
        var router = new FileTransport { Transcribe = (_, _) => Task.FromResult(Transcribed(replies.TryDequeue(out var text) ? text : null, null)) };
        await using var app = Host(database, google, router);
        using var owner = new AuthTests.Browser(app);
        await SignInAsync(google, owner);
        await using (var connection = new NpgsqlConnection(database))
        {
            await connection.OpenAsync(Ct);
            await using var command = new NpgsqlCommand("""
                ALTER TABLE ask_file_texts ADD CONSTRAINT rejected_text CHECK ("Text" !~ 'Topaz|17:00')
                """, connection);
            await command.ExecuteNonQueryAsync(Ct);
        }
        var rejected = await UploadAsync(owner, fixture);
        await EventuallyAsync(() => owner.ReadAsync($"/items/{rejected}"), html => html.Contains(reason, StringComparison.Ordinal));

        var following = await UploadAsync(owner, "event-screenshot.png");
        await EventuallyAsync(() => HomeAskTests.AskAsync(owner, "Cedr?"), html => html.Contains($"/items/{following}", StringComparison.Ordinal));
        Assert.Equal(paidReads, router.Transcriptions.Count);
    }

    private static async Task WaitUntilReadAsync(IntakeHost app, Guid id)
    {
        await EventuallyAsync(async () =>
        {
            await using var scope = app.Services.CreateAsyncScope();
            var file = await scope.ServiceProvider.GetRequiredService<HouseholdDbContext>().AskFileTexts.IgnoreQueryFilters()
                .SingleOrDefaultAsync(row => row.SourceId == id, Ct);
            return file?.Outcome.ToString() ?? "";
        }, outcome => outcome == nameof(FileTextOutcome.Read));
    }

    private static async Task ShareAsync(AuthTests.Browser owner, Guid id, bool shared)
    {
        using var response = await OwnerPrivacyTests.PostAsync(owner, $"/items/{id}?handler=Share", "sharing", new() { ["shared"] = shared ? "true" : "false" });
        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
    }

    private static async Task<Guid> UploadAsync(AuthTests.Browser owner, string fixture) =>
        await OwnerPrivacyTests.SaveAsync(owner, upload: (await File.ReadAllBytesAsync(HomeClient.FixturePath(fixture), Ct), fixture));

    private sealed class WarsawClock : TimeProvider
    {
        private static readonly DateTimeOffset BeforeMidnight = new(2026, 12, 31, 22, 59, 0, TimeSpan.Zero);
        private int _seconds;
        public void AdvanceOneSecond() => Interlocked.Increment(ref _seconds);
        public void CrossMidnight() => Interlocked.Exchange(ref _seconds, 60);
        public override DateTimeOffset GetUtcNow() => BeforeMidnight.AddSeconds(Volatile.Read(ref _seconds));
    }

    private static Task SignInAsync(AuthTests.FakeGoogle google, AuthTests.Browser owner) =>
        OwnerPrivacyTests.SignInAsync(google, owner, OwnerPrivacyTests.OwnerSubject, IntakeHost.AllowedEmail);

    private static IntakeHost Host(string database, AuthTests.FakeGoogle google, FileTransport router, TimeProvider? clock = null, bool semantic = false, bool fileIndexing = true)
    {
        var settings = HomeAskTests.RouterSettings();
        settings["Authentication:AllowedEmails"] = $"{OwnerPrivacyTests.SecondEmail},{IntakeHost.AllowedEmail}";
        settings["AskEmbeddings:Enabled"] = semantic ? "true" : "false";
        settings["AskEmbeddings:ZeroRetentionVerified"] = "true";
        settings["AskEmbeddings:ApiKey"] = string.Join('-', "invented", "embedding", "credential");
        settings["AskEmbeddings:Model"] = "test-embedding-model";
        settings["AskEmbeddings:Provider"] = "test-embedding-provider";
        return new(database, services =>
        {
            services.Configure<GoogleOptions>(GoogleDefaults.AuthenticationScheme, options => options.BackchannelHttpHandler = google);
            services.AddHttpClient("OpenRouter").ConfigurePrimaryHttpMessageHandler(() => router);
            if (clock is not null)
            {
                services.AddSingleton(clock);
            }
        }, settings, realSignIn: true, fileIndexing: fileIndexing);
    }

    private static async Task<string> EventuallyAsync(Func<Task<string>> observe, Func<string, bool> done)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(25));
        while (true)
        {
            var result = await observe();
            if (done(result))
            {
                return result;
            }
            await Task.Delay(TimeSpan.FromSeconds(1), timeout.Token);
        }
    }

    private static HttpResponseMessage Transcribed(string? text, decimal? cost) =>
        AskTransport.RawCompletion(JsonSerializer.Serialize(new { text }), cost);

    private sealed class FileTransport : HttpMessageHandler
    {
        public ConcurrentQueue<JsonElement> Transcriptions { get; } = new();
        public ConcurrentQueue<JsonElement> Answers { get; } = new();
        public string SavedEvent { get; init; } = "";
        public string SavedPayment { get; init; } = "";
        public Func<JsonElement, CancellationToken, Task<HttpResponseMessage>> Transcribe { get; init; } =
            (_, _) => Task.FromResult(Transcribed(null, null));
        public Func<CancellationToken, Task> Classify { get; set; } = _ => Task.CompletedTask;
        public string Intent { get; init; } = """
            {"operation":"not_a_calculation","from":null,"through":null,"title":null,"status":null}
            """;
        public Func<JsonElement, CancellationToken, Task<HttpResponseMessage>> Answer { get; set; } =
            (data, _) => Task.FromResult(AskTransport.QuoteFirst(data));
        public Func<string, float[]> Embed { get; init; } = _ => [1, 0];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = Assert.IsAssignableFrom<HttpContent>(request.Content);
            var envelope = await body.ReadFromJsonAsync<JsonElement>(cancellationToken);
            if (request.RequestUri?.AbsolutePath == "/api/v1/embeddings")
            {
                var data = envelope.GetProperty("input").EnumerateArray().Select((text, index) => new { index, embedding = Embed(text.GetString() ?? "") });
                return new(System.Net.HttpStatusCode.OK) { Content = JsonContent.Create(new { model = envelope.GetProperty("model").GetString(), data }) };
            }
            switch (envelope.GetProperty("response_format").GetProperty("json_schema").GetProperty("name").GetString())
            {
                case "household_item":
                    return AskTransport.RawCompletion($$"""
                        {"typeMatches":["Dom i naprawy"],"isKeepsakePhoto":false,"typeSuggestion":null,"title":"Wymyślony zapis",
                         "summary":"Krótki opis z formularza.","people":[],"dates":[],"amounts":[],"events":[{{SavedEvent}}],"payments":[{{SavedPayment}}]}
                        """, null);
                case "household_file_text":
                    Transcriptions.Enqueue(envelope);
                    return await Transcribe(envelope, cancellationToken);
                case "household_intent":
                    await Classify(cancellationToken);
                    return AskTransport.RawCompletion(Intent, null);
                default:
                    var passages = AskTransport.Data(envelope);
                    Answers.Enqueue(passages);
                    return await Answer(passages, cancellationToken);
            }
        }
    }
}
