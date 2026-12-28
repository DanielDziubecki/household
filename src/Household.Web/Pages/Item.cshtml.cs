using System.Globalization;
using Household.Web.Calendar;
using Household.Web.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Household.Web.Pages;

public sealed class ItemModel(HouseholdDbContext database, TimeProvider clock) : PageModel
{
    private static readonly CultureInfo Polish = CultureInfo.GetCultureInfo("pl-PL");
    private int _year;

    public ItemFacts? Item { get; private set; }
    public OtherFacts Facts { get; private set; } = new([], [], []);
    public IReadOnlyList<CalendarEvent> Events { get; private set; } = [];
    public IReadOnlyList<Payment> Payments { get; private set; } = [];
    public ReadingStatus? Status { get; private set; }
    public bool IsNote { get; private set; }
    public bool IsMissing { get; private set; }
    public string Title => Item?.Title ?? "Bez tytułu";
    public Guid SourceId { get; private set; }
    public string SourceLink { get; private set; } = "";
    public DateTimeOffset IntakeAt { get; private set; }
    public string IntakeLabel => HomeCalendar.IntakeLabel(IntakeAt);

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken cancellationToken)
    {
        var saved = await (from source in database.Sources.AsNoTracking()
                           where source.Id == id
                           join item in database.Items on source.Id equals item.SourceId into items
                           from item in items.DefaultIfEmpty()
                           select new { Facts = item, source.IntakeAt, source.Status, source.MediaType, IsNote = source.Note != null })
            .SingleOrDefaultAsync(cancellationToken);
        if (saved is null)
        {
            IsMissing = true;
            Response.StatusCode = StatusCodes.Status404NotFound;
            return Page();
        }

        SourceId = id;
        Item = saved.Facts;
        Status = ReadingStatus.ForSavedSource(saved.Status, saved.MediaType, Item is not null);
        IsNote = saved.IsNote;
        SourceLink = IsNote ? $"/notes/{id:D}" : $"/sources/{id:D}";
        IntakeAt = saved.IntakeAt;
        _year = HomeCalendar.WarsawDay(clock.GetUtcNow()).Year;
        if (Item is not null || saved.Status == SourceStatus.Succeeded)
        {
            Events = await database.Events.Where(row => row.SourceId == id).OrderBy(row => row.Date).ThenBy(row => row.Time)
                .ThenBy(row => row.Id).ToListAsync(cancellationToken);
        }
        if (Item is not null)
        {
            Facts = Item.ReadOtherFacts();
            Payments = await database.Payments.Where(row => row.SourceId == id).OrderBy(row => row.Date).ThenBy(row => row.Id)
                .ToListAsync(cancellationToken);
        }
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

    public string Day(DateOnly date) => date.ToString(date.Year == _year ? "d MMMM" : "d MMMM yyyy", Polish);
    public static string Weekday(DateOnly date) => date.ToString("dddd", Polish);
    public static string TimeLabel(TimeOnly time) => time.ToString("HH:mm", CultureInfo.InvariantCulture);
    public static string DateTimeAttribute(DateOnly date, TimeOnly? time) => HomeCalendar.IsoDate(date) + (time is { } known ? "T" + TimeLabel(known) : "");
    public static string FullDate(DateOnly date, TimeOnly? time) => date.ToString("d MMMM yyyy", Polish) + (time is { } known ? ", " + TimeLabel(known) : "");

    public static string Amount(decimal amount, string? currency) => amount.ToString("#,0.00##########################", Polish).Replace(' ', '\u00a0')
        + "\u00a0" + (currency == "PLN" ? "zł" : currency);
}
