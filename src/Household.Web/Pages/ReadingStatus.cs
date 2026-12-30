using Household.Web.Data;

namespace Household.Web.Pages;

public sealed record ReadingStatus(string Title, string IconPath, bool IsReadingLink = false)
{
    internal const string PageFailureTitle = "Nie udało się odczytać strony";
    internal const string PageFailureMessage = PageFailureTitle + ". Wklej jej treść albo dodaj zrzut ekranu.";
    internal const string LinkPendingMessage = "Notatka jest zapisana. Odśwież za chwilę, aby sprawdzić wynik.";

    internal static bool IsLinkPending(SourceStatus status, PageOutcome? page) =>
        page is PageOutcome.Pending || (page is not null && status == SourceStatus.Pending);

    internal static ReadingStatus? ForLinkPage(SourceStatus status, PageOutcome? page) => page switch
    {
        _ when IsLinkPending(status, page) => new("Odczyt jeszcze trwa", "M21 12a9 9 0 1 1-18 0 9 9 0 0 1 18 0zM8 12h.1M12 12h.1M16 12h.1", IsReadingLink: true),
        PageOutcome.Failed => new(PageFailureTitle, IndexModel.UnreadIcon),
        _ => null,
    };

    public static ReadingStatus? ForSavedSource(SourceStatus status, string? mediaType, bool hasFacts, PageOutcome? page) => ForLinkPage(status, page) ?? (status switch
    {
        SourceStatus.Pending => new("Odczyt nie został dokończony", "M21 12a9 9 0 1 1-18 0 9 9 0 0 1 18 0zM8 12h.1M12 12h.1M16 12h.1"),
        SourceStatus.Uncertain when hasFacts => new("Część danych jest niepewna",
            "M21 12a9 9 0 1 1-18 0 9 9 0 0 1 18 0zM9.5 9.5a2.5 2.5 0 1 1 3.6 2.2c-.8.4-1.1.9-1.1 1.8M12 16.8v.1"),
        _ => IndexModel.ForExtraction(status, null, mediaType) is { } problem ? new(problem.Title, problem.Path) : null,
    });
}
