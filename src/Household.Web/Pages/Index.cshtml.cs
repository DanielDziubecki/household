using System.Globalization;
using Household.Web.Data;
using Household.Web.Extraction;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Household.Web.Pages;

public sealed class IndexModel(HouseholdDbContext database, SourceStore sources, IEventExtractor extractor, TimeProvider clock) : PageModel
{
    private static readonly CultureInfo Polish = CultureInfo.GetCultureInfo("pl-PL");
    private static readonly TimeZoneInfo Warsaw = TimeZoneInfo.FindSystemTimeZoneById("Europe/Warsaw");

    public DateOnly Today { get; private set; }
    public EventView? Nearest { get; private set; }
    public IReadOnlyList<EventView> Upcoming { get; private set; } = [];
    public IReadOnlyList<EventView> Past { get; private set; } = [];
    public EventView? JustAdded { get; private set; }
    public Problem? Notice { get; private set; }

    public async Task OnGetAsync(Guid? submitted, bool tooLarge, CancellationToken cancellationToken)
    {
        await LoadEventsAsync(cancellationToken);
        if (tooLarge)
        {
            Notice = Unreadable("Plik przekracza 10 MiB.");
            return;
        }
        if (submitted is not { } id)
        {
            return;
        }

        var status = await database.Sources.Where(item => item.Id == id)
            .Select(item => (SourceStatus?)item.Status).SingleOrDefaultAsync(cancellationToken);
        if (status == SourceStatus.Succeeded)
        {
            JustAdded = AllEvents().FirstOrDefault(item => item.SourceId == id);
        }
        else if (status.HasValue)
        {
            Notice = ForExtraction(status.Value, id);
        }
    }

    public async Task<IActionResult> OnPostAsync(IFormFile? file, CancellationToken cancellationToken)
    {
        var intake = clock.GetUtcNow();
        if (file is null || file.Length == 0 || file.Length > DocumentFormat.MaxBytes)
        {
            Notice = Unreadable(file?.Length > DocumentFormat.MaxBytes ? "Plik przekracza 10 MiB." : null);
            await LoadEventsAsync(cancellationToken);
            return Page();
        }

        var bytes = new byte[checked((int)file.Length)];
        await using var stream = file.OpenReadStream();
        await stream.ReadExactlyAsync(bytes, cancellationToken);
        var mediaType = DocumentFormat.ReadMediaType(bytes, out var tooManyPixels);
        if (mediaType is null)
        {
            Notice = Unreadable(tooManyPixels ? "Zdjęcie przekracza 20 megapikseli." : null);
            await LoadEventsAsync(cancellationToken);
            return Page();
        }

        var source = await sources.SaveAsync(bytes, mediaType, null, intake, cancellationToken);
        var result = await extractor.ExtractAsync(bytes, mediaType, WarsawDay(source.IntakeAt), cancellationToken);
        source.Status = result.Status;
        if (result is { Status: SourceStatus.Succeeded, Event: { } item })
        {
            database.Events.Add(new CalendarEvent(source.Id, item.Title, item.Date, item.Time));
        }
        await database.SaveChangesAsync(cancellationToken);
        return RedirectToPage(new { submitted = source.Id });
    }

    public string TodayLabel => Today.ToString("dddd, d MMMM yyyy", Polish);
    public static string IsoDate(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    public static string EventDay(EventView item) => item.Date.ToString("d MMMM", Polish);
    public static string Weekday(EventView item) => item.Date.ToString("dddd", Polish);
    public static string TimeLabel(EventView item) => item.Time?.ToString("HH:mm", CultureInfo.InvariantCulture) ?? "bez podanej godziny";
    public string DateLabel(EventView item) => item.Date.ToString(item.Date.Year == Today.Year ? "dddd, d MMMM" : "dddd, d MMMM yyyy", Polish);
    public static string DateTimeAttribute(EventView item) => IsoDate(item.Date) + (item.Time is null ? "" : "T" + TimeLabel(item));
    public static string IntakeLabel(EventView item) => TimeZoneInfo.ConvertTime(item.IntakeAt, Warsaw).ToString("d MMMM, H:mm", Polish);

    private static DateOnly WarsawDay(DateTimeOffset instant) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, Warsaw).DateTime);

    private async Task LoadEventsAsync(CancellationToken cancellationToken)
    {
        Today = WarsawDay(clock.GetUtcNow());
        var items = await (from item in database.Events
                           join source in database.Sources on item.SourceId equals source.Id
                           orderby item.Date, item.Time, source.IntakeAt
                           select new EventView(item.SourceId, item.Title, item.Date, item.Time, source.IntakeAt)).ToListAsync(cancellationToken);
        var upcoming = items.Where(item => item.Date >= Today).ToArray();
        Nearest = upcoming.FirstOrDefault();
        Upcoming = upcoming.Skip(1).ToArray();
        Past = items.Where(item => item.Date < Today).Reverse().ToArray();
    }

    private IEnumerable<EventView> AllEvents() => Nearest is { } nearest ? Upcoming.Prepend(nearest).Concat(Past) : Past;

    private static Problem Unreadable(string? detail) => new("Nie można odczytać pliku",
        "Plik jest uszkodzony, zabezpieczony hasłem albo ma nieobsługiwany format. Obsługujemy PDF, PNG, JPG i WebP. Nie został zapisany ani nigdzie wysłany. Wybierz inny plik.",
        "M14 3H7a2 2 0 0 0-2 2v14a2 2 0 0 0 2 2h10a2 2 0 0 0 2-2V8z M14 3v5h5M9.8 12l4.4 4.4M14.2 12l-4.4 4.4", Detail: detail);

    private static Problem? ForExtraction(SourceStatus status, Guid id) => status switch
    {
        SourceStatus.MissingKey => new("Brakuje klucza OpenRouter",
            "Plik jest zapisany, ale bez klucza aplikacja nie może go odczytać. Dodaj klucz w lokalnej konfiguracji według README, uruchom aplikację ponownie i prześlij plik jeszcze raz.",
            "M12.5 15.5a4.5 4.5 0 1 1-9 0 4.5 4.5 0 0 1 9 0z M11.3 12.2l8.2-8.2M16 7.5l3 3", id),
        SourceStatus.NoEligibleRoute => new("Żaden dostawca nie spełnia wymagań",
            "OpenRouter nie znalazł dla tego modelu dostawcy, który nie przechowuje danych i odpowiada w wymaganym formacie. Sprawdź model i dostawcę w lokalnej konfiguracji albo spróbuj później.",
            "M21 12a9 9 0 1 1-18 0 9 9 0 0 1 18 0z M5.7 5.7l12.6 12.6", id),
        SourceStatus.InvalidOutput => new("Model zwrócił błędną odpowiedź",
            "W odpowiedzi brakowało wymaganych danych albo były w niej błędne wartości, więc została odrzucona. Prześlij plik jeszcze raz.",
            "M12 4 2.8 20h18.4zM12 10v4.5M12 17.2v.1", id),
        SourceStatus.Uncertain => new("Nie ma pewności co do wydarzenia",
            "Z pliku nie da się jednoznacznie odczytać wydarzenia albo jego daty. Prześlij wyraźniejszy plik, w którym widać pełną datę.",
            "M21 12a9 9 0 1 1-18 0 9 9 0 0 1 18 0z M9.5 9.5a2.5 2.5 0 1 1 3.6 2.2c-.8.4-1.1.9-1.1 1.8M12 16.8v.1", id),
        _ => null,
    };
}

public sealed record Problem(string Title, string Body, string Path, Guid? SourceId = null, string? Detail = null);
public sealed record EventView(Guid SourceId, string Title, DateOnly Date, TimeOnly? Time, DateTimeOffset IntakeAt);
