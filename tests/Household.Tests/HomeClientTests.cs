using Xunit;
using Xunit.Sdk;

namespace Household.Tests;

public sealed class HomeClientTests
{
    private const string Template = "<template id=\"mixed-intake-problem\">\n<p>Wymyślony komunikat</p>\n</template>";

    [Theory]
    [InlineData("<main></main>")]
    [InlineData("<main>" + Template + "<p>Treść</p>" + Template + "</main>")]
    public void RemovingTheIntakeTemplateFailsUnlessThePageHasExactlyOne(string html) =>
        Assert.ThrowsAny<XunitException>(() => HomeClient.WithoutIntakeTemplate(html));
}
