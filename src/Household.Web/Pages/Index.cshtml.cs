using System.Text;
using Household.Web.Ask;
using Household.Web.Backups;
using Household.Web.Calendar;
using Household.Web.Data;
using Household.Web.Extraction;
using Household.Web.Mail;
using Household.Web.Push;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Household.Web.Pages;

public sealed partial class IndexModel(HouseholdDbContext database, SourceStore sources, ItemTypeStore types, IEventExtractor extractor,
    TimeProvider clock, IHostApplicationLifetime lifetime, GmailProofSettings gmailProofSettings, GmailProofChecks gmailProofChecks,
    SharedEventAlerts alerts, BackupStatus backupStatus, LinkNoteJobs linkNotes, IConfiguration configuration, AskUsageStore askUsage, ILogger<IndexModel> logger) : PageModel
{
    private const string JustPaidKey = "JustPaidPayment";
    internal const string RegionHeader = "X-Household-Region";
    internal const string UnreadTitle = "Nie udało się odczytać danych";
    internal const string UnreadIcon = "M12 4 2.8 20h18.4zM12 10v4.5M12 17.2v.1";
    private const string OwnerOnlyTypeProblem = "Nie dodano typu. Wybierz jeden z listy.";

    private bool IsPaymentRegionRequest => Request.Headers[RegionHeader] == "payments";
    private bool IsTypeRegionRequest => Request.Headers[RegionHeader] == "types";
    public bool IsIntakeRegionRequest => Request.Headers[RegionHeader] == "intake-feedback";

    public static Problem MixedIntakeProblem { get; } = new("Wybierz plik albo notatkę",
        "Naraz można dodać tylko jedno z nich. Nic nie zostało zapisane ani wysłane. Notatka jest nadal w polu: dodaj ją teraz albo ją usuń i wybierz plik ponownie.",
        "M8 8h12v12H8zM16 8V4H4v12h4");

    public static Problem OversizedIntakeProblem { get; } = Unreadable("Plik przekracza 10 MiB.");

    public static Problem UnconfirmedIntakeProblem { get; } = new("Nie udało się potwierdzić wyniku",
        "Zanim dodasz to jeszcze raz, sprawdź, czy nie ma tego już na liście.",
        "M12 4 2.8 20h18.4zM12 10v4.5M12 17.2v.1", CheckSavedItems: true);

    public HomeCalendar Calendar { get; private set; } = new(default, null, null, [], null);
    public UpcomingPayments Payments { get; private set; } = new(default, []);
    public AskResult AskCard { get; private set; } = new();
    public Problem? Notice { get; private set; }
    public string? NoteText { get; private set; }
    public SavedItemNotice? SavedItem { get; private set; }
    public Guid? SubmittedSource { get; private set; }
    /// <summary>The submitted link note is saved, but its page or facts are still being read.</summary>
    public bool IsLinkPending { get; private set; }
    /// <summary>The submitted note's page could not be read, so any facts come from the note's own text.</summary>
    public bool IsPageUnread { get; private set; }
    public EventJump? IntakeJump { get; private set; }
    public bool RefreshCalendar { get; private set; }
    public bool RefreshPayments { get; private set; }
    public bool RefreshUntyped { get; private set; }
    public AssignedTypeNotice? AssignedType { get; private set; }
    public UntypedItems? Untyped { get; private set; }
    /// <summary>Null when the proof isn't configured.</summary>
    public GmailProofCard? GmailProof { get; private set; }
    /// <summary>Null for anyone but the owner, for a widget update and when the check is off.</summary>
    public BackupState? Backup { get; private set; }

    public async Task OnGetAsync(Guid? submitted, bool tooLarge, string? month, string? day, int? shown, string? shared, Guid? assigned, bool added, CancellationToken cancellationToken)
    {
        var sharedHidden = shared == HomeCalendar.HiddenValue;
        if (assigned is { } id)
        {
            AssignedType = await ReadAssignmentAsync(id, added, cancellationToken);
        }
        if (Request.Headers.ContainsKey(RegionHeader) || submitted is not null || tooLarge)
        {
            // Widget reads and intake receipts must not consume a native paid confirmation.
            await LoadHomeAsync(cancellationToken, month, day, submitted, tooLarge, shown: shown, sharedHidden: sharedHidden);
            return;
        }
        await LoadHomeAsync(cancellationToken, month, day, submitted, tooLarge,
            justPaid: TempData[JustPaidKey] is Guid justPaid ? justPaid : null, shown: shown, sharedHidden: sharedHidden);
    }

    public async Task<IActionResult> OnPostAskAsync([FromForm] string? question, [FromServices] AskService ask,
        [FromServices] IDataProtectionProvider protection, CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-store";
        var result = await ask.AnswerAsync(question, cancellationToken);
        result = await WithFileStatusAsync(result, HomeCalendar.WarsawDay(clock.GetUtcNow()), cancellationToken);
        return Partial("_Ask", result with { SavePayload = AnswerSavePayload.Protect(result, database.AccountKey, clock.GetUtcNow(), protection) });
    }

    private async Task<AskResult> WithFileStatusAsync(AskResult result, DateOnly today, CancellationToken cancellationToken)
    {
        var paused = await database.AskFileTexts.AnyAsync(file => file.Outcome == FileTextOutcome.Deferred && file.DeferredDay == today, cancellationToken)
            && await askUsage.TranscriptionsAtLimitAsync(today, cancellationToken);
        return result with
        {
            FileReadingPaused = paused,
            QuestionsAtLimit = result.Outcome == AskOutcome.Limit || (paused && await askUsage.QuestionsAtLimitAsync(today, cancellationToken)),
        };
    }

    public async Task<IActionResult> OnPostSaveAnswerAsync([FromForm] string? payload, [FromServices] IDataProtectionProvider protection,
        CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-store";
        var result = AnswerSavePayload.Read(payload, database.AccountKey, protection);
        var now = clock.GetUtcNow();
        var keep = result switch
        {
            null => new AskKeep(Problem: "Tej odpowiedzi nie można zapisać. Zapytaj jeszcze raz."),
            _ when result.Expires <= now => new AskKeep(Problem: "Odpowiedź można zapisać przez 10 minut. Zapytaj jeszcze raz i zapisz nową."),
            _ => await sources.SaveAnswerAsync(result.Question, result.Answer, result.Citations, now, cancellationToken) is { } id
                ? new AskKeep(SavedId: id)
                : new AskKeep(Problem: "Nie wszystkie źródła tej odpowiedzi są nadal dostępne. Zapytaj jeszcze raz."),
        };
        return Partial("_AskKeep", keep);
    }

    public async Task<IActionResult> OnPostAcceptAsync(Guid id, CancellationToken cancellationToken)
    {
        if (!database.IsOwner)
        {
            return await RefuseTypeAsync(new(id, AcceptProblem: OwnerOnlyTypeProblem), cancellationToken);
        }
        var suggestion = await database.TypeSuggestions.AsNoTracking().SingleOrDefaultAsync(item => item.SourceId == id, cancellationToken);
        var catalog = await types.LoadCatalogAsync(cancellationToken);
        return suggestion is not null && catalog.NameProblem(suggestion.Name, "") is null && TypeCatalog.DescriptionProblem(suggestion.Description) is null &&
            await types.ApproveAsync(id, new(suggestion.Name, suggestion.Description), cancellationToken)
            ? await RespondToAssignmentAsync(id, added: true, cancellationToken)
            : await RefuseTypeAsync(new(id, AcceptProblem: "Nie można zaakceptować tej propozycji. Wpisz typ albo wybierz go z listy."), cancellationToken);
    }

    public async Task<IActionResult> OnPostApproveAsync(Guid id, string? name, string? description, CancellationToken cancellationToken)
    {
        if (!database.IsOwner)
        {
            return await RefuseTypeAsync(new(id, AcceptProblem: OwnerOnlyTypeProblem), cancellationToken);
        }
        const string advice = "Zmień nazwę albo wybierz ten typ z listy.";
        var refused = new RefusedType(id, name ?? "", description ?? "",
            (await types.LoadCatalogAsync(cancellationToken)).NameProblem(name, advice), TypeCatalog.DescriptionProblem(description));
        if (refused is { NameProblem: null, DescriptionProblem: null })
        {
            if (await types.ApproveAsync(id, new(refused.Name ?? "", refused.Description ?? ""), cancellationToken))
            {
                return await RespondToAssignmentAsync(id, added: true, cancellationToken);
            }
            // Another approval may have taken the name between the check and the save.
            refused = refused with
            {
                NameProblem = (await types.LoadCatalogAsync(cancellationToken)).NameProblem(name, advice)
                    ?? "Nie można dodać typu dla tego elementu.",
            };
        }
        return await RefuseTypeAsync(refused, cancellationToken);
    }

    public async Task<IActionResult> OnPostPickAsync(Guid id, string? type, CancellationToken cancellationToken) =>
        type is not null && (await types.LoadCatalogAsync(cancellationToken)).Contains(type) && await types.AssignAsync(id, type, cancellationToken)
            ? await RespondToAssignmentAsync(id, added: false, cancellationToken)
            : await RefuseTypeAsync(new(id, ChoiceProblem: "Tego typu nie ma na liście. Wybierz inny.", Choice: type ?? ""), cancellationToken);

    private RedirectToPageResult Assigned(Guid id, bool added) => RedirectToPage(new { assigned = id, added = added ? "true" : null });

    private Task<AssignedTypeNotice?> ReadAssignmentAsync(Guid id, bool added, CancellationToken cancellationToken) =>
        database.Items.Where(item => item.SourceId == id && item.TypeName != null)
            .Select(item => new AssignedTypeNotice(id, item.TypeName ?? "", item.Title ?? "Bez tytułu", added)).SingleOrDefaultAsync(cancellationToken);

    private async Task<IActionResult> RespondToAssignmentAsync(Guid id, bool added, CancellationToken cancellationToken)
    {
        if (!IsTypeRegionRequest)
        {
            return Assigned(id, added);
        }
        var assigned = await ReadAssignmentAsync(id, added, cancellationToken);
        return assigned is null ? NotFound() : Partial("_TypeRegion", new TypeRegion(await LoadUntypedAsync(cancellationToken), assigned));
    }

    private async Task<IActionResult> RefuseTypeAsync(RefusedType refused, CancellationToken cancellationToken)
    {
        if (IsTypeRegionRequest)
        {
            return Partial("_TypeRegion", new TypeRegion(await LoadUntypedAsync(cancellationToken, refused: refused)));
        }
        await LoadHomeAsync(cancellationToken, refused: refused);
        // An item that already has a type (a second click, an old tab) has nothing left to decide: show the type it has.
        return Untyped?.Items.Any(item => item.SourceId == refused.SourceId) == true ? Page() : Assigned(refused.SourceId, added: false);
    }

    public async Task<IActionResult> OnPostAsync(IFormFile? file, string? note, CancellationToken cancellationToken)
    {
        var intake = clock.GetUtcNow();
        if (!string.IsNullOrWhiteSpace(note))
        {
            if (file is not null)
            {
                NoteText = note;
                return await RejectAsync(MixedIntakeProblem, cancellationToken);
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
            return await RejectAsync(new("Nie ma czego dodać",
                "Notatka jest pusta i nie wybrano pliku. Wpisz, co i kiedy się odbędzie, albo wybierz plik.",
                "M4 20h4L19 9l-4-4L4 16zM12.5 7.5l4 4"), cancellationToken);
        }
        if (file.Length == 0 || file.Length > DocumentFormat.MaxBytes)
        {
            return await RejectAsync(Unreadable(file.Length > DocumentFormat.MaxBytes ? "Plik przekracza 10 MiB." : null), cancellationToken);
        }

        var bytes = new byte[checked((int)file.Length)];
        await using var stream = file.OpenReadStream();
        await stream.ReadExactlyAsync(bytes, cancellationToken);
        var mediaType = DocumentFormat.ReadMediaType(bytes, out var tooManyPixels);
        if (mediaType is null)
        {
            return await RejectAsync(Unreadable(tooManyPixels ? "Zdjęcie przekracza 20 megapikseli." : null), cancellationToken);
        }

        var source = await sources.SaveAsync(bytes, mediaType, null, intake, cancellationToken);
        return await ExtractAsync(source, bytes, mediaType, lifetime.ApplicationStopping);
    }

    public async Task<IActionResult> OnPostPaidAsync(Guid id, CancellationToken cancellationToken)
    {
        var changed = await database.Payments.Where(payment => payment.Id == id && !payment.IsPaid)
            .ExecuteUpdateAsync(update => update.SetProperty(payment => payment.IsPaid, true), cancellationToken);
        if (IsPaymentRegionRequest)
        {
            if (changed == 0)
            {
                return NotFound();
            }
            await LoadHomeAsync(cancellationToken, justPaid: id);
            return Page();
        }
        if (changed > 0)
        {
            TempData[JustPaidKey] = id;
        }
        return LocalRedirect("/#payments");
    }

    public async Task<IActionResult> OnPostUndoPaidAsync(Guid id, CancellationToken cancellationToken)
    {
        var changed = await database.Payments.Where(payment => payment.Id == id && payment.IsPaid)
            .ExecuteUpdateAsync(update => update.SetProperty(payment => payment.IsPaid, false), cancellationToken);
        if (IsPaymentRegionRequest)
        {
            if (changed == 0)
            {
                return NotFound();
            }
            await LoadHomeAsync(cancellationToken);
            return Page();
        }
        return LocalRedirect("/#payments");
    }

    private async Task<IActionResult> RejectAsync(Problem problem, CancellationToken cancellationToken)
    {
        Notice = problem;
        if (IsIntakeRegionRequest)
        {
            return Partial("_IntakeFeedback", this);
        }
        await LoadHomeAsync(cancellationToken);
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
            await LoadIntakeNoticeAsync(source.Id, cancellationToken);
            if (SavedItem is { EventCount: > 0 })
            {
                var today = HomeCalendar.WarsawDay(clock.GetUtcNow());
                var events = await DatedEvents().ToListAsync(cancellationToken);
                if (JumpTarget(events, source.Id, today) is { } added)
                {
                    IntakeJump = JumpTo(events, added);
                }
            }
            RefreshCalendar = IntakeJump is not null;
            RefreshPayments = SubmittedSource is not null && result.Item?.Payments.Any(payment => payment.Date is not null) == true;
            RefreshUntyped = SavedItem is { Item.TypeName: null, Item.TypeRejection: null };
        }
        return Partial("_IntakeFeedback", this);
    }

    private RedirectToPageResult RedirectToReceipt(Guid id) =>
        RedirectToPage(pageName: "/Index", pageHandler: null, routeValues: new { submitted = id }, fragment: "intake-feedback");

    private async Task<UntypedItems> LoadUntypedAsync(CancellationToken cancellationToken, Guid? submitted = null, RefusedType? refused = null)
    {
        var untyped = await (from item in database.Items
                             join source in database.Sources on item.SourceId equals source.Id
                             where item.TypeName == null && item.TypeRejection == null && !source.SavedAnswerCitations.Any()
                             orderby source.IntakeAt descending, source.Id
                             select new UntypedItem(item.SourceId, item.Title, source.IntakeAt, source.Note != null,
                                 database.Events.Count(e => e.SourceId == item.SourceId && e.Date != null),
                                 database.Payments.Count(p => p.SourceId == item.SourceId && p.Date != null && p.Amount != null),
                                 database.TypeSuggestions.Where(suggestion => suggestion.SourceId == item.SourceId)
                                     .Select(suggestion => new ItemType(suggestion.Name, suggestion.Description)).SingleOrDefault())).ToListAsync(cancellationToken);
        return new(untyped, await types.LoadCatalogAsync(cancellationToken), submitted, refused, database.IsOwner);
    }

    private async Task LoadHomeAsync(CancellationToken cancellationToken, string? month = null, string? day = null, Guid? submitted = null,
        bool tooLarge = false, RefusedType? refused = null, Guid? justPaid = null, int? shown = null, bool sharedHidden = false)
    {
        // Read beside the database queries, so a slow answer adds as little waiting as possible.
        var showsBackup = database.IsOwner && (!Request.Headers.TryGetValue(RegionHeader, out var requested) || requested == "page");
        var backup = showsBackup ? backupStatus.FindAsync(cancellationToken) : null;

        Untyped = await LoadUntypedAsync(cancellationToken, submitted, refused);
        if (gmailProofSettings.Enabled is not null && Mail.GmailProof.Owner(HttpContext) is { } owner)
        {
            // Another card's request must not use up the outcome.
            var showsProof = !Request.Headers.TryGetValue(RegionHeader, out var region) || region == "gmail-proof" || region == "page";
            GmailProof = new(await gmailProofChecks.FindAsync(owner, cancellationToken), clock.GetUtcNow(),
                showsProof ? TempData[Mail.GmailProof.OutcomeKey] as string : null);
        }

        var today = HomeCalendar.WarsawDay(clock.GetUtcNow());
        var items = await DatedEvents().ToListAsync(cancellationToken);
        var paid = justPaid is { } paidId
            ? await database.Payments.Where(payment => payment.Id == paidId && payment.IsPaid)
                .Select(payment => new PaidConfirmation(payment.Id, payment.Title, payment.Date))
                .SingleOrDefaultAsync(cancellationToken)
            : null;
        Payments = new(today, await VisiblePayments.Ordered(database, onlyDue: true)
            .Select(match => new UpcomingPayment(match.Payment, match.Payment.Date.GetValueOrDefault(), match.IsNote))
            .ToListAsync(cancellationToken), paid, AnnounceConfirmation: !IsPaymentRegionRequest);

        EventView? justAdded = null;
        if (tooLarge)
        {
            Notice = OversizedIntakeProblem;
        }
        else if (submitted is { } id)
        {
            var status = await LoadIntakeNoticeAsync(id, cancellationToken);
            if (status == SourceStatus.Succeeded || SavedItem is not null)
            {
                justAdded = JumpTarget(items, id, today);
                if (justAdded is not null)
                {
                    IntakeJump = JumpTo(items, justAdded);
                    if (month is null && day is null)
                    {
                        day = HomeCalendar.IsoDate(justAdded.Date);
                        shown = Math.Max(shown.GetValueOrDefault(), HomeCalendar.PositionFromItsDay(items, justAdded, sharedHidden));
                    }
                }
            }
        }
        Calendar = new HomeCalendar(today, month, day, items, justAdded, shown, sharedHidden);
        AskCard = await WithFileStatusAsync(new(), today, cancellationToken);
        Backup = backup is null ? null : await backup;
    }

    private IQueryable<EventView> DatedEvents() =>
        from item in database.Events
        join source in database.Sources on item.SourceId equals source.Id
        where item.Date.HasValue
        orderby item.Date, item.Time, source.IntakeAt, item.Id
        select new EventView(item.SourceId, item.Title, item.Date.GetValueOrDefault(), item.Time, source.IntakeAt, source.Note != null)
        {
            Id = item.Id,
            EndDate = item.EndDate,
            HasDetails = true,
            Sharing = !source.IsShared ? EventSharing.Private
                : database.OwnedSources.Any(owned => owned.Id == source.Id) ? EventSharing.ByViewer : EventSharing.ByOther,
        };

    private static EventView? JumpTarget(IReadOnlyList<EventView> items, Guid sourceId, DateOnly today) =>
        items.FirstOrDefault(item => item.SourceId == sourceId && item.Date >= today) ?? items.FirstOrDefault(item => item.SourceId == sourceId);

    /// <summary>The link opens a list that shows shared events, whatever the current view hides.</summary>
    private static EventJump JumpTo(IReadOnlyList<EventView> items, EventView target) =>
        new(target, HomeCalendar.PositionFromItsDay(items, target, sharedHidden: false));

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

public sealed record EventJump(EventView Event, int Position)
{
    public string Href => $"/?month={HomeCalendar.MonthQuery(Event.Date)}&day={HomeCalendar.IsoDate(Event.Date)}&shown={Position}&submitted={Event.SourceId:D}#{HomeCalendar.NewEventAnchor}";
}

public sealed record Problem(string Title, string Body, string Path, Guid? SourceId = null, string? Detail = null, bool IsNote = false, bool CheckSavedItems = false, bool ShowNoEvent = true);

public sealed record UpcomingPayments(DateOnly Today, IReadOnlyList<UpcomingPayment> Items, PaidConfirmation? JustPaid = null, bool AnnounceConfirmation = true);

public sealed record PaidConfirmation(Guid Id, string Title, DateOnly? Due);

public sealed record UpcomingPayment(Payment Payment, DateOnly Due, bool IsNote)
{
    public string SourceLink => IsNote ? $"/notes/{Payment.SourceId:D}" : $"/sources/{Payment.SourceId:D}";
}

public sealed record SavedItemNotice(ItemFacts Item, bool IsUncertain, int EventCount, int PaymentCount)
{
    public string TypeLabel => LabelFor(Item);

    internal static string LabelFor(ItemFacts? item, bool isSavedAnswer = false) => item?.TypeRejection is not null ? "Typ odrzucony"
        : item?.TypeName ?? (isSavedAnswer ? ItemsModel.SavedAnswer : ItemsModel.NoType);
}
