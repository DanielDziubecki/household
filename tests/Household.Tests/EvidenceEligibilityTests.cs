using Household.Web.Ask;
using Household.Web.Data;
using Xunit;

namespace Household.Tests;

public sealed class EvidenceEligibilityTests
{
    [Theory]
    [InlineData(EvidenceField.Note, false, PageOutcome.Failed, true)]
    [InlineData(EvidenceField.Note, false, PageOutcome.Pending, true)]
    [InlineData(EvidenceField.Page, false, PageOutcome.Read, true)]
    [InlineData(EvidenceField.Page, false, PageOutcome.Pending, false)]
    [InlineData(EvidenceField.Page, false, PageOutcome.Failed, false)]
    [InlineData(EvidenceField.File, false, null, false)]
    [InlineData(EvidenceField.Note, true, PageOutcome.Read, false)]
    public void OnlyOriginalReadableTextCanBeEvidence(EvidenceField field, bool savedAnswer, PageOutcome? pageOutcome, bool expected)
    {
        // Even a saved answer with an exact match and visible citations is not independent evidence.
        Assert.Equal(expected, EvidenceEligibility.Allows(field, "Przegląd komina jest o 10:30.", pageOutcome, savedAnswer));
    }
}
