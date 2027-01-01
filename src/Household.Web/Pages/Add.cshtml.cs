using System.Text;
using Household.Web.Calendar;
using Household.Web.Data;
using Household.Web.Extraction;
using Household.Web.Push;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Household.Web.Pages;

public sealed partial class AddModel(HouseholdDbContext database, SourceStore sources, ItemTypeStore types, IEventExtractor extractor,
    TimeProvider clock, IHostApplicationLifetime lifetime, SharedEventAlerts alerts, LinkNoteJobs linkNotes, IConfiguration configuration,
    ILogger<AddModel> logger) : PageModel
{
    internal const string UnreadTitle = "Nie udało się odczytać danych";
    internal const string UnreadIcon = "M12 4 2.8 20h18.4zM12 10v4.5M12 17.2v.1";

    public bool IsIntakeRegionRequest => Request.Headers[IndexModel.RegionHeader] == "intake-feedback";

    public static Problem MixedIntakeProblem { get; } = new("Wybierz plik albo notatkę",
        "Naraz można dodać tylko jedno z nich. Nic nie zostało zapisane ani wysłane. Notatka jest nadal w polu: dodaj ją teraz albo ją usuń i wybierz plik ponownie.",
        "M8 8h12v12H8zM16 8V4H4v12h4");

    public static Problem OversizedIntakeProblem { get; } = Unreadable("Plik przekracza 10 MiB.");

    public static Problem UnconfirmedIntakeProblem { get; } = new("Nie udało się potwierdzić wyniku",
        "Zanim dodasz to jeszcze raz, sprawdź, czy nie ma tego już na liście.",
        "M12 4 2.8 20h18.4zM12 10v4.5M12 17.2v.1", CheckSavedItems: true);

    public Problem? Notice { get; private set; }
    public string? NoteText { get; private set; }
    public SavedItemNotice? SavedItem { get; private set; }
    public Guid? SubmittedSource { get; private set; }
    /// <summary>The submitted link note is saved, but its page or facts are still being read.</summary>
    public bool IsLinkPending { get; private set; }
    /// <summary>The submitted note's page could not be read, so any facts come from the note's own text.</summary>
    public bool IsPageUnread { get; private set; }
    public EventJump? IntakeJump { get; private set; }
    public DateOnly Today => HomeCalendar.WarsawDay(clock.GetUtcNow());
    /// <summary>The member may be on Kalendarz when the reading ends: what changed there.</summary>
    public bool RefreshCalendar { get; private set; }
    public bool RefreshUntyped { get; private set; }

    public async Task OnGetAsync(Guid? submitted, bool tooLarge, CancellationToken cancellationToken)
    {
        if (tooLarge)
        {
            Notice = OversizedIntakeProblem;
        }
        else if (submitted is { } id)
        {
            await LoadReceiptAsync(id, cancellationToken);
        }
    }

    public async Task<IActionResult> OnPostAsync(IFormFile? file, string? note, CancellationToken cancellationToken)
    {
        var intake = clock.GetUtcNow();
        if (!string.IsNullOrWhiteSpace(note))
        {
            if (file is not null)
            {
                NoteText = note;
                return Reject(MixedIntakeProblem);
            }

            if (configuration.GetValue<bool>("LinkIntake:Enabled") && NoteLinkParser.Parse(note).Link is { } link)
            {
                var linkNote = await sources.SaveLinkNoteAsync(note, link, intake, cancellationToken);
                linkNotes.Add(new(linkNote.Id, linkNote.OwnerKey));
                if (!IsIntakeRegionRequest)
                {
                    return RedirectToReceipt(linkNote.Id);
                }
                SubmittedSource = linkNote.Id;
                IsLinkPending = true;
                return Partial("_IntakeFeedback", this);
            }

            var savedNote = await sources.SaveAsync(null, null, note, intake, cancellationToken);
            return await ExtractAsync(savedNote, Encoding.UTF8.GetBytes(note), "text/plain", lifetime.ApplicationStopping);
        }

        if (file is null)
        {
            return Reject(new("Nie ma czego dodać",
                "Notatka jest pusta i nie wybrano pliku. Wpisz, co i kiedy się odbędzie, albo wybierz plik.",
                "M4 20h4L19 9l-4-4L4 16zM12.5 7.5l4 4"));
        }
        if (file.Length == 0 || file.Length > DocumentFormat.MaxBytes)
        {
            return Reject(Unreadable(file.Length > DocumentFormat.MaxBytes ? "Plik przekracza 10 MiB." : null));
        }

        var bytes = new byte[checked((int)file.Length)];
        await using var stream = file.OpenReadStream();
        await stream.ReadExactlyAsync(bytes, cancellationToken);
        var mediaType = DocumentFormat.ReadMediaType(bytes, out var tooManyPixels);
        if (mediaType is null)
        {
            return Reject(Unreadable(tooManyPixels ? "Zdjęcie przekracza 20 megapikseli." : null));
        }

        var source = await sources.SaveAsync(bytes, mediaType, null, intake, cancellationToken);
        return await ExtractAsync(source, bytes, mediaType, lifetime.ApplicationStopping);
    }

    private IActionResult Reject(Problem problem)
    {
        Notice = problem;
        if (IsIntakeRegionRequest)
        {
            return Partial("_IntakeFeedback", this);
        }
        return Page();
    }

    private async Task<IActionResult> ExtractAsync(StoredSource source, byte[] bytes, string mediaType, CancellationToken cancellationToken)
    {
        var result = await extractor.ExtractAsync(bytes, mediaType, HomeCalendar.WarsawDay(source.IntakeAt),
            await types.LoadCatalogAsync(cancellationToken), cancellationToken);
        if (IsFailedReading(result.Status))
        {
            // Before the save, so the cause is logged even when the source was deleted meanwhile.
            LogReadingFailed(logger, result.Status);
        }
        if (!await sources.SaveReadingAsync(source.Id, result, cancellationToken))
        {
            return IsIntakeRegionRequest ? Partial("_IntakeFeedback", this) : RedirectToPage();
        }
        if (result.Item?.Events.Any(row => row.Date != null) == true)
        {
            await alerts.TrySendAsync(source.Id, HttpContext);
        }
        if (!IsIntakeRegionRequest)
        {
            return RedirectToReceipt(source.Id);
        }
        if (!HttpContext.RequestAborted.IsCancellationRequested)
        {
            await LoadReceiptAsync(source.Id, cancellationToken);
            RefreshCalendar = IntakeJump is not null;
            RefreshUntyped = SavedItem is { Item.TypeName: null, Item.TypeRejection: null };
        }
        return Partial("_IntakeFeedback", this);
    }

    private RedirectToPageResult RedirectToReceipt(Guid id) =>
        RedirectToPage(pageName: "/Add", pageHandler: null, routeValues: new { submitted = id }, fragment: "intake-feedback");

    private async Task LoadReceiptAsync(Guid id, CancellationToken cancellationToken)
    {
        var status = await LoadIntakeNoticeAsync(id, cancellationToken);
        if (status == SourceStatus.Succeeded || SavedItem is not null)
        {
            IntakeJump = EventJump.To(await VisibleEvents.Ordered(database).ToListAsync(cancellationToken), id, Today);
        }
    }

    private async Task<SourceStatus?> LoadIntakeNoticeAsync(Guid id, CancellationToken cancellationToken)
    {
        var source = await database.Sources.Where(item => item.Id == id)
            .Select(item => new { item.Status, item.MediaType, item.Note, item.PageOutcome }).SingleOrDefaultAsync(cancellationToken);
        if (source is null)
        {
            return null;
        }
        SubmittedSource = id;
        IsLinkPending = ReadingStatus.IsLinkPending(source.Status, source.PageOutcome);
        IsPageUnread = !IsLinkPending && source.PageOutcome == PageOutcome.Failed;
        if (IsLinkPending)
        {
            return source.Status;
        }
        if (source.Status is SourceStatus.Succeeded or SourceStatus.Uncertain)
        {
            SavedItem = await database.Items.Where(item => item.SourceId == id)
                .Select(item => new SavedItemNotice(item, source.Status == SourceStatus.Uncertain,
                    database.Events.Count(e => e.SourceId == id && e.Date != null),
                    database.Payments.Count(p => p.SourceId == id && p.Date != null && p.Amount != null)))
                .SingleOrDefaultAsync(cancellationToken);
        }
        if (IsPageUnread)
        {
            // Sending the same link again would only add a second item, so the note stays out of the field.
            Notice = SavedItem is null ? UnreadPageProblem(id) : null;
        }
        else if (SavedItem is { IsUncertain: true, EventCount: 0, PaymentCount: 0 })
        {
            // Nothing confirmed was added, so a note can be completed and sent again without duplicates.
            NoteText = source.Note;
        }
        else if (SavedItem is null && source.Status != SourceStatus.Succeeded)
        {
            NoteText = source.Note;
            if (ForExtraction(source.Status, id, source.MediaType) is { } problem)
            {
                Notice = problem with { IsNote = source.Note is not null };
            }
        }
        return source.Status;
    }

    private static Problem UnreadPageProblem(Guid id) => new(ReadingStatus.PageFailureMessage,
        "Notatka jest zapisana. Nie dodano wydarzenia.", UnreadIcon, id, IsNote: true, ShowNoEvent: false);

    private static Problem Unreadable(string? detail) => new("Nie można odczytać pliku",
        "Plik jest uszkodzony, zabezpieczony hasłem albo ma nieobsługiwany format. Obsługujemy PDF, PNG, JPG i WebP. Nie został zapisany ani nigdzie wysłany. Wybierz inny plik.",
        "M14 3H7a2 2 0 0 0-2 2v14a2 2 0 0 0 2 2h10a2 2 0 0 0 2-2V8z M14 3v5h5M9.8 12l4.4 4.4M14.2 12l-4.4 4.4", Detail: detail);

    [LoggerMessage(LogLevel.Warning, "Reading failed: {Status}.")]
    private static partial void LogReadingFailed(ILogger logger, SourceStatus status);

    /// <summary>The page shows one message for all of these; only the log tells them apart.</summary>
    internal static bool IsFailedReading(SourceStatus status) => status is SourceStatus.MissingKey or SourceStatus.NoEligibleRoute
        or SourceStatus.InvalidOutput or SourceStatus.OpenRouterUnauthorized or SourceStatus.OpenRouterInsufficientCredit
        or SourceStatus.OpenRouterRateLimited or SourceStatus.OpenRouterTimeout or SourceStatus.OpenRouterConnectionFailed;

    internal static Problem? ForExtraction(SourceStatus status, Guid? id, string? mediaType) => status switch
    {
        _ when IsFailedReading(status) => new(UnreadTitle,
            mediaType is null
                ? "Notatka jest zapisana, ale nie została odczytana. Jej treść jest nadal w polu: możesz dodać ją ponownie później albo otworzyć zapisaną pozycję, wybrać „Popraw dane” i dodać wydarzenie ręcznie."
                : "Plik jest zapisany, ale nie został odczytany. Możesz dodać go ponownie później albo otworzyć zapisaną pozycję, wybrać „Popraw dane” i dodać wydarzenie ręcznie.",
            UnreadIcon, id),
        SourceStatus.Uncertain => new("Nie ma pewności co do wydarzenia",
            mediaType is null
                ? "Z notatki nie da się jednoznacznie odczytać wydarzenia albo jego daty. Jej treść jest nadal w polu: dopisz, co i kiedy się odbędzie, i dodaj ją jeszcze raz."
                : "Z pliku nie da się jednoznacznie odczytać wydarzenia albo jego daty. Prześlij wyraźniejszy plik, w którym widać pełną datę.",
            "M21 12a9 9 0 1 1-18 0 9 9 0 0 1 18 0z M9.5 9.5a2.5 2.5 0 1 1 3.6 2.2c-.8.4-1.1.9-1.1 1.8M12 16.8v.1", id),
        _ => null,
    };
}

public sealed record Problem(string Title, string Body, string Path, Guid? SourceId = null, string? Detail = null, bool IsNote = false, bool CheckSavedItems = false, bool ShowNoEvent = true);

public sealed record SavedItemNotice(ItemFacts Item, bool IsUncertain, int EventCount, int PaymentCount)
{
    public string TypeLabel => LabelFor(Item);

    internal static string LabelFor(ItemFacts? item, bool isSavedAnswer = false) => item?.TypeRejection is not null ? "Typ odrzucony"
        : item?.TypeName ?? (isSavedAnswer ? ItemsModel.SavedAnswer : ItemsModel.NoType);
}
