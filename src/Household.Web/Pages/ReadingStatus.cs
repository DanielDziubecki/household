using Household.Web.Data;

namespace Household.Web.Pages;

public sealed record ReadingStatus(string Title, string IconPath)
{
    public static ReadingStatus? ForSavedSource(SourceStatus status, string? mediaType, bool hasFacts, PageOutcome? page) => status switch
    {
        _ when page == PageOutcome.Failed => new(IndexModel.UnreadTitle, IndexModel.UnreadIcon),
        SourceStatus.Pending => new("Odczyt nie został dokończony", "M21 12a9 9 0 1 1-18 0 9 9 0 0 1 18 0zM8 12h.1M12 12h.1M16 12h.1"),
        SourceStatus.Uncertain when hasFacts => new("Część danych jest niepewna",
            "M21 12a9 9 0 1 1-18 0 9 9 0 0 1 18 0zM9.5 9.5a2.5 2.5 0 1 1 3.6 2.2c-.8.4-1.1.9-1.1 1.8M12 16.8v.1"),
        _ => IndexModel.ForExtraction(status, null, mediaType) is { } problem ? new(problem.Title, problem.Path) : null,
    };
}
