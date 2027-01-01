using System.Net;
using System.Text.RegularExpressions;
using Household.Web.Data;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;
using static Household.Tests.OwnerPrivacyTests;

namespace Household.Tests;

/// <summary>Two signed-in accounts and the items one of them shares. "Aster" items belong to the sharer, "Birch" items to the other account.</summary>
public sealed class ItemSharingTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private const string December = "/?month=2026-12";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(null)]
    [InlineData("sharing")]
    public async Task SourceOwnerSharesAndUnsharesAnUnreadItemAndSeesEachConfirmationOnce(string? region)
    {
        using var home = await OpenAsync(householdOwnerShares: true);
        var file = await SaveAsync(home.Sharer, upload: (await PngAsync(), "unread.png"));
        AssertPanel(await home.Sharer.ReadAsync($"/items/{file}"), shared: false, confirmation: null);

        foreach (var (shared, confirmation) in new[] { (true, "Udostępniono"), (false, "Cofnięto udostępnienie") })
        {
            using var response = await ShareAsync(home.Sharer, file, shared, region);
            if (region is null)
            {
                Assert.Equal($"/items/{file}#sharing", response.Headers.Location?.OriginalString);
                AssertPanel(await home.Sharer.ReadAsync($"/items/{file}"), shared, confirmation);
            }
            else
            {
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                var updated = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync(Ct));
                AssertPanel(updated, shared, confirmation);
                Assert.DoesNotContain("item-title", updated, StringComparison.Ordinal);
            }
            AssertPanel(await home.Sharer.ReadAsync($"/items/{file}"), shared, confirmation: null);
        }
    }

    [Fact]
    public async Task SharingNeedsAnAntiforgeryTokenAndARequestedState()
    {
        using var home = await OpenAsync(householdOwnerShares: true);
        var note = await SaveAsync(home.Sharer, "Aster typed");

        using var withoutToken = await home.Sharer.PostAsync($"/items/{note}?handler=Share", new() { ["shared"] = "true" });
        using var withoutState = await PostAsync(home.Sharer, $"/items/{note}?handler=Share");

        Assert.Equal(HttpStatusCode.BadRequest, withoutToken.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, withoutState.StatusCode);
        AssertPanel(await home.Sharer.ReadAsync($"/items/{note}"), shared: false, confirmation: null);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SharedFileAndNoteAppearForTheOtherAccountWhileOtherItemsStayPrivate(bool householdOwnerShares)
    {
        using var home = await OpenAsync(householdOwnerShares);
        var bytes = await PngAsync();
        var note = await SaveAsync(home.Sharer, "Aster untyped");
        var file = await SaveAsync(home.Sharer, upload: (bytes, "shared.png"));
        var privateNote = await SaveAsync(home.Sharer, "Aster typed");
        var privateFile = await SaveAsync(home.Sharer, upload: (bytes, "private.png"));
        var own = await SaveAsync(home.Other, "Birch typed");
        await SetSharedAsync(home.Sharer, note, true);
        await SetSharedAsync(home.Sharer, file, true);

        var list = await home.Other.ReadAsync("/items");
        Assert.Equal(new[] { note, file, own }.Order(), ListedItems(list).Order());
        Assert.Contains("<option value=\"Podróże\"", OwnerPrivacyTests.ListFilter(list), StringComparison.Ordinal);
        Assert.DoesNotContain("<option value=\"Zdrowie\"", OwnerPrivacyTests.ListFilter(list), StringComparison.Ordinal);
        Assert.Equal([note], ListedItems(await home.Other.ReadAsync("/items?q=Aster")));
        Assert.Empty(ListedItems(await home.Other.ReadAsync("/items?type=Zdrowie")));

        var otherHome = await home.Other.ReadAsync(December);
        Assert.Contains("Aster untyped", Section(otherHome, "month-label"), StringComparison.Ordinal);
        // A shared item waits for a type in both accounts.
        Assert.Contains("Aster untyped", Section(list, "untyped-label"), StringComparison.Ordinal);
        foreach (var page in new[] { otherHome, list, await home.Sharer.ReadAsync("/") })
        {
            Assert.Contains(", bez typu: 1<", page, StringComparison.Ordinal);
        }
        var payments = await home.Other.ReadAsync("/payments");
        Assert.Contains("Aster untyped payment", payments, StringComparison.Ordinal);
        Assert.Contains("Birch typed payment", payments, StringComparison.Ordinal);
        Assert.DoesNotContain("Aster typed payment", payments, StringComparison.Ordinal);
        Assert.Contains("Birch typed", otherHome, StringComparison.Ordinal);
        Assert.DoesNotContain("Aster typed", otherHome, StringComparison.Ordinal);

        Assert.Contains("Aster untyped", await home.Other.ReadAsync($"/items/{note}"), StringComparison.Ordinal);
        Assert.Contains("Aster untyped", await home.Other.ReadAsync($"/notes/{note}"), StringComparison.Ordinal);
        Assert.Equal("Aster untyped", await home.Other.ReadAsync($"/sources/{note}"));
        await home.Other.ReadAsync($"/items/{file}");
        using var original = await home.Other.GetAsync($"/sources/{file}");
        Assert.Equal("image/png", original.Content.Headers.ContentType?.MediaType);
        Assert.Equal(bytes, await original.Content.ReadAsByteArrayAsync(Ct));
        foreach (var path in new[] { $"/items/{privateNote}", $"/notes/{privateNote}", $"/sources/{privateNote}", $"/items/{privateFile}", $"/sources/{privateFile}" })
        {
            await AssertNotFoundAsync(home.Other, path);
        }

        await SetSharedAsync(home.Sharer, privateNote, true);
        Assert.Contains("<option value=\"Zdrowie\"", OwnerPrivacyTests.ListFilter(await home.Other.ReadAsync("/items")), StringComparison.Ordinal);
        Assert.Equal([privateNote], ListedItems(await home.Other.ReadAsync("/items?type=Zdrowie")));
    }

    [Fact]
    public async Task OtherAccountCorrectsASharedItemAndBothSeeItWhileTheOriginalStays()
    {
        using var home = await OpenAsync(householdOwnerShares: true);
        var note = await SaveAsync(home.Sharer, "Aster typed");
        await SetSharedAsync(home.Sharer, note, true);
        var editPath = $"/items/{note}/edit";

        using var refused = await home.Other.SendAsync(HomeClient.CorrectionRequest(editPath, await home.Other.ReadAsync(editPath),
            new() { ["type"] = "Nieznany typ", ["title"] = "Aster refused" }));
        Assert.Equal(HttpStatusCode.OK, refused.StatusCode);
        Assert.Contains("Nie zapisano poprawek", WebUtility.HtmlDecode(await refused.Content.ReadAsStringAsync(Ct)), StringComparison.Ordinal);
        var unchanged = await home.Sharer.ReadAsync($"/items/{note}");
        Assert.Contains("<span class=\"vh\">Typ: </span>Zdrowie", unchanged, StringComparison.Ordinal);
        Assert.DoesNotContain("Aster refused", unchanged, StringComparison.Ordinal);

        using var saved = await home.Other.SendAsync(HomeClient.CorrectionRequest(editPath, await home.Other.ReadAsync(editPath), new()
        {
            ["type"] = "Umowy",
            ["title"] = "Aster corrected",
            ["event-1-date"] = "30.12.2026",
            ["payment-1-amount"] = "31,50",
        }));
        Assert.Equal($"/items/{note}", saved.Headers.Location?.OriginalString);
        foreach (var reader in new[] { home.Sharer, home.Other })
        {
            var detail = await reader.ReadAsync($"/items/{note}");
            foreach (var value in new[] { "<span class=\"vh\">Typ: </span>Umowy", "Aster corrected", "datetime=\"2026-12-30\"", "31,50\u00a0zł" })
            {
                Assert.Contains(value, detail, StringComparison.Ordinal);
            }
            Assert.Contains("datetime=\"2026-12-30\"", Section(await reader.ReadAsync(December), "month-label"), StringComparison.Ordinal);
            Assert.Equal("Aster typed", await reader.ReadAsync($"/sources/{note}"));
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("types")]
    public async Task OtherAccountPicksOnlyExistingTypesForASharedItem(string? region)
    {
        using var home = await OpenAsync(householdOwnerShares: true);
        var note = await SaveAsync(home.Sharer, "Aster untyped");
        await SetSharedAsync(home.Sharer, note, true);

        using var refused = await PickAsync(home.Other, note, "Nieznany typ", region);
        Assert.Contains("Tego typu nie ma na liście.", WebUtility.HtmlDecode(await refused.Content.ReadAsStringAsync(Ct)), StringComparison.Ordinal);
        Assert.Contains("Bez typu", await home.Sharer.ReadAsync($"/items/{note}"), StringComparison.Ordinal);

        using var picked = await PickAsync(home.Other, note, "Podróże", region);
        Assert.Equal(region is null ? HttpStatusCode.Redirect : HttpStatusCode.OK, picked.StatusCode);
        foreach (var reader in new[] { home.Sharer, home.Other })
        {
            Assert.Contains("<span class=\"vh\">Typ: </span>Podróże", await reader.ReadAsync($"/items/{note}"), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task OnlyTheHouseholdOwnerAddsTypesEvenFromSharedItemsWithAValidSuggestion()
    {
        using var home = await OpenAsync(householdOwnerShares: true);
        var shared = await SaveAsync(home.Sharer, "catalog owner workshop");
        var own = await SaveAsync(home.Other, "catalog other workshop");
        await SetSharedAsync(home.Sharer, shared, true);

        foreach (var id in new[] { shared, own })
        {
            foreach (var handler in new[] { "Accept", "Approve" })
            {
                using var refused = await PostAsync(home.Other, $"/items?handler={handler}&id={id}", "types",
                    new() { ["name"] = "Invented direct type", ["description"] = "Invented direct description." });
                Assert.Contains("Nie dodano typu. Wybierz jeden z listy.", WebUtility.HtmlDecode(await refused.Content.ReadAsStringAsync(Ct)), StringComparison.Ordinal);
            }
            Assert.Contains("Bez typu", await home.Other.ReadAsync($"/items/{id}"), StringComparison.Ordinal);
        }
        var catalog = await home.Sharer.ReadAsync($"/items/{shared}/edit");
        Assert.Contains("value=\"Umowy\"", catalog, StringComparison.Ordinal);
        foreach (var name in new[] { "Owner workshop type", "Other workshop type", "Invented direct type" })
        {
            Assert.DoesNotContain($"value=\"{name}\"", catalog, StringComparison.Ordinal);
        }

        // The same suggestion is valid: only the role was missing.
        using var accepted = await PostAsync(home.Sharer, $"/items?handler=Accept&id={shared}");
        Assert.Equal(HttpStatusCode.Redirect, accepted.StatusCode);
        Assert.Contains("Owner workshop type", await home.Other.ReadAsync($"/items/{shared}"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task OtherAccountMarksASharedPaymentPaidAndUndoesItFromPaymentsOrDetails()
    {
        using var home = await OpenAsync(householdOwnerShares: true);
        var item = await SaveAsync(home.Sharer, "Aster typed");
        var neighbor = await SaveAsync(home.Sharer, "Aster untyped");
        await SetSharedAsync(home.Sharer, item, true);
        await SetSharedAsync(home.Sharer, neighbor, true);
        var payment = PaymentId(await home.Other.ReadAsync("/payments"), "Aster typed payment");
        var neighborPayment = PaymentId(await home.Other.ReadAsync("/payments"), "Aster untyped payment");

        foreach (var undoOnPayments in new[] { true, false })
        {
            using var paid = await ChangePaymentAsync(home.Other, "Paid", payment, "payments");
            var card = WebUtility.HtmlDecode(await paid.Content.ReadAsStringAsync(Ct));
            Assert.Contains("Oznaczono jako zapłacone", card, StringComparison.Ordinal);
            await AssertPaidAsync(item, true);
            await AssertPaidAsync(neighbor, false);

            using var undone = undoOnPayments
                ? await ChangePaymentAsync(home.Other, "UndoPaid", payment)
                : await UndoOnDetailsAsync(home.Other, item, payment);
            Assert.Equal(undoOnPayments ? "/payments" : $"/items/{item}#payment-{payment}", undone.Headers.Location?.OriginalString);
            await AssertPaidAsync(item, false);
            await AssertPaidAsync(neighbor, false);
        }

        using var neighborPaid = await ChangePaymentAsync(home.Other, "Paid", neighborPayment, "payments");
        using var mismatched = await UndoOnDetailsAsync(home.Other, item, neighborPayment);
        Assert.Equal(HttpStatusCode.NotFound, mismatched.StatusCode);
        await AssertPaidAsync(neighbor, true);

        async Task AssertPaidAsync(Guid id, bool expected)
        {
            foreach (var reader in new[] { home.Sharer, home.Other })
            {
                Assert.Equal(expected, IsPaid(await reader.ReadAsync($"/items/{id}")));
            }
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OnlyTheSourceOwnerCanChangeSharingOrDelete(bool householdOwnerShares)
    {
        using var home = await OpenAsync(householdOwnerShares);
        var note = await SaveAsync(home.Sharer, "Aster typed");
        var file = await SaveAsync(home.Sharer, upload: (await PngAsync(), "shared.png"));
        foreach (var id in new[] { note, file })
        {
            await SetSharedAsync(home.Sharer, id, true);
            var detail = await home.Other.ReadAsync($"/items/{id}");
            Assert.Contains("Popraw dane", detail, StringComparison.Ordinal);
            foreach (var control in new[] { "id=\"sharing\"", "handler=Share", "<span>Udostępnij</span>", "Przestań udostępniać", "/delete", "Usuń" })
            {
                Assert.DoesNotContain(control, detail, StringComparison.Ordinal);
            }

            var before = Normalize(await home.Sharer.ReadAsync($"/items/{id}"), null);
            await AssertMissingEquivalentAsync(target => home.Other.GetAsync($"/items/{target}/delete"), id, Guid.NewGuid());
            await AssertMissingEquivalentAsync(target => PostAsync(home.Other, $"/items/{target}/delete"), id, Guid.NewGuid());
            foreach (var region in new[] { null, "sharing" })
            {
                foreach (var shared in new[] { false, true })
                {
                    using var denied = await ShareAsync(home.Other, id, shared, region);
                    Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
                }
            }
            Assert.Equal(before, Normalize(await home.Sharer.ReadAsync($"/items/{id}"), null));
            await home.Other.ReadAsync($"/sources/{id}");
        }

        await SetSharedAsync(home.Sharer, file, false);
        foreach (var id in new[] { note, file })
        {
            Assert.Contains("Tego nie można cofnąć.", await home.Sharer.ReadAsync($"/items/{id}/delete"), StringComparison.Ordinal);
            using var deleted = await PostAsync(home.Sharer, $"/items/{id}/delete");
            Assert.Equal("/items", deleted.Headers.Location?.OriginalString);
            await AssertNotFoundAsync(home.Sharer, $"/items/{id}");
            await AssertNotFoundAsync(home.Other, $"/items/{id}");
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UnsharingRemovesTheItemFromTheOtherAccountAndKeepsItsContents(bool householdOwnerShares)
    {
        using var home = await OpenAsync(householdOwnerShares);
        var bytes = await PngAsync();
        // The untyped note waits for a type and gets a paid payment; the typed one keeps an unpaid payment.
        var untyped = await SaveAsync(home.Sharer, "Aster untyped");
        var typed = await SaveAsync(home.Sharer, "Aster typed");
        var file = await SaveAsync(home.Sharer, upload: (bytes, "shared.png"));
        Guid[] all = [untyped, typed, file];
        var emptyHome = Normalize(await home.Other.ReadAsync(December), null);
        foreach (var id in all)
        {
            await SetSharedAsync(home.Sharer, id, true);
        }
        var payments = await home.Other.ReadAsync("/payments");
        var paidPayment = PaymentId(payments, "Aster untyped payment");
        var unpaidPayment = PaymentId(payments, "Aster typed payment");
        var edit = await home.Other.ReadAsync($"/items/{untyped}/edit");
        // The confirmation of this native mark still waits for the redirect when the item becomes private.
        using var paid = await ChangePaymentAsync(home.Other, "Paid", paidPayment);
        Assert.Equal("/payments", paid.Headers.Location?.OriginalString);
        Assert.NotNull(home.Other.PaymentConfirmationCookie);
        var before = await ContentsAsync();

        foreach (var id in all)
        {
            await SetSharedAsync(home.Sharer, id, false);
        }

        Assert.Equal(emptyHome, Normalize(await home.Other.ReadAsync(December), null));
        Assert.Contains("Nic jeszcze nie zapisano", await home.Other.ReadAsync("/items"), StringComparison.Ordinal);
        Assert.Empty(ListedItems(await home.Other.ReadAsync("/items?q=Aster")));
        var missing = Guid.NewGuid();
        var emptyPayments = await home.Other.ReadAsync("/payments");
        Assert.DoesNotContain("Aster", emptyPayments, StringComparison.Ordinal);
        Assert.DoesNotContain("Oznaczono jako zapłacone", WebUtility.HtmlDecode(emptyPayments), StringComparison.Ordinal);
        foreach (var (path, region) in new[] { (December, "month"), ("/items", "types") })
        {
            using var response = await GetAsync(home.Other, path, region);
            Assert.DoesNotContain("Aster", await response.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        }
        foreach (var id in all)
        {
            foreach (var path in new[] { "/items/{0}", "/items/{0}/edit", "/items/{0}/delete", "/notes/{0}", "/sources/{0}" })
            {
                await AssertMissingEquivalentAsync(target => home.Other.GetAsync(For(path, target)), id, missing);
            }
            foreach (var query in new[] { "/add?submitted={0}", "/?submitted={0}", "/items?submitted={0}", "/items?assigned={0}" })
            {
                foreach (var region in new[] { null, "page", "intake-feedback", "month", "types" })
                {
                    await AssertMissingEquivalentAsync(target => GetAsync(home.Other, For(query, target), region), id, missing, normalizeId: false);
                }
            }
        }

        await AssertMissingEquivalentAsync(target => home.Other.SendAsync(HomeClient.CorrectionRequest($"/items/{target}/edit", edit,
            new() { ["title"] = "Aster stale correction" })), untyped, missing);
        foreach (var region in new[] { null, "types" })
        {
            await AssertMissingEquivalentAsync(target => PickAsync(home.Other, target, "Podróże", region), untyped, missing);
        }
        foreach (var region in new[] { null, "payments" })
        {
            await AssertMissingEquivalentAsync(target => ChangePaymentAsync(home.Other, "Paid", target, region), unpaidPayment, missing);
            await AssertMissingEquivalentAsync(target => ChangePaymentAsync(home.Other, "UndoPaid", target, region), paidPayment, missing);
        }
        using var staleUndo = await UndoOnDetailsAsync(home.Other, untyped, paidPayment);
        Assert.Equal(HttpStatusCode.NotFound, staleUndo.StatusCode);
        Assert.Equal(emptyHome, Normalize(await home.Other.ReadAsync(December), null));

        Assert.Equal(before, await ContentsAsync());
        Assert.True(IsPaid(await home.Sharer.ReadAsync($"/items/{untyped}")));
        Assert.False(IsPaid(await home.Sharer.ReadAsync($"/items/{typed}")));

        // Everything the sharer can read about the items, without the panel and the label that show who sees them.
        async Task<string[]> ContentsAsync()
        {
            var contents = new List<string> { Regex.Replace(Normalize(await home.Sharer.ReadAsync(December), null), "<p class=\"whose\">.*?</p>", "", RegexOptions.Singleline, TimeSpan.FromSeconds(1)), Normalize(await home.Sharer.ReadAsync("/items"), null) };
            foreach (var id in all)
            {
                var detail = await home.Sharer.ReadAsync($"/items/{id}");
                contents.Add(Normalize(detail.Replace(Panel(detail), "", StringComparison.Ordinal), null));
                using var original = await home.Sharer.GetAsync($"/sources/{id}");
                contents.Add(Convert.ToBase64String(await original.Content.ReadAsByteArrayAsync(Ct)));
            }
            return [.. contents];
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NewFilesAndNotesStartPrivate(bool householdOwnerSaves)
    {
        using var home = await OpenAsync(householdOwnerSaves);
        var note = await SaveAsync(home.Sharer, "Aster typed");
        var file = await SaveAsync(home.Sharer, upload: (await PngAsync(), "new.png"));

        Assert.Empty(ListedItems(await home.Other.ReadAsync("/items?q=Aster")));
        foreach (var id in new[] { note, file })
        {
            AssertPanel(await home.Sharer.ReadAsync($"/items/{id}"), shared: false, confirmation: null);
            await AssertNotFoundAsync(home.Other, $"/items/{id}");
            await AssertNotFoundAsync(home.Other, $"/sources/{id}");
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EachEventSaysWhoseItIsForTheSignedInAccount(bool householdOwnerShares)
    {
        using var home = await OpenWithEveryCategoryAsync(householdOwnerShares);

        Assert.Equal([("Aster typed event", Private), ("Aster untyped event", SharedByYou), ("Birch untyped event", SharedByOther)],
            Listed(await home.Sharer.ReadAsync("/")));
        Assert.Equal([("Aster untyped event", SharedByOther), ("Birch typed event", Private), ("Birch untyped event", SharedByYou)],
            Listed(await home.Other.ReadAsync("/")));
    }

    [Fact]
    public async Task SharedItemFromBeforeAccountsBelongsToTheHouseholdOwner()
    {
        using var home = await OpenAsync(householdOwnerShares: true);
        await SeedAsync(home.App, ("Legacy event", new(2026, 12, 28), new StoredSource().OwnerKey, true));

        Assert.Equal([("Legacy event", SharedByYou)], Listed(await home.Sharer.ReadAsync("/")));
        Assert.Equal([("Legacy event", SharedByOther)], Listed(await home.Other.ReadAsync("/")));
    }

    [Fact]
    public async Task SharedEventsHideFromTheListAndTheMonthAndComeBackInTheSameView()
    {
        using var home = await OpenWithEveryCategoryAsync(householdOwnerShares: true);
        await SeedAsync(home.App, ("Shared alone", new(2026, 12, 30), $"google:{SecondSubject}", true));
        const string view = "/?month=2026-12&day=2026-12-28";
        var all = await home.Sharer.ReadAsync(view);
        Assert.Equal(4, Listed(all).Length);
        Assert.Contains("aria-label=\"30 grudnia, pokaż wydarzenia\"", Calendar(all), StringComparison.Ordinal);

        var hide = Toggle(all, "Ukryj udostępnione");
        Assert.Equal("/?month=2026-12&day=2026-12-28&shared=hidden#month", hide);
        var hidden = await home.Sharer.ReadAsync(hide);
        Assert.Equal([("Aster typed event", Private)], Listed(hidden));
        Assert.Contains("aria-label=\"30 grudnia\"", Calendar(hidden), StringComparison.Ordinal);
        Assert.Contains("aria-label=\"28 grudnia, wybrany, pokaż wydarzenia\"", Calendar(hidden), StringComparison.Ordinal);
        Assert.Single(Regex.Matches(Calendar(hidden), "class=\"has-events", RegexOptions.None, TimeSpan.FromSeconds(1)));
        Assert.Contains("data-month=\"2026-12\"", Calendar(hidden), StringComparison.Ordinal);

        var show = Toggle(hidden, "Pokaż udostępnione");
        Assert.Equal(view + "#month", show);
        Assert.Equal(Calendar(all), Calendar(await home.Sharer.ReadAsync(show)));
        Assert.Equal(Calendar(all), Calendar(await home.Sharer.ReadAsync(view + "&shared=abc")));
    }

    [Fact]
    public async Task OnlySharedEventsLeftAreNotReportedAsNoEvents()
    {
        using var home = await OpenAsync(householdOwnerShares: true);
        await SeedAsync(home.App, ("Shared alone", new(2026, 12, 30), $"google:{OwnerSubject}", true));

        var hidden = await home.Sharer.ReadAsync("/?shared=hidden");
        Assert.Empty(Listed(hidden));
        Assert.Contains("<p class=\"none\">Od wybranego dnia nie ma prywatnych wydarzeń.</p>", Calendar(hidden), StringComparison.Ordinal);
        Toggle(hidden, "Pokaż udostępnione");

        var later = Calendar(await home.Sharer.ReadAsync("/?day=2026-12-31&shared=hidden"));
        Assert.Contains("<p class=\"none\">Od wybranego dnia nie ma wydarzeń.</p>", later, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SharedRangeAndItsDaysHideAndComeBackWhileAnotherAccountsPrivateRangeNeverAppears()
    {
        using var home = await OpenAsync(householdOwnerShares: true);
        await SeedRangeAsync(home.App, "Own private range", new(2026, 12, 27), new(2026, 12, 29), $"google:{OwnerSubject}", isShared: false);
        await SeedRangeAsync(home.App, "Shared range", new(2026, 12, 29), new(2027, 1, 2), $"google:{SecondSubject}", isShared: true);
        await SeedRangeAsync(home.App, "Foreign private range", new(2026, 12, 24), new(2027, 1, 5), $"google:{SecondSubject}", isShared: false);
        var all = await home.Sharer.ReadAsync("/?month=2026-12&day=2026-12-28");
        Assert.Equal([("Own private range", Private), ("Shared range", SharedByOther)], Listed(all));
        Assert.Equal([27, 28, 29, 30, 31], MarkedDays(all));

        var hidden = await home.Sharer.ReadAsync(Toggle(all, "Ukryj udostępnione"));
        Assert.Equal([("Own private range", Private)], Listed(hidden));
        Assert.Equal([27, 28, 29], MarkedDays(hidden));
        Assert.Contains("28 grudnia, wybrany, pokaż wydarzenia", Calendar(hidden), StringComparison.Ordinal);
        Assert.Equal(Calendar(all), Calendar(await home.Sharer.ReadAsync(Toggle(hidden, "Pokaż udostępnione"))));

        var lastDay = await home.Sharer.ReadAsync("/?day=2027-01-02&shared=hidden");
        Assert.Empty(Listed(lastDay));
        Assert.Contains("<p class=\"none\">Od wybranego dnia nie ma prywatnych wydarzeń.</p>", Calendar(lastDay), StringComparison.Ordinal);
        Assert.Equal([("Shared range", SharedByOther)], Listed(await home.Sharer.ReadAsync(Toggle(lastDay, "Pokaż udostępnione"))));
        var dayAfter = Calendar(await home.Sharer.ReadAsync("/?day=2027-01-03&shared=hidden"));
        Assert.Contains("<p class=\"none\">Od wybranego dnia nie ma wydarzeń.</p>", dayAfter, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SharedEventsStayHiddenAcrossCalendarLinksAndANewPrivateEvent()
    {
        using var home = await OpenAsync(householdOwnerShares: true);
        var shared = await SaveAsync(home.Sharer, "Aster untyped");
        await SetSharedAsync(home.Sharer, shared, true);
        await SeedAsync(home.App, [.. Enumerable.Range(1, 11).Select(day => ($"Private {day:00}", new DateOnly(2027, 1, day), $"google:{OwnerSubject}", false))]);
        const string view = "/?month=2026-12&day=2026-12-28&shared=hidden";
        var hidden = await home.Sharer.ReadAsync(view);
        Assert.Equal(10, Listed(hidden).Length);

        var links = Regex.Matches(Calendar(hidden), "<a [^>]*href=\"(/[?][^\"]*)\"[^>]*data-region=\"month\"[^>]*>", RegexOptions.None, TimeSpan.FromSeconds(1))
            .Where(link => !link.Value.Contains("shared-toggle", StringComparison.Ordinal)).Select(link => link.Groups[1].Value).ToArray();
        // "Dziś", both arrows, 31 days and "Pokaż więcej".
        Assert.Equal(35, links.Length);
        Assert.All(links, link => Assert.Contains("&shared=hidden", link, StringComparison.Ordinal));
        var more = await home.Sharer.ReadAsync(Assert.Single(links, link => link.Contains("shown=20", StringComparison.Ordinal)));
        Assert.Equal(11, Listed(more).Length);
        Toggle(more, "Pokaż udostępnione");

        var added = await SaveAsync(home.Sharer, "Aster typed");
        using var region = await GetAsync(home.Sharer, $"{view}&submitted={added}", "month");
        var refreshed = WebUtility.HtmlDecode(await region.Content.ReadAsStringAsync(Ct));
        Assert.Equal(("Aster typed event", Private), Listed(refreshed)[0]);
        Assert.DoesNotContain("Aster untyped event", Calendar(refreshed), StringComparison.Ordinal);
        Assert.Contains($"&submitted={added}", Toggle(refreshed, "Pokaż udostępnione"), StringComparison.Ordinal);
    }

    private const string Private = "Prywatne";
    private const string SharedByYou = "Udostępnione przez Ciebie";
    private const string SharedByOther = "Udostępnione przez drugą osobę";

    /// <summary>Each account has one private and one shared event, all on 28 December.</summary>
    private async Task<TwoAccounts> OpenWithEveryCategoryAsync(bool householdOwnerShares)
    {
        var home = await OpenAsync(householdOwnerShares);
        await SaveAsync(home.Sharer, "Aster typed");
        await SetSharedAsync(home.Sharer, await SaveAsync(home.Sharer, "Aster untyped"), true);
        await SaveAsync(home.Other, "Birch typed");
        await SetSharedAsync(home.Other, await SaveAsync(home.Other, "Birch untyped"), true);
        return home;
    }

    private static async Task SeedAsync(IntakeHost app, params (string Title, DateOnly Date, string OwnerKey, bool IsShared)[] events)
    {
        using var scope = app.Services.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<HouseholdDbContext>();
        foreach (var (title, date, ownerKey, isShared) in events)
        {
            var source = new StoredSource { Id = Guid.NewGuid(), Note = title, IntakeAt = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero), OwnerKey = ownerKey, IsShared = isShared };
            store.Sources.Add(source);
            store.Events.Add(new CalendarEvent(Guid.NewGuid(), source.Id, title, date, null, null));
        }
        await store.SaveChangesAsync(Ct);
    }

    private static async Task SeedRangeAsync(IntakeHost app, string title, DateOnly first, DateOnly last, string ownerKey, bool isShared)
    {
        using var scope = app.Services.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<HouseholdDbContext>();
        var source = new StoredSource { Id = Guid.NewGuid(), Note = title, IntakeAt = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero), OwnerKey = ownerKey, IsShared = isShared };
        store.Sources.Add(source);
        store.Events.Add(new CalendarEvent(Guid.NewGuid(), source.Id, title, first, null, null) { EndDate = last });
        await store.SaveChangesAsync(Ct);
    }

    private static int[] MarkedDays(string home) => [.. Regex.Matches(Calendar(home), "aria-label=\"([0-9]+) [^\"]*, pokaż wydarzenia\"", RegexOptions.None, TimeSpan.FromSeconds(1))
        .Select(day => int.Parse(day.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture))];

    private static string Calendar(string home) => Section(WebUtility.HtmlDecode(home), "month-label");

    /// <summary>The title and the ownership labels of every listed event, by title: events of one day follow their time of intake.</summary>
    private static (string Title, string Labels)[] Listed(string home) => [.. Regex.Matches(Calendar(home), "<li class=\"row.*?</li>", RegexOptions.Singleline, TimeSpan.FromSeconds(1))
        .Select(row => (Regex.Match(row.Value, "<h3>(.*?)</h3>", RegexOptions.None, TimeSpan.FromSeconds(1)).Groups[1].Value,
            string.Join('|', Regex.Matches(row.Value, "<p class=\"whose\">.*?</svg>(.*?)</p>", RegexOptions.Singleline, TimeSpan.FromSeconds(1)).Select(label => label.Groups[1].Value.Trim()))))
        .OrderBy(row => row.Item1, StringComparer.Ordinal)];

    private static string Toggle(string home, string text)
    {
        var control = Assert.Single(Regex.Matches(Calendar(home), "<a class=\"shared-toggle\" href=\"([^\"]+)\"[^>]*><span>(.*?)</span></a>", RegexOptions.None, TimeSpan.FromSeconds(1)));
        Assert.Equal(text, control.Groups[2].Value);
        return control.Groups[1].Value;
    }

    private sealed record TwoAccounts(IntakeHost App, AuthTests.Browser Sharer, AuthTests.Browser Other) : IDisposable
    {
        public void Dispose()
        {
            Sharer.Dispose();
            Other.Dispose();
            App.Dispose();
        }
    }

    private async Task<TwoAccounts> OpenAsync(bool householdOwnerShares)
    {
        var google = new AuthTests.FakeGoogle();
        var app = CreateHost(new NpgsqlConnectionStringBuilder(postgres.ConnectionString) { Database = $"sharing_{Guid.NewGuid():N}" }.ConnectionString, google);
        var owner = new AuthTests.Browser(app);
        var second = new AuthTests.Browser(app);
        await SignInAsync(google, owner, OwnerSubject, IntakeHost.AllowedEmail);
        await SignInAsync(google, second, SecondSubject, SecondEmail);
        return householdOwnerShares ? new(app, owner, second) : new(app, second, owner);
    }

    private static Task<byte[]> PngAsync() => File.ReadAllBytesAsync(HomeClient.FixturePath("image.png"), Ct);

    private static string For(string path, Guid id) => path.Replace("{0}", id.ToString(), StringComparison.Ordinal);

    private static Task<HttpResponseMessage> ShareAsync(AuthTests.Browser browser, Guid id, bool shared, string? region = null) =>
        PostAsync(browser, $"/items/{id}?handler=Share", region, new() { ["shared"] = shared ? "true" : "false" });

    private static async Task SetSharedAsync(AuthTests.Browser browser, Guid id, bool shared)
    {
        using var response = await ShareAsync(browser, id, shared, "sharing");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static Task<HttpResponseMessage> PickAsync(AuthTests.Browser browser, Guid id, string type, string? region) =>
        PostAsync(browser, $"/items?handler=Pick&id={id}", region, new() { ["chosenType"] = type });

    private static Task<HttpResponseMessage> UndoOnDetailsAsync(AuthTests.Browser browser, Guid id, Guid payment) =>
        PostAsync(browser, $"/items/{id}?handler=UndoPaid", fields: new() { ["paymentId"] = payment.ToString() });

    private static async Task AssertNotFoundAsync(AuthTests.Browser browser, string path)
    {
        using var response = await browser.GetAsync(path);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    private static bool IsPaid(string detail)
    {
        var card = Section(detail, "payments-label");
        var isPaid = card.Contains("class=\"payment-paid\"", StringComparison.Ordinal);
        Assert.NotEqual(isPaid, card.Contains("class=\"not-paid\"", StringComparison.Ordinal));
        return isPaid;
    }

    private static Guid[] ListedItems(string list) => [.. Regex.Matches(list, "<h3><a href=\"/items/([0-9a-f-]{36})\"", RegexOptions.None, TimeSpan.FromSeconds(1))
        .Select(match => Guid.Parse(match.Groups[1].Value))];

    private static string Section(string html, string label) => Assert.Single(Regex.Matches(html,
        $"<section[^>]*aria-labelledby=\"{label}\"[^>]*>.*?</section>", RegexOptions.Singleline, TimeSpan.FromSeconds(1))).Value;

    private static string Panel(string html) => Section(html, "sharing-title");

    private static void AssertPanel(string html, bool shared, string? confirmation)
    {
        var panel = Panel(html);
        Assert.Contains(shared ? "Widzi to też druga osoba" : "Widzisz to tylko Ty", panel, StringComparison.Ordinal);
        Assert.Contains(shared ? "<span>Przestań udostępniać</span>" : "<span>Udostępnij</span>", panel, StringComparison.Ordinal);
        if (confirmation is null)
        {
            Assert.DoesNotContain("shared-now", panel, StringComparison.Ordinal);
        }
        else
        {
            Assert.Matches($"<p class=\"shared-now\">.*</svg>{confirmation}</p>", panel);
        }
    }
}
