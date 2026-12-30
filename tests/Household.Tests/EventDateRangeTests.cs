using System.Globalization;
using Household.Web.Calendar;
using Xunit;

namespace Household.Tests;

public sealed class EventDateRangeTests
{
    [Theory]
    [InlineData("2027-02-05", null, "5 lutego 2027")]
    [InlineData("2027-02-05", "2027-02-05", "5 lutego 2027")]
    [InlineData("2027-02-05", "2027-02-07", "5–7 lutego 2027")]
    [InlineData("2027-06-28", "2027-07-09", "28 czerwca – 9 lipca 2027")]
    [InlineData("2026-12-30", "2027-01-02", "30 grudnia 2026 – 2 stycznia 2027")]
    [InlineData("2026-02-05", "2027-02-07", "5 lutego 2026 – 7 lutego 2027")]
    public void DatesAreNamedInPolishWhateverTheRequestCulture(string first, string? last, string expected)
    {
        var culture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");

            Assert.Equal(expected, EventDateRange.Label(Day(first), last is null ? null : Day(last)));
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }
    }

    private static DateOnly Day(string value) => DateOnly.ParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture);
}
