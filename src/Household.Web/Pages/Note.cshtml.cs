using System.Globalization;
using Household.Web.Ask;
using Household.Web.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Household.Web.Pages;

public sealed class NoteModel(SourceStore sources) : PageModel
{
    private static readonly CultureInfo Polish = CultureInfo.GetCultureInfo("pl-PL");
    private static readonly TimeZoneInfo Warsaw = TimeZoneInfo.FindSystemTimeZoneById("Europe/Warsaw");

    public string Text { get; private set; } = "";
    public IReadOnlyList<AskCitation> Citations { get; private set; } = [];
    public int CitationCount { get; private set; }
    public ReadingStatus? Status { get; private set; }
    public string? PageAddress { get; private set; }
    public string[] PageLines { get; private set; } = [];
    public DateTimeOffset Added { get; private set; }
    public string AddedLabel => Added.ToString("d MMMM yyyy, H:mm", Polish);
    public string AddedIso => Added.ToString("yyyy-MM-dd'T'HH:mmzzz", CultureInfo.InvariantCulture);

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken cancellationToken)
    {
        if (await sources.FindAsync(id, cancellationToken) is not { Note: { } note } source)
        {
            return NotFound();
        }

        Text = note;
        (Citations, CitationCount) = await sources.ReadAnswerCitationsAsync(id, cancellationToken);
        Status = ReadingStatus.ForLinkPage(source.Status, source.PageOutcome);
        if (source is { PageOutcome: PageOutcome.Read, PageText: { } pageText })
        {
            PageAddress = source.LinkAddress;
            PageLines = pageText.Split('\n');
        }
        Added = TimeZoneInfo.ConvertTime(source.IntakeAt, Warsaw);
        return Page();
    }
}
