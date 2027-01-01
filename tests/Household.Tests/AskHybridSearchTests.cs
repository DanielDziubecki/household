using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Household.Web.Ask;
using Household.Web.Data;
using Household.Web.Extraction;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using Xunit;

namespace Household.Tests;

[Trait("Category", "Integration")]
public sealed class AskHybridSearchTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task WordSearchFindsExactIdentifiersNamesAndDecimalAmountsWithoutASemanticHit()
    {
        var google = new AuthTests.FakeGoogle();
        var transport = new Transport { Embed = text => text.Length < 10 ? [-1, 0] : [1, 0] };
        var database = postgres.NewDatabase();
        await using var app = Host(database, google, transport, Route());
        using var owner = new AuthTests.Browser(app);
        await SignInAsync(google, owner);
        const string page = "Firma Modrzew: ref. VZ-12345, zaliczka 129,75 PLN.";
        await HomeAskTests.SeedAsync(database, OwnerPrivacyTests.OwnerSubject, false, "Firma Modrzewie: ref. VZ-12346, zaliczka 129,76 PLN.");
        var source = await HomeAskTests.SeedAsync(database, OwnerPrivacyTests.OwnerSubject, false, "Kopia cennika", page);
        await IndexAsync(app);

        foreach (var question in new[] { "VZ-12345", "129.75", "Modrzew" })
        {
            var html = await AskAsync(owner, question);
            Assert.Contains(page, html, StringComparison.Ordinal);
            Assert.Contains($"href=\"/notes/{source}#page-label\"", html, StringComparison.Ordinal);
        }
        Assert.Equal(4, transport.Embeddings.Count);
        Assert.DoesNotContain("129,76", transport.Answers.First().GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task DecimalAmountsMatchWithOrWithoutPolishThousandsGrouping()
    {
        var google = new AuthTests.FakeGoogle();
        var transport = new Transport();
        var database = postgres.NewDatabase();
        await using var app = Host(database, google, transport);
        using var owner = new AuthTests.Browser(app);
        await SignInAsync(google, owner);
        var source = await HomeAskTests.SeedAsync(database, OwnerPrivacyTests.OwnerSubject, false, "Wycena 1\u202f234\u00a0567,89 PLN.");
        var distractor = await HomeAskTests.SeedAsync(database, OwnerPrivacyTests.OwnerSubject, false, "Wycena 567,89 PLN.");

        foreach (var question in new[] { "1234567.89", "1 234 567,89" })
        {
            var html = await AskAsync(owner, question);
            Assert.Contains($"href=\"/notes/{source}\"", html, StringComparison.Ordinal);
            Assert.DoesNotContain($"href=\"/notes/{distractor}\"", html, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("FV/2026/12/001", "Kuchnia: faktura FV/2026/12/001.")]
    [InlineData("12345", "Umowa VZ-12345 leży w teczce.")]
    [InlineData("jawor", "Kontakt: jawor@example.test.")]
    [InlineData("łazienka", "Remont kuchnia/łazienka w maju.")]
    [InlineData("12.05.2026", "Odbiór 12.05.2026 rano.")]
    [InlineData("12.05", "Odbiór 12.05.2026 po południu.")]
    [InlineData("129", "Zaliczka 129,75 PLN.")]
    public async Task ExactWordsAreFoundInsideNumbersAndAddressesWithPunctuation(string question, string note)
    {
        var google = new AuthTests.FakeGoogle();
        var transport = new Transport();
        var database = postgres.NewDatabase();
        await using var app = Host(database, google, transport);
        using var owner = new AuthTests.Browser(app);
        await SignInAsync(google, owner);
        var source = await HomeAskTests.SeedAsync(database, OwnerPrivacyTests.OwnerSubject, false, note);
        await HomeAskTests.SeedAsync(database, OwnerPrivacyTests.OwnerSubject, false, "Faktura FV/2026/11/001, odbiór 05.12.2026, umowa VZ-12346.");

        Assert.Contains($"href=\"/notes/{source}\"", await AskAsync(owner, question), StringComparison.Ordinal);
        Assert.Single(Assert.Single(transport.Answers).GetProperty("passages").EnumerateArray());
    }

    [Fact]
    public async Task RefusedQueryEmbeddingNeverFallsBackToAnotherProviderAndItsCostSharesTheAnswerClaim()
    {
        var google = new AuthTests.FakeGoogle();
        var transport = new Transport
        {
            Refuse = true,
            Answer = (data, _) => Task.FromResult(AskTransport.Completion("Ubezpieczenie jawor kosztuje 85 PLN.", 0.007m,
                (AskTransport.Reference(data, "Ubezpieczenie jawor"), "Ubezpieczenie jawor kosztuje 85 PLN."))),
        };
        var database = postgres.NewDatabase();
        await using var app = Host(database, google, transport, Route());
        using var owner = new AuthTests.Browser(app);
        await SignInAsync(google, owner);
        var source = await HomeAskTests.SeedAsync(database, OwnerPrivacyTests.OwnerSubject, false, "Ubezpieczenie jawor kosztuje 85 PLN.");

        var html = await AskAsync(owner, "Ubezpieczenie jawor?");

        Assert.Contains($"href=\"/notes/{source}\"", html, StringComparison.Ordinal);
        AssertPinned(Assert.Single(transport.Embeddings), "Ubezpieczenie jawor?");
        Assert.Single(transport.Answers);
        await using var scope = app.Services.CreateAsyncScope();
        var usage = await scope.ServiceProvider.GetRequiredService<HouseholdDbContext>().AskUsage.ToArrayAsync(Ct);
        var claim = Assert.Single(usage);
        Assert.Equal(AskOperation.Question, claim.Operation);
        Assert.Equal(0.010m, claim.ReportedCost);
    }

    [Fact]
    public async Task AnUnmatchedTitleIsAnsweredByMeaningAndAllThreeChargesShareOneQuestion()
    {
        const string note = "Zapasowy klucz schowano pod żółtą donicą.";
        const string question = "Kiedy awaryjne wejście?";
        var google = new AuthTests.FakeGoogle();
        var transport = new Transport
        {
            Operation = "event_dates",
            Title = "awaryjne wejście",
            ClassificationCost = 0.004m,
            Answer = (data, _) => Task.FromResult(AskTransport.Completion(note, 0.011m, (AskTransport.Reference(data, note), note))),
        };
        var database = postgres.NewDatabase();
        await using var app = Host(database, google, transport, Route());
        using var owner = new AuthTests.Browser(app);
        await SignInAsync(google, owner);
        var source = await HomeAskTests.SeedAsync(database, OwnerPrivacyTests.OwnerSubject, false, note);
        await IndexAsync(app);
        transport.Embeddings.Clear();

        var html = await AskAsync(owner, question);

        Assert.Contains($"href=\"/notes/{source}\"", html, StringComparison.Ordinal);
        AssertPinned(Assert.Single(transport.Embeddings), question);
        Assert.DoesNotContain("donicą", Assert.Single(transport.Classifications).GetRawText(), StringComparison.Ordinal);
        Assert.Equal(0.018m, Assert.Single(await HomeAskTests.ClaimsAsync(app)).ReportedCost);
    }

    [Fact]
    public async Task ACalculatedAnswerNeitherEmbedsTheQuestionNorReadsNotes()
    {
        var google = new AuthTests.FakeGoogle();
        var transport = new Transport { Operation = "count_events", ClassificationCost = 0.004m };
        await using var app = Host(postgres.NewDatabase(), google, transport, Route());
        using var owner = new AuthTests.Browser(app);
        await SignInAsync(google, owner);

        Assert.Contains(">0 wydarzeń</p>", await AskAsync(owner, "Ile mamy wydarzeń?"), StringComparison.Ordinal);

        Assert.Empty(transport.Embeddings);
        Assert.Empty(transport.Answers);
        Assert.Equal(0.004m, Assert.Single(await HomeAskTests.ClaimsAsync(app)).ReportedCost);
    }

    [Fact]
    public async Task PreviouslySavedNoteAndSnapshotAreCitedForPolishParaphrasesWithoutSharedWords()
    {
        var google = new AuthTests.FakeGoogle();
        var database = postgres.NewDatabase();
        Guid note;
        Guid page;
        await using (var setup = Host(database, google, new Transport()))
        {
            using var owner = new AuthTests.Browser(setup);
            await SignInAsync(google, owner);
            note = await HomeAskTests.SeedAsync(database, OwnerPrivacyTests.OwnerSubject, false, "Zapasowy klucz schowano pod żółtą donicą.");
            page = await HomeAskTests.SeedAsync(database, OwnerPrivacyTests.OwnerSubject, false, "Stary cennik", "Warsztat rowerowy zamyka się o 16:45.");
            await HomeAskTests.SeedAsync(database, OwnerPrivacyTests.OwnerSubject, false, "Altana wymaga wymiany kłódki.");
        }
        var transport = new Transport
        {
            Embed = text => text switch
            {
                "Jak wejść awaryjnie?" or "Zapasowy klucz schowano pod żółtą donicą." => [1, 0, 0],
                "Kiedy kończy pracę serwis jednośladów?" or "Warsztat rowerowy zamyka się o 16:45." => [0, 1, 0],
                "Altana wymaga wymiany kłódki." => [0.2f, 0.2f, 1],
                _ => [0, 0, 1],
            },
        };
        await using var app = Host(database, google, transport, Route(), background: true);
        using var browser = new AuthTests.Browser(app);
        await SignInAsync(google, browser);
        await WaitForIndexAsync(app, 4);

        var first = await AskAsync(browser, "Jak wejść awaryjnie?");
        Assert.Contains("pod żółtą donicą", first, StringComparison.Ordinal);
        Assert.Contains($"href=\"/notes/{note}\"", first, StringComparison.Ordinal);
        var second = await AskAsync(browser, "Kiedy kończy pracę serwis jednośladów?");
        Assert.Contains("16:45", second, StringComparison.Ordinal);
        Assert.Contains($"href=\"/notes/{page}#page-label\"", second, StringComparison.Ordinal);
        Assert.Contains("Warsztat rowerowy zamyka się o 16:45.", await browser.ReadAsync($"/notes/{page}"), StringComparison.Ordinal);
        await using var scope = app.Services.CreateAsyncScope();
        var claims = await scope.ServiceProvider.GetRequiredService<HouseholdDbContext>().AskUsage.ToArrayAsync(Ct);
        Assert.Equal(2, claims.Length);
        Assert.All(claims, claim => Assert.Equal(0.003m, claim.ReportedCost));
    }

    [Fact]
    public async Task AmountOnlyCorrectionUsesLiveLexicalEvidenceAndInvalidatesTheOldVectorUntilReindexed()
    {
        const string note = "Rata za serwis Altana: 51,25 PLN przed korektą.";
        var google = new AuthTests.FakeGoogle();
        var transport = new Transport
        {
            Embed = text => text.Contains("Aktualne zapisane dane:", StringComparison.Ordinal) || text == "Jakie jest zobowiązanie?" ? [1, 0] : [0, 1],
        };
        var database = postgres.NewDatabase();
        await using var app = Host(database, google, transport, Route(), background: false);
        using var owner = new AuthTests.Browser(app);
        await SignInAsync(google, owner);
        var id = await HomeAskTests.SeedAsync(database, OwnerPrivacyTests.OwnerSubject, false, note);
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HouseholdDbContext>();
            db.Payments.Add(new(Guid.NewGuid(), id, "Serwis Altana", new(2026, 12, 31), null, 51.25m, "PLN", null));
            await db.SaveChangesAsync(Ct);
        }
        await IndexAsync(app);
        Assert.Contains("51,25", await AskAsync(owner, "Jakie jest zobowiązanie?"), StringComparison.Ordinal);

        var edit = $"/items/{id}/edit";
        using var saved = await owner.SendAsync(HomeClient.CorrectionRequest(edit, await owner.ReadAsync(edit), new() { ["payment-1-amount"] = "82,70" }));
        Assert.Equal($"/items/{id}", saved.Headers.Location?.OriginalString);

        var requestCount = transport.Answers.Count;
        Assert.Contains("Nie wiem", await AskAsync(owner, "Jakie jest zobowiązanie?"), StringComparison.Ordinal);
        Assert.Equal(requestCount, transport.Answers.Count);
        var lexical = await AskAsync(owner, "82.70");
        Assert.Contains("82,70", lexical, StringComparison.Ordinal);
        Assert.Contains($"href=\"/items/{id}\"", lexical, StringComparison.Ordinal);
        Assert.All(transport.Answers.Last().GetProperty("passages").EnumerateArray(), passage =>
            Assert.DoesNotContain("51,25", passage.GetProperty("text").GetString(), StringComparison.Ordinal));
        Assert.Equal(note, await owner.ReadAsync($"/sources/{id}"));

        await IndexAsync(app);
        Assert.Contains("82,70", await AskAsync(owner, "Jakie jest zobowiązanie?"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Abonament na basen: 120,00 PLN.", null)]
    [InlineData("Kopia cennika", "Abonament na basen: 120,00 PLN.")]
    public async Task AQuestionWordedLikeTheOriginalStillSendsTheCorrectedAmountOfThatSource(string note, string? page)
    {
        const string corrected = "Płatność Pływalnia: 140,00 PLN";
        var google = new AuthTests.FakeGoogle();
        var transport = new Transport
        {
            Answer = (data, _) => Task.FromResult(AskTransport.Completion("Kosztuje 140,00 PLN.", null, (AskTransport.Reference(data, corrected), corrected))),
        };
        var database = postgres.NewDatabase();
        await using var app = Host(database, google, transport);
        using var owner = new AuthTests.Browser(app);
        await SignInAsync(google, owner);
        var id = await HomeAskTests.SeedAsync(database, OwnerPrivacyTests.OwnerSubject, false, note, page);
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HouseholdDbContext>();
            db.Payments.Add(new(Guid.NewGuid(), id, "Pływalnia", new(2026, 12, 31), null, 120m, "PLN", null));
            await db.SaveChangesAsync(Ct);
        }
        var edit = $"/items/{id}/edit";
        using var saved = await owner.SendAsync(HomeClient.CorrectionRequest(edit, await owner.ReadAsync(edit), new() { ["payment-1-amount"] = "140,00" }));
        Assert.Equal($"/items/{id}", saved.Headers.Location?.OriginalString);

        var html = await AskAsync(owner, "Ile kosztuje abonament?");

        var passages = Assert.Single(transport.Answers).GetProperty("passages").EnumerateArray().ToArray();
        Assert.Equal(["original", "current"], passages.Select(passage => passage.GetProperty("kind").GetString()));
        Assert.Contains("120,00", passages[0].GetProperty("text").GetString(), StringComparison.Ordinal);
        Assert.Contains(corrected, passages[1].GetProperty("text").GetString(), StringComparison.Ordinal);
        Assert.Equal(passages[0].GetProperty("source").GetString(), passages[1].GetProperty("source").GetString());
        Assert.Contains("Kosztuje 140,00 PLN.", html, StringComparison.Ordinal);
        Assert.Contains($"href=\"/items/{id}\"", html, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HigherRankedPrivateMatchesCannotCrowdOutEitherAccountsOwnAndSharedEvidence(bool hybrid)
    {
        var google = new AuthTests.FakeGoogle();
        var transport = new Transport
        {
            Embed = text => text switch
            {
                "Gdzie jest urządzenie zastępcze?" => [1, 0, 0],
                "Kto ma wskaźnik rezerwowy?" => [0, 1, 0],
                _ when text.Contains("Miernik zapasowy", StringComparison.Ordinal) => [1, 1, 1],
                _ when text.Contains("dawny miernik", StringComparison.Ordinal) => [1, 1, 1],
                _ when text.Contains("czujnik", StringComparison.Ordinal) => [1, 0, 0],
                _ when text.Contains("kalibracja", StringComparison.Ordinal) => [0, 1, 0],
                _ => [0, 1, 1],
            },
        };
        var database = postgres.NewDatabase();
        await using var app = Host(database, google, transport, hybrid ? Route() : null);
        using var owner = new AuthTests.Browser(app);
        using var other = new AuthTests.Browser(app);
        await SignInAsync(google, owner);
        await SignInOtherAsync(google, other);
        const string legacy = "Kasztan: dawny miernik w szufladzie.";
        var legacySource = await SeedSourceAsync(app, legacy);
        var otherSource = await HomeAskTests.SeedAsync(database, OwnerPrivacyTests.SecondSubject, false, "Akacja: miernik leży na ławce.");
        var shared = await HomeAskTests.SeedAsync(database, OwnerPrivacyTests.SecondSubject, true, "Miernik zapasowy: Kasztan i Akacja.");
        for (var i = 0; i < 10; i++)
        {
            await HomeAskTests.SeedAsync(database, OwnerPrivacyTests.SecondSubject, false, $"Prywatny tłok B: Kasztan czujnik firmowy {i}.");
            await HomeAskTests.SeedAsync(database, OwnerPrivacyTests.OwnerSubject, false, $"Prywatny tłok A: Akacja warsztat kalibracja {i}.");
        }
        if (hybrid)
        {
            await IndexSweepAsync(app);
        }

        foreach (var (browser, subject, expected, privateMarker) in new[]
        {
            (owner, "Kasztan", legacySource, "Prywatny tłok B"),
            (other, "Akacja", otherSource, "Prywatny tłok A"),
        })
        {
            transport.Answer = (data, _) => Task.FromResult(AskTransport.Completion("Miernik jest w domu.", null,
                (AskTransport.Reference(data, "miernik"), "miernik"), (AskTransport.Reference(data, "Miernik zapasowy"), "Miernik zapasowy")));
            var lexical = subject == "Kasztan" ? "Kasztan czujnik firmowy" : "Akacja warsztat kalibracja";
            var semantic = browser == owner ? "Gdzie jest urządzenie zastępcze?" : "Kto ma wskaźnik rezerwowy?";
            foreach (var question in hybrid ? new[] { lexical, semantic } : [lexical])
            {
                var html = await AskAsync(browser, question);
                Assert.Contains($"href=\"/notes/{expected}\"", html, StringComparison.Ordinal);
                Assert.Contains($"href=\"/notes/{shared}\"", html, StringComparison.Ordinal);
                Assert.DoesNotContain(privateMarker, transport.Answers.Last().GetRawText(), StringComparison.Ordinal);
                if (browser == other)
                {
                    Assert.DoesNotContain(legacy, transport.Answers.Last().GetRawText(), StringComparison.Ordinal);
                }
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnsharingOrDeletingImmediatelyRemovesIndexedEvidenceFromTheOtherAccountsQuestions(bool delete)
    {
        const string note = "Czeremcha: instrukcja obsługi domofonu.";
        const string paraphrase = "Jak otworzyć drzwi?";
        var google = new AuthTests.FakeGoogle();
        var transport = new Transport
        {
            Embed = text => text == note || text == paraphrase ? [1, 0] : [0, 1],
        };
        var database = postgres.NewDatabase();
        await using var app = Host(database, google, transport, Route());
        using var owner = new AuthTests.Browser(app);
        using var other = new AuthTests.Browser(app);
        await SignInAsync(google, owner);
        await SignInOtherAsync(google, other);
        var source = await HomeAskTests.SeedAsync(database, OwnerPrivacyTests.OwnerSubject, true, note);
        await IndexAsync(app);
        foreach (var question in new[] { "Czeremcha", paraphrase })
        {
            Assert.Contains($"href=\"/notes/{source}\"", await AskAsync(other, question), StringComparison.Ordinal);
        }

        if (delete)
        {
            using var response = await OwnerPrivacyTests.PostAsync(owner, $"/items/{source}/delete");
            Assert.Equal("/items", response.Headers.Location?.OriginalString);
        }
        else
        {
            await UnshareAsync(owner, source);
        }

        transport.Answers.Clear();
        foreach (var question in new[] { "Czeremcha", paraphrase })
        {
            var unavailable = await AskAsync(other, question);
            Assert.Contains("Nie wiem", unavailable, StringComparison.Ordinal);
            Assert.DoesNotContain("ask-source", unavailable, StringComparison.Ordinal);
        }
        Assert.Empty(transport.Answers);
        await using var scope = app.Services.CreateAsyncScope();
        var chunks = scope.ServiceProvider.GetRequiredService<HouseholdDbContext>().AskSearchChunks.IgnoreQueryFilters();
        Assert.Equal(delete ? 0 : 1, await chunks.CountAsync(chunk => chunk.SourceId == source, Ct));
        if (!delete)
        {
            Assert.Contains($"href=\"/notes/{source}\"", await AskAsync(owner, paraphrase), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task LosingAnySentEvidenceDuringGenerationRejectsTextEvenWhenTheModelCitesOnlyAnAccessibleNote()
    {
        const string visible = "Nocleg w Domu Jeleń.";
        const string revoked = "Nocleg obejmuje prywatną saunę.";
        const string generated = "Nocleg w Domu Jeleń obejmuje prywatną saunę.";
        var google = new AuthTests.FakeGoogle();
        var gate = new BrowserReviewHost.ReadingGate();
        var transport = new Transport
        {
            Answer = async (data, token) =>
            {
                await gate.HoldAsync(token);
                return AskTransport.Completion(generated, null, (AskTransport.Reference(data, visible), visible));
            },
        };
        var database = postgres.NewDatabase();
        await using var app = Host(database, google, transport, Route());
        using var owner = new AuthTests.Browser(app);
        using var other = new AuthTests.Browser(app);
        await SignInAsync(google, owner);
        await SignInOtherAsync(google, other);
        await HomeAskTests.SeedAsync(database, OwnerPrivacyTests.OwnerSubject, false, visible);
        var source = await HomeAskTests.SeedAsync(database, OwnerPrivacyTests.SecondSubject, true, revoked);
        await IndexAsync(app);

        var pending = AskAsync(owner, "Gdzie będziemy spać?");
        try
        {
            await gate.Started.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
            Assert.Contains(revoked, Assert.Single(transport.Answers).GetRawText(), StringComparison.Ordinal);
            await UnshareAsync(other, source);
        }
        finally
        {
            gate.Release.TrySetResult();
        }
        var html = await pending;
        Assert.Contains("Nie wiem", html, StringComparison.Ordinal);
        Assert.DoesNotContain("prywatną saunę", html, StringComparison.Ordinal);
        Assert.DoesNotContain("ask-source", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task UnsharedEvidenceSelectedBeforeTheQuotaWaitIsNeverDispatched()
    {
        var google = new AuthTests.FakeGoogle();
        var transport = new Transport();
        var database = postgres.NewDatabase();
        await using var app = Host(database, google, transport, Route());
        using var owner = new AuthTests.Browser(app);
        using var other = new AuthTests.Browser(app);
        await SignInAsync(google, owner);
        await SignInOtherAsync(google, other);
        var source = await HomeAskTests.SeedAsync(database, OwnerPrivacyTests.OwnerSubject, true, "Niezapominajka: zapas w szafie.");
        await IndexAsync(app);
        await using var connection = new NpgsqlConnection(database);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await using var hold = new NpgsqlCommand("LOCK TABLE ask_usage IN SHARE MODE", connection, transaction);
        await hold.ExecuteNonQueryAsync(Ct);

        var pending = AskAsync(other, "Niezapominajka?");
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            await using var waiting = new NpgsqlCommand("""
                SELECT EXISTS (SELECT FROM pg_locks WHERE relation = 'ask_usage'::regclass AND mode = 'RowExclusiveLock'
                    AND database = (SELECT oid FROM pg_database WHERE datname = current_database()) AND NOT granted)
                """, connection, transaction);
            while (await waiting.ExecuteScalarAsync(timeout.Token) is not true)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(20), timeout.Token);
            }
            await UnshareAsync(owner, source);
        }
        finally
        {
            await transaction.CommitAsync(Ct);
        }
        Assert.Contains("Nie wiem", await pending, StringComparison.Ordinal);
        Assert.Empty(transport.Answers);
    }

    [Theory]
    [InlineData("hosted default")]
    [InlineData("disabled")]
    [InlineData("missing")]
    [InlineData("unverified")]
    [InlineData("unpinned model")]
    public async Task IneligibleRoutesSendNeitherQuestionNorSourceTextForEmbedding(string mode)
    {
        var settings = mode == "hosted default" ? null : Route();
        if (settings is not null)
        {
            var (key, value) = mode switch
            {
                "disabled" => ("Enabled", "false"),
                "missing" => ("Provider", ""),
                "unpinned model" => ("Model", "openrouter/auto"),
                _ => ("ZeroRetentionVerified", "false"),
            };
            settings[$"AskEmbeddings:{key}"] = value;
        }
        var google = new AuthTests.FakeGoogle();
        var transport = new Transport();
        var database = postgres.NewDatabase();
        await using var app = Host(database, google, transport, settings);
        using var owner = new AuthTests.Browser(app);
        await SignInAsync(google, owner);
        const string note = "Cis: śrubokręt w górnej szufladzie.";
        await HomeAskTests.SeedAsync(database, OwnerPrivacyTests.OwnerSubject, false, note);

        await IndexAsync(app);
        Assert.Contains(note, await AskAsync(owner, "śrubokręt"), StringComparison.Ordinal);
        Assert.Empty(transport.Embeddings);
        await using var scope = app.Services.CreateAsyncScope();
        Assert.Empty(await scope.ServiceProvider.GetRequiredService<HouseholdDbContext>().AskSearchChunks.IgnoreQueryFilters().ToArrayAsync(Ct));
    }

    [Fact]
    public async Task RefusedIndexingSendsOnePinnedRequestWithoutSavingVectorsOrChargingAQuestion()
    {
        var google = new AuthTests.FakeGoogle();
        var transport = new Transport { Refuse = true };
        var database = postgres.NewDatabase();
        await using var app = Host(database, google, transport, Route());
        using var owner = new AuthTests.Browser(app);
        await SignInAsync(google, owner);
        const string note = "Rdest: nowa etykieta doniczki.";
        await HomeAskTests.SeedAsync(database, OwnerPrivacyTests.OwnerSubject, false, note);

        await IndexAsync(app);

        AssertPinned(Assert.Single(transport.Embeddings), note);
        Assert.Empty(transport.Answers);
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HouseholdDbContext>();
        Assert.Empty(await db.AskSearchChunks.IgnoreQueryFilters().ToArrayAsync(Ct));
        Assert.Empty(await db.AskUsage.ToArrayAsync(Ct));
    }

    [Theory]
    [InlineData("qwen/qwen3-embedding-8b", "Qwen/Qwen3-Embedding-8B")]
    [InlineData("baai/bge-m3", "BAAI/bge-m3")]
    [InlineData("openai/text-embedding-3-large", "text-embedding-3-large")]
    [InlineData("intfloat/multilingual-e5-large", "intfloat/multilingual-e5-large")]
    public async Task AReplyNamingTheSameModelInAnotherFormIsIndexedUnderTheConfiguredNameAndAnswersAParaphrase(string configured, string replied)
    {
        const string note = "Zapasowy klucz schowano pod żółtą donicą.";
        var google = new AuthTests.FakeGoogle();
        var transport = new Transport { ReplyModel = replied };
        var logs = new CaptureLogs();
        var database = postgres.NewDatabase();
        var settings = Route();
        settings["AskEmbeddings:Model"] = configured;
        await using var app = Host(database, google, transport, settings, services => services.AddSingleton<ILoggerProvider>(logs));
        using var owner = new AuthTests.Browser(app);
        await SignInAsync(google, owner);
        var source = await HomeAskTests.SeedAsync(database, OwnerPrivacyTests.OwnerSubject, false, note);

        await IndexAsync(app);

        Assert.Contains($"href=\"/notes/{source}\"", await AskAsync(owner, "Jak wejść awaryjnie?"), StringComparison.Ordinal);
        await using var scope = app.Services.CreateAsyncScope();
        var chunk = Assert.Single(await scope.ServiceProvider.GetRequiredService<HouseholdDbContext>().AskSearchChunks.IgnoreQueryFilters().ToArrayAsync(Ct));
        Assert.Equal(configured, chunk.Model);
        Assert.Empty(EmbeddingWarnings(logs));
    }

    [Theory]
    [InlineData("status", "HTTP status 403")]
    [InlineData("status without JSON", "HTTP status 502")]
    [InlineData("error", "provider error")]
    [InlineData("model", "different model")]
    [InlineData("shape", "wrong shape")]
    [InlineData("not JSON", "wrong shape")]
    [InlineData("timeout", "timeout")]
    [InlineData("connection", "connection failed")]
    public async Task ARefusedEmbeddingReplyLogsOneWarningWithOnlyItsReason(string failure, string reason)
    {
        const string note = "Rdest: nowa etykieta doniczki.";
        const string question = "Jak wejść awaryjnie?";
        const string providerText = "invented-provider-text-marker";
        var google = new AuthTests.FakeGoogle();
        var transport = new Transport
        {
            EmbeddingReply = failure switch
            {
                "status" => () => Json(HttpStatusCode.Forbidden, new { error = new { message = providerText } }),
                "status without JSON" => () => new(HttpStatusCode.BadGateway) { Content = new StringContent(providerText) },
                "error" => () => Json(HttpStatusCode.OK, new { error = new { message = providerText } }),
                "model" => () => Json(HttpStatusCode.OK, new { model = "embedding-model-" + providerText, data = new[] { new { index = 0, embedding = (float[])[1, 0] } } }),
                "shape" => () => Json(HttpStatusCode.OK, new { model = "embedding-model", data = new[] { new { index = 0, embedding = providerText } } }),
                "not JSON" => () => new(HttpStatusCode.OK) { Content = new StringContent(providerText) },
                "timeout" => () => throw new TaskCanceledException(providerText),
                _ => () => throw new HttpRequestException(providerText),
            },
        };
        var logs = new CaptureLogs();
        var database = postgres.NewDatabase();
        var settings = Route();
        await using var app = Host(database, google, transport, settings, services => services.AddSingleton<ILoggerProvider>(logs));
        using var owner = new AuthTests.Browser(app);
        await SignInAsync(google, owner);
        await HomeAskTests.SeedAsync(database, OwnerPrivacyTests.OwnerSubject, false, note);

        await IndexAsync(app);
        Assert.Equal([$"Embedding reply refused for indexing: {reason}."], EmbeddingWarnings(logs));
        Assert.Contains("Nie wiem", await AskAsync(owner, question), StringComparison.Ordinal);

        Assert.Equal([$"Embedding reply refused for indexing: {reason}.", $"Embedding reply refused for question: {reason}."], EmbeddingWarnings(logs));
        await using var scope = app.Services.CreateAsyncScope();
        Assert.Empty(await scope.ServiceProvider.GetRequiredService<HouseholdDbContext>().AskSearchChunks.IgnoreQueryFilters().ToArrayAsync(Ct));
        foreach (var secret in new[] { note, question, providerText, settings["AskEmbeddings:ApiKey"] ?? "" })
        {
            Assert.All(logs.Messages, message => Assert.DoesNotContain(secret, message, StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task ARefusingProviderGetsTheTextAgainOnlyAfterAGrowingWaitThatASuccessResets()
    {
        const string note = "Rdest: nowa etykieta doniczki.";
        var google = new AuthTests.FakeGoogle();
        var transport = new Transport { Refuse = true };
        var clock = new MovableClock();
        var database = postgres.NewDatabase();
        await using var app = Host(database, google, transport, Route(), services => services.AddSingleton<TimeProvider>(clock));
        using var owner = new AuthTests.Browser(app);
        await SignInAsync(google, owner);
        var source = await HomeAskTests.SeedAsync(database, OwnerPrivacyTests.OwnerSubject, false, note);

        await IndexAsync(app);
        Assert.Contains($"href=\"/notes/{source}\"", await AskAsync(owner, "etykieta"), StringComparison.Ordinal);
        transport.Embeddings.Clear();
        foreach (var minutes in new[] { 1, 2, 4, 8, 16, 16 })
        {
            clock.Advance(TimeSpan.FromMinutes(minutes) - TimeSpan.FromSeconds(1));
            await IndexAsync(app);
            Assert.Empty(transport.Embeddings);
            clock.Advance(TimeSpan.FromSeconds(1));
            await IndexAsync(app);
            Assert.Single(transport.Embeddings);
            transport.Embeddings.Clear();
        }

        transport.Refuse = false;
        clock.Advance(TimeSpan.FromMinutes(16));
        await IndexAsync(app);
        await HomeAskTests.SeedAsync(database, OwnerPrivacyTests.OwnerSubject, false, "Druga notatka po powrocie dostawcy.");
        await IndexAsync(app);
        Assert.Equal(2, transport.Embeddings.Count);

        transport.Refuse = true;
        await HomeAskTests.SeedAsync(database, OwnerPrivacyTests.OwnerSubject, false, "Trzecia notatka przy nowej odmowie.");
        await IndexAsync(app);
        clock.Advance(TimeSpan.FromMinutes(1));
        await IndexAsync(app);
        Assert.Equal(4, transport.Embeddings.Count);
    }

    [Fact]
    public async Task IndexPassesCoverOldAndNewSnapshotsInBoundedBatchesWithoutRefetchOrQuestionCharges()
    {
        var google = new AuthTests.FakeGoogle();
        var transport = new Transport { Embed = text => text.StartsWith("Notatka partii", StringComparison.Ordinal) ? [0, 1] : [1, 0] };
        var requests = new ConcurrentQueue<string>();
        var database = postgres.NewDatabase();
        await using var app = Host(database, google, transport, Route(), services =>
        {
            services.Remove(Assert.Single(services, descriptor => descriptor.ServiceType == typeof(IHostedService)
                && descriptor.ImplementationType == typeof(LinkNoteWorker)));
            services.AddSingleton(new PageFetchNetwork((host, _) =>
            {
                requests.Enqueue(host);
                return Task.FromResult(Array.Empty<IPAddress>());
            }, (_, _) => throw new InvalidOperationException("Indexing should not dial a public page.")));
        });
        using var owner = new AuthTests.Browser(app);
        await SignInAsync(google, owner);
        var saved = new List<Guid>();
        for (var index = 0; index < 19; index++)
        {
            saved.Add(await HomeAskTests.SeedAsync(database, OwnerPrivacyTests.OwnerSubject, false, $"Notatka partii {index}."));
        }
        var oldPage = await HomeAskTests.SeedAsync(database, OwnerPrivacyTests.OwnerSubject, false, "Starsza kopia", "Zajęcia w fabryce porcelany.");
        var pending = await SeedSourceAsync(app, "Wrzos przy wejściu.", PageOutcome.Pending);
        var failed = await SeedSourceAsync(app, "Rozmaryn pod oknem.", PageOutcome.Failed);

        var next = await IndexAsync(app);
        Assert.NotNull(next);
        Assert.InRange(Assert.Single(transport.Embeddings).Body.GetProperty("input").GetArrayLength(), 1, 16);
        await IndexSweepAsync(app);
        var newNote = await HomeAskTests.SeedAsync(database, OwnerPrivacyTests.OwnerSubject, false, "Nowa notatka po pierwszym przejściu.");
        var newPage = await HomeAskTests.SeedAsync(database, OwnerPrivacyTests.OwnerSubject, false, "Późniejsza kopia", "Przerwa w kursie ceramiki.");
        await IndexSweepAsync(app);
        var requestsAfterNewSources = transport.Embeddings.Count;
        await IndexSweepAsync(app);

        Assert.Equal(requestsAfterNewSources, transport.Embeddings.Count);
        Assert.All(transport.Embeddings, request => Assert.InRange(request.Body.GetProperty("input").GetArrayLength(), 1, 16));
        Assert.Empty(requests);
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HouseholdDbContext>();
        var chunks = await db.AskSearchChunks.IgnoreQueryFilters().ToArrayAsync(Ct);
        Assert.Equal(saved.Concat([oldPage, oldPage, pending, failed, newNote, newPage, newPage]).Order(), chunks.Select(chunk => chunk.SourceId).Order());
        Assert.All(chunks, chunk => Assert.Equal("embedding-model", chunk.Model));
        Assert.Empty(await db.AskUsage.ToArrayAsync(Ct));
        // Force lexical results for the two page-read failure states without allowing semantic distractors.
        transport.Embed = _ => [-1, -1];
        foreach (var (question, source) in new[] { ("Wrzos", pending), ("Rozmaryn", failed) })
        {
            Assert.Contains($"href=\"/notes/{source}\"", await AskAsync(owner, question), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task CosineRankingIgnoresCloserVectorsFromAnIncompatibleModelOrDimension()
    {
        const string valid = "Niebieska skrytka zawiera pilot do bramy.";
        var google = new AuthTests.FakeGoogle();
        var transport = new Transport { Embed = text => text == valid ? [1, 1] : [1, 0] };
        var database = postgres.NewDatabase();
        await using var app = Host(database, google, transport, Route());
        using var owner = new AuthTests.Browser(app);
        await SignInAsync(google, owner);
        var source = await HomeAskTests.SeedAsync(database, OwnerPrivacyTests.OwnerSubject, false, valid);
        var wrongModel = await HomeAskTests.SeedAsync(database, OwnerPrivacyTests.OwnerSubject, false, "Niezgodny stary model.");
        var wrongDimension = await HomeAskTests.SeedAsync(database, OwnerPrivacyTests.OwnerSubject, false, "Niezgodna długość wektora.");
        await IndexAsync(app);
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HouseholdDbContext>();
        await db.AskSearchChunks.IgnoreQueryFilters().Where(chunk => chunk.SourceId == wrongModel)
            .ExecuteUpdateAsync(set => set.SetProperty(chunk => chunk.Model, "retired-model"), Ct);
        await db.Database.ExecuteSqlAsync($"""UPDATE ask_search_chunks SET "Embedding" = '[1,0,0]'::vector WHERE "SourceId" = {wrongDimension}""", Ct);

        var html = await AskAsync(owner, "Jak wjechać autem?");

        Assert.Contains($"href=\"/notes/{source}\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("Niezgodn", Assert.Single(transport.Answers).GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task IndexingSendsOnlyTheOriginalNoteForEmbeddingAndCreatesNoChunkForTheSavedAnswer()
    {
        const string note = "Zapasowy klucz schowano pod żółtą donicą.";
        var google = new AuthTests.FakeGoogle();
        var transport = new Transport();
        var database = postgres.NewDatabase();
        await using var app = Host(database, google, transport, Route());
        using var owner = new AuthTests.Browser(app);
        await SignInAsync(google, owner);
        var original = await HomeAskTests.SeedAsync(database, OwnerPrivacyTests.OwnerSubject, false, note);
        var result = await AskSavedAnswerTests.AskAsync(owner, "Gdzie jest zapasowy klucz?");
        var saved = AskSavedAnswerTests.SavedId(await AskSavedAnswerTests.SaveAsync(owner, AskSavedAnswerTests.Payload(result)));
        Assert.Contains($"href=\"/notes/{original}\"", await owner.ReadAsync($"/notes/{saved}"), StringComparison.Ordinal);
        transport.Embeddings.Clear();

        await IndexAsync(app);

        AssertPinned(Assert.Single(transport.Embeddings), note);
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HouseholdDbContext>();
        var chunk = Assert.Single(await db.AskSearchChunks.IgnoreQueryFilters().ToArrayAsync(Ct));
        Assert.Equal(original, chunk.SourceId);

        await AskSavedAnswerTests.CorrectAsync(owner, saved, new() { ["title"] = "Klucz awaryjny" });
        transport.Embeddings.Clear();
        await IndexAsync(app);
        Assert.Empty(transport.Embeddings);
        Assert.Equal(original, Assert.Single(await db.AskSearchChunks.IgnoreQueryFilters().ToArrayAsync(Ct)).SourceId);
    }

    [Theory]
    [InlineData("Zapasowy klucz?", false)]
    [InlineData("Jak wejść awaryjnie?", true)]
    public async Task WordAndVectorSearchReturnTheOriginalButNeverASavedAnswerWithALeftoverChunk(string question, bool vectorMatch)
    {
        const string note = "Zapasowy klucz schowano pod żółtą donicą.";
        var google = new AuthTests.FakeGoogle();
        var transport = new Transport { Embed = text => text == question && !vectorMatch ? [-1, 0] : [1, 0] };
        var database = postgres.NewDatabase();
        await using var app = Host(database, google, transport, Route());
        using var owner = new AuthTests.Browser(app);
        await SignInAsync(google, owner);
        var original = await HomeAskTests.SeedAsync(database, OwnerPrivacyTests.OwnerSubject, false, note);
        await IndexAsync(app);
        var result = await AskSavedAnswerTests.AskAsync(owner, "Gdzie jest zapasowy klucz?");
        var saved = AskSavedAnswerTests.SavedId(await AskSavedAnswerTests.SaveAsync(owner, AskSavedAnswerTests.Payload(result)));
        Assert.Contains($"href=\"/notes/{original}\"", await owner.ReadAsync($"/notes/{saved}"), StringComparison.Ordinal);
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HouseholdDbContext>();

        await AssertOnlyOriginalIsFoundAsync();
        await AskSavedAnswerTests.CorrectAsync(owner, saved, new() { ["title"] = "Zapasowy klucz, wejście awaryjne" });
        await AssertOnlyOriginalIsFoundAsync();

        async Task AssertOnlyOriginalIsFoundAsync()
        {
            // Leave the chunks the titled answer would have if it were eligible: the original's vector and its own current freshness.
            await db.AskSearchChunks.IgnoreQueryFilters().Where(chunk => chunk.SourceId == saved).ExecuteDeleteAsync(Ct);
            var answer = Assert.Single(await new AskEvidence(db).BatchAsync(null, 64, forIndexing: true, Ct), row => row.Id == saved);
            var leftovers = AskEvidence.Candidates(answer with { IsSavedAnswer = false }).ToArray();
            Assert.Equal(2, leftovers.Length);
            foreach (var leftover in leftovers)
            {
                Assert.Equal(1, await db.Database.ExecuteSqlAsync($"""
                    INSERT INTO ask_search_chunks ("SourceId", "Field", "Ordinal", "Freshness", "Model", "Embedding")
                    SELECT {saved}, "Field", {leftover.Ordinal}, {leftover.Freshness()}, "Model", "Embedding"
                    FROM ask_search_chunks WHERE "SourceId" = {original}
                    """, Ct));
            }
            transport.Answers.Clear();

            var html = await AskAsync(owner, question);

            Assert.Contains($"href=\"/notes/{original}\"", html, StringComparison.Ordinal);
            Assert.DoesNotContain($"href=\"/notes/{saved}\"", html, StringComparison.Ordinal);
            var evidence = Assert.Single(Assert.Single(transport.Answers).GetProperty("passages").EnumerateArray());
            Assert.Equal(note, evidence.GetProperty("text").GetString());
        }
    }

    private static string[] EmbeddingWarnings(CaptureLogs logs) =>
        [.. logs.Messages.Where(message => message.StartsWith("Embedding", StringComparison.Ordinal))];

    private static HttpResponseMessage Json(HttpStatusCode status, object body) => new(status) { Content = JsonContent.Create(body) };

    private static async Task UnshareAsync(AuthTests.Browser browser, Guid source)
    {
        using var response = await OwnerPrivacyTests.PostAsync(browser, $"/items/{source}?handler=Share", "sharing", new() { ["shared"] = "false" });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static Task SignInOtherAsync(AuthTests.FakeGoogle google, AuthTests.Browser other) =>
        OwnerPrivacyTests.SignInAsync(google, other, OwnerPrivacyTests.SecondSubject, OwnerPrivacyTests.SecondEmail);

    private static async Task<Guid> SeedSourceAsync(IntakeHost app, string note, PageOutcome? outcome = null)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<HouseholdDbContext>();
        var row = new StoredSource
        {
            Id = Guid.NewGuid(),
            Note = note,
            IntakeAt = new(2026, 12, 27, 10, 0, 0, TimeSpan.Zero),
            Status = SourceStatus.Succeeded,
            PageOutcome = outcome,
            LinkAddress = outcome is null ? null : "https://workshop.example/test",
        };
        database.Sources.Add(row);
        await database.SaveChangesAsync(Ct);
        return row.Id;
    }

    private static async Task IndexSweepAsync(IntakeHost app)
    {
        Guid? after = null;
        for (var pass = 0; pass < 12; pass++)
        {
            after = await IndexAsync(app, after);
            if (after is null)
            {
                return;
            }
        }
        Assert.Fail("Indexing did not complete its bounded sweep.");
    }

    private static async Task<Guid?> IndexAsync(IntakeHost app, Guid? after = null)
    {
        await using var scope = app.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<AskSearchIndexer>().RunPassAsync(after, Ct);
    }

    private static async Task WaitForIndexAsync(IntakeHost app, int expected)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        await using var scope = app.Services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<HouseholdDbContext>();
        var count = await database.AskSearchChunks.IgnoreQueryFilters().CountAsync(Ct);
        try
        {
            while (count != expected)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(30), timeout.Token);
                count = await database.AskSearchChunks.IgnoreQueryFilters().CountAsync(timeout.Token);
            }
        }
        catch (OperationCanceledException) when (!Ct.IsCancellationRequested)
        {
            Assert.Equal(expected, count);
        }
    }

    private static Dictionary<string, string?> Route() => new()
    {
        ["AskEmbeddings:Enabled"] = "true",
        ["AskEmbeddings:ZeroRetentionVerified"] = "true",
        ["AskEmbeddings:ApiKey"] = string.Join('-', "invented", "embedding", "credential"),
        ["AskEmbeddings:Provider"] = "embedding-provider",
        ["AskEmbeddings:Model"] = "embedding-model",
    };

    private static void AssertPinned((Uri? Destination, JsonElement Body) request, string input)
    {
        Assert.Equal(new Uri("https://openrouter.ai/api/v1/embeddings"), request.Destination);
        Assert.Equal("embedding-model", request.Body.GetProperty("model").GetString());
        var provider = request.Body.GetProperty("provider");
        Assert.Equal("embedding-provider", Assert.Single(provider.GetProperty("only").EnumerateArray()).GetString());
        Assert.True(provider.GetProperty("zdr").GetBoolean());
        Assert.True(provider.GetProperty("require_parameters").GetBoolean());
        Assert.False(provider.GetProperty("allow_fallbacks").GetBoolean());
        Assert.Equal(input, Assert.Single(request.Body.GetProperty("input").EnumerateArray()).GetString());
    }

    private static IntakeHost Host(string database, AuthTests.FakeGoogle google, Transport transport, Dictionary<string, string?>? embedding = null,
        Action<IServiceCollection>? replaceServices = null, bool background = false)
    {
        var settings = HomeAskTests.RouterSettings();
        foreach (var (key, value) in embedding ?? [])
        {
            settings[key] = value;
        }
        return OwnerPrivacyTests.CreateHost(database, google, services =>
        {
            if (!background)
            {
                services.Remove(Assert.Single(services, descriptor => descriptor.ServiceType == typeof(IHostedService)
                    && descriptor.ImplementationType?.Name == "AskIndexingWorker"));
            }
            services.AddHttpClient("OpenRouter").ConfigurePrimaryHttpMessageHandler(() => transport);
            replaceServices?.Invoke(services);
        }, settings);
    }

    private static Task SignInAsync(AuthTests.FakeGoogle google, AuthTests.Browser owner) =>
        OwnerPrivacyTests.SignInAsync(google, owner, OwnerPrivacyTests.OwnerSubject, IntakeHost.AllowedEmail);

    private static async Task<string> AskAsync(AuthTests.Browser browser, string question)
    {
        using var response = await OwnerPrivacyTests.PostAsync(browser, "/ask?handler=Ask", "ask", new() { ["question"] = question });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync(Ct));
    }

    private sealed class MovableClock : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.UtcNow;

        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan time) => _now += time;
    }

    private sealed class Transport : HttpMessageHandler
    {
        public ConcurrentQueue<JsonElement> Classifications { get; } = new();
        public string Operation { get; init; } = "not_a_calculation";
        public string? Title { get; init; }
        public decimal? ClassificationCost { get; init; }
        public ConcurrentQueue<JsonElement> Answers { get; } = new();
        public ConcurrentQueue<(Uri? Destination, JsonElement Body)> Embeddings { get; } = new();
        public Func<JsonElement, CancellationToken, Task<HttpResponseMessage>> Answer { get; set; } =
            (data, _) => Task.FromResult(AskTransport.QuoteFirst(data));
        public Func<string, float[]> Embed { get; set; } = _ => [1, 0];
        public bool Refuse { get; set; }
        public string? ReplyModel { get; set; }
        public Func<HttpResponseMessage>? EmbeddingReply { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = await Assert.IsAssignableFrom<HttpContent>(request.Content).ReadFromJsonAsync<JsonElement>(cancellationToken);
            if (request.RequestUri?.AbsolutePath == "/api/v1/chat/completions")
            {
                var data = AskTransport.Data(body);
                if (data.TryGetProperty("today", out _))
                {
                    Classifications.Enqueue(data);
                    return AskTransport.RawCompletion(JsonSerializer.Serialize(
                        new { operation = Operation, from = (string?)null, through = (string?)null, title = Title, status = (string?)null }), ClassificationCost);
                }
                Answers.Enqueue(data);
                return await Answer(data, cancellationToken);
            }
            Embeddings.Enqueue((request.RequestUri, body));
            if (EmbeddingReply is not null)
            {
                return EmbeddingReply();
            }
            var input = body.GetProperty("input").EnumerateArray().Select(value => value.GetString() ?? "").ToArray();
            return new HttpResponseMessage(Refuse ? HttpStatusCode.Forbidden : HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new
                {
                    model = ReplyModel ?? body.GetProperty("model").GetString(),
                    data = input.Select((text, index) => new { index, embedding = Embed(text) }),
                    usage = new { cost = 0.003m },
                }),
            };
        }
    }
}
