using System.Net;
using System.Net.Http.Headers;
using System.Text.RegularExpressions;
using Household.Web.Data;
using Household.Web.Extraction;
using Microsoft.AspNetCore.Authentication.Google;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.RazorPages.Infrastructure;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.StaticAssets;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Npgsql;
using Xunit;
using static Household.Tests.PublicPageFetcherTests;

namespace Household.Tests;

public sealed class OwnerPrivacyTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    internal const string SecondEmail = "jan@example.test";
    internal const string OwnerSubject = "privacy-owner-subject";
    internal const string SecondSubject = "privacy-second-subject";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private string TestDatabase() => new NpgsqlConnectionStringBuilder(postgres.ConnectionString) { Database = $"privacy_{Guid.NewGuid():N}" }.ConnectionString;

    [Fact]
    public async Task PrivateNotesAndFilesCanOnlyBeReadByTheirSubmittingAccount()
    {
        var google = new AuthTests.FakeGoogle();
        var database = TestDatabase();
        using var app = CreateHost(database, google);
        using var owner = new AuthTests.Browser(app);
        using var second = new AuthTests.Browser(app);
        await SignInAsync(google, owner, OwnerSubject, IntakeHost.AllowedEmail);
        await SignInAsync(google, second, SecondSubject, SecondEmail);
        var bytes = await File.ReadAllBytesAsync(HomeClient.FixturePath("image.png"), Ct);
        const string ownerText = "Owner note <literal>";
        const string secondText = "Second note <literal>";
        var ownerNote = await SaveAsync(owner, ownerText);
        var secondFile = await SaveAsync(second, upload: (bytes, "second.png"));
        var ownerFile = await SaveAsync(owner, upload: (bytes, "owner.png"));
        var secondNote = await SaveAsync(second, secondText);

        await using var connection = new NpgsqlConnection(database);
        await connection.OpenAsync(Ct);
        await using var query = new NpgsqlCommand("""
            SELECT "Id", "OwnerKey", "IsShared", f."SourceId" IS NULL
            FROM sources LEFT JOIN item_facts f ON sources."Id" = f."SourceId"
            """, connection);
        var ownership = new Dictionary<Guid, (string, bool, bool)>();
        await using var rows = await query.ExecuteReaderAsync(Ct);
        while (await rows.ReadAsync(Ct))
        {
            ownership.Add(rows.GetGuid(0), (rows.GetString(1), rows.GetBoolean(2), rows.GetBoolean(3)));
        }
        Assert.Equal(4, ownership.Count);
        Assert.Equal(("google:privacy-owner-subject", false, true), ownership[ownerNote]);
        Assert.Equal(("google:privacy-owner-subject", false, true), ownership[ownerFile]);
        Assert.Equal(("google:privacy-second-subject", false, true), ownership[secondNote]);
        Assert.Equal(("google:privacy-second-subject", false, true), ownership[secondFile]);

        foreach (var (reader, ownNote, ownText, ownFile, otherNote, otherFile) in new[]
        {
            (owner, ownerNote, ownerText, ownerFile, secondNote, secondFile),
            (second, secondNote, secondText, secondFile, ownerNote, ownerFile),
        })
        {
            Assert.Equal(ownText, await reader.ReadAsync($"/sources/{ownNote}"));
            using var file = await reader.GetAsync($"/sources/{ownFile}");
            Assert.Equal(HttpStatusCode.OK, file.StatusCode);
            Assert.Equal(bytes, await file.Content.ReadAsByteArrayAsync(Ct));
            foreach (var id in new[] { otherNote, otherFile })
            {
                using var response = await reader.GetAsync($"/sources/{id}");
                Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            }
        }
    }

    [Fact]
    public async Task ABackgroundLinkJobOnlyTouchesTheSourceOfTheOwnerItNames()
    {
        var google = new AuthTests.FakeGoogle();
        var database = TestDatabase();
        await using var page = new PageServer((_, _) => Reply(200, "<p>Workshop page</p>"u8.ToArray(), "Content-Type: text/html\r\n"));
        using var app = CreateHost(database, google, services => services.AddSingleton(LocalNetwork(page)),
            new() { ["LinkIntake:Enabled"] = "true" });
        using var owner = new AuthTests.Browser(app);
        using var second = new AuthTests.Browser(app);
        await SignInAsync(google, owner, OwnerSubject, IntakeHost.AllowedEmail);
        await SignInAsync(google, second, SecondSubject, SecondEmail);
        // A shared link note that is still waiting to be read.
        var target = Guid.NewGuid();
        await using var connection = new NpgsqlConnection(database);
        await connection.OpenAsync(Ct);
        await using (var seed = new NpgsqlCommand("""
            INSERT INTO sources ("Id", "Note", "IntakeAt", "Status", "OwnerKey", "IsShared", "LinkAddress", "PageOutcome") VALUES
                (@id, 'Shared http://workshop.example/target', '2026-12-27 10:00:00+00', 'Pending', 'google:privacy-owner-subject', true, 'http://workshop.example/target', 'Pending')
            """, connection))
        {
            seed.Parameters.AddWithValue("id", target);
            await seed.ExecuteNonQueryAsync(Ct);
        }
        var before = await RowAsync();
        var jobs = app.Services.GetRequiredService<LinkNoteJobs>();

        jobs.Add(new(target, $"google:{SecondSubject}"));
        // The worker takes one job at a time, so when it has read this note it has finished the mismatched job.
        var submitted = await SaveAsync(second, "Second http://workshop.example/second");
        await WaitUntilReadAsync(submitted);

        Assert.StartsWith("GET /second ", Assert.Single(page.Requests), StringComparison.Ordinal);
        Assert.Equal(before, await RowAsync());
        Assert.Contains("Shared http://workshop.example/target", await second.ReadAsync($"/sources/{target}"), StringComparison.Ordinal);
        using var hidden = await owner.GetAsync($"/items/{submitted}");
        Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);

        jobs.Add(new(target, $"google:{OwnerSubject}"));
        await WaitUntilReadAsync(target);
        Assert.Equal(2, page.Requests.Count);

        async Task<string?> RowAsync()
        {
            await using var read = new NpgsqlCommand("SELECT to_jsonb(s)::text FROM sources s WHERE \"Id\" = @id", connection);
            read.Parameters.AddWithValue("id", target);
            return await read.ExecuteScalarAsync(Ct) as string;
        }

        async Task WaitUntilReadAsync(Guid id)
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            limit.CancelAfter(TimeSpan.FromSeconds(30));
            await using var read = new NpgsqlCommand("""SELECT "PageOutcome" = 'Read' AND "Status" = 'InvalidOutput' FROM sources WHERE "Id" = @id""", connection);
            read.Parameters.AddWithValue("id", id);
            while (await read.ExecuteScalarAsync(limit.Token) is not true)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(20), limit.Token);
            }
        }
    }

    [Fact]
    public async Task OnlyTheOwnerAddsTypesButBothAccountsCanPickFromTheCommonCatalog()
    {
        var google = new AuthTests.FakeGoogle();
        using var app = CreateHost(TestDatabase(), google);
        using var owner = new AuthTests.Browser(app);
        using var second = new AuthTests.Browser(app);
        await SignInAsync(google, owner, OwnerSubject, IntakeHost.AllowedEmail);
        await SignInAsync(google, second, SecondSubject, SecondEmail);
        var ownerItem = await SaveAsync(owner, "catalog owner workshop");
        var secondItem = await SaveAsync(second, "catalog other workshop");

        var ownerHome = await owner.ReadAsync("/items");
        var secondHome = await second.ReadAsync("/items");
        Assert.Contains("Zaakceptuj typ", ownerHome, StringComparison.Ordinal);
        Assert.Contains("Który typ pasuje?", secondHome, StringComparison.Ordinal);
        foreach (var unavailable in new[] { "Zaakceptuj typ", "Popraw", "Wpisz typ", "Propozycja nowego typu" })
        {
            Assert.DoesNotContain(unavailable, secondHome, StringComparison.Ordinal);
        }
        foreach (var handler in new[] { "Accept", "Approve" })
        {
            using var refused = await PostAsync(second, $"/items?handler={handler}&id={secondItem}", "types",
                new() { ["name"] = "Second invented type", ["description"] = "Second invented description." });
            Assert.Equal(HttpStatusCode.OK, refused.StatusCode);
            Assert.Contains("Nie dodano typu. Wybierz jeden z listy.", WebUtility.HtmlDecode(await refused.Content.ReadAsStringAsync(Ct)), StringComparison.Ordinal);
        }
        Assert.DoesNotContain("Second invented type", await owner.ReadAsync("/items"), StringComparison.Ordinal);
        using var accepted = await PostAsync(owner, $"/items?handler=Accept&id={ownerItem}", fields: []);
        Assert.Equal(HttpStatusCode.Redirect, accepted.StatusCode);
        Assert.Contains("Owner workshop type", await second.ReadAsync("/items"), StringComparison.Ordinal);
        Assert.Contains("Dom i naprawy", await second.ReadAsync("/items"), StringComparison.Ordinal);
        using var picked = await PostAsync(second, $"/items?handler=Pick&id={secondItem}", fields: new() { ["chosenType"] = "Owner workshop type" });
        Assert.Equal(HttpStatusCode.Redirect, picked.StatusCode);
        Assert.Contains("Owner workshop type", await second.ReadAsync($"/items/{secondItem}"), StringComparison.Ordinal);

        var next = await SaveAsync(owner, "catalog another workshop");
        using var approved = await PostAsync(owner, $"/items?handler=Approve&id={next}", fields: new()
        {
            ["name"] = "Ceramic workshop",
            ["description"] = "Materials and classes at a ceramic workshop.",
        });
        Assert.Equal(HttpStatusCode.Redirect, approved.StatusCode);
        Assert.Contains("Ceramic workshop", await owner.ReadAsync($"/items/{next}"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task PrivateListsAndDirectActionsCoverTheRegisteredSavedDataEndpoints()
    {
        var google = new AuthTests.FakeGoogle();
        var router = new AskTransport();
        using var app = CreateHost(TestDatabase(), google,
            services => services.AddHttpClient("OpenRouter").ConfigurePrimaryHttpMessageHandler(() => router), HomeAskTests.RouterSettings());
        using var owner = new AuthTests.Browser(app);
        using var second = new AuthTests.Browser(app);
        var covered = new HashSet<string>(StringComparer.Ordinal);
        await SignInAsync(google, owner, OwnerSubject, IntakeHost.AllowedEmail);
        await SignInAsync(google, second, SecondSubject, SecondEmail);
        var bytes = await File.ReadAllBytesAsync(HomeClient.FixturePath("image.png"), Ct);
        var aster = await SaveEntriesAsync(owner, "Aster", "Zdrowie", bytes);
        var emptyHome = await second.ReadAsync("/?month=2026-12");
        Assert.DoesNotContain("Aster", emptyHome, StringComparison.Ordinal);
        Assert.DoesNotContain("class=\"count\"", emptyHome, StringComparison.Ordinal);
        Assert.Contains("Nie ma jeszcze żadnych wydarzeń.", emptyHome, StringComparison.Ordinal);
        Assert.Contains("Nie ma niezapłaconych płatności z terminem.", await second.ReadAsync("/payments"), StringComparison.Ordinal);
        // Aster's events are on 28 December.
        const string eventMarker = "28 grudnia, wybrany, pokaż wydarzenia";
        const string selectedDay = "/?month=2026-12&day=2026-12-28";
        Assert.Contains(eventMarker, WebUtility.HtmlDecode(await owner.ReadAsync(selectedDay)), StringComparison.Ordinal);
        var emptyDay = WebUtility.HtmlDecode(await second.ReadAsync(selectedDay));
        Assert.Contains("28 grudnia, wybrany", emptyDay, StringComparison.Ordinal);
        Assert.DoesNotContain("Aster", emptyDay, StringComparison.Ordinal);
        Assert.DoesNotContain("pokaż wydarzenia", emptyDay, StringComparison.Ordinal);
        Assert.DoesNotContain("has-events", emptyDay, StringComparison.Ordinal);
        Assert.Contains("Nic jeszcze nie zapisano", await second.ReadAsync("/items"), StringComparison.Ordinal);
        var birch = await SaveEntriesAsync(second, "Birch", "Podróże", bytes);
        covered.Add("POST /Add");

        foreach (var (reader, owned, other) in new[] { (owner, aster, birch), (second, birch, aster) })
        {
            await AssertListsAsync(reader, owned, other);
            covered.Add("GET /Index");
            covered.Add("GET /Payments");
            covered.Add("GET /Items");
            var missing = Guid.NewGuid();
            await AssertMissingEquivalentAsync(target => GetAsync(reader, WithId("/add?submitted={0}", target)), other.Untyped, missing, normalizeId: false);
            covered.Add("GET /Add");
            var ask = await reader.ReadAsync("/ask");
            Assert.Contains("id=\"ask\"", ask, StringComparison.Ordinal);
            Assert.DoesNotContain(other.Marker, ask, StringComparison.Ordinal);
            covered.Add("GET /Ask");
            foreach (var (entry, path, id, range) in new (string, string, Guid, bool)[]
            {
                ("GET /Item", "/items/{0}", other.Untyped, false),
                ("GET /ItemEdit", "/items/{0}/edit", other.Untyped, false),
                ("GET /ItemDelete", "/items/{0}/delete", other.Untyped, false),
                ("GET /Note", "/notes/{0}", other.Untyped, false),
                ("GET /sources/{id:guid}", "/sources/{0}", other.File, false),
                ("GET /sources/{id:guid}", "/sources/{0}", other.File, true),
                ("GET /sources/{id:guid}", "/sources/{0}", other.Untyped, false),
            })
            {
                await AssertMissingEquivalentAsync(target => GetAsync(reader, WithId(path, target), range: range), id, missing);
                covered.Add(entry);
            }

            var ownEdit = await reader.ReadAsync($"/items/{owned.Untyped}/edit");
            await AssertMissingEquivalentAsync(id => reader.SendAsync(HomeClient.CorrectionRequest($"/items/{id}/edit", ownEdit,
                new() { ["title"] = "Unexpected correction" })), other.Untyped, missing);
            covered.Add("POST /ItemEdit");
            await AssertMissingEquivalentAsync(id => PostAsync(reader, $"/items/{id}/delete"), other.Untyped, missing);
            covered.Add("POST /ItemDelete");
            foreach (var region in new[] { null, "sharing" })
            {
                await AssertMissingEquivalentAsync(id => PostAsync(reader, $"/items/{id}?handler=Share", region,
                    new() { ["shared"] = "true" }), other.Untyped, missing);
            }
            covered.Add("POST /Item Share");

            foreach (var handler in new[] { "Accept", "Approve", "Pick" })
            {
                foreach (var region in new[] { null, "types" })
                {
                    await AssertMissingEquivalentAsync(id => PostAsync(reader, $"/items?handler={handler}&id={id}", region,
                        new() { ["name"] = "Unexpected catalog type", ["description"] = "Unexpected shared catalog change.", ["chosenType"] = "Zdrowie" }), other.Untyped, missing);
                }
                covered.Add($"POST /Items {handler}");
            }

            var otherPayment = other.Payment;
            foreach (var region in new[] { null, "payments" })
            {
                await AssertMissingEquivalentAsync(id => ChangePaymentAsync(reader, "Paid", id, region), otherPayment, missing);
            }
            covered.Add("POST /Payments Paid");
        }

        foreach (var (reader, otherBrowser, owned, other) in new[] { (owner, second, aster, birch), (second, owner, birch, aster) })
        {
            Assert.Contains($"{owned.Marker} untyped payment", await reader.ReadAsync("/payments"), StringComparison.Ordinal);
            using var paid = await ChangePaymentAsync(reader, "Paid", owned.Payment);
            Assert.Equal("/payments", paid.Headers.Location?.OriginalString);
            Assert.Contains("Oznaczono jako zapłacone", await reader.ReadAsync("/payments"), StringComparison.Ordinal);
            foreach (var region in new[] { null, "payments" })
            {
                await AssertMissingEquivalentAsync(id => ChangePaymentAsync(otherBrowser, "UndoPaid", id, region), owned.Payment, Guid.NewGuid());
            }
            covered.Add("POST /Payments UndoPaid");
            foreach (var region in new[] { null, $"payment-{owned.Payment}" })
            {
                await AssertMissingEquivalentAsync(id => PostAsync(otherBrowser, $"/items/{id}?handler=UndoPaid", region,
                    new() { ["paymentId"] = owned.Payment.ToString() }), owned.Untyped, Guid.NewGuid());
                await AssertMissingEquivalentAsync(id => PostAsync(otherBrowser, $"/items/{other.Untyped}?handler=UndoPaid", region,
                    new() { ["paymentId"] = id.ToString() }), owned.Payment, Guid.NewGuid());
            }
            covered.Add("POST /Item UndoPaid");
            Assert.Contains("Cofnij", await reader.ReadAsync($"/items/{owned.Untyped}"), StringComparison.Ordinal);
            using var undone = await ChangePaymentAsync(reader, "UndoPaid", owned.Payment, "payments");
            Assert.Equal(HttpStatusCode.OK, undone.StatusCode);
            Assert.Contains($"{owned.Marker} untyped payment", await undone.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        }

        foreach (var (reader, owned) in new[] { (owner, aster), (second, birch) })
        {
            var home = await reader.ReadAsync("/");
            Assert.DoesNotContain("Unexpected catalog type", home, StringComparison.Ordinal);
            var documents = await reader.ReadAsync("/items");
            Assert.DoesNotContain("Unexpected catalog type", documents, StringComparison.Ordinal);
            Assert.Contains($"{owned.Marker} untyped suggestion", documents, StringComparison.Ordinal);
            Assert.Contains($"{owned.Marker} untyped event", home, StringComparison.Ordinal);
            var note = await reader.ReadAsync($"/notes/{owned.Untyped}");
            Assert.Contains($"{owned.Marker} untyped", note, StringComparison.Ordinal);
            Assert.DoesNotContain("Unexpected correction", await reader.ReadAsync($"/items/{owned.Untyped}"), StringComparison.Ordinal);

            var editPath = $"/items/{owned.Untyped}/edit";
            var editedTitle = $"{owned.Marker} corrected";
            using var edit = await reader.SendAsync(HomeClient.CorrectionRequest(editPath, await reader.ReadAsync(editPath), new()
            {
                ["title"] = editedTitle,
                ["type"] = owned.Type,
            }));
            Assert.Equal($"/items/{owned.Untyped}", edit.Headers.Location?.OriginalString);
            Assert.Contains(editedTitle, await reader.ReadAsync($"/items/{owned.Untyped}"), StringComparison.Ordinal);
            var fileEditPath = $"/items/{owned.File}/edit";
            using var fileEdit = await reader.SendAsync(HomeClient.CorrectionRequest(fileEditPath, await reader.ReadAsync(fileEditPath), []));
            Assert.Equal($"/items/{owned.File}", fileEdit.Headers.Location?.OriginalString);
            using var ownRange = await GetAsync(reader, $"/sources/{owned.File}", range: true);
            Assert.Equal(HttpStatusCode.PartialContent, ownRange.StatusCode);
            Assert.Equal(bytes[..4], await ownRange.Content.ReadAsByteArrayAsync(Ct));
        }

        foreach (var (reader, otherBrowser, owned, other) in new[] { (owner, second, aster, birch), (second, owner, birch, aster) })
        {
            foreach (var id in new[] { owned.Untyped, owned.File })
            {
                var confirmation = await reader.ReadAsync($"/items/{id}/delete");
                Assert.Contains("Tego nie można cofnąć.", confirmation, StringComparison.Ordinal);
                using var deletion = await PostAsync(reader, $"/items/{id}/delete");
                Assert.Equal("/items", deletion.Headers.Location?.OriginalString);
                using var missingSource = await reader.GetAsync($"/sources/{id}");
                Assert.Equal(HttpStatusCode.NotFound, missingSource.StatusCode);
            }
            Assert.Contains($"{other.Marker} typed", await otherBrowser.ReadAsync($"/items/{other.Typed}"), StringComparison.Ordinal);
        }
        foreach (var (reader, outsider, marker) in new[] { (owner, second, "Klon"), (second, owner, "Brzoza") })
        {
            var privateNote = await SaveAsync(reader, $"Przegląd {marker} jest o 10:37.");
            var question = $"O której jest {marker}?";
            using var ownAsk = await PostAsync(reader, "/ask?handler=Ask", "ask", new() { ["question"] = question });
            using var outsiderAsk = await PostAsync(outsider, "/ask?handler=Ask", "ask", new() { ["question"] = question });
            Assert.Equal(HttpStatusCode.OK, ownAsk.StatusCode);
            Assert.Equal(HttpStatusCode.OK, outsiderAsk.StatusCode);
            var visible = WebUtility.HtmlDecode(await ownAsk.Content.ReadAsStringAsync(Ct));
            Assert.Contains($"Przegląd {marker} jest o 10:37.", visible, StringComparison.Ordinal);
            Assert.Contains($"href=\"/notes/{privateNote}\"", visible, StringComparison.Ordinal);
            var hidden = WebUtility.HtmlDecode(await outsiderAsk.Content.ReadAsStringAsync(Ct));
            Assert.Contains("Nie wiem", hidden, StringComparison.Ordinal);
            Assert.DoesNotContain("10:37", hidden, StringComparison.Ordinal);
            Assert.DoesNotContain(privateNote.ToString(), hidden, StringComparison.Ordinal);
        }
        Assert.Equal(2, router.ContentRequests.Count());
        covered.Add("POST /Ask Ask");
        var invalidSave = await AskSavedAnswerTests.SaveAsync(second, null);
        Assert.Contains("Nie zapisano notatki", WebUtility.HtmlDecode(invalidSave), StringComparison.Ordinal);
        covered.Add("POST /Ask SaveAnswer");
        await AssertInventoryAsync(app, covered);
    }

    [Fact]
    public async Task ASharedOriginalDoesNotLetAnotherAccountSaveOrOpenThePrivateAnswer()
    {
        var database = TestDatabase();
        var google = new AuthTests.FakeGoogle();
        await using var app = AskSavedAnswerTests.Host(database, google, new AskTransport());
        using var owner = new AuthTests.Browser(app);
        using var second = new AuthTests.Browser(app);
        await AskSavedAnswerTests.SignInOwnerAsync(google, owner);
        await SignInAsync(google, second, SecondSubject, SecondEmail);
        var original = await HomeAskTests.SeedAsync(database, OwnerSubject, true, HomeAskTests.Fact);
        Assert.Equal(HomeAskTests.Fact, await second.ReadAsync($"/sources/{original}"));
        var payload = AskSavedAnswerTests.Payload(await AskSavedAnswerTests.AskAsync(owner));

        var refused = await AskSavedAnswerTests.SaveAsync(second, payload);
        Assert.Contains("Tej odpowiedzi nie można zapisać", WebUtility.HtmlDecode(refused), StringComparison.Ordinal);
        Assert.Contains("Wszystkie zapisane: 1", await second.ReadAsync("/items"), StringComparison.Ordinal);
        var saved = AskSavedAnswerTests.SavedId(await AskSavedAnswerTests.SaveAsync(owner, payload));
        var item = await owner.ReadAsync($"/items/{saved}");
        Assert.Contains("Widzisz to tylko Ty", item, StringComparison.Ordinal);
        Assert.DoesNotContain("handler=Share", item, StringComparison.Ordinal);
        Assert.Contains($"href=\"/items/{saved}/delete\"", item, StringComparison.Ordinal);
        await AssertStaysPrivateAsync(AskSavedAnswerTests.Question);
        const string renamed = "Kominiarz w styczniu";
        await AskSavedAnswerTests.CorrectAsync(owner, saved, new() { ["title"] = renamed });
        await AssertStaysPrivateAsync(renamed);
        using var deleted = await PostAsync(owner, $"/items/{saved}/delete");
        Assert.Equal(HttpStatusCode.Redirect, deleted.StatusCode);
        using var missing = await owner.GetAsync($"/notes/{saved}");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal(HomeAskTests.Fact, await owner.ReadAsync($"/sources/{original}"));
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HouseholdDbContext>();
        Assert.Empty(await db.Set<SavedAnswerCitation>().ToArrayAsync(Ct));

        async Task AssertStaysPrivateAsync(string title)
        {
            Assert.Contains(title, await owner.ReadAsync("/items"), StringComparison.Ordinal);
            using var share = await PostAsync(owner, $"/items/{saved}?handler=Share", "sharing", new() { ["shared"] = "true" });
            Assert.Equal(HttpStatusCode.NotFound, share.StatusCode);
            var list = await second.ReadAsync("/items");
            Assert.Contains("Wszystkie zapisane: 1", list, StringComparison.Ordinal);
            Assert.DoesNotContain($"/items/{saved}", list, StringComparison.Ordinal);
            Assert.DoesNotContain(title, list, StringComparison.Ordinal);
            foreach (var route in new[] { "notes", "items", "sources" })
            {
                using var unavailable = await second.GetAsync($"/{route}/{saved}");
                Assert.Equal(HttpStatusCode.NotFound, unavailable.StatusCode);
            }
        }
    }

    [Fact]
    public async Task ReopeningAnAnswerUsesCurrentCitationVisibilityWithoutChangingTheSnapshot()
    {
        const string answer = "Przegląd komina trzeba potwierdzić w warsztacie.";
        const string ownFact = "Na przegląd komina przynieś protokół.";
        const string sharedFact = "Na przegląd komina zapisz się w warsztacie.";
        var database = TestDatabase();
        var google = new AuthTests.FakeGoogle();
        var router = new AskTransport
        {
            Respond = (data, _) => Task.FromResult(AskTransport.Completion(answer, null,
                (AskTransport.Reference(data, ownFact), ownFact), (AskTransport.Reference(data, sharedFact), sharedFact))),
        };
        await using var app = AskSavedAnswerTests.Host(database, google, router,
            services => services.AddSingleton<IEventExtractor, AskSavedAnswerTests.TitledNoteReading>());
        using var owner = new AuthTests.Browser(app);
        using var second = new AuthTests.Browser(app);
        await AskSavedAnswerTests.SignInOwnerAsync(google, owner);
        await SignInAsync(google, second, SecondSubject, SecondEmail);
        var ownOriginal = await SaveAsync(owner, ownFact);
        var sharedOriginal = await SaveAsync(second, sharedFact);
        await CorrectTitleAsync(second, sharedOriginal, "Dane wspólnego warsztatu");
        using var shared = await PostAsync(second, $"/items/{sharedOriginal}?handler=Share", fields: new() { ["shared"] = "true" });
        Assert.Equal(HttpStatusCode.Redirect, shared.StatusCode);
        var result = await AskSavedAnswerTests.AskAsync(owner);
        var saved = AskSavedAnswerTests.SavedId(await AskSavedAnswerTests.SaveAsync(owner, AskSavedAnswerTests.Payload(result)));
        var notePath = $"/notes/{saved}";

        await CorrectTitleAsync(owner, ownOriginal, "Zmienione dane przeglądu");
        var corrected = await owner.ReadAsync(notePath);
        Assert.Contains(answer, corrected, StringComparison.Ordinal);
        Assert.Contains("Zmienione dane przeglądu", corrected, StringComparison.Ordinal);
        Assert.Contains($"href=\"/notes/{ownOriginal}\"", corrected, StringComparison.Ordinal);
        Assert.Contains($"href=\"/notes/{sharedOriginal}\"", corrected, StringComparison.Ordinal);
        Assert.Contains("Dane wspólnego warsztatu", corrected, StringComparison.Ordinal);

        using var unshared = await PostAsync(second, $"/items/{sharedOriginal}?handler=Share", fields: new() { ["shared"] = "false" });
        Assert.Equal(HttpStatusCode.Redirect, unshared.StatusCode);
        var partlyVisible = await owner.ReadAsync(notePath);
        Assert.Contains(answer, partlyVisible, StringComparison.Ordinal);
        Assert.Contains($"href=\"/notes/{ownOriginal}\"", partlyVisible, StringComparison.Ordinal);
        Assert.Contains("Część źródeł nie jest już dostępna.", partlyVisible, StringComparison.Ordinal);
        Assert.DoesNotContain(sharedOriginal.ToString(), partlyVisible, StringComparison.Ordinal);
        Assert.DoesNotContain("Dane wspólnego warsztatu", partlyVisible, StringComparison.Ordinal);

        using var deleted = await PostAsync(owner, $"/items/{ownOriginal}/delete");
        Assert.Equal(HttpStatusCode.Redirect, deleted.StatusCode);
        var noneVisible = await owner.ReadAsync(notePath);
        Assert.Contains(answer, noneVisible, StringComparison.Ordinal);
        Assert.Contains("Źródła tej odpowiedzi nie są już dostępne.", noneVisible, StringComparison.Ordinal);
        Assert.DoesNotContain("class=\"ask-source\"", noneVisible, StringComparison.Ordinal);
        Assert.DoesNotContain("Zmienione dane przeglądu", noneVisible, StringComparison.Ordinal);

        static async Task CorrectTitleAsync(AuthTests.Browser browser, Guid id, string title)
        {
            var path = $"/items/{id}/edit";
            using var edit = await browser.SendAsync(HomeClient.CorrectionRequest(path, await browser.ReadAsync(path), new() { ["title"] = title }));
            Assert.Equal(HttpStatusCode.Redirect, edit.StatusCode);
        }
    }

    [Fact]
    public async Task ReceiptsAndNativePaidConfirmationCanOnlyDescribeVisibleItems()
    {
        var google = new AuthTests.FakeGoogle();
        using var app = CreateHost(TestDatabase(), google);
        using var owner = new AuthTests.Browser(app);
        using var second = new AuthTests.Browser(app);
        await SignInAsync(google, owner, OwnerSubject, IntakeHost.AllowedEmail);
        await SignInAsync(google, second, SecondSubject, SecondEmail);
        var successful = await SaveAsync(owner, "Aster untyped");
        const string retry = "Please retry <literal> & carefully";
        var failed = await SaveAsync(owner, retry);
        var missing = Guid.NewGuid();
        var receipts = new[]
        {
            (Query: "/add?submitted={0}", Id: successful, Text: "Zapisano: Aster untyped"),
            (Query: "/add?submitted={0}", Id: failed, Text: retry),
        };
        foreach (var (query, id, text) in receipts)
        {
            foreach (var region in new[] { null, "page", "intake-feedback" })
            {
                using var visible = await GetAsync(owner, WithId(query, id), region);
                Assert.Contains(text, WebUtility.HtmlDecode(await visible.Content.ReadAsStringAsync(Ct)), StringComparison.Ordinal);
                await AssertMissingEquivalentAsync(target => GetAsync(second, WithId(query, target), region), id, missing, normalizeId: false);
            }
            foreach (var region in new[] { null, "page", "month", "types" })
            {
                await AssertMissingEquivalentAsync(target => GetAsync(second, WithId("/?submitted={0}&month=2026-12&day=2026-12-28&shown=200", target), region),
                    id, missing, normalizeId: false);
            }
        }
        var receipt = WebUtility.HtmlDecode(await owner.ReadAsync($"/add?submitted={successful}"));
        Assert.Contains("id=\"event-new\"", await owner.ReadAsync(HomeClient.EventLink(receipt)), StringComparison.Ordinal);

        using var picked = await PostAsync(owner, $"/items?handler=Pick&id={successful}", fields: new() { ["chosenType"] = "Zdrowie" });
        var assigned = Assert.IsType<Uri>(picked.Headers.Location).OriginalString;
        // Without scripts the browser lands on the confirmation, in Dokumenty.
        Assert.EndsWith("#assigned", assigned, StringComparison.Ordinal);
        Assert.Contains("id=\"assigned\"", await owner.ReadAsync(assigned), StringComparison.Ordinal);
        foreach (var region in new[] { null, "types", "results" })
        {
            using var visible = await GetAsync(owner, assigned, region);
            Assert.Contains("Przypisano typ: Zdrowie", WebUtility.HtmlDecode(await visible.Content.ReadAsStringAsync(Ct)), StringComparison.Ordinal);
            await AssertMissingEquivalentAsync(target => GetAsync(second, assigned.Replace(successful.ToString(), target.ToString(), StringComparison.Ordinal), region),
                successful, missing, normalizeId: false);
        }

        var payment = PaymentId(await owner.ReadAsync("/payments"), "Aster untyped payment");
        var withoutConfirmation = Normalize(await second.ReadAsync("/payments"), null);
        using var paid = await ChangePaymentAsync(owner, "Paid", payment);
        Assert.Equal("/payments", paid.Headers.Location?.OriginalString);
        Assert.NotNull(owner.PaymentConfirmationCookie);
        var secondSession = second.Session;
        second.PaymentConfirmationCookie = owner.PaymentConfirmationCookie;
        Assert.Equal(withoutConfirmation, Normalize(await second.ReadAsync("/payments"), null));
        Assert.Equal(secondSession, second.Session);
        var confirmation = await owner.ReadAsync("/payments");
        Assert.Contains("Oznaczono jako zapłacone", confirmation, StringComparison.Ordinal);
        Assert.Contains("Aster untyped payment", confirmation, StringComparison.Ordinal);
    }

    private sealed record SavedEntries(string Marker, string Type, Guid Typed, Guid Untyped, Guid File, Guid Payment);

    private static async Task<SavedEntries> SaveEntriesAsync(AuthTests.Browser browser, string marker, string type, byte[] bytes)
    {
        var typed = await SaveAsync(browser, $"{marker} typed");
        var untyped = await SaveAsync(browser, $"{marker} untyped");
        var file = await SaveAsync(browser, upload: (bytes, $"{marker}.png"));
        var payment = PaymentId(await browser.ReadAsync("/payments"), $"{marker} untyped payment");
        return new(marker, type, typed, untyped, file, payment);
    }

    private static async Task AssertListsAsync(AuthTests.Browser browser, SavedEntries owned, SavedEntries other)
    {
        foreach (var region in new[] { null, "month" })
        {
            using var response = await GetAsync(browser, "/?month=2026-12&day=2026-12-28&shown=200", region);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var home = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync(Ct));
            Assert.DoesNotContain(other.Marker, home, StringComparison.Ordinal);
            Assert.DoesNotContain(other.Untyped.ToString(), home, StringComparison.Ordinal);
            Assert.DoesNotContain("Pokaż więcej", home, StringComparison.Ordinal);
            Assert.Contains($"{owned.Marker} untyped", Card(home, "month-label"), StringComparison.Ordinal);
            Assert.DoesNotContain("untyped-label", home, StringComparison.Ordinal);
            Assert.Contains(", bez typu: 1<", home, StringComparison.Ordinal);
        }
        foreach (var region in new[] { null, "page", "types", "results" })
        {
            using var response = await GetAsync(browser, "/items", region);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var documents = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync(Ct));
            Assert.DoesNotContain(other.Marker, documents, StringComparison.Ordinal);
            Assert.DoesNotContain(other.Untyped.ToString(), documents, StringComparison.Ordinal);
            var card = Card(documents, "untyped-label");
            Assert.Contains($"{owned.Marker} untyped", card, StringComparison.Ordinal);
            Assert.Contains("Wydarzenia: 1. Płatności: 1.", card, StringComparison.Ordinal);
            Assert.Contains($"{owned.Marker} untyped suggestion", card, StringComparison.Ordinal);
            Assert.Contains(", bez typu: 1<", documents, StringComparison.Ordinal);
        }
        foreach (var region in new[] { null, "page", "payments-list" })
        {
            using var response = await GetAsync(browser, "/payments", region);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var payments = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync(Ct));
            Assert.Contains($"{owned.Marker} untyped payment", payments, StringComparison.Ordinal);
            Assert.DoesNotContain(other.Marker, payments, StringComparison.Ordinal);
        }
        var all = await browser.ReadAsync("/items");
        Assert.Contains("Wszystkie zapisane: 3", all, StringComparison.Ordinal);
        Assert.Contains($"<option value=\"{owned.Type}\"", all, StringComparison.Ordinal);
        Assert.DoesNotContain($"<option value=\"{other.Type}\"", ListFilter(all), StringComparison.Ordinal);
        Assert.DoesNotContain(other.Marker, all, StringComparison.Ordinal);
        foreach (var id in new[] { owned.Typed, owned.Untyped, owned.File })
        {
            Assert.Contains($"href=\"/items/{id}\"", all, StringComparison.Ordinal);
        }
        var filtered = await browser.ReadAsync($"/items?q={owned.Marker}&type={Uri.EscapeDataString(owned.Type)}");
        Assert.Contains("Znaleziono: 1", filtered, StringComparison.Ordinal);
        Assert.Contains($"href=\"/items/{owned.Typed}\"", filtered, StringComparison.Ordinal);
        foreach (var query in new[] { $"q={other.Marker}", $"type={Uri.EscapeDataString(other.Type)}" })
        {
            var none = await browser.ReadAsync($"/items?{query}");
            Assert.Contains("Znaleziono: 0", none, StringComparison.Ordinal);
            Assert.DoesNotContain("<h3><a href=\"/items/", none, StringComparison.Ordinal);
            var foreignOption = $"<option value=\"{other.Type}\"";
            if (query.StartsWith("type=", StringComparison.Ordinal))
            {
                Assert.Single(Regex.Matches(ListFilter(none), Regex.Escape(foreignOption), RegexOptions.None, TimeSpan.FromSeconds(1)));
                Assert.Contains($"{foreignOption} selected>", none, StringComparison.Ordinal);
            }
            else
            {
                Assert.DoesNotContain(foreignOption, ListFilter(none), StringComparison.Ordinal);
            }
        }
    }

    private static string Card(string page, string label) => Regex.Match(page,
        $"<section[^>]*aria-labelledby=\"{label}\"[^>]*>.*?</section>", RegexOptions.Singleline, TimeSpan.FromSeconds(1)).Value;

    /// <summary>The type filter of the list; a waiting item has a picker with the whole catalog.</summary>
    internal static string ListFilter(string page) => Regex.Match(page,
        "<select id=\"type\".*?</select>", RegexOptions.Singleline, TimeSpan.FromSeconds(1)).Value;

    /// <summary>Every page handler and route the app registers needs an executed privacy case or an explicit classification here.</summary>
    private static async Task AssertInventoryAsync(IntakeHost app, HashSet<string> covered)
    {
        var anonymous = new HashSet<string>(StringComparer.Ordinal) { "GET /SignIn", "POST /SignIn", "GET /health" };
        var signedInWithoutSavedData = new HashSet<string>(StringComparer.Ordinal)
        {
            "POST /sign-out",
            // Holds browser registrations, not saved items; AuthTests covers its account scope.
            "POST /push/subscriptions",
            // Only in Development: the framework's fallback for static files missing from its asset manifest.
            "GET {**path:file}", "HEAD {**path:file}",
        };
        var pages = app.Services.GetRequiredService<PageLoader>();
        var registered = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (var endpoint in app.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>())
        {
            var allowsAnonymous = endpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null;
            if (endpoint.Metadata.GetMetadata<StaticAssetDescriptor>() is not null)
            {
                Assert.True(allowsAnonymous, endpoint.DisplayName);
                continue;
            }
            foreach (var entry in await EntriesAsync(pages, endpoint))
            {
                registered[entry] = allowsAnonymous;
            }
        }

        Assert.Empty(registered.Keys.Except(covered).Except(anonymous).Except(signedInWithoutSavedData));
        Assert.Empty(covered.Concat(anonymous).Concat(signedInWithoutSavedData).Except(registered.Keys));
        Assert.Equal(anonymous.Order(), registered.Where(entry => entry.Value).Select(entry => entry.Key).Order());
        // The authentication middleware answers Google's callback itself, so it is no endpoint.
        Assert.Equal("/signin-google", app.Services.GetRequiredService<IOptionsMonitor<GoogleOptions>>()
            .Get(GoogleDefaults.AuthenticationScheme).CallbackPath.Value);
    }

    private static async Task<IEnumerable<string>> EntriesAsync(PageLoader pages, RouteEndpoint endpoint)
    {
        if (endpoint.Metadata.GetMetadata<PageActionDescriptor>() is not { } page)
        {
            var methods = endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? ["ANY"];
            return methods.Select(method => $"{method} {endpoint.RoutePattern.RawText}");
        }
        var handlers = (await pages.LoadAsync(page, endpoint.Metadata)).HandlerMethods;
        return handlers.Count == 0
            ? [$"PAGE {page.ViewEnginePath}"]
            : handlers.Select(handler => $"{handler.HttpMethod.ToUpperInvariant()} {page.ViewEnginePath} {handler.Name}".TrimEnd());
    }

    internal static async Task AssertMissingEquivalentAsync(Func<Guid, Task<HttpResponseMessage>> send, Guid known, Guid missing, bool normalizeId = true)
    {
        using var actual = await send(known);
        using var expected = await send(missing);
        Assert.Equal(expected.StatusCode, actual.StatusCode);
        Assert.Equal(Normalize(expected.Headers.Location?.OriginalString ?? "", normalizeId ? missing : null),
            Normalize(actual.Headers.Location?.OriginalString ?? "", normalizeId ? known : null));
        Assert.Equal(expected.Content.Headers.ContentType, actual.Content.Headers.ContentType);
        Assert.Equal(expected.Content.Headers.ContentRange, actual.Content.Headers.ContentRange);
        Assert.Equal(Normalize(await expected.Content.ReadAsStringAsync(Ct), normalizeId ? missing : null),
            Normalize(await actual.Content.ReadAsStringAsync(Ct), normalizeId ? known : null));
    }

    internal static string Normalize(string value, Guid? suppliedId)
    {
        if (suppliedId is { } id)
        {
            value = value.Replace(id.ToString(), "supplied-id", StringComparison.OrdinalIgnoreCase);
        }
        return Regex.Replace(value, "(name=\"__RequestVerificationToken\"[^>]*value=\")[^\"]+", "$1request-token", RegexOptions.None, TimeSpan.FromSeconds(1));
    }

    private static string WithId(string path, Guid id) => FormattableString.Invariant($"{path.Replace("{0}", id.ToString(), StringComparison.Ordinal)}");

    internal static Guid PaymentId(string home, string title) => Guid.Parse(Regex.Match(home,
        $"data-payment-action=\"paid\" data-title=\"{Regex.Escape(title)}\"[^>]*>\\s*<input type=\"hidden\" name=\"id\" value=\"([^\"]+)\"",
        RegexOptions.None, TimeSpan.FromSeconds(1)).Groups[1].Value);

    internal static Task<HttpResponseMessage> ChangePaymentAsync(AuthTests.Browser browser, string handler, Guid id, string? region = null) =>
        PostAsync(browser, $"/payments?handler={handler}", region, new() { ["id"] = id.ToString() });

    internal static Task<HttpResponseMessage> GetAsync(AuthTests.Browser browser, string path, string? region = null, bool range = false)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (region is not null)
        {
            request.Headers.Add("X-Household-Region", region);
        }
        if (range)
        {
            request.Headers.Range = new RangeHeaderValue(0, 3);
        }
        return browser.SendAsync(request);
    }

    internal static async Task<HttpResponseMessage> PostAsync(AuthTests.Browser browser, string path, string? region = null, Dictionary<string, string>? fields = null)
    {
        fields ??= [];
        fields["__RequestVerificationToken"] = HomeClient.IntakeToken(await browser.ReadAsync("/"));
        var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new FormUrlEncodedContent(fields) };
        if (region is not null)
        {
            request.Headers.Add("X-Household-Region", region);
        }
        return await browser.SendAsync(request);
    }

    internal static IntakeHost CreateHost(string connectionString, AuthTests.FakeGoogle google, Action<IServiceCollection>? configure = null,
        Dictionary<string, string?>? settings = null) => new(connectionString, services =>
    {
        services.Configure<GoogleOptions>(GoogleDefaults.AuthenticationScheme, options => options.BackchannelHttpHandler = google);
        services.AddSingleton<IEventExtractor, InventedExtractor>();
        services.AddSingleton<TimeProvider>(new FixedClock());
        configure?.Invoke(services);
    }, new Dictionary<string, string?>(settings ?? []) { ["Authentication:AllowedEmails"] = $"{SecondEmail},{IntakeHost.AllowedEmail}" }, realSignIn: true);

    internal static async Task SignInAsync(AuthTests.FakeGoogle google, AuthTests.Browser browser, string subject, string email)
    {
        google.Answer(subject, email, true);
        using var response = await browser.SignInAsync();
        Assert.Equal("/", response.Headers.Location?.OriginalString);
    }

    internal static async Task<Guid> SaveAsync(AuthTests.Browser browser, string? note = null, (byte[], string)? upload = null)
    {
        using var response = await browser.SendAsync(HomeClient.IntakeRequest(await browser.ReadAsync("/add"), note, upload, enhanced: false));
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var location = Assert.IsType<Uri>(response.Headers.Location).OriginalString;
        return Guid.Parse(QueryHelpers.ParseQuery(new Uri(new Uri("http://localhost"), location).Query)["submitted"].ToString());
    }

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 12, 27, 16, 0, 0, TimeSpan.Zero);
    }

    private sealed class InventedExtractor : IEventExtractor
    {
        public Task<ExtractionResult> ExtractAsync(byte[] bytes, string mediaType, DateOnly intakeDay, TypeCatalog catalog, CancellationToken cancellationToken)
        {
            var text = System.Text.Encoding.UTF8.GetString(bytes);
            var typed = text is "Aster typed" or "Birch typed";
            if (typed || text is "Aster untyped" or "Birch untyped")
            {
                var type = typed ? text == "Aster typed" ? "Zdrowie" : "Podróże" : null;
                var suggestion = typed ? null : new ItemType($"{text} suggestion", "Invented workshop materials and classes.");
                return Task.FromResult(new ExtractionResult(SourceStatus.Succeeded, new ExtractedItem(type, null, text, null, [], [], [],
                    [new($"{text} event", intakeDay.AddDays(1), null, null)], [new($"{text} payment", intakeDay.AddDays(2), null, 25, "PLN", null)],
                    TypeSuggestion: suggestion)));
            }
            return Task.FromResult(text.StartsWith("catalog ", StringComparison.Ordinal)
                ? new ExtractionResult(SourceStatus.Succeeded, new ExtractedItem(null, null, text, null, [], [], [], [], [],
                    TypeSuggestion: new ItemType(text.Contains("owner", StringComparison.Ordinal) ? "Owner workshop type" : "Other workshop type", "Workshop classes and materials.")))
                : new ExtractionResult(SourceStatus.InvalidOutput));
        }
    }
}
