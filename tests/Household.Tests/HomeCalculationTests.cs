using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Household.Web.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Household.Tests;

[Trait("Category", "Integration")]
public sealed class HomeCalculationTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly DateOnly Today = new(2027, 1, 18);

    [Fact]
    public async Task CountsLiteralTitleMatchesIncludingTheLastDayAndLinksTheItemOnce()
    {
        var google = new AuthTests.FakeGoogle();
        var router = new AskTransport
        {
            Classify = _ => AskTransport.RawCompletion("""
                {"operation":"count_events","from":"2027-01-18","through":"2027-01-31","title":"Ferii","status":null}
                """, 0.003m),
        };
        await using var app = Host(google, router);
        using var owner = new AuthTests.Browser(app);
        await SignInAsync(google, owner);
        var holiday = await OwnerPrivacyTests.SaveAsync(owner, "Plan ferii");
        var other = await OwnerPrivacyTests.SaveAsync(owner, "Inne zajęcia");
        var earlier = await OwnerPrivacyTests.SaveAsync(owner, "Wcześniejszy plan");
        await SeedAsync(app,
            [new(Guid.NewGuid(), holiday, "Początek ferii", Today.AddDays(-2), new(16, 0), null) { EndDate = Today },
             new(Guid.NewGuid(), holiday, "Koniec ferii", new(2027, 1, 31), null, null),
             new(Guid.NewGuid(), holiday, "Wyjazd podczas ferii", null, null, null),
             new(Guid.NewGuid(), other, "Warsztaty", Today, null, null),
             new(Guid.NewGuid(), earlier, "Obchody ferii", Today.AddDays(-1), null, null)], []);

        var html = await HomeAskTests.AskAsync(owner, "Ile wydarzeń mamy w ferie od 18 do 31 stycznia? Z tytułem zawierającym ferii.");

        Assert.Contains(">2 wydarzenia</p>", html, StringComparison.Ordinal);
        Assert.Contains("18–31 stycznia 2027", html, StringComparison.Ordinal);
        Assert.Contains("„Ferii”", html, StringComparison.Ordinal);
        Assert.Equal([holiday], Links(html));
        Assert.Contains("Początek ferii", html, StringComparison.Ordinal);
        Assert.Contains("Koniec ferii", html, StringComparison.Ordinal);
        Assert.DoesNotContain("Wyjazd podczas ferii", html, StringComparison.Ordinal);
        var data = AskTransport.Data(Assert.Single(router.Requests));
        Assert.Equal("2027-01-18", data.GetProperty("today").GetString());
        Assert.Collection(data.EnumerateObject(), field => Assert.Equal("question", field.Name), field => Assert.Equal("today", field.Name));
        Assert.Equal(0.003m, Assert.Single(await HomeAskTests.ClaimsAsync(app)).ReportedCost);
    }

    [Fact]
    public async Task DateAnswerShowsTheSavedRangeAndStartTimeAndListsAllMatchesWhenThereAreSeveral()
    {
        var google = new AuthTests.FakeGoogle();
        var router = new AskTransport { Classify = data => Intent("event_dates", title: Question(data).Contains("obóz", StringComparison.Ordinal) ? "obóz" : "zajęcia") };
        await using var app = Host(google, router);
        using var owner = new AuthTests.Browser(app);
        await SignInAsync(google, owner);
        var camp = await OwnerPrivacyTests.SaveAsync(owner, "Informacja dla rodziców");
        var classes = await OwnerPrivacyTests.SaveAsync(owner, "Zapiski szkolne");
        await SeedAsync(app,
            [new(Guid.NewGuid(), camp, "Obóz narciarski", new(2027, 1, 19), new(8, 0), null) { EndDate = new(2027, 1, 24) },
             new(Guid.NewGuid(), classes, "Zajęcia w lesie", new(2027, 1, 21), null, null),
             new(Guid.NewGuid(), camp, "Zajęcia na stoku", new(2027, 1, 22), new(13, 30), null)], []);

        var date = await HomeAskTests.AskAsync(owner, "kiedy jest obóz?");
        Assert.Contains(">19–24 stycznia 2027</p>", date, StringComparison.Ordinal);
        Assert.Contains("Początek: <time datetime=\"2027-01-19T08:00\">wtorek, 08:00</time>", date, StringComparison.Ordinal);
        Assert.Equal([camp], Links(date));

        var dates = await HomeAskTests.AskAsync(owner, "Kiedy są zajęcia?");
        Assert.Contains(">2 wydarzenia</p>", dates, StringComparison.Ordinal);
        Assert.Contains("21 stycznia, bez podanej godziny", dates, StringComparison.Ordinal);
        Assert.Contains("22 stycznia, 13:30", dates, StringComparison.Ordinal);
        Assert.Equal([classes, camp], Links(dates));
    }

    [Fact]
    public async Task TotalsKeepCurrenciesAndZeroSeparateAndDiscloseRowsWithoutAnAmountOrCurrency()
    {
        var google = new AuthTests.FakeGoogle();
        var router = new AskTransport
        {
            Classify = data => Question(data).Contains("styczniu", StringComparison.Ordinal)
                ? Intent("total_payments", "2027-01-01", "2027-01-31", status: "unpaid")
                : Intent("total_payments", title: Question(data).Contains("warsztaty", StringComparison.Ordinal) ? "warsztaty" : null),
        };
        await using var app = Host(google, router);
        using var owner = new AuthTests.Browser(app);
        await SignInAsync(google, owner);
        var utilities = await OwnerPrivacyTests.SaveAsync(owner, "Opłaty domowe");
        var rental = await OwnerPrivacyTests.SaveAsync(owner, "Wynajem");
        var workshops = await OwnerPrivacyTests.SaveAsync(owner, "Warsztaty");
        await SeedAsync(app, [],
            [Bill(utilities, "Prąd", Today, 129.27m), Bill(utilities, "Gaz", Today.AddDays(1), 190.73m),
             Bill(utilities, "Gaz, dopłata", null, 2.3m) with { IsPaid = true }, Bill(rental, "Nocleg", Today, 12.30m, "EUR"),
             Bill(rental, "Karnet gratis", Today, 0), Bill(workshops, "Warsztaty, materiały", Today, null),
             Bill(workshops, "Warsztaty, wpisowe", null, 750m, null)]);

        var all = await HomeAskTests.AskAsync(owner, "ile kosztują nas rachunki?");
        Assert.Contains(">322,30\u00a0zł</p>", all, StringComparison.Ordinal);
        Assert.Contains(">12,30\u00a0EUR</p>", all, StringComparison.Ordinal);
        Assert.Contains("Karnet gratis: 18 stycznia, 0,00\u00a0zł", all, StringComparison.Ordinal);
        Assert.Contains("Każda waluta jest policzona osobno.", all, StringComparison.Ordinal);
        Assert.Contains("Suma częściowa", all, StringComparison.Ordinal);
        Assert.Contains("Nie doliczono rachunków bez kwoty lub waluty: 2.", all, StringComparison.Ordinal);
        Assert.Equal(3, Links(all).Length);
        Assert.Equal(new[] { utilities, rental, workshops }.Order(), Links(all).Order());

        var january = await HomeAskTests.AskAsync(owner, "ile mam do zapłaty w styczniu?");
        Assert.Contains("Niezapłacone rachunki z terminem 1–31 stycznia 2027", january, StringComparison.Ordinal);
        Assert.Contains(">320,00\u00a0zł</p>", january, StringComparison.Ordinal);
        Assert.Contains("Nie doliczono rachunków bez kwoty lub waluty: 1.", january, StringComparison.Ordinal);
        Assert.DoesNotContain("wpisowe", january, StringComparison.Ordinal);

        var unknown = await HomeAskTests.AskAsync(owner, "Ile kosztują warsztaty?");
        Assert.Contains(">Nie da się policzyć sumy</p>", unknown, StringComparison.Ordinal);
        Assert.DoesNotContain("Suma częściowa", unknown, StringComparison.Ordinal);
        Assert.DoesNotContain("\u00a0zł", unknown, StringComparison.Ordinal);
        Assert.Equal([workshops], Links(unknown));
    }

    [Fact]
    public async Task DueListMatchesHomeOrderAndRespectsInclusiveEndpointsAndWarsawOverdue()
    {
        var google = new AuthTests.FakeGoogle();
        var router = new AskTransport
        {
            Classify = data => Question(data) switch
            {
                "co muszę opłacić w tym tygodniu" => Intent("due_payments", "2027-01-18", "2027-01-24"),
                "czy mam coś po terminie" => Intent("due_payments", status: "overdue"),
                _ => Intent("due_payments"),
            },
        };
        await using var app = Host(google, router);
        using var owner = new AuthTests.Browser(app);
        await SignInAsync(google, owner);
        var first = await OwnerPrivacyTests.SaveAsync(owner, "Zestaw pierwszy");
        var second = await OwnerPrivacyTests.SaveAsync(owner, "Zestaw drugi");
        var start = Bill(first, "Opłata dzisiaj", Today, 15m);
        var tie = Bill(second, "Druga opłata dzisiaj", Today, 19m);
        await SeedAsync(app, [],
            [Bill(second, "Spóźniona rata", Today.AddDays(-1), 81m), start, tie,
             Bill(first, "Termin w niedzielę", Today.AddDays(6), null), Bill(second, "Termin w poniedziałek", Today.AddDays(7), 12m, "EUR"),
             Bill(first, "Zapłacono wcześniej", Today, 3m) with { IsPaid = true }, Bill(second, "Jeszcze bez terminu", null, 2m)]);

        var all = await HomeAskTests.AskAsync(owner, "Co jest do zapłaty?");
        var home = WebUtility.HtmlDecode(await owner.ReadAsync("/"));
        var homeTitles = Regex.Matches(home, "data-payment-action=\"paid\" data-title=\"([^\"]+)\"")
            .Select(match => match.Groups[1].Value).ToArray();
        Assert.Equal(homeTitles, DueTitles(all));
        Assert.Equal(5, homeTitles.Length);
        Assert.Contains("2027-01-17\">17 stycznia", all, StringComparison.Ordinal);
        Assert.Contains("2027-01-18\">18 stycznia", all, StringComparison.Ordinal);
        Assert.Contains("2027-01-24\">24 stycznia, niedziela", all, StringComparison.Ordinal);
        Assert.Contains(">15,00\u00a0zł</span>", all, StringComparison.Ordinal);
        Assert.Contains(">12,00\u00a0EUR</span>", all, StringComparison.Ordinal);
        Assert.Contains(">Nie ustalono</span>", all, StringComparison.Ordinal);
        Assert.Equal(homeTitles.Select(title => title is "Opłata dzisiaj" or "Termin w niedzielę" ? first : second), Links(all));

        var week = await HomeAskTests.AskAsync(owner, "co muszę opłacić w tym tygodniu");
        Assert.Equal(homeTitles[1..4], DueTitles(week));
        Assert.Contains("18–24 stycznia 2027", week, StringComparison.Ordinal);
        Assert.Equal(Links(all)[1..4], Links(week));

        var overdue = await HomeAskTests.AskAsync(owner, "czy mam coś po terminie");
        Assert.Equal("Spóźniona rata", Assert.Single(DueTitles(overdue)));
        Assert.Contains("z terminem przed 18 stycznia 2027", overdue, StringComparison.Ordinal);
        Assert.Equal([second], Links(overdue));
    }

    [Theory]
    [InlineData("Ile mamy wydarzeń?", "count_events", "0 wydarzeń")]
    [InlineData("Kiedy jest wywiadówka?", "event_dates", "Nie ma zapisanej daty")]
    [InlineData("Ile kosztują rachunki?", "total_payments", "Nie ma takich rachunków")]
    [InlineData("Co muszę opłacić?", "due_payments", "Nie ma takich rachunków")]
    public async Task EmptyCalculationsStillShowTheirScopeAndOperationSpecificResult(string question, string operation, string result)
    {
        var google = new AuthTests.FakeGoogle();
        var router = new AskTransport { Classify = _ => Intent(operation) };
        await using var app = Host(google, router);
        using var owner = new AuthTests.Browser(app);
        await SignInAsync(google, owner);

        var html = await HomeAskTests.AskAsync(owner, question);

        Assert.Contains("class=\"ask-scope\"", html, StringComparison.Ordinal);
        Assert.Contains($">{result}</p>", html, StringComparison.Ordinal);
        Assert.Empty(Links(html));
        Assert.Single(router.Requests);
    }

    [Fact]
    public async Task ResubmissionReadsCorrectionsAndPaidAndUndoneMarks()
    {
        var google = new AuthTests.FakeGoogle();
        var router = new AskTransport
        {
            Classify = data => Question(data) switch
            {
                "Kiedy jest koncert?" => Intent("event_dates", title: "koncert"),
                "Ile mam jeszcze do zapłaty?" => Intent("total_payments", status: "unpaid"),
                _ => Intent("due_payments"),
            },
        };
        await using var app = Host(google, router);
        using var owner = new AuthTests.Browser(app);
        await SignInAsync(google, owner);
        var source = await OwnerPrivacyTests.SaveAsync(owner, "Zaproszenie i rachunek");
        var bill = Bill(source, "Opłata za bilety", Today.AddDays(1), 35m);
        await SeedAsync(app, [new(Guid.NewGuid(), source, "Koncert", Today, null, null)], [bill]);

        await ExpectDate("18 stycznia 2027");
        await ExpectPayment("35,00\u00a0zł");

        var editPath = $"/items/{source}/edit";
        using var edit = await owner.SendAsync(HomeClient.CorrectionRequest(editPath, await owner.ReadAsync(editPath), new()
        {
            ["event-1-date"] = "20.01.2027",
            ["payment-1-amount"] = "42,50",
        }));
        Assert.Equal(HttpStatusCode.Redirect, edit.StatusCode);
        Assert.Equal($"/items/{source}", edit.Headers.Location?.OriginalString);
        await ExpectDate("20 stycznia 2027");
        await ExpectPayment("42,50\u00a0zł");

        using var paid = await OwnerPrivacyTests.PostAsync(owner, "/?handler=Paid", "payments", new() { ["id"] = bill.Id.ToString() });
        Assert.Equal(HttpStatusCode.OK, paid.StatusCode);
        Assert.Contains("Cofnij", await paid.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        await ExpectPayment(null);

        using var undone = await OwnerPrivacyTests.PostAsync(owner, "/?handler=UndoPaid", "payments", new() { ["id"] = bill.Id.ToString() });
        Assert.Equal(HttpStatusCode.OK, undone.StatusCode);
        await ExpectPayment("42,50\u00a0zł");

        async Task ExpectDate(string expected)
        {
            var answer = await HomeAskTests.AskAsync(owner, "Kiedy jest koncert?");
            Assert.Contains($">{expected}</p>", answer, StringComparison.Ordinal);
            Assert.Equal([source], Links(answer));
        }
        async Task ExpectPayment(string? amount)
        {
            var total = await HomeAskTests.AskAsync(owner, "Ile mam jeszcze do zapłaty?");
            var due = await HomeAskTests.AskAsync(owner, "Co jest do zapłaty?");
            Assert.Contains($">{amount ?? "Nie ma takich rachunków"}</p>", total, StringComparison.Ordinal);
            Assert.Contains(amount is null ? ">Nie ma takich rachunków</p>" : $">{amount}</span>", due, StringComparison.Ordinal);
            Assert.Equal(amount is null ? [] : [source], Links(total));
            Assert.Equal(amount is null ? [] : [source], Links(due));
        }
    }

    [Fact]
    public async Task OwnAndSharedRowsContributeButOtherAccountsPrivateRowsDoNot()
    {
        var google = new AuthTests.FakeGoogle();
        var router = new AskTransport
        {
            Classify = data => Question(data) switch
            {
                "Ile wydarzeń?" => Intent("count_events"),
                "Kiedy jest prywatny koncert?" => Intent("event_dates", title: "koncert"),
                "Ile kosztują rachunki?" => Intent("total_payments"),
                _ => Intent("due_payments"),
            },
        };
        await using var app = Host(google, router);
        using var owner = new AuthTests.Browser(app);
        using var guest = new AuthTests.Browser(app);
        await SignInAsync(google, owner);
        await OwnerPrivacyTests.SignInAsync(google, guest, OwnerPrivacyTests.SecondSubject, OwnerPrivacyTests.SecondEmail);
        var own = await OwnerPrivacyTests.SaveAsync(owner, "Prywatna notatka pierwszego konta");
        var other = await OwnerPrivacyTests.SaveAsync(guest, "Prywatna notatka drugiego konta");
        var shared = await OwnerPrivacyTests.SaveAsync(owner, "Wspólny terminarz");
        using var sharing = await OwnerPrivacyTests.PostAsync(owner, $"/items/{shared}?handler=Share", "sharing", new() { ["shared"] = "true" });
        Assert.Equal(HttpStatusCode.OK, sharing.StatusCode);
        await SeedAsync(app,
            [new(Guid.NewGuid(), own, "Prywatny koncert", Today, null, null),
             new(Guid.NewGuid(), other, "Prywatne zawody", Today.AddDays(1), null, null),
             new(Guid.NewGuid(), shared, "Wspólne zajęcia", Today.AddDays(2), null, null)],
            [Bill(own, "Prywatna kwota", Today, null), Bill(other, "Prywatna opłata", Today.AddDays(1), 25m),
             Bill(shared, "Wspólne wpisowe", Today.AddDays(2), 10m)]);

        foreach (var (browser, privateId, isOwner) in new[] { (owner, own, true), (guest, other, false) })
        {
            var count = await HomeAskTests.AskAsync(browser, "Ile wydarzeń?");
            var date = await HomeAskTests.AskAsync(browser, "Kiedy jest prywatny koncert?");
            var total = await HomeAskTests.AskAsync(browser, "Ile kosztują rachunki?");
            var due = await HomeAskTests.AskAsync(browser, "Co jest do zapłaty?");
            Assert.Contains(">2 wydarzenia</p>", count, StringComparison.Ordinal);
            Assert.Contains(isOwner ? ">18 stycznia 2027</p>" : ">Nie ma zapisanej daty</p>", date, StringComparison.Ordinal);
            Assert.Equal(isOwner ? [own] : [], Links(date));
            Assert.Contains(isOwner ? ">10,00\u00a0zł</p>" : ">35,00\u00a0zł</p>", total, StringComparison.Ordinal);
            Assert.Equal(isOwner, total.Contains("Suma częściowa", StringComparison.Ordinal));
            Assert.Equal(isOwner, due.Contains("Nie ustalono", StringComparison.Ordinal));
            foreach (var answer in new[] { count, total, due })
            {
                Assert.Equal([privateId, shared], Links(answer));
            }
            foreach (var id in new[] { count, date, total, due }.SelectMany(Links).Distinct())
            {
                using var item = await browser.GetAsync($"/items/{id}");
                Assert.Equal(HttpStatusCode.OK, item.StatusCode);
            }
        }
    }

    [Fact]
    public async Task PaymentHistoryFallsThroughButPaidBillsCanBeTotaledByDueDate()
    {
        var google = new AuthTests.FakeGoogle();
        var router = new AskTransport
        {
            Classify = data => Question(data).Contains("z terminem", StringComparison.Ordinal)
                ? Intent("total_payments", "2027-01-01", "2027-01-31", status: "paid") : Intent("not_a_calculation"),
        };
        await using var app = Host(google, router);
        using var owner = new AuthTests.Browser(app);
        await SignInAsync(google, owner);
        var item = await OwnerPrivacyTests.SaveAsync(owner, "Rachunek za prąd");
        await SeedAsync(app, [], [Bill(item, "Prąd", Today, 90m) with { IsPaid = true }, Bill(item, "Woda", Today, 110m)]);

        var historical = await HomeAskTests.AskAsync(owner, "Ile zapłaciłem w tym miesiącu?");
        Assert.Contains("Nie wiem", historical, StringComparison.Ordinal);
        Assert.Empty(Links(historical));
        var classified = Assert.Single(router.Requests);
        var system = classified.GetProperty("messages")[0].GetProperty("content").GetString() ?? "";
        Assert.Contains("no payment date", system, StringComparison.Ordinal);

        var paid = await HomeAskTests.AskAsync(owner, "Jaka jest suma opłaconych rachunków z terminem w tym miesiącu?");
        Assert.Contains(">90,00\u00a0zł</p>", paid, StringComparison.Ordinal);
        Assert.Contains("Zapłacone rachunki z terminem 1–31 stycznia 2027", paid, StringComparison.Ordinal);
        Assert.Equal([item], Links(paid));
        Assert.Empty(router.ContentRequests);
    }

    [Theory]
    [InlineData("{\"operation\":\"multiply\"}")]
    [InlineData("{\"operation\":\"count_events\",\"from\":\"2027-01-18\"}")]
    [InlineData("{\"operation\":\"count_events\",\"from\":\"2027-01-32\",\"through\":\"2027-01-31\"}")]
    [InlineData("{\"operation\":\"count_events\",\"from\":\"2027-01-31\",\"through\":\"2027-01-01\"}")]
    [InlineData("{\"operation\":\"count_events\",\"status\":\"paid\"}")]
    [InlineData("{\"operation\":\"due_payments\",\"status\":\"paid\"}")]
    [InlineData("{\"operation\":\"total_payments\",\"query\":\"query text\",\"answer\":\"Kwota: 765 zł.\"}")]
    [InlineData("{malformed}")]
    public async Task InvalidIntentsUseOnlyTheOrdinaryQuotedPathAndBothChargesStayOnOneQuestion(string json)
    {
        const string note = "Rachunki są w zielonej teczce.";
        var google = new AuthTests.FakeGoogle();
        var router = new AskTransport
        {
            Classify = _ => AskTransport.RawCompletion(json, 0.008m),
            Respond = (data, _) => Task.FromResult(AskTransport.Completion(note, 0.013m, (AskTransport.Reference(data, note), note))),
        };
        await using var app = Host(google, router);
        using var owner = new AuthTests.Browser(app);
        await SignInAsync(google, owner);
        var source = await OwnerPrivacyTests.SaveAsync(owner, note);
        await SeedAsync(app, [new(Guid.NewGuid(), source, "Spotkanie", Today, null, null)], [Bill(source, "Rachunki", Today, 5m)]);

        var html = await HomeAskTests.AskAsync(owner, "Co z rachunkami?");

        Assert.Contains(note, html, StringComparison.Ordinal);
        Assert.Contains($"href=\"/notes/{source}\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("765 zł", html, StringComparison.Ordinal);
        Assert.Empty(Links(html));
        Assert.Equal(2, router.Requests.Count);
        Assert.Single(router.ContentRequests);
        Assert.Equal(0.021m, Assert.Single(await HomeAskTests.ClaimsAsync(app)).ReportedCost);
    }

    [Fact]
    public async Task ChargedAbstentionUsesTheHundredthQuestionAndTheNextSubmissionMakesNoCall()
    {
        var google = new AuthTests.FakeGoogle();
        var router = new AskTransport { Classify = _ => Intent("not_a_calculation", cost: 0.002m) };
        await using var app = Host(google, router);
        using var owner = new AuthTests.Browser(app);
        await SignInAsync(google, owner);
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var ledger = scope.ServiceProvider.GetRequiredService<AskUsageStore>();
            for (var i = 0; i < 99; i++)
            {
                Assert.NotNull(await ledger.TryClaimAsync(AskOperation.Question, Ct));
            }
        }

        var unknown = await HomeAskTests.AskAsync(owner, "Ile zapłaciłem w zeszłym miesiącu?");
        Assert.Contains("Nie wiem", unknown, StringComparison.Ordinal);
        var limited = await HomeAskTests.AskAsync(owner, "Ile wydarzeń?");
        Assert.Contains("Limit pytań na dziś jest wykorzystany", limited, StringComparison.Ordinal);
        Assert.Single(router.Requests);
        var claims = await HomeAskTests.ClaimsAsync(app);
        Assert.Equal(100, claims.Length);
        Assert.Equal(0.002m, Assert.Single(claims, claim => claim.ReportedCost.HasValue).ReportedCost);
    }

    private static string[] DueTitles(string html) => Regex.Matches(html, "<span><strong>([^<]+)</strong>")
        .Select(match => match.Groups[1].Value).ToArray();

    private static string Question(JsonElement data) => data.GetProperty("question").GetString() ?? "";

    private static HttpResponseMessage Intent(string operation, string? from = null, string? through = null, string? title = null,
        string? status = null, decimal? cost = null) =>
        AskTransport.RawCompletion(JsonSerializer.Serialize(new { operation, from, through, title, status }), cost);

    private static Payment Bill(Guid source, string title, DateOnly? due, decimal? amount, string? currency = "PLN") =>
        new(Guid.NewGuid(), source, title, due, null, amount, currency, null);

    private IntakeHost Host(AuthTests.FakeGoogle google, AskTransport router) =>
        OwnerPrivacyTests.CreateHost(postgres.NewDatabase(), google, services =>
        {
            services.AddSingleton<TimeProvider>(new FixedClock());
            services.AddHttpClient("OpenRouter").ConfigurePrimaryHttpMessageHandler(() => router);
        }, HomeAskTests.RouterSettings());

    private static Task SignInAsync(AuthTests.FakeGoogle google, AuthTests.Browser browser) =>
        OwnerPrivacyTests.SignInAsync(google, browser, OwnerPrivacyTests.OwnerSubject, IntakeHost.AllowedEmail);

    private static async Task SeedAsync(IntakeHost app, CalendarEvent[] events, Payment[] payments)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HouseholdDbContext>();
        db.Events.AddRange(events);
        db.Payments.AddRange(payments);
        await db.SaveChangesAsync(Ct);
    }

    private static Guid[] Links(string html) => Regex.Matches(html, "href=\"/items/([0-9a-f-]+)\"")
        .Select(match => Guid.Parse(match.Groups[1].Value)).ToArray();

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2027, 1, 17, 23, 30, 0, TimeSpan.Zero);
    }
}
