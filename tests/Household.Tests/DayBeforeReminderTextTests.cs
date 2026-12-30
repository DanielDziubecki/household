using System.Text.Json;
using Household.Web.Push;
using Xunit;

namespace Household.Tests;

public sealed class DayBeforeReminderTextTests
{
    private static readonly DateOnly Day = new(2027, 1, 19);
    private static readonly DateTimeOffset Intake = new(2027, 1, 4, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void OneEntryShowsItsNameAndDateAndOpensItsItem()
    {
        var entry = Event("Dentysta Oli", new TimeOnly(17, 0)) with { SourceId = Guid.Parse("d3c5a90a-f667-4b25-8fb0-8cd2ce8f39bd") };

        var payload = Compose(entry);

        Assert.Equal(["body", "itemUrl", "title"], payload.EnumerateObject().Select(field => field.Name).Order(StringComparer.Ordinal));
        Assert.Equal("Dentysta Oli", payload.GetProperty("title").GetString());
        Assert.Equal("19 stycznia 2027", payload.GetProperty("body").GetString());
        Assert.Equal("/items/d3c5a90a-f667-4b25-8fb0-8cd2ce8f39bd", payload.GetProperty("itemUrl").GetString());
    }

    [Fact]
    public void SeveralEntriesShowTheFirstNameTheDateAndTheRemainingCountAndOpenHome()
    {
        var payload = Compose(Payment("Składka za polisę"), Event("Zebranie"), Event("Dentysta Oli", new TimeOnly(17, 0)));

        Assert.Equal(["body", "itemUrl", "title"], payload.EnumerateObject().Select(field => field.Name).Order(StringComparer.Ordinal));
        Assert.Equal("Dentysta Oli", payload.GetProperty("title").GetString());
        Assert.Equal("19 stycznia 2027 · jeszcze 2 tego dnia", payload.GetProperty("body").GetString());
        Assert.Equal("/", payload.GetProperty("itemUrl").GetString());
    }

    [Fact]
    public void TwoEntriesOfOneItemCountAsSeveral()
    {
        var first = Event("Wycieczka", new TimeOnly(8, 0));

        var payload = Compose(first, Payment("Dopłata") with { SourceId = first.SourceId });

        Assert.Equal("19 stycznia 2027 · jeszcze 1 tego dnia", payload.GetProperty("body").GetString());
        Assert.Equal("/", payload.GetProperty("itemUrl").GetString());
    }

    [Fact]
    public void EarliestTimedEventComesFirstThenUntimedEventsThenPaymentsWithTiesByIntakeThenId()
    {
        var expected = new[]
        {
            Event("Poranek", new TimeOnly(8, 0)) with { IntakeAt = Intake.AddDays(3) },
            Event("Wieczór", new TimeOnly(19, 0)),
            Event("Dodane wcześniej"),
            Event("Remis pierwszy") with { IntakeAt = Intake.AddDays(1), Id = Guid.Parse("1da4af32-1dba-40bd-a184-9ca9e2b800c5") },
            Event("Remis drugi") with { IntakeAt = Intake.AddDays(1), Id = Guid.Parse("2fb5da43-1ecb-472f-a580-0a1468d91e9c") },
            Payment("Czynsz") with { IntakeAt = Intake.AddDays(-9) },
        };

        for (var skipped = 0; skipped < expected.Length; skipped++)
        {
            Assert.Equal(expected[skipped].Title, Compose([.. expected.Skip(skipped).Reverse()]).GetProperty("title").GetString());
        }
    }

    [Theory]
    [InlineData("Rata 642,50 zł za polisę")]
    [InlineData("Składka pięćset złotych")]
    [InlineData("Składka w CHF")]
    [InlineData("Opłata €")]
    [InlineData("Zebranie 3b")]
    [InlineData("To jest długa nazwa wydarzenia, która przekracza sześćdziesiąt znaków")]
    public void AnUnsafeFirstNameIsReplacedInFull(string name)
    {
        foreach (var (entry, generic) in new[] { (Event(name), "Wydarzenie"), (Payment(name), "Płatność") })
        {
            var payload = Compose(entry);

            Assert.Equal(generic, payload.GetProperty("title").GetString());
            Assert.Equal("19 stycznia 2027", payload.GetProperty("body").GetString());
        }
    }

    [Fact]
    public void AnEventOfSeveralDaysShowsItsWholeRangeAcrossMonths()
    {
        var entry = Event("Wyjazd nad morze") with { EndDate = new DateOnly(2027, 2, 2) };

        var payload = Compose(new DateOnly(2027, 1, 30), entry);

        Assert.Equal("Wyjazd nad morze", payload.GetProperty("title").GetString());
        Assert.Equal("30 stycznia – 2 lutego 2027", payload.GetProperty("body").GetString());
        Assert.Equal($"/items/{entry.SourceId:D}", payload.GetProperty("itemUrl").GetString());
    }

    [Fact]
    public void AGroupFeaturingAnEventOfSeveralDaysShowsItsRangeAndTheRemainingCount()
    {
        var payload = Compose(Payment("Składka za polisę"), Event("Zebranie"),
            Event("Wyjazd nad morze", new TimeOnly(8, 0)) with { EndDate = new DateOnly(2027, 1, 22) });

        Assert.Equal("Wyjazd nad morze", payload.GetProperty("title").GetString());
        Assert.Equal("19–22 stycznia 2027 · jeszcze 2 tego dnia", payload.GetProperty("body").GetString());
        Assert.Equal("/", payload.GetProperty("itemUrl").GetString());
    }

    [Fact]
    public void AGroupFeaturingASingleDayEventShowsNoRangeOfAnotherEvent()
    {
        var payload = Compose(Event("Wyjazd nad morze") with { EndDate = new DateOnly(2027, 1, 22) }, Event("Dentysta Oli", new TimeOnly(17, 0)));

        Assert.Equal("Dentysta Oli", payload.GetProperty("title").GetString());
        Assert.Equal("19 stycznia 2027 · jeszcze 1 tego dnia", payload.GetProperty("body").GetString());
    }

    [Fact]
    public void AnUnsafeNameOfAnEventOfSeveralDaysLeavesOnlyTheRange()
    {
        var payload = Compose(Event("Rata 642,50 zł za polisę") with { EndDate = new DateOnly(2027, 1, 22) });

        Assert.Equal("Wydarzenie", payload.GetProperty("title").GetString());
        Assert.Equal("19–22 stycznia 2027", payload.GetProperty("body").GetString());
        Assert.DoesNotContain("642,50", payload.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void NoEntriesMeansNoReminder() => Assert.Null(DayBeforeReminderText.Compose(Day, []));

    private static JsonElement Compose(params ReminderEntry[] entries) => Compose(Day, entries);

    private static JsonElement Compose(DateOnly day, params ReminderEntry[] entries)
    {
        using var document = JsonDocument.Parse(DayBeforeReminderText.Compose(day, entries) ?? "{}");
        return document.RootElement.Clone();
    }

    private static ReminderEntry Event(string title, TimeOnly? time = null) => new(Guid.NewGuid(), Guid.NewGuid(), title, time, false, Intake);

    private static ReminderEntry Payment(string title) => new(Guid.NewGuid(), Guid.NewGuid(), title, null, true, Intake);
}
