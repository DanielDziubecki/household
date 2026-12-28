using System.Net;
using System.Text.RegularExpressions;
using Household.Web.Data;
using Household.Web.Extraction;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace Household.Tests;

public sealed partial class HomePaymentTests : IAsyncLifetime
{
    private const string PreviousMigration = "20261228093452_AddExtractedItemFacts";

    // 00:30 on 14 January in Warsaw, still 13 January in UTC.
    private static readonly DateTimeOffset JustAfterWarsawMidnight = new(2026, 1, 13, 23, 30, 0, TimeSpan.Zero);

    private readonly PostgresFixture _postgres = new();

    public ValueTask InitializeAsync() => _postgres.InitializeAsync();
    public ValueTask DisposeAsync() => _postgres.DisposeAsync();

    [Fact]
    public async Task PaymentsFromOneSourceAreSeparateRowsAndMarkingOnePaidRemovesOnlyThatRowAfterRestart()
    {
        var ct = TestContext.Current.CancellationToken;
        var bytes = await File.ReadAllBytesAsync(HomeClient.FixturePath("image.png"), ct);
        Guid firstId;
        Guid secondId;
        string sourceLink;
        using (var app = CreateHost(
            new("Druga rata", new DateOnly(2027, 1, 20), null, 1250.5m, "EUR", null),
            new("Pierwsza rata", new DateOnly(2026, 1, 20), null, 642, "PLN", null)))
        using (var client = app.CreateClient())
        {
            await HomeClient.UploadAsync(client, bytes, "insurance.png", ct);
            var home = await ReadHomeAsync(client, ct);
            var rows = PaymentRows(home);
            Assert.Equal(2, rows.Length);
            Assert.Contains("<h3>Pierwsza rata</h3>", rows[0], StringComparison.Ordinal);
            Assert.Contains("<time datetime=\"2026-01-20\">20 stycznia</time>", rows[0], StringComparison.Ordinal);
            Assert.Contains("642,00\u00a0zł", rows[0], StringComparison.Ordinal);
            Assert.Contains("<h3>Druga rata</h3>", rows[1], StringComparison.Ordinal);
            Assert.Contains("<time datetime=\"2027-01-20\">20 stycznia 2027</time>", rows[1], StringComparison.Ordinal);
            Assert.Contains("1\u00a0250,50\u00a0EUR", rows[1], StringComparison.Ordinal);
            Assert.All(rows, row => Assert.Contains("Oznacz jako zapłacone", row, StringComparison.Ordinal));
            sourceLink = SourceLink(rows[0]);
            Assert.Equal(sourceLink, SourceLink(rows[1]));
            Assert.Equal(bytes, await client.GetByteArrayAsync(new Uri(sourceLink, UriKind.Relative), ct));
            firstId = PaymentId(rows[0]);
            secondId = PaymentId(rows[1]);

            await MarkPaidAsync(client, rows[0], ct);
        }

        using var restarted = CreateHost();
        using var reader = restarted.CreateClient();
        var remaining = Assert.Single(PaymentRows(await ReadHomeAsync(reader, ct)));
        Assert.Equal(secondId, PaymentId(remaining));
        Assert.Contains("<h3>Druga rata</h3>", remaining, StringComparison.Ordinal);
        Assert.Equal(sourceLink, SourceLink(remaining));

        var sourceId = Guid.Parse(sourceLink["/sources/".Length..]);
        Assert.Equal(new(firstId, sourceId, "Pierwsza rata", new DateOnly(2026, 1, 20), 642, "PLN", true), await ReadStoredAsync(firstId, ct));
        Assert.Equal(new(secondId, sourceId, "Druga rata", new DateOnly(2027, 1, 20), 1250.5m, "EUR", false), await ReadStoredAsync(secondId, ct));
    }

    [Fact]
    public async Task UpcomingStartsAtTheWarsawDayAndPayingTheLastRowShowsTheEmptyState()
    {
        var ct = TestContext.Current.CancellationToken;
        using var app = CreateHost(
            new("Wczorajsza opłata", new DateOnly(2026, 1, 13), null, 50, "PLN", null),
            new("Dzisiejsza opłata", new DateOnly(2026, 1, 14), null, 70, "PLN", null));
        using var client = app.CreateClient();
        await HomeClient.SubmitAsync(client, "Dwie wymyślone opłaty", null, ct);

        var row = Assert.Single(PaymentRows(await ReadHomeAsync(client, ct)));
        Assert.Contains("<h3>Dzisiejsza opłata</h3>", row, StringComparison.Ordinal);
        Assert.Contains("dzisiaj", row, StringComparison.Ordinal);
        Assert.StartsWith("/notes/", SourceLink(row), StringComparison.Ordinal);

        await MarkPaidAsync(client, row, ct);

        var card = PaymentCard(await ReadHomeAsync(client, ct));
        Assert.Contains("Nie ma nadchodzących płatności.", card, StringComparison.Ordinal);
        Assert.DoesNotContain("<li", card, StringComparison.Ordinal);
        Assert.DoesNotContain("<button", card, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DatedPaymentWithoutAReadableAmountIsListedWithItsReasonOnARejectedUploadToo()
    {
        var ct = TestContext.Current.CancellationToken;
        using var app = CreateHost(
            new("Rozliczenie wody", new DateOnly(2026, 1, 16), null, null, null, "Kwota jest zasłonięta."),
            new("Opłata bez terminu", null, "Nie podano dnia.", 20, "PLN", null));
        using var client = app.CreateClient();
        await HomeClient.SubmitAsync(client, "Rozliczenie wody", null, ct);

        // An empty submission renders Home directly instead of redirecting.
        var rejected = WebUtility.HtmlDecode(await HomeClient.SubmitAsync(client, "", null, ct));
        Assert.Contains("Nie ma czego dodać", rejected, StringComparison.Ordinal);
        var row = Assert.Single(PaymentRows(rejected));
        Assert.Contains("<h3>Rozliczenie wody</h3>", row, StringComparison.Ordinal);
        Assert.Contains("Nie ustalono", row, StringComparison.Ordinal);
        Assert.Contains("Niepewna kwota", row, StringComparison.Ordinal);
        Assert.Contains("Kwota jest zasłonięta.", row, StringComparison.Ordinal);
    }

    [Fact]
    public async Task UpgradeKeepsExistingPaymentsAsUnpaidAndChangesOnlyThePaymentTable()
    {
        var ct = TestContext.Current.CancellationToken;
        var sourceId = Guid.NewGuid();
        var paymentId = Guid.NewGuid();
        var options = new DbContextOptionsBuilder<HouseholdDbContext>().UseNpgsql(_postgres.ConnectionString).Options;
        await using var database = new HouseholdDbContext(options);
        await database.GetService<IMigrator>().MigrateAsync(PreviousMigration, ct);
        await using (var connection = new NpgsqlConnection(_postgres.ConnectionString))
        {
            await connection.OpenAsync(ct);
            using var seed = new NpgsqlCommand("""
                INSERT INTO sources ("Id", "Note", "IntakeAt", "Status")
                VALUES (@source, 'Wymyślona składka', '2026-01-10 12:00:00+00', 'Succeeded');
                INSERT INTO payments ("Id", "SourceId", "Title", "Date", "Amount", "Currency")
                VALUES (@payment, @source, 'Stara składka', '2026-01-20', 99.90, 'PLN');
                """, connection);
            seed.Parameters.AddWithValue("source", sourceId);
            seed.Parameters.AddWithValue("payment", paymentId);
            await seed.ExecuteNonQueryAsync(ct);
        }

        using var upgraded = CreateHost();
        using var client = upgraded.CreateClient();
        var row = Assert.Single(PaymentRows(await ReadHomeAsync(client, ct)));

        Assert.Equal(paymentId, PaymentId(row));
        Assert.Equal(new(paymentId, sourceId, "Stara składka", new DateOnly(2026, 1, 20), 99.90m, "PLN", false), await ReadStoredAsync(paymentId, ct));

        var migrations = database.GetService<IMigrationsAssembly>();
        var added = Assert.Single(migrations.Migrations, item => string.CompareOrdinal(item.Key, PreviousMigration) > 0
            && item.Key.EndsWith("_AddPaymentPaidStatus", StringComparison.Ordinal));
        var migration = migrations.CreateMigration(added.Value, "Npgsql.EntityFrameworkCore.PostgreSQL");
        var up = Assert.IsType<AddColumnOperation>(Assert.Single(migration.UpOperations));
        var down = Assert.IsType<DropColumnOperation>(Assert.Single(migration.DownOperations));
        Assert.Equal(("payments", "IsPaid", false), (up.Table, up.Name, up.IsNullable));
        Assert.Equal(("payments", "IsPaid"), (down.Table, down.Name));
    }

    private IntakeHost CreateHost(params ExtractedPayment[] payments) => new(_postgres.ConnectionString, services =>
    {
        services.AddSingleton<TimeProvider>(new FixedClock());
        services.AddSingleton<IEventExtractor>(new InventedPayments(payments));
    });

    private static async Task<string> ReadHomeAsync(HttpClient client, CancellationToken ct) =>
        WebUtility.HtmlDecode(await client.GetStringAsync(new Uri("/", UriKind.Relative), ct));

    /// <summary>Submits the row's own form: its action and every hidden field it renders.</summary>
    private static async Task MarkPaidAsync(HttpClient client, string row, CancellationToken ct)
    {
        var action = FormAction().Match(row);
        Assert.True(action.Success, "The payment row should have a POST form.");
        var fields = HiddenField().Matches(row).ToDictionary(field => field.Groups[1].Value, field => field.Groups[2].Value);
        Assert.Contains("__RequestVerificationToken", fields.Keys);
        var target = new Uri(action.Groups[1].Value, UriKind.Relative);

        using var withoutToken = new FormUrlEncodedContent(fields.Where(field => field.Key != "__RequestVerificationToken"));
        using var refused = await client.PostAsync(target, withoutToken, ct);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);

        using var form = new FormUrlEncodedContent(fields);
        using var response = await client.PostAsync(target, form, ct);
        response.EnsureSuccessStatusCode();
        Assert.Equal(HttpMethod.Get, response.RequestMessage?.Method);
        Assert.Equal("/", response.RequestMessage?.RequestUri?.PathAndQuery);
    }

    private static string PaymentCard(string home)
    {
        var card = Card().Match(home);
        Assert.True(card.Success, "Home should show the upcoming payments card.");
        Assert.Contains("Nadchodzące płatności", card.Value, StringComparison.Ordinal);
        return card.Value;
    }

    private static string[] PaymentRows(string home) => Row().Matches(PaymentCard(home)).Select(row => row.Value).ToArray();
    private static string SourceLink(string row) => Assert.Single(Source().Matches(row)).Groups[1].Value;
    private static Guid PaymentId(string row) => Guid.Parse(Assert.Single(Id().Matches(row)).Groups[1].Value);

    private async Task<StoredPayment> ReadStoredAsync(Guid id, CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(_postgres.ConnectionString);
        await connection.OpenAsync(ct);
        using var query = new NpgsqlCommand("""
            SELECT "Id", "SourceId", "Title", "Date", "Amount", "Currency", "IsPaid" FROM payments WHERE "Id" = @id
            """, connection);
        query.Parameters.AddWithValue("id", id);
        await using var reader = await query.ExecuteReaderAsync(ct);
        Assert.True(await reader.ReadAsync(ct));
        return new(reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2), reader.GetFieldValue<DateOnly>(3),
            reader.GetDecimal(4), reader.GetString(5), reader.GetBoolean(6));
    }

    [GeneratedRegex("<section[^>]* aria-labelledby=\"payments-label\"[^>]*>.*?</section>", RegexOptions.Singleline)]
    private static partial Regex Card();

    [GeneratedRegex("<li.*?</li>", RegexOptions.Singleline)]
    private static partial Regex Row();

    [GeneratedRegex("href=\"([^\"]+)\">Pokaż źródło")]
    private static partial Regex Source();

    [GeneratedRegex("name=\"id\" value=\"([^\"]+)\"")]
    private static partial Regex Id();

    [GeneratedRegex("<form method=\"post\" action=\"([^\"]+)\"")]
    private static partial Regex FormAction();

    [GeneratedRegex("<input[^>]* name=\"([^\"]+)\"[^>]* value=\"([^\"]*)\"")]
    private static partial Regex HiddenField();

    private sealed record StoredPayment(Guid Id, Guid SourceId, string Title, DateOnly Date, decimal Amount, string Currency, bool IsPaid);

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => JustAfterWarsawMidnight;
    }

    private sealed class InventedPayments(ExtractedPayment[] payments) : IEventExtractor
    {
        public Task<ExtractionResult> ExtractAsync(byte[] bytes, string mediaType, DateOnly intakeDay, CancellationToken cancellationToken) =>
            Task.FromResult(new ExtractionResult(SourceStatus.Succeeded,
                new ExtractedItem("Ubezpieczenia", null, "Wymyślone płatności", null, [], [], [], [], payments)));
    }
}
