using Household.Web.Extraction;
using Xunit;

namespace Household.Tests;

public sealed class HtmlPageReaderTests
{
    private const string NoteProse = "Zabrać śpiwór";

    [Fact]
    public void ASparsePageYieldsMetadataAndJsonLdFactsAlongsideTheNoteProse()
    {
        const string html = """
            <!doctype html><html><head>
            <title>Ob&oacute;z &amp; rejs</title>
            <meta name="description" content="Lato nad jeziorem &quot;Mokre&quot;">
            <meta property="og:url" content="https://oboz.example/lato">
            <meta property="og:image:width" content="1200">
            <meta property="event:start_time" content="2027-07-03T09:00">
            <script type="application/ld+json">
            {"@context":"https://schema.org","@graph":[{"@type":"Event","@id":"#oboz-id","description":"<p>Dla <b>dzieci</b></p>",
              "offers":[{"@type":"Offer","price":1249.50,"priceCurrency":"PLN","url":"/zapisy-cel"}]}]}
            </script></head>
            <body><p>Zapisy trwają na https://zapisy.example/start do wyczerpania miejsc</p></body></html>
            """;
        var note = NoteLinkParser.Parse("Zabrać śpiwór https://oboz.example/lato?z=notatki");

        var reading = HtmlPageReader.Read(html, note.Prose);

        Assert.Null(reading.UnreadableReason);
        foreach (var text in new[] { reading.PageText, reading.ExtractionText })
        {
            Assert.NotNull(text);
            Assert.Contains("Zapisy trwają na do wyczerpania miejsc", text, StringComparison.Ordinal);
            Assert.Contains("Obóz & rejs", text, StringComparison.Ordinal);
            Assert.Contains("Lato nad jeziorem \"Mokre\"", text, StringComparison.Ordinal);
            Assert.Contains("start_time: 2027-07-03T09:00", text, StringComparison.Ordinal);
            Assert.Contains("offers.price: 1249.50", text, StringComparison.Ordinal);
            Assert.Contains("offers.priceCurrency: PLN", text, StringComparison.Ordinal);
            Assert.Contains("description: Dla dzieci", text, StringComparison.Ordinal);
            foreach (var unwanted in new[] { "http", ".example", "schema.org", "oboz-id", "zapisy-cel", "1200", "<", ">" })
            {
                Assert.DoesNotContain(unwanted, text, StringComparison.OrdinalIgnoreCase);
            }
        }

        Assert.Contains(NoteProse, reading.ExtractionText, StringComparison.Ordinal);
        Assert.DoesNotContain(NoteProse, reading.PageText, StringComparison.Ordinal);
    }

    [Fact]
    public void ASchemaOrgTermInJsonLdKeepsItsLastPartWhileOtherAddressesAreRemoved()
    {
        const string html = """
            <html><head><script type="application/ld+json">
            {"@context":"https://schema.org","@type":"Event","name":"Koncert","eventStatus":"https://schema.org/EventCancelled",
             "eventAttendanceMode":"http://schema.org/OfflineEventAttendanceMode","about":"https://cel.example/EventPostponed",
             "keywords":"https://schema.org.cel.example/EventMoved"}
            </script></head><body></body></html>
            """;

        var text = HtmlPageReader.Read(html, "").PageText;

        Assert.Equal("name: Koncert\neventStatus: EventCancelled\neventAttendanceMode: OfflineEventAttendanceMode", text);
    }

    [Fact]
    public void LinksResourcesFormsAndScriptsStayInert()
    {
        const string html = """
            <html><head><title>Festyn</title>
            <link rel="stylesheet" href="https://cel.example/styl.css"><style>.cel-styl { color: red }</style>
            <script src="https://cel.example/skrypt.js"></script>
            <script>document.title = "cel-skrypt";</script>
            <script type="application/ld+json">{"@context":"https://cel.example/kontekst","startDate":"2027-06-01"}</script>
            <script type="application/ld+json">{"name":"cel-uszkodzony", "price": </script>
            </head><body>
            <p>Festyn szkolny,<br>wstęp wolny. <a href="https://cel.example/program">Program festynu</a></p>
            <img src="https://cel.example/obraz.png" onerror="document.title='cel-skrypt'"><iframe src="https://cel.example/ramka"></iframe>
            <form action="https://cel.example/wyslij"><button>Zapisz się</button></form>
            </body></html>
            """;

        var reading = HtmlPageReader.Read(html, NoteProse);

        Assert.Null(reading.UnreadableReason);
        Assert.NotNull(reading.ExtractionText);
        Assert.Contains("Festyn szkolny,\nwstęp wolny. Program festynu", reading.ExtractionText, StringComparison.Ordinal);
        Assert.Contains("startDate: 2027-06-01", reading.ExtractionText, StringComparison.Ordinal);
        Assert.Contains("Zapisz się", reading.ExtractionText, StringComparison.Ordinal);
        Assert.DoesNotContain("cel", reading.ExtractionText, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("", PageUnreadableReason.NoUsableContent)]
    [InlineData(" \n ", PageUnreadableReason.NoUsableContent)]
    [InlineData("<html><head><script>start()</script><meta property='og:image' content='https://a.example/1.png'></head><body><div id='root'> — </div><noscript>Włącz JavaScript</noscript></body></html>", PageUnreadableReason.NoUsableContent)]
    [InlineData("<html><head><title>Portal rodzica</title></head><body><header>Portal</header><main><h1>Zaloguj się</h1><form><label>Hasło <input type='PASSWORD'></label> Pamiętaj mnie przez 30 dni <button>Zaloguj</button></form></main><footer>Kontakt 12.05 zł</footer></body></html>", PageUnreadableReason.SignInRequired)]
    public void AnUnusablePageOrSignInGateIsUnreadableForItsOwnReason(string html, PageUnreadableReason reason)
    {
        var reading = HtmlPageReader.Read(html, NoteProse);

        Assert.Equal(reason, reading.UnreadableReason);
        Assert.Null(reading.PageText);
        Assert.Null(reading.ExtractionText);
    }

    [Theory]
    [InlineData("<main><p>Zebranie rodziców 14 marca</p><a href='https://szkola.example/login'>Zaloguj się</a></main>")]
    [InlineData("<header><form><input type='password'><button>Zaloguj się</button></form></header><main><p>Zebranie rodziców</p></main>")]
    [InlineData("<main><p>Zebranie rodziców klasy trzeciej odbędzie się 14 marca o 18:00 w sali 12. Omówimy wycieczkę do Torunia, składkę 240 zł płatną do końca miesiąca, plan egzaminów oraz dyżury podczas festynu. Prosimy zabrać podpisane zgody i legitymacje dzieci.</p><form><input type='password'><button>Zaloguj się</button></form></main>")]
    public void AReadablePageThatOffersSignInKeepsItsContent(string html)
    {
        var reading = HtmlPageReader.Read(html, NoteProse);

        Assert.Null(reading.UnreadableReason);
        Assert.Contains("Zebranie rodziców", reading.PageText, StringComparison.Ordinal);
        Assert.Contains("Zaloguj się", reading.PageText, StringComparison.Ordinal);
        Assert.DoesNotContain("szkola.example", reading.ExtractionText, StringComparison.Ordinal);
    }
}
