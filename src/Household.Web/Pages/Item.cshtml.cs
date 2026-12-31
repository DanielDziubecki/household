using System.Globalization;
using Household.Web.Calendar;
using Household.Web.Data;
using Household.Web.Push;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Household.Web.Pages;

public sealed class ItemModel(HouseholdDbContext database, SourceStore sources, TimeProvider clock, SharedEventAlerts alerts) : PageModel
{
    private const string JustSharedKey = "JustSharedItem";
    private static readonly CultureInfo Polish = CultureInfo.GetCultureInfo("pl-PL");
    private int _year;

    public ItemFacts? Item { get; private set; }
    public OtherFacts Facts { get; private set; } = new([], [], []);
    public IReadOnlyList<CalendarEvent> Events { get; private set; } = [];
    public IReadOnlyList<Payment> Payments { get; private set; } = [];
    public ReadingStatus? Status { get; private set; }
    public string? AskFileReason { get; private set; }
    public SharingPanel? Sharing { get; private set; }
    public bool CanDelete { get; private set; }
    public bool IsSavedAnswer { get; private set; }
    public bool IsNote { get; private set; }
    /// <summary>The note's page or facts may still be being read in the background.</summary>
    public bool IsLinkPending { get; private set; }
    /// <summary>The note's page could not be read, so any extracted facts come from the note's own text.</summary>
    public bool IsPageUnread { get; private set; }
    public bool HasUncertainFacts { get; private set; }
    public bool IsMissing { get; private set; }
    /// <summary>A saved answer, or an item whose reading left no facts, keeps the narrow page led by its original.</summary>
    public bool IsSimple => Item is null || IsSavedAnswer;
    /// <summary>An ordinary item also says what was not found; a saved answer shows only what was added by hand.</summary>
    public bool ShowsEmptySections => !IsSimple;
    public bool HasFacts => Facts.People.Count + Facts.Dates.Count + Facts.Amounts.Count > 0;
    public bool HasLongTitle => IsSavedAnswer && Title.Length > 80;
    public string Title => Item?.Title ?? "Bez tytułu";
    public Guid SourceId { get; private set; }
    public string SourceLink { get; private set; } = "";
    public string EditLink { get; private set; } = "";
    public DateTimeOffset IntakeAt { get; private set; }
    public string IntakeLabel => HomeCalendar.IntakeLabel(IntakeAt);

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken cancellationToken)
    {
        var owned = database.OwnedSources;
        var saved = await (from source in database.Sources.AsNoTracking()
                           where source.Id == id
                           join item in database.Items on source.Id equals item.SourceId into items
                           from item in items.DefaultIfEmpty()
                           select new
                           {
                               Facts = item,
                               source.IntakeAt,
                               source.Status,
                               source.MediaType,
                               source.PageOutcome,
                               AskOutcome = database.AskFileTexts.Where(file => file.SourceId == source.Id)
                                   .Select(file => (FileTextOutcome?)file.Outcome).SingleOrDefault(),
                               IsNote = source.Note != null,
                               IsSavedAnswer = source.SavedAnswerCitations.Any(),
                               source.IsShared,
                               IsOwned = owned.Any(row => row.Id == source.Id),
                           })
            .SingleOrDefaultAsync(cancellationToken);
        if (saved is null)
        {
            IsMissing = true;
            Response.StatusCode = StatusCodes.Status404NotFound;
            return Page();
        }

        SourceId = id;
        CanDelete = saved.IsOwned;
        IsSavedAnswer = saved.IsSavedAnswer;
        if (saved.IsOwned && !IsSavedAnswer)
        {
            Sharing = new(id, saved.IsShared, JustChanged: TempData[JustSharedKey] is Guid changed && changed == id);
        }
        Item = saved.Facts;
        AskFileReason = saved.AskOutcome switch
        {
            FileTextOutcome.Unreadable => "Nie znaleziono w nim czytelnego tekstu.",
            FileTextOutcome.Invalid => "Nie udało się go odczytać w całości, więc nic z tego odczytu nie jest używane.",
            FileTextOutcome.Interrupted => "Odczyt został przerwany i nie będzie powtórzony.",
            _ => null,
        };
        Status = ReadingStatus.ForSavedSource(saved.Status, saved.MediaType, Item is not null, saved.PageOutcome);
        IsLinkPending = Status?.IsReadingLink == true;
        IsPageUnread = !IsLinkPending && saved.PageOutcome == PageOutcome.Failed;
        HasUncertainFacts = Item is not null && saved.Status == SourceStatus.Uncertain;
        IsNote = saved.IsNote;
        SourceLink = IsNote ? $"/notes/{id:D}" : $"/sources/{id:D}";
        EditLink = $"/items/{id:D}/edit";
        IntakeAt = saved.IntakeAt;
        _year = HomeCalendar.WarsawDay(clock.GetUtcNow()).Year;
        if (Item is not null)
        {
            Facts = Item.ReadOtherFacts();
        }
        Events = await database.Events.Where(row => row.SourceId == id).OrderBy(row => row.Date).ThenBy(row => row.Time)
            .ThenBy(row => row.Id).ToListAsync(cancellationToken);
        Payments = await database.Payments.Where(row => row.SourceId == id).OrderBy(row => row.Date).ThenBy(row => row.Id)
            .ToListAsync(cancellationToken);
        return Page();
    }

    public async Task<IActionResult> OnPostUndoPaidAsync([FromRoute] Guid id, [FromForm] Guid paymentId, CancellationToken cancellationToken)
    {
        var updated = await database.Payments.Where(payment => payment.SourceId == id && payment.Id == paymentId)
            .ExecuteUpdateAsync(update => update.SetProperty(payment => payment.IsPaid, false), cancellationToken);
        if (updated == 0)
        {
            return NotFound();
        }

        return RedirectToPage("/Item", pageHandler: null, routeValues: new { id }, fragment: $"payment-{paymentId:D}");
    }

    public async Task<IActionResult> OnPostShareAsync([FromRoute] Guid id, [FromForm] bool? shared, CancellationToken cancellationToken)
    {
        if (shared is not { } requested)
        {
            return BadRequest();
        }
        if (!await sources.SetSharedAsync(id, requested, cancellationToken))
        {
            return NotFound();
        }
        if (requested)
        {
            await alerts.TrySendAsync(id, HttpContext);
        }
        if (Request.Headers[IndexModel.RegionHeader] == "sharing")
        {
            return Partial("_Sharing", new SharingPanel(id, requested, JustChanged: true));
        }

        TempData[JustSharedKey] = id;
        return RedirectToPage("/Item", pageHandler: null, routeValues: new { id }, fragment: "sharing");
    }

    public string Day(DateOnly date) => date.ToString(date.Year == _year ? "d MMMM" : "d MMMM yyyy", Polish);
    public static string Weekday(DateOnly date) => date.ToString("dddd", Polish);
    public static string TimeLabel(TimeOnly time) => time.ToString("HH:mm", CultureInfo.InvariantCulture);
    public static string DateTimeAttribute(DateOnly date, TimeOnly? time) => HomeCalendar.IsoDate(date) + (time is { } known ? "T" + TimeLabel(known) : "");
    public static string FullDate(DateOnly date, TimeOnly? time) => date.ToString("d MMMM yyyy", Polish) + (time is { } known ? ", " + TimeLabel(known) : "");

    public static string Amount(decimal amount, string? currency) => amount.ToString("#,0.00##########################", Polish).Replace(' ', '\u00a0')
        + "\u00a0" + (currency == "PLN" ? "zł" : currency);
}

public sealed record SharingPanel(Guid SourceId, bool IsShared, bool JustChanged);
