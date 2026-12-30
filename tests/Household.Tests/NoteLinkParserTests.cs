using Household.Web.Extraction;
using Xunit;

namespace Household.Tests;

public sealed class NoteLinkParserTests
{
    [Theory]
    [InlineData(
        "Zapisać Olę na obóz (https://oboz.example/lato?id=7), wpłata do piątku. Mapa: https://mapa.example/dojazd. Zabrać śpiwór.",
        "https://oboz.example/lato?id=7",
        "Zapisać Olę na obóz, wpłata do piątku. Mapa:. Zabrać śpiwór.")]
    [InlineData("Najpierw\nHTTPS://Szkola.example/a_(b)!\npotem <http://drugi.example> koniec", "HTTPS://Szkola.example/a_(b)", "Najpierw\n!\npotem koniec")]
    [InlineData("Bilety [https://kino.example/1](https://kino.example/1) dla dwojga", "https://kino.example/1", "Bilety dla dwojga")]
    public void SelectsTheFirstLinkAndKeepsTheProseInOrderWithoutAnyLink(string note, string link, string prose)
    {
        var parsed = NoteLinkParser.Parse(note);

        Assert.Equal(note, parsed.Original);
        Assert.Equal(link, parsed.Link?.OriginalString);
        Assert.Equal(prose, parsed.Prose);
    }

    [Theory]
    [InlineData("  w piątek 17:00 dentysta Oli,  zabrać skierowanie\n")]
    [InlineData("Sprawdzić przychodnia.example/cennik i /kontakt, napisać na biuro@przychodnia.example")]
    [InlineData("Adres zaczyna się od https:// i tyle")]
    public void ANoteWithoutAnExplicitWebLinkIsUnchanged(string note)
    {
        var parsed = NoteLinkParser.Parse(note);

        Assert.Equal(note, parsed.Original);
        Assert.Null(parsed.Link);
        Assert.Equal(note, parsed.Prose);
    }

    [Theory]
    [InlineData("https://oboz.example/2027-07-01/wplata?kwota=900", "https://oboz.example/2027-07-01/wplata?kwota=900")]
    [InlineData(" <https://oboz.example/lato>.\n", "https://oboz.example/lato")]
    public void ALinkAloneSuppliesNoProse(string note, string link)
    {
        var parsed = NoteLinkParser.Parse(note);

        Assert.Equal(note, parsed.Original);
        Assert.Equal(link, parsed.Link?.OriginalString);
        Assert.Empty(parsed.Prose);
    }
}
