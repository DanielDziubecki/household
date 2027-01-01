using Household.Web.Data;

namespace Household.Web.Ask;

public enum EvidenceField { Note, Page, File }

public static class EvidenceEligibility
{
    public static bool Allows(EvidenceField field, string? text, PageOutcome? pageOutcome, bool isSavedAnswer, FileTextOutcome? fileOutcome = null) =>
        !isSavedAnswer && !string.IsNullOrWhiteSpace(text) && field switch
        {
            EvidenceField.Note => true,
            EvidenceField.Page => pageOutcome == PageOutcome.Read,
            EvidenceField.File => fileOutcome == FileTextOutcome.Read,
            _ => false,
        };
}
