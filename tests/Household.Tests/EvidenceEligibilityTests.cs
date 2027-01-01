using Household.Web.Ask;
using Household.Web.Data;
using Xunit;

namespace Household.Tests;

public sealed class EvidenceEligibilityTests
{
    [Theory]
    [InlineData(EvidenceField.Note, false, PageOutcome.Failed, null, true)]
    [InlineData(EvidenceField.Note, false, PageOutcome.Pending, null, true)]
    [InlineData(EvidenceField.Page, false, PageOutcome.Read, null, true)]
    [InlineData(EvidenceField.Page, false, PageOutcome.Pending, null, false)]
    [InlineData(EvidenceField.Page, false, PageOutcome.Failed, null, false)]
    [InlineData(EvidenceField.File, false, null, FileTextOutcome.Read, true)]
    [InlineData(EvidenceField.File, false, null, FileTextOutcome.Unreadable, false)]
    [InlineData(EvidenceField.File, false, null, FileTextOutcome.Invalid, false)]
    [InlineData(EvidenceField.File, false, null, FileTextOutcome.Interrupted, false)]
    [InlineData(EvidenceField.File, false, null, FileTextOutcome.Deferred, false)]
    [InlineData(EvidenceField.File, false, null, null, false)]
    [InlineData(EvidenceField.File, true, null, FileTextOutcome.Read, false)]
    [InlineData(EvidenceField.Note, true, PageOutcome.Read, null, false)]
    public void OnlyOriginalReadableTextCanBeEvidence(EvidenceField field, bool savedAnswer, PageOutcome? pageOutcome, FileTextOutcome? fileOutcome, bool expected)
    {
        // Even a saved answer with an exact match and visible citations is not independent evidence.
        Assert.Equal(expected, EvidenceEligibility.Allows(field, "Przegląd komina jest o 10:30.", pageOutcome, savedAnswer, fileOutcome));
    }
}
