using System.Net;
using System.Text.RegularExpressions;
using Household.Web.Data;
using Household.Web.Extraction;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Household.Tests;

public sealed partial class ItemPaymentTests : IAsyncLifetime
{
    private readonly PostgresFixture _postgres = new();

    public ValueTask InitializeAsync() => _postgres.InitializeAsync();
    public ValueTask DisposeAsync() => _postgres.DisposeAsync();

    [Fact]
    public async Task ReopenedItemShowsSavedStatusAndOffersUndoOnlyForPaidRows()
    {
        var ct = TestContext.Current.CancellationToken;
        using var app = CreateHost(
            new("Zaliczka", new DateOnly(2026, 1, 14), null, 150, "PLN", null),
            new("Bilety", new DateOnly(2026, 1, 29), null, 85, "PLN", null));
        using var client = app.CreateClient();
        var item = await AddItemAsync(client, ct);
        var home = await ReadPageAsync(client, "/payments", ct);
        await MarkPaidAsync(client, PaymentRow(home, "Zaliczka"), ct);

        var detail = await ReadPageAsync(client, item, ct);

        AssertStatus(PaymentRow(detail, "Zaliczka"), paid: true);
        AssertStatus(PaymentRow(detail, "Bilety"), paid: false);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UndoReturnsToSameItemAndRestoresOnlySelectedPaymentToTheList(bool enhanced)
    {
        var ct = TestContext.Current.CancellationToken;
        using var app = CreateHost(
            new("Autokar i nocleg", new DateOnly(2026, 1, 14), null, null, null, "Kwota jest rozmazana."),
            new("Zaliczka", new DateOnly(2026, 1, 20), null, 150, "EUR", null),
            new("Bilety", new DateOnly(2026, 1, 29), null, 85, "PLN", null));
        using var client = app.CreateClient();
        using var withoutRedirects = app.CreateClient(new() { AllowAutoRedirect = false });
        var item = await AddItemAsync(client, ct);
        var originalHome = await ReadPageAsync(client, "/payments", ct);
        await MarkPaidAsync(client, PaymentRow(originalHome, "Autokar i nocleg"), ct);
        await MarkPaidAsync(client, PaymentRow(originalHome, "Zaliczka"), ct);
        var beforeHome = PaymentCard(await ReadPageAsync(client, "/payments", ct));
        Assert.DoesNotContain("<h3>Autokar i nocleg</h3>", beforeHome, StringComparison.Ordinal);
        Assert.DoesNotContain("<h3>Zaliczka</h3>", beforeHome, StringComparison.Ordinal);
        var before = await ReadPageAsync(withoutRedirects, item, ct);
        var selected = PaymentRow(before, "Autokar i nocleg");
        var anchor = Assert.Single(PaymentAnchor().Matches(selected)).Groups[1].Value;
        AssertStatus(selected, paid: true);
        AssertStatus(PaymentRow(before, "Zaliczka"), paid: true);
        AssertStatus(PaymentRow(before, "Bilety"), paid: false);
        var itemId = Guid.Parse(item["/items/".Length..]);
        var selectedId = Guid.Parse(ReadForm(selected).Fields["paymentId"]);
        var savedBefore = await ReadStoredPaymentsAsync(app, itemId, ct);
        Assert.Equal(3, savedBefore.Length);
        Assert.True(Assert.Single(savedBefore, payment => payment.Id == selectedId).IsPaid);

        if (enhanced)
        {
            withoutRedirects.DefaultRequestHeaders.Add("X-Household-Region", anchor);
        }
        using var response = await PostRowAsync(withoutRedirects, selected, ct);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal($"{item}#{anchor}", response.Headers.Location?.OriginalString);
        var savedAfter = await ReadStoredPaymentsAsync(app, itemId, ct);
        Assert.Equal(savedBefore.Select(payment => payment.Id == selectedId ? payment with { IsPaid = false } : payment), savedAfter);
        var redirected = await ReadPageAsync(withoutRedirects, $"{item}#{anchor}", ct);
        if (enhanced)
        {
            Assert.Contains($"id=\"{anchor}\"", redirected, StringComparison.Ordinal);
            Assert.Contains("tabindex=\"-1\"", PaymentRow(redirected, "Autokar i nocleg"), StringComparison.Ordinal);
        }
        using var freshClient = app.CreateClient();
        var reopened = await ReadPageAsync(freshClient, item, ct);
        foreach (var detail in new[] { redirected, reopened })
        {
            var restored = PaymentRow(detail, "Autokar i nocleg");
            var stillPaid = PaymentRow(detail, "Zaliczka");
            var stillUnpaid = PaymentRow(detail, "Bilety");
            AssertStatus(restored, paid: false);
            AssertStatus(stillPaid, paid: true);
            AssertStatus(stillUnpaid, paid: false);
            Assert.Contains($"id=\"{anchor}\"", restored, StringComparison.Ordinal);
            Assert.Contains("datetime=\"2026-01-14\"", restored, StringComparison.Ordinal);
            Assert.Contains("Niepewna kwota", restored, StringComparison.Ordinal);
            Assert.Contains("Kwota jest rozmazana.", restored, StringComparison.Ordinal);
            Assert.Contains("datetime=\"2026-01-20\"", stillPaid, StringComparison.Ordinal);
            Assert.Contains("150,00\u00a0EUR", stillPaid, StringComparison.Ordinal);
            Assert.Contains("datetime=\"2026-01-29\"", stillUnpaid, StringComparison.Ordinal);
            Assert.Contains("85,00\u00a0zł", stillUnpaid, StringComparison.Ordinal);
        }
        var home = await ReadPageAsync(freshClient, "/payments", ct);
        Assert.Contains("2026-01-14", PaymentRow(home, "Autokar i nocleg"), StringComparison.Ordinal);
        Assert.DoesNotContain("<h3>Zaliczka</h3>", PaymentCard(home), StringComparison.Ordinal);
        Assert.Contains("<h3>Bilety</h3>", PaymentCard(home), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UndoRejectsAnotherItemsPaymentAndKeepsBothPaid(bool enhanced)
    {
        var ct = TestContext.Current.CancellationToken;
        using var app = CreateHost(new ExtractedPayment("Zaliczka", new DateOnly(2026, 1, 14), null, 150, "PLN", null));
        using var client = app.CreateClient();
        var firstItem = await AddItemAsync(client, ct);
        await MarkPaidAsync(client, PaymentRow(await ReadPageAsync(client, "/payments", ct), "Zaliczka"), ct);
        var secondItem = await AddItemAsync(client, ct);
        await MarkPaidAsync(client, PaymentRow(await ReadPageAsync(client, "/payments", ct), "Zaliczka"), ct);
        var firstRow = PaymentRow(await ReadPageAsync(client, firstItem, ct), "Zaliczka");
        var secondRow = PaymentRow(await ReadPageAsync(client, secondItem, ct), "Zaliczka");
        var (action, fields) = ReadForm(firstRow);
        fields["paymentId"] = ReadForm(secondRow).Fields["paymentId"];
        if (enhanced)
        {
            client.DefaultRequestHeaders.Add("X-Household-Region", $"payment-{fields["paymentId"]}");
        }

        using var form = new FormUrlEncodedContent(fields);
        using var response = await client.PostAsync(action, form, ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        AssertStatus(PaymentRow(await ReadPageAsync(client, firstItem, ct), "Zaliczka"), paid: true);
        AssertStatus(PaymentRow(await ReadPageAsync(client, secondItem, ct), "Zaliczka"), paid: true);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UndoWithoutRequestTokenIsRejectedAndPaymentStaysPaid(bool enhanced)
    {
        var ct = TestContext.Current.CancellationToken;
        using var app = CreateHost(new ExtractedPayment("Zaliczka", new DateOnly(2026, 1, 14), null, 150, "PLN", null));
        using var client = app.CreateClient();
        var item = await AddItemAsync(client, ct);
        await MarkPaidAsync(client, PaymentRow(await ReadPageAsync(client, "/payments", ct), "Zaliczka"), ct);
        var (action, fields) = ReadForm(PaymentRow(await ReadPageAsync(client, item, ct), "Zaliczka"));
        fields.Remove("__RequestVerificationToken");
        if (enhanced)
        {
            client.DefaultRequestHeaders.Add("X-Household-Region", $"payment-{fields["paymentId"]}");
        }

        using var form = new FormUrlEncodedContent(fields);
        using var response = await client.PostAsync(action, form, ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        AssertStatus(PaymentRow(await ReadPageAsync(client, item, ct), "Zaliczka"), paid: true);
    }

    private IntakeHost CreateHost(params ExtractedPayment[] payments) => new(_postgres.ConnectionString, services =>
    {
        services.AddSingleton<TimeProvider>(new FixedClock());
        services.AddSingleton<IEventExtractor>(new InventedPayments(payments));
    });

    private static async Task<Payment[]> ReadStoredPaymentsAsync(IntakeHost app, Guid itemId, CancellationToken ct)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<HouseholdDbContext>();
        return await database.Payments.IgnoreQueryFilters().AsNoTracking().Where(payment => payment.SourceId == itemId)
            .OrderBy(payment => payment.Id).ToArrayAsync(ct);
    }

    private static async Task<string> AddItemAsync(HttpClient client, CancellationToken ct)
    {
        var home = await HomeClient.SubmitAsync(client, "Wymyślone opłaty na wycieczkę", null, ct);
        return Assert.Single(DetailLink().Matches(home)).Groups[1].Value;
    }

    private static async Task<string> ReadPageAsync(HttpClient client, string path, CancellationToken ct) =>
        WebUtility.HtmlDecode(await client.GetStringAsync(new Uri(path, UriKind.Relative), ct));

    private static string PaymentCard(string page) => Assert.Single(Card().Matches(page)).Value;

    private static string PaymentRow(string page, string title) =>
        Assert.Single(Row().Matches(PaymentCard(page)), row => row.Value.Contains($"<h3>{title}</h3>", StringComparison.Ordinal)).Value;

    private static void AssertStatus(string row, bool paid)
    {
        if (paid)
        {
            Assert.Contains("Zapłacono", row, StringComparison.Ordinal);
            Assert.DoesNotContain("Nie zapłacono", row, StringComparison.Ordinal);
            Assert.Single(FormAction().Matches(row));
            Assert.Matches("<button[^>]*type=\"submit\"[^>]*>.*?Cofnij", row);
        }
        else
        {
            Assert.Contains("Nie zapłacono", row, StringComparison.Ordinal);
            Assert.DoesNotContain("<button", row, StringComparison.Ordinal);
        }
    }

    private static async Task MarkPaidAsync(HttpClient client, string row, CancellationToken ct)
    {
        using var response = await PostRowAsync(client, row, ct);
        response.EnsureSuccessStatusCode();
    }

    private static async Task<HttpResponseMessage> PostRowAsync(HttpClient client, string row, CancellationToken ct)
    {
        var (action, fields) = ReadForm(row);
        using var form = new FormUrlEncodedContent(fields);
        return await client.PostAsync(action, form, ct);
    }

    private static (Uri Action, Dictionary<string, string> Fields) ReadForm(string row)
    {
        var action = Assert.Single(FormAction().Matches(row)).Groups[1].Value;
        var fields = HiddenField().Matches(row).ToDictionary(field => field.Groups[1].Value, field => field.Groups[2].Value);
        Assert.Contains("__RequestVerificationToken", fields.Keys);
        return (new Uri(action, UriKind.Relative), fields);
    }

    [GeneratedRegex("href=\"(/items/[0-9a-f-]{36})\">Zobacz odczytane dane")]
    private static partial Regex DetailLink();

    [GeneratedRegex("<section[^>]* aria-labelledby=\"payments-label\"[^>]*>.*?</section>", RegexOptions.Singleline)]
    private static partial Regex Card();

    [GeneratedRegex("<li\\b.*?</li>", RegexOptions.Singleline)]
    private static partial Regex Row();

    [GeneratedRegex("id=\"(payment-[0-9a-f-]{36})\"")]
    private static partial Regex PaymentAnchor();

    [GeneratedRegex("<form method=\"post\"[^>]* action=\"([^\"]+)\"")]
    private static partial Regex FormAction();

    [GeneratedRegex("<input[^>]* name=\"([^\"]+)\"[^>]* value=\"([^\"]*)\"")]
    private static partial Regex HiddenField();

    private sealed class FixedClock : TimeProvider
    {
        // 00:30 on 14 January in Warsaw.
        public override DateTimeOffset GetUtcNow() => new(2026, 1, 13, 23, 30, 0, TimeSpan.Zero);
    }

    private sealed class InventedPayments(ExtractedPayment[] payments) : IEventExtractor
    {
        public Task<ExtractionResult> ExtractAsync(byte[] bytes, string mediaType, DateOnly intakeDay, TypeCatalog catalog, CancellationToken cancellationToken) =>
            Task.FromResult(new ExtractionResult(SourceStatus.Succeeded,
                new ExtractedItem("Szkoła", null, "Wymyślona wycieczka", null, [], [], [], [], payments)));
    }
}
