using Household.Web.Data;

namespace Household.Web.Ask;

public enum EvidenceField { Note, Page, File }

public static class EvidenceEligibility
{
    public static bool Allows(EvidenceField field, string? text, PageOutcome? pageOutcome, bool isSavedAnswer) =>
        !isSavedAnswer && !string.IsNullOrWhiteSpace(text)
        && (field == EvidenceField.Note || (field == EvidenceField.Page && pageOutcome == PageOutcome.Read));
}
