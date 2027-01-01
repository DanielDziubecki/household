using System.Net;
using System.Text.RegularExpressions;
using Household.Web.Data;
using Household.Web.Extraction;
using Microsoft.AspNetCore.Mvc.Testing;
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
            var home = await ReadPaymentsAsync(client, ct);
            var rows = PaymentRows(home);
            Assert.Equal(2, rows.Length);
            Assert.Contains("<h3>Pierwsza rata</h3>", rows[0], StringComparison.Ordinal);
            Assert.Contains("<time datetime=\"2026-01-20\">20 stycznia</time>", rows[0], StringComparison.Ordinal);
            Assert.Contains("642,00\u00a0zł", rows[0], StringComparison.Ordinal);
            Assert.Contains("<h3>Druga rata</h3>", rows[1], StringComparison.Ordinal);
            Assert.Contains("<time datetime=\"2027-01-20\">20 stycznia 2027</time>", rows[1], StringComparison.Ordinal);
            Assert.Contains("1\u00a0250,50\u00a0EUR", rows[1], StringComparison.Ordinal);
            Assert.Contains(">Zapłacone<span class=\"vh\">: Pierwsza rata", rows[0], StringComparison.Ordinal);
            Assert.Contains(">Zapłacone<span class=\"vh\">: Druga rata", rows[1], StringComparison.Ordinal);
            sourceLink = SourceLink(rows[0]);
            Assert.Equal(sourceLink, SourceLink(rows[1]));
            Assert.Equal(bytes, await client.GetByteArrayAsync(new Uri(sourceLink, UriKind.Relative), ct));
            firstId = PaymentId(rows[0]);
            secondId = PaymentId(rows[1]);

            using var forms = CreateFormClient(app);
            var paymentHome = await ReadPaymentsAsync(forms, ct);
            await MarkPaidAsync(forms, PaymentRows(paymentHome)[0], ct);
        }

        using var restarted = CreateHost();
        using var reader = restarted.CreateClient();
        var remaining = Assert.Single(PaymentRows(await ReadPaymentsAsync(reader, ct)));
        Assert.Equal(secondId, PaymentId(remaining));
        Assert.Contains("<h3>Druga rata</h3>", remaining, StringComparison.Ordinal);
        Assert.Equal(sourceLink, SourceLink(remaining));

        var sourceId = Guid.Parse(sourceLink["/sources/".Length..]);
        Assert.Equal(new(firstId, sourceId, "Pierwsza rata", new DateOnly(2026, 1, 20), 642, "PLN", true), await ReadStoredAsync(firstId, ct));
        Assert.Equal(new(secondId, sourceId, "Druga rata", new DateOnly(2027, 1, 20), 1250.5m, "EUR", false), await ReadStoredAsync(secondId, ct));
    }

    [Fact]
    public async Task DatedUnpaidBillsStayInDueOrderAndChangeLabelsAtWarsawMidnight()
    {
        var ct = TestContext.Current.CancellationToken;
        var clock = new FixedClock { UtcNow = new(2026, 1, 13, 22, 30, 0, TimeSpan.Zero) };
        using var app = CreateHostWithClock(clock,
            new("Gaz", new DateOnly(2026, 1, 16), null, 80, "PLN", null),
            new("Wtorkowa składka", new DateOnly(2026, 1, 13), null, 50, "PLN", null),
            new("Woda", new DateOnly(2026, 1, 12), null, 110, "PLN", null),
            new("Czynsz", new DateOnly(2025, 12, 31), null, 750, "PLN", null),
            new("Środowa składka", new DateOnly(2026, 1, 14), null, 70, "PLN", null),
            new("Internet", new DateOnly(2026, 1, 15), null, 60, "PLN", null));
        using var client = app.CreateClient();
        await HomeClient.SubmitAsync(client, "Wymyślone opłaty", null, ct);

        var before = PaymentRows(await ReadPaymentsAsync(client, ct));
        Assert.Collection(before,
            row => AssertDue(row, "Czynsz", "2025-12-31", "31 grudnia 2025", "po terminie"),
            row => AssertDue(row, "Woda", "2026-01-12", "12 stycznia", "po terminie"),
            row => AssertDue(row, "Wtorkowa składka", "2026-01-13", "13 stycznia", "dzisiaj"),
            row => AssertDue(row, "Środowa składka", "2026-01-14", "14 stycznia", "środa"),
            row => AssertDue(row, "Internet", "2026-01-15", "15 stycznia", "czwartek"),
            row => AssertDue(row, "Gaz", "2026-01-16", "16 stycznia", "piątek"));
        Assert.StartsWith("/notes/", SourceLink(before[2]), StringComparison.Ordinal);

        clock.UtcNow = JustAfterWarsawMidnight;
        var after = PaymentRows(await ReadPaymentsAsync(client, ct));
        Assert.Collection(after,
            row => AssertDue(row, "Czynsz", "2025-12-31", "31 grudnia 2025", "po terminie"),
            row => AssertDue(row, "Woda", "2026-01-12", "12 stycznia", "po terminie"),
            row => AssertDue(row, "Wtorkowa składka", "2026-01-13", "13 stycznia", "po terminie"),
            row => AssertDue(row, "Środowa składka", "2026-01-14", "14 stycznia", "dzisiaj"),
            row => AssertDue(row, "Internet", "2026-01-15", "15 stycznia", "czwartek"),
            row => AssertDue(row, "Gaz", "2026-01-16", "16 stycznia", "piątek"));
        Assert.Equal(before.Select(PaymentId), after.Select(PaymentId));
    }

    [Fact]
    public async Task MarkingAnOverdueBillPaidLeavesOnlyTheDatedUnpaidBillWithUnknownAmount()
    {
        var ct = TestContext.Current.CancellationToken;
        using var app = CreateHost(
            new("Składka szkolna", new DateOnly(2026, 1, 13), null, 50, "PLN", null),
            new("Rozliczenie wody", new DateOnly(2026, 1, 16), null, null, null, "Kwota jest zasłonięta."),
            new("Opłata bez terminu", null, "Nie podano dnia.", 20, "PLN", null),
            new("Zaliczka", new DateOnly(2026, 1, 14), null, 40, "PLN", null));
        using var intake = app.CreateClient();
        await HomeClient.SubmitAsync(intake, "Wymyślone opłaty", null, ct);
        using var client = CreateFormClient(app);
        var initial = PaymentRows(await ReadPaymentsAsync(client, ct));
        await MarkPaidAsync(client, Assert.Single(initial, row => row.Contains("<h3>Zaliczka</h3>", StringComparison.Ordinal)), ct);

        var rows = PaymentRows(await ReadPaymentsAsync(client, ct));
        Assert.Collection(rows,
            row => AssertDue(row, "Składka szkolna", "2026-01-13", "13 stycznia", "po terminie"),
            row => Assert.Contains("<h3>Rozliczenie wody</h3>", row, StringComparison.Ordinal));

        var redirectedHome = await MarkPaidAsync(client, rows[0], ct);
        var afterReload = await ReadPaymentsAsync(client, ct);
        foreach (var home in new[] { redirectedHome, afterReload })
        {
            var remaining = Assert.Single(PaymentRows(home));
            Assert.Contains("<h3>Rozliczenie wody</h3>", remaining, StringComparison.Ordinal);
            Assert.Contains("Nie ustalono", remaining, StringComparison.Ordinal);
            Assert.Contains("Niepewna kwota", remaining, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task UndoRestoresOnlyTheNamedOverdueInstallmentAndRequiresAntiforgery()
    {
        var ct = TestContext.Current.CancellationToken;
        using var app = CreateHost(
            new("Prąd", new DateOnly(2025, 12, 30), null, 80, "PLN", null),
            new("Wycieczka, rata", new DateOnly(2025, 12, 31), null, 620, "PLN", null),
            new("Internet", new DateOnly(2026, 1, 16), null, 70, "PLN", null),
            new("Wycieczka, rata", new DateOnly(2026, 1, 20), null, 640, "PLN", null));
        using var intake = app.CreateClient();
        await HomeClient.SubmitAsync(intake, "Wymyślone opłaty", null, ct);
        using var client = CreateFormClient(app);
        var initial = PaymentRows(await ReadPaymentsAsync(client, ct));
        Assert.Equal(4, initial.Length);
        var alreadyPaidId = PaymentId(initial[2]);
        var before = PaymentRows(await MarkPaidAsync(client, initial[2], ct));
        Assert.Equal(3, before.Length);
        var target = before[1];
        var targetId = PaymentId(target);
        var source = SourceLink(target);
        AssertDue(target, "Wycieczka, rata", "2025-12-31", "31 grudnia 2025", "po terminie");
        AssertDue(before[2], "Wycieczka, rata", "2026-01-20", "20 stycznia", "wtorek");
        Assert.Equal(source, SourceLink(before[2]));

        var paidHome = await MarkPaidAsync(client, target, ct);
        Assert.Equal(new[] { PaymentId(before[0]), PaymentId(before[2]) }, PaymentRows(paidHome).Select(PaymentId));
        var confirmation = AssertPaidConfirmation(PaymentCard(paidHome), "Wycieczka, rata", "2025-12-31", "31 grudnia 2025", targetId);
        var paidTarget = await ReadStoredAsync(targetId, ct);
        Assert.True(paidTarget.IsPaid);
        var others = new[] { alreadyPaidId, PaymentId(before[0]), PaymentId(before[2]) };
        var otherStates = await Task.WhenAll(others.Select(id => ReadStoredAsync(id, ct)));
        Assert.Collection(otherStates, payment => Assert.True(payment.IsPaid),
            payment => Assert.False(payment.IsPaid), payment => Assert.False(payment.IsPaid));

        using var refused = await SubmitPaymentFormAsync(client, confirmation, includeToken: false, ct);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Equal(paidTarget, await ReadStoredAsync(targetId, ct));
        Assert.Equal(otherStates, await Task.WhenAll(others.Select(id => ReadStoredAsync(id, ct))));

        using var undone = await SubmitPaymentFormAsync(client, confirmation, includeToken: true, ct);
        var restoredHome = await FollowPaymentRedirectAsync(client, undone, ct);
        var freshHome = await ReadPaymentsAsync(client, ct);
        foreach (var home in new[] { restoredHome, freshHome })
        {
            var rows = PaymentRows(home);
            Assert.Equal(before.Select(PaymentId), rows.Select(PaymentId));
            AssertDue(rows[1], "Wycieczka, rata", "2025-12-31", "31 grudnia 2025", "po terminie");
            Assert.Contains("620,00\u00a0zł", rows[1], StringComparison.Ordinal);
            Assert.Equal(source, SourceLink(rows[1]));
            AssertNoPaidConfirmation(home);
        }
        Assert.Equal(paidTarget with { IsPaid = false }, await ReadStoredAsync(targetId, ct));
        Assert.Equal(otherStates, await Task.WhenAll(others.Select(id => ReadStoredAsync(id, ct))));
    }

    [Fact]
    public async Task MarkingTheLastOverdueBillPaidShowsUndoAboveTheEmptyStateOnlyOnce()
    {
        var ct = TestContext.Current.CancellationToken;
        using var app = CreateHost(new ExtractedPayment("Składka szkolna", new DateOnly(2026, 1, 13), null, 50, "PLN", null));
        using var intake = app.CreateClient();
        await HomeClient.SubmitAsync(intake, "Wymyślona składka", null, ct);
        using var client = CreateFormClient(app);
        var row = Assert.Single(PaymentRows(await ReadPaymentsAsync(client, ct)));

        var redirectedHome = await MarkPaidAsync(client, row, ct);
        var card = PaymentCard(redirectedHome);
        Assert.Empty(PaymentRows(redirectedHome));
        Assert.Contains("Nie ma niezapłaconych płatności z terminem.", card, StringComparison.Ordinal);
        Assert.Contains("Płatność z terminem, odczytana z dokumentu lub notatki, pojawi się tutaj.", card, StringComparison.Ordinal);
        AssertPaidConfirmation(card, "Składka szkolna", "2026-01-13", "13 stycznia", PaymentId(row));
        Assert.True(card.IndexOf("Cofnij", StringComparison.Ordinal) <
            card.IndexOf("Nie ma niezapłaconych płatności z terminem.", StringComparison.Ordinal));

        var reloaded = await ReadPaymentsAsync(client, ct);
        Assert.Empty(PaymentRows(reloaded));
        Assert.Contains("Nie ma niezapłaconych płatności z terminem.", PaymentCard(reloaded), StringComparison.Ordinal);
        AssertNoPaidConfirmation(reloaded);
        Assert.True((await ReadStoredAsync(PaymentId(row), ct)).IsPaid);
    }

    [Fact]
    public async Task CalendarAndBackgroundPaymentReadsLeaveTheNativeConfirmationForTheRedirect()
    {
        var ct = TestContext.Current.CancellationToken;
        using var app = CreateHost(new ExtractedPayment("Składka szkolna", new DateOnly(2026, 1, 13), null, 50, "PLN", null));
        using var intake = app.CreateClient();
        await HomeClient.SubmitAsync(intake, "Wymyślona składka", null, ct);
        using var client = CreateFormClient(app);
        var row = Assert.Single(PaymentRows(await ReadPaymentsAsync(client, ct)));
        using var paid = await SubmitPaymentFormAsync(client, row, includeToken: true, ct);
        Assert.Equal("/payments", paid.Headers.Location?.OriginalString);

        var calendar = await client.GetStringAsync(new Uri("/?month=2026-02", UriKind.Relative), ct);
        Assert.DoesNotContain("id=\"payments\"", calendar, StringComparison.Ordinal);
        using var background = new HttpRequestMessage(HttpMethod.Get, new Uri("/payments", UriKind.Relative));
        background.Headers.Add("X-Household-Region", "payments-list");
        using var response = await client.SendAsync(background, ct);
        response.EnsureSuccessStatusCode();
        var backgroundPage = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync(ct));
        Assert.Contains("id=\"payments-list\"", backgroundPage, StringComparison.Ordinal);
        AssertNoPaidConfirmation(backgroundPage);
        var page = await FollowPaymentRedirectAsync(client, paid, ct);
        AssertPaidConfirmation(PaymentCard(page), "Składka szkolna", "2026-01-13", "13 stycznia", PaymentId(row));
        AssertNoPaidConfirmation(await ReadPaymentsAsync(client, ct));
    }

    [Fact]
    public async Task EnhancedPaymentFormsReturnTheUpdatedCardWithoutLeavingARedirectConfirmation()
    {
        var ct = TestContext.Current.CancellationToken;
        using var app = CreateHost(
            new("Składka szkolna", new DateOnly(2026, 1, 13), null, 50, "PLN", null),
            new("Dopłata", new DateOnly(2026, 1, 16), null, 60, "PLN", null));
        using var intake = app.CreateClient();
        await HomeClient.SubmitAsync(intake, "Wymyślona składka", null, ct);
        using var client = CreateFormClient(app);
        var before = PaymentRows(await ReadPaymentsAsync(client, ct));
        var selected = PaymentId(before[0]);
        using var refusedPaid = await SubmitPaymentFormAsync(client, before[0], includeToken: false, ct, enhanced: true);
        Assert.Equal(HttpStatusCode.BadRequest, refusedPaid.StatusCode);
        Assert.Equal(before.Select(PaymentId), PaymentRows(await ReadPaymentsAsync(client, ct)).Select(PaymentId));

        using var paid = await SubmitPaymentFormAsync(client, before[0], includeToken: true, ct, enhanced: true);
        Assert.Equal(HttpStatusCode.OK, paid.StatusCode);
        var paidCard = WebUtility.HtmlDecode(await paid.Content.ReadAsStringAsync(ct));
        Assert.Equal(PaymentId(before[1]), PaymentId(Assert.Single(PaymentRows(paidCard))));
        Assert.Contains("Oznaczono jako zapłacone", PaymentCard(paidCard), StringComparison.Ordinal);
        var undo = Assert.Single(UndoForm().Matches(PaymentCard(paidCard))).Value;
        Assert.Equal(selected, PaymentId(undo));
        var freshPaid = await ReadPaymentsAsync(client, ct);
        Assert.Equal(PaymentId(before[1]), PaymentId(Assert.Single(PaymentRows(freshPaid))));
        AssertNoPaidConfirmation(freshPaid);

        using var refusedUndo = await SubmitPaymentFormAsync(client, undo, includeToken: false, ct, enhanced: true);
        Assert.Equal(HttpStatusCode.BadRequest, refusedUndo.StatusCode);
        Assert.Equal(PaymentId(before[1]), PaymentId(Assert.Single(PaymentRows(await ReadPaymentsAsync(client, ct)))));
        using var undone = await SubmitPaymentFormAsync(client, undo, includeToken: true, ct, enhanced: true);
        Assert.Equal(HttpStatusCode.OK, undone.StatusCode);
        foreach (var home in new[] { WebUtility.HtmlDecode(await undone.Content.ReadAsStringAsync(ct)), await ReadPaymentsAsync(client, ct) })
        {
            Assert.Equal(before.Select(PaymentId), PaymentRows(home).Select(PaymentId));
            AssertNoPaidConfirmation(home);
        }
    }

    [Theory]
    [InlineData(true, false, 1)] // Overdue only
    [InlineData(true, true, 2)] // Mixed
    [InlineData(false, true, 1)] // Upcoming only
    [InlineData(false, false, 0)] // Empty
    public async Task PaymentCardUsesTheSameTitleAndExplainsEmptyStateOnlyWhenThereAreNoRows(bool overdue, bool future, int expectedRows)
    {
        var ct = TestContext.Current.CancellationToken;
        var payments = new List<ExtractedPayment> { new("Opłata bez terminu", null, "Nie podano dnia.", 20, "PLN", null) };
        if (overdue)
        {
            payments.Add(new("Składka szkolna", new DateOnly(2026, 1, 13), null, 50, "PLN", null));
        }
        if (future)
        {
            payments.Add(new("Rozliczenie wody", new DateOnly(2026, 1, 16), null, 70, "PLN", null));
        }
        using var app = CreateHost([.. payments]);
        using var client = app.CreateClient();
        await HomeClient.SubmitAsync(client, "Wymyślone opłaty", null, ct);

        var card = PaymentCard(await ReadPaymentsAsync(client, ct));
        Assert.Matches("<h2[^>]*>Do zapłaty</h2>", card);
        Assert.Equal(expectedRows, Row().Count(card));
        const string message = "Nie ma niezapłaconych płatności z terminem.";
        const string hint = "Płatność z terminem, odczytana z dokumentu lub notatki, pojawi się tutaj.";
        if (expectedRows == 0)
        {
            Assert.Contains(message, card, StringComparison.Ordinal);
            Assert.Contains(hint, card, StringComparison.Ordinal);
            Assert.DoesNotContain("<button", card, StringComparison.Ordinal);
            Assert.DoesNotContain("<a ", card, StringComparison.Ordinal);
        }
        else
        {
            Assert.DoesNotContain(message, card, StringComparison.Ordinal);
            Assert.DoesNotContain(hint, card, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task DatedPaymentWithoutAReadableAmountStaysListedWithItsReasonAfterARejectedUpload()
    {
        var ct = TestContext.Current.CancellationToken;
        using var app = CreateHost(
            new("Rozliczenie wody", new DateOnly(2026, 1, 16), null, null, null, "Kwota jest zasłonięta."),
            new("Opłata bez terminu", null, "Nie podano dnia.", 20, "PLN", null));
        using var client = app.CreateClient();
        await HomeClient.SubmitAsync(client, "Rozliczenie wody", null, ct);

        // An empty submission renders Dodaj directly instead of redirecting.
        var rejected = WebUtility.HtmlDecode(await HomeClient.SubmitAsync(client, "", null, ct));
        Assert.Contains("Nie ma czego dodać", rejected, StringComparison.Ordinal);
        Assert.Contains("<h1>Dodaj</h1>", rejected, StringComparison.Ordinal);
        Assert.DoesNotContain("Rozliczenie wody", rejected, StringComparison.Ordinal);
        var row = Assert.Single(PaymentRows(await ReadPaymentsAsync(client, ct)));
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
        var row = Assert.Single(PaymentRows(await ReadPaymentsAsync(client, ct)));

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

    private IntakeHost CreateHost(params ExtractedPayment[] payments) => CreateHostWithClock(new FixedClock(), payments);

    private IntakeHost CreateHostWithClock(TimeProvider clock, params ExtractedPayment[] payments) => new(_postgres.ConnectionString, services =>
    {
        services.AddSingleton(clock);
        services.AddSingleton<IEventExtractor>(new InventedPayments(payments));
    });

    private static HttpClient CreateFormClient(IntakeHost app) =>
        app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    private static async Task<string> ReadPaymentsAsync(HttpClient client, CancellationToken ct) =>
        WebUtility.HtmlDecode(await client.GetStringAsync(new Uri("/payments", UriKind.Relative), ct));

    private static async Task<string> MarkPaidAsync(HttpClient client, string row, CancellationToken ct)
    {
        using var refused = await SubmitPaymentFormAsync(client, row, includeToken: false, ct);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);

        using var response = await SubmitPaymentFormAsync(client, row, includeToken: true, ct);
        return await FollowPaymentRedirectAsync(client, response, ct);
    }

    /// <summary>Submits the rendered form's own action and hidden fields.</summary>
    private static async Task<HttpResponseMessage> SubmitPaymentFormAsync(HttpClient client, string html, bool includeToken, CancellationToken ct, bool enhanced = false)
    {
        var action = Assert.Single(FormAction().Matches(html));
        Assert.StartsWith("/payments?handler=", action.Groups[1].Value, StringComparison.Ordinal);
        var fields = HiddenField().Matches(html).ToDictionary(field => field.Groups[1].Value, field => field.Groups[2].Value);
        Assert.Contains("__RequestVerificationToken", fields.Keys);
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(action.Groups[1].Value, UriKind.Relative))
        {
            Content = new FormUrlEncodedContent(includeToken ? fields : fields.Where(field => field.Key != "__RequestVerificationToken")),
        };
        if (enhanced)
        {
            request.Headers.Add("X-Household-Region", "payments");
        }
        return await client.SendAsync(request, ct);
    }

    private static async Task<string> FollowPaymentRedirectAsync(HttpClient client, HttpResponseMessage response, CancellationToken ct)
    {
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/payments", response.Headers.Location?.OriginalString);
        return await ReadPaymentsAsync(client, ct);
    }

    private static string AssertPaidConfirmation(string card, string title, string date, string displayDate, Guid id)
    {
        var status = Assert.Single(PaidStatus().Matches(card)).Value;
        Assert.Contains("Oznaczono jako zapłacone", status, StringComparison.Ordinal);
        Assert.Contains($">{title}<", status, StringComparison.Ordinal);
        Assert.Contains($"Termin: <time datetime=\"{date}\">{displayDate}</time>", status, StringComparison.Ordinal);
        var undo = Assert.Single(UndoForm().Matches(card)).Value;
        Assert.Equal(id, PaymentId(undo));
        Assert.Single(FormAction().Matches(undo));
        Assert.Contains("__RequestVerificationToken", undo, StringComparison.Ordinal);
        return undo;
    }

    private static void AssertNoPaidConfirmation(string home)
    {
        var card = PaymentCard(home);
        Assert.DoesNotContain("Oznaczono jako zapłacone", card, StringComparison.Ordinal);
        Assert.DoesNotContain("Cofnij", card, StringComparison.Ordinal);
    }

    private static string PaymentCard(string home)
    {
        var card = Card().Match(home);
        Assert.True(card.Success, "Płatności should show the payment list.");
        return card.Value;
    }

    private static void AssertDue(string row, string title, string date, string displayDate, string label)
    {
        Assert.Contains($"<h3>{title}</h3>", row, StringComparison.Ordinal);
        Assert.Matches($"<time datetime=\"{date}\">{displayDate}</time>\\s*<span[^>]*>{label}</span>\\s*</p>", row);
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

    [GeneratedRegex("<div[^>]* role=\"status\"[^>]*>.*?</div>", RegexOptions.Singleline)]
    private static partial Regex PaidStatus();

    [GeneratedRegex("<form\\b[^>]*>(?:(?!</form>).)*>Cofnij<.*?</form>", RegexOptions.Singleline)]
    private static partial Regex UndoForm();

    [GeneratedRegex("<form method=\"post\"[^>]* action=\"([^\"]+)\"")]
    private static partial Regex FormAction();

    [GeneratedRegex("<input[^>]* name=\"([^\"]+)\"[^>]* value=\"([^\"]*)\"")]
    private static partial Regex HiddenField();

    private sealed record StoredPayment(Guid Id, Guid SourceId, string Title, DateOnly Date, decimal Amount, string Currency, bool IsPaid);

    private sealed class FixedClock : TimeProvider
    {
        public DateTimeOffset UtcNow { get; set; } = JustAfterWarsawMidnight;
        public override DateTimeOffset GetUtcNow() => UtcNow;
    }

    private sealed class InventedPayments(ExtractedPayment[] payments) : IEventExtractor
    {
        public Task<ExtractionResult> ExtractAsync(byte[] bytes, string mediaType, DateOnly intakeDay, TypeCatalog catalog, CancellationToken cancellationToken) =>
            Task.FromResult(new ExtractionResult(SourceStatus.Succeeded,
                new ExtractedItem("Ubezpieczenia", null, "Wymyślone płatności", null, [], [], [], [], payments)));
    }
}
