using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Household.Web.Data;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Household.Tests;

public sealed class ItemDeletionTests : IAsyncLifetime
{
    private readonly PostgresFixture _postgres = new();
    private static readonly DateTimeOffset Intake = new(2026, 1, 31, 23, 30, 0, TimeSpan.Zero);
    private const string NoteText = "Kup balony do próbnego przedstawienia.";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync() => _postgres.InitializeAsync();
    public ValueTask DisposeAsync() => _postgres.DisposeAsync();

    [Fact]
    public async Task OpeningRefreshingAndCancellingLeavesTheUnreadNoteAndItsOriginalIntact()
    {
        using var app = new IntakeHost(_postgres.ConnectionString);
        using var client = app.CreateClient();
        var id = await SaveUnreadNoteAsync(app);
        var detail = $"/items/{id:D}";
        var before = await ReadAsync(client, detail);
        var original = LinkTo(before, "Pokaż źródło");
        var confirmation = LinkTo(before, "Usuń");
        Assert.Equal(detail + "/delete", confirmation);

        foreach (var _ in Enumerable.Range(0, 2))
        {
            var page = await ReadAsync(client, confirmation);
            Assert.Contains("Bez tytułu", page, StringComparison.Ordinal);
            Assert.Contains("Notatka, dodano", page, StringComparison.Ordinal);
            Assert.Contains("1 lutego, 0:30", page, StringComparison.Ordinal);
            Assert.Contains("oryginalną notatkę", page, StringComparison.Ordinal);
            Assert.Contains("Tego nie można cofnąć.", page, StringComparison.Ordinal);
            Assert.DoesNotContain(NoteText, page, StringComparison.Ordinal);
            Assert.Equal(detail, LinkTo(page, "Szczegóły"));
            Assert.Equal(detail, LinkTo(page, "Anuluj"));
            Assert.Equal(OwnerPrivacyTests.Normalize(before, null), OwnerPrivacyTests.Normalize(await ReadAsync(client, LinkTo(page, "Anuluj")), null));
            Assert.Contains(NoteText, await ReadAsync(client, original), StringComparison.Ordinal);
            Assert.Contains($"href=\"{detail}\"", await ReadAsync(client, "/items"), StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OnlyAnAntiforgeryProtectedPostCanDeleteAndOnlyItsRouteSelectsTheItem(bool conflictInForm)
    {
        using var app = new IntakeHost(_postgres.ConnectionString);
        using var client = app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var target = await SaveUnreadNoteAsync(app);
        var survivor = await SaveUnreadNoteAsync(app, "Wymyślony plan dekoracji, który zostaje.");
        var confirmation = await OpenConfirmationAsync(client, target);
        var form = ReadForm(confirmation);
        Assert.Equal($"/items/{target:D}/delete", form.Action);

        foreach (var token in new[] { null, "invalid" })
        {
            using var refused = await PostAsync(client, form.Action, token);
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
            await ReadAsync(client, $"/items/{target:D}");
            await ReadAsync(client, $"/items/{survivor:D}");
        }

        var path = conflictInForm ? form.Action : $"{form.Action}?id={survivor:D}";
        using var deleted = await PostAsync(client, path, form.Token, conflictInForm ? survivor : null);
        Assert.Equal(HttpStatusCode.Redirect, deleted.StatusCode);
        Assert.Equal("/items", deleted.Headers.Location?.OriginalString);
        await AssertMissingAsync(client, $"/sources/{target:D}");
        Assert.Contains("Wymyślony plan dekoracji, który zostaje.", await ReadAsync(client, $"/notes/{survivor:D}"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task DeletingAFileRemovesItsOriginalAndEntriesButKeepsAnotherItemAndTheSharedType()
    {
        using var app = new IntakeHost(_postgres.ConnectionString, services => services.AddSingleton<TimeProvider>(new FixedClock()));
        using var client = app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var bytes = await File.ReadAllBytesAsync(HomeClient.FixturePath("image.png"), Ct);
        var target = await SaveFileWithEntriesAsync(app, bytes, "Próbny festyn");
        var survivor = await SaveFileWithEntriesAsync(app, bytes, "Próbny koncert");
        var sharedType = new ApprovedType("GRY PLANSZOWE", "Gry planszowe", "Spotkania i zakupy do gier.");
        using (var scope = app.Services.CreateScope())
        {
            var database = scope.ServiceProvider.GetRequiredService<HouseholdDbContext>();
            database.ApprovedTypes.Add(sharedType);
            await database.SaveChangesAsync(Ct);
        }

        var detail = $"/items/{target:D}";
        var original = LinkTo(await ReadAsync(client, detail), "Pokaż źródło");
        Assert.Equal($"/sources/{target:D}", original);
        var confirmation = await OpenConfirmationAsync(client, target);
        Assert.Contains("Próbny festyn", confirmation, StringComparison.Ordinal);
        Assert.Contains("oryginalny plik", confirmation, StringComparison.Ordinal);
        Assert.Contains("Tego nie można cofnąć.", confirmation, StringComparison.Ordinal);
        var form = ReadForm(confirmation);
        await ReadAsync(client, form.Action);
        Assert.Equal(detail, LinkTo(confirmation, "Anuluj"));
        await ReadAsync(client, LinkTo(confirmation, "Anuluj"));
        using (var refused = await PostAsync(client, form.Action, null))
        {
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        }

        Assert.Equal(bytes, await client.GetByteArrayAsync(new Uri(original, UriKind.Relative), Ct));
        Assert.Contains($"href=\"{detail}\"", await ReadAsync(client, "/items"), StringComparison.Ordinal);
        AssertEntries(await ReadAsync(client, "/items"), await ReadAsync(client, "/?month=2026-02"), await ReadAsync(client, "/payments"), "Próbny festyn", present: true);

        using var deleted = await PostAsync(client, form.Action, form.Token);
        Assert.Equal(HttpStatusCode.Redirect, deleted.StatusCode);
        Assert.Equal("/items", deleted.Headers.Location?.OriginalString);
        var list = await ReadAsync(client, "/items");
        Assert.DoesNotContain($"href=\"{detail}\"", list, StringComparison.Ordinal);
        Assert.Contains($"href=\"/items/{survivor:D}\"", list, StringComparison.Ordinal);
        var home = await ReadAsync(client, "/?month=2026-02");
        var payments = await ReadAsync(client, "/payments");
        AssertEntries(list, home, payments, "Próbny festyn", present: false);
        AssertEntries(list, home, payments, "Próbny koncert", present: true);
        Assert.Equal(bytes, await client.GetByteArrayAsync(new Uri($"/sources/{survivor:D}", UriKind.Relative), Ct));

        using (var scope = app.Services.CreateScope())
        {
            var database = scope.ServiceProvider.GetRequiredService<HouseholdDbContext>();
            Assert.Equal(survivor, Assert.Single(await database.Sources.IgnoreQueryFilters().Select(row => row.Id).ToListAsync(Ct)));
            Assert.Equal(survivor, Assert.Single(await database.Items.IgnoreQueryFilters().Select(row => row.SourceId).ToListAsync(Ct)));
            Assert.Equal(survivor, Assert.Single(await database.Events.IgnoreQueryFilters().Select(row => row.SourceId).ToListAsync(Ct)));
            Assert.Equal(survivor, Assert.Single(await database.Payments.IgnoreQueryFilters().Select(row => row.SourceId).ToListAsync(Ct)));
            Assert.Equal(survivor, Assert.Single(await database.TypeSuggestions.IgnoreQueryFilters().Select(row => row.SourceId).ToListAsync(Ct)));
            Assert.Equal(sharedType, Assert.Single(await database.ApprovedTypes.ToListAsync(Ct)));
        }
        await AssertMissingAsync(client, original);
        await AssertMissingItemAsync(client, detail);
    }

    [Fact]
    public async Task DeletingAnUnreadNoteMakesItsOldLinksAndStaleConfirmationReturnNotFound()
    {
        using var app = new IntakeHost(_postgres.ConnectionString);
        using var client = app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var target = await SaveUnreadNoteAsync(app);
        var survivor = await SaveUnreadNoteAsync(app, "Wymyślona lista rekwizytów, która zostaje.");
        var detail = $"/items/{target:D}";
        var original = LinkTo(await ReadAsync(client, detail), "Pokaż źródło");
        Assert.Equal($"/notes/{target:D}", original);
        Assert.Contains(NoteText, await ReadAsync(client, original), StringComparison.Ordinal);
        Assert.Equal(NoteText, await ReadAsync(client, $"/sources/{target:D}"));
        var form = ReadForm(await OpenConfirmationAsync(client, target));

        using var deleted = await PostAsync(client, form.Action, form.Token);
        Assert.Equal(HttpStatusCode.Redirect, deleted.StatusCode);
        Assert.Equal("/items", deleted.Headers.Location?.OriginalString);
        await AssertMissingAsync(client, original);
        await AssertMissingAsync(client, $"/sources/{target:D}");
        await AssertMissingItemAsync(client, detail);
        await AssertMissingItemAsync(client, form.Action);

        using var resubmitted = await PostAsync(client, $"{form.Action}?id={survivor:D}", form.Token, survivor);
        await AssertMissingItemPageAsync(resubmitted);
        Assert.Contains("Wymyślona lista rekwizytów, która zostaje.", await ReadAsync(client, $"/notes/{survivor:D}"), StringComparison.Ordinal);
        await ReadAsync(client, $"/items/{survivor:D}");
    }

    private static void AssertEntries(string documents, string home, string payments, string title, bool present)
    {
        foreach (var (section, heading) in new[]
        {
            ("untyped-label", title), ("month-label", $"{title}: spotkanie"),
            ("payments-label", $"{title}: wpłata"),
        })
        {
            var card = Assert.Single(Regex.Matches(section switch { "payments-label" => payments, "untyped-label" => documents, _ => home }, $"<section[^>]*aria-labelledby=\"{section}\"[^>]*>(.*?)</section>",
                RegexOptions.Singleline, TimeSpan.FromSeconds(1))).Groups[1].Value;
            if (present)
            {
                Assert.Contains(heading, card, StringComparison.Ordinal);
            }
            else
            {
                Assert.DoesNotContain(heading, card, StringComparison.Ordinal);
            }
        }
    }

    private static async Task<Guid> SaveFileWithEntriesAsync(IntakeHost app, byte[] bytes, string title)
    {
        using var scope = app.Services.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<HouseholdDbContext>();
        var source = new StoredSource { Id = Guid.NewGuid(), Bytes = bytes, MediaType = "image/png", IntakeAt = Intake };
        database.Sources.Add(source);
        database.Entry(source).Property(row => row.Status).CurrentValue = SourceStatus.Succeeded;
        database.Items.Add(new ItemFacts(source.Id, null, null, title, null, JsonSerializer.Serialize(new OtherFacts([], [], []))));
        var date = new DateOnly(2026, 2, 3);
        database.Events.Add(new CalendarEvent(Guid.NewGuid(), source.Id, $"{title}: spotkanie", date, null, null));
        database.Payments.Add(new Payment(Guid.NewGuid(), source.Id, $"{title}: wpłata", date, null, 30, "PLN", null));
        database.TypeSuggestions.Add(new StoredTypeSuggestion(source.Id, "Wydarzenia sąsiedzkie", "Spotkania i wydarzenia w okolicy."));
        await database.SaveChangesAsync(Ct);
        return source.Id;
    }

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Intake;
    }

    private static async Task<Guid> SaveUnreadNoteAsync(IntakeHost app, string note = NoteText)
    {
        using var scope = app.Services.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<HouseholdDbContext>();
        var source = new StoredSource { Id = Guid.NewGuid(), Note = note, IntakeAt = Intake };
        database.Sources.Add(source);
        await database.SaveChangesAsync(Ct);
        return source.Id;
    }

    private static async Task<string> OpenConfirmationAsync(HttpClient client, Guid id) =>
        await ReadAsync(client, LinkTo(await ReadAsync(client, $"/items/{id:D}"), "Usuń"));

    private static (string Action, string Token) ReadForm(string html)
    {
        var form = Assert.Single(Regex.Matches(html, "<form[^>]*method=\"post\"[^>]*data-page-action=\"delete\"[^>]*action=\"([^\"]+)\"[^>]*>(.*?)</form>",
            RegexOptions.Singleline, TimeSpan.FromSeconds(1)));
        var token = Assert.Single(Regex.Matches(form.Groups[2].Value, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"",
            RegexOptions.None, TimeSpan.FromSeconds(1)));
        return (form.Groups[1].Value, token.Groups[1].Value);
    }

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, string path, string? token, Guid? conflictingId = null)
    {
        var fields = new Dictionary<string, string>();
        if (token is not null)
        {
            fields.Add("__RequestVerificationToken", token);
        }
        if (conflictingId is { } id)
        {
            fields.Add("id", id.ToString("D"));
        }
        using var content = new FormUrlEncodedContent(fields);
        return await client.PostAsync(new Uri(path, UriKind.Relative), content, Ct);
    }

    private static async Task AssertMissingAsync(HttpClient client, string path)
    {
        using var response = await client.GetAsync(new Uri(path, UriKind.Relative), Ct);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    private static async Task AssertMissingItemAsync(HttpClient client, string path)
    {
        using var response = await client.GetAsync(new Uri(path, UriKind.Relative), Ct);
        await AssertMissingItemPageAsync(response);
    }

    private static async Task AssertMissingItemPageAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var html = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync(Ct));
        Assert.Matches("<h1[^>]*>Nie znaleziono tej pozycji</h1>", html);
        Assert.Contains("Została usunięta albo adres jest nieprawidłowy.", html, StringComparison.Ordinal);
        Assert.Equal("/items", LinkTo(html, "Pokaż zapisane"));
    }

    private static async Task<string> ReadAsync(HttpClient client, string path) =>
        WebUtility.HtmlDecode(await client.GetStringAsync(new Uri(path, UriKind.Relative), Ct));

    private static string LinkTo(string html, string label) => Assert.Single(Regex.Matches(html,
        $"<a[^>]*href=\"([^\"]+)\"[^>]*>(?:\\s*<svg[^>]*>(?:(?!</svg>).)*</svg>)?\\s*{Regex.Escape(label)}\\s*</a>",
        RegexOptions.Singleline, TimeSpan.FromSeconds(1))).Groups[1].Value;
}
