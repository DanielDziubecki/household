using System.Text.Json;
using Household.Web.Data;
using Household.Web.Push;
using Xunit;

namespace Household.Tests;

public sealed class SharedEventAlertTextTests
{
    private static readonly Guid Item = Guid.Parse("d3c5a90a-f667-4b25-8fb0-8cd2ce8f39bd");
    // Already 19 January in Warsaw, still the 18th in UTC.
    private static readonly DateTimeOffset Now = new(2027, 1, 18, 23, 15, 0, TimeSpan.Zero);

    [Fact]
    public void TheFirstUpcomingWarsawEventSendsOnlyItsNameDateAndLocalItemPath()
    {
        var payload = Compose(
            Event("Wczorajsze zajęcia", 18),
            Event("Dentysta Oli", 19, new TimeOnly(17, 0), "Wymyślony fragment dokumentu"),
            Event("Wieczorny spacer", 19, new TimeOnly(19, 0)),
            Event("Późniejsze spotkanie", 20),
            new CalendarEvent(Guid.NewGuid(), Item, "Brak daty", null, null, null));

        Assert.Equal(["body", "itemUrl", "title"], payload.EnumerateObject().Select(field => field.Name).Order(StringComparer.Ordinal));
        Assert.Equal("Dentysta Oli", payload.GetProperty("title").GetString());
        Assert.Equal("19 stycznia 2027", payload.GetProperty("body").GetString());
        Assert.Equal("/items/d3c5a90a-f667-4b25-8fb0-8cd2ce8f39bd", payload.GetProperty("itemUrl").GetString());
    }

    [Theory]
    [InlineData("Rata 642,50 zł za polisę")]
    [InlineData("Składka pięćset złotych")]
    [InlineData("Wpłata w eur")]
    [InlineData("Zwrot jednej złotówki")]
    [InlineData("Składka w CHF")]
    [InlineData("Zaliczka w ILS")]
    [InlineData("Rata pięćset franków")]
    [InlineData("Dopłata jednego franka")]
    [InlineData("Składka £")]
    [InlineData("Zebranie 3b")]
    [InlineData("To jest długa nazwa wydarzenia, która przekracza sześćdziesiąt znaków")]
    public void ANameThatMayContainAnAmountOrCopiedTextIsReplacedInFull(string name)
    {
        var payload = Compose(Event(name, 19));

        Assert.Equal("Nowe wspólne wydarzenie", payload.GetProperty("title").GetString());
        Assert.Equal("19 stycznia 2027", payload.GetProperty("body").GetString());
        Assert.DoesNotContain(name, payload.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Zajęcia w centrum")]
    [InlineData("Wyjazd nad morze")]
    [InlineData("Spacer nad Wisłą")]
    [InlineData("Urodziny Franka")]
    [InlineData("Wyjazd do Frankfurtu")]
    public void AnOrdinaryNameThatOnlyResemblesACurrencyIsShown(string name)
    {
        Assert.Equal(name, Compose(Event(name, 19)).GetProperty("title").GetString());
    }

    [Fact]
    public void ExactlySixtyCharactersAreAllowed()
    {
        var name = new string('Ą', 60);
        Assert.Equal(name, Compose(Event(name, 19)).GetProperty("title").GetString());
        Assert.Equal("Nowe wspólne wydarzenie", Compose(Event(name + "a", 19)).GetProperty("title").GetString());
    }

    [Fact]
    public void IfEveryEventIsPastTheEarliestWinsWithTiesDecidedByTimeThenId()
    {
        var time = new TimeOnly(8, 0);
        var payload = Compose(Event("Nowsze spotkanie", 18), Event("Późna godzina", 10, new TimeOnly(10, 0)),
            Event("Przegrany remis", 10, time) with { Id = Guid.Parse("2fb5da43-1ecb-472f-a580-0a1468d91e9c") },
            Event("Pierwsze spotkanie", 10, time) with { Id = Guid.Parse("1da4af32-1dba-40bd-a184-9ca9e2b800c5") });

        Assert.Equal("Pierwsze spotkanie", payload.GetProperty("title").GetString());
        Assert.Equal("10 stycznia 2027", payload.GetProperty("body").GetString());
    }

    private static JsonElement Compose(params CalendarEvent[] events)
    {
        using var document = JsonDocument.Parse(SharedEventAlertText.Compose(Item, events, Now) ?? "{}");
        return document.RootElement.Clone();
    }

    private static CalendarEvent Event(string title, int day, TimeOnly? time = null, string? reason = null) =>
        new(Guid.NewGuid(), Item, title, new DateOnly(2027, 1, day), time, reason);
}
