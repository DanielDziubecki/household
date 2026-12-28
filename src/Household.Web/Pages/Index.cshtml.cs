using System.Text;
using Household.Web.Calendar;
using Household.Web.Data;
using Household.Web.Extraction;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Household.Web.Pages;

public sealed class IndexModel(HouseholdDbContext database, SourceStore sources, IEventExtractor extractor, TimeProvider clock) : PageModel
{
    public static Problem MixedIntakeProblem { get; } = new("Wybierz plik albo notatkę",
        "Naraz można dodać tylko jedno z nich. Nic nie zostało zapisane ani wysłane. Notatka jest nadal w polu: dodaj ją teraz albo ją usuń i wybierz plik ponownie.",
        "M8 8h12v12H8zM16 8V4H4v12h4", ReturnToForm: true);

    public HomeCalendar Calendar { get; private set; } = new(default, null, [], null);
    public UpcomingPayments Payments { get; private set; } = new(default, []);
    public Problem? Notice { get; private set; }
    public string? NoteText { get; private set; }
    public SavedItemNotice? SavedItem { get; private set; }

    public Task OnGetAsync(Guid? submitted, bool tooLarge, string? month, CancellationToken cancellationToken) =>
        LoadHomeAsync(cancellationToken, month, submitted, tooLarge);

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

            var savedNote = await sources.SaveAsync(null, null, note, intake, cancellationToken);
            return await ExtractAsync(savedNote, Encoding.UTF8.GetBytes(note), "text/plain", cancellationToken);
        }

        if (file is null)
        {
            return await RejectAsync(new("Nie ma czego dodać",
                "Notatka jest pusta i nie wybrano pliku. Wpisz, co i kiedy się odbędzie, albo wybierz plik.",
                "M4 20h4L19 9l-4-4L4 16zM12.5 7.5l4 4", ReturnToForm: true), cancellationToken);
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
        return await ExtractAsync(source, bytes, mediaType, cancellationToken);
    }

    public async Task<IActionResult> OnPostPaidAsync(Guid id, CancellationToken cancellationToken)
    {
        await database.Payments.Where(payment => payment.Id == id)
            .ExecuteUpdateAsync(update => update.SetProperty(payment => payment.IsPaid, true), cancellationToken);
        return LocalRedirect("/#payments");
    }

    private async Task<IActionResult> RejectAsync(Problem problem, CancellationToken cancellationToken)
    {
        Notice = problem;
        await LoadHomeAsync(cancellationToken);
        return Page();
    }

    private async Task<IActionResult> ExtractAsync(StoredSource source, byte[] bytes, string mediaType, CancellationToken cancellationToken)
    {
        var result = await extractor.ExtractAsync(bytes, mediaType, HomeCalendar.WarsawDay(source.IntakeAt), cancellationToken);
        source.Status = result.Status;
        if (result.Item is { } item)
        {
            database.Items.Add(ItemFacts.From(source.Id, item));
            database.Events.AddRange(item.Events.Select(fact => new CalendarEvent(Guid.NewGuid(), source.Id,
                fact.Label, fact.Date, fact.Time, fact.DateReason)));
            database.Payments.AddRange(item.Payments.Select(fact => new Payment(Guid.NewGuid(), source.Id,
                fact.Label, fact.Date, fact.DateReason, fact.Amount, fact.Currency, fact.AmountReason)));
        }
        await database.SaveChangesAsync(cancellationToken);
        return RedirectToPage(new { submitted = source.Id });
    }

    private async Task LoadHomeAsync(CancellationToken cancellationToken, string? month = null, Guid? submitted = null, bool tooLarge = false)
    {
        var today = HomeCalendar.WarsawDay(clock.GetUtcNow());
        var items = await (from item in database.Events
                           join source in database.Sources on item.SourceId equals source.Id
                           where item.Date.HasValue
                           orderby item.Date, item.Time, source.IntakeAt, item.Id
                           select new EventView(item.SourceId, item.Title, item.Date.GetValueOrDefault(), item.Time, source.IntakeAt, source.Note != null)
                           {
                               Id = item.Id,
                               HasDetails = database.Items.Any(facts => facts.SourceId == item.SourceId),
                           }).ToListAsync(cancellationToken);
        Payments = new(today, await (from payment in database.Payments
                                     join source in database.Sources on payment.SourceId equals source.Id
                                     where !payment.IsPaid && payment.Date.HasValue
                                     orderby payment.Date, source.IntakeAt, payment.Id
                                     select new UpcomingPayment(payment, payment.Date.GetValueOrDefault(), source.Note != null))
            .ToListAsync(cancellationToken));

        EventView? justAdded = null;
        if (tooLarge)
        {
            Notice = Unreadable("Plik przekracza 10 MiB.");
        }
        else if (submitted is { } id)
        {
            var source = await database.Sources.Where(item => item.Id == id)
                .Select(item => new { item.Status, item.MediaType, item.Note }).SingleOrDefaultAsync(cancellationToken);
            if (source is { Status: SourceStatus.Succeeded or SourceStatus.Uncertain })
            {
                SavedItem = await database.Items.Where(item => item.SourceId == id)
                    .Select(item => new SavedItemNotice(item, source.Status == SourceStatus.Uncertain,
                        database.Events.Count(e => e.SourceId == id && e.Date != null),
                        database.Payments.Count(p => p.SourceId == id && p.Date != null && p.Amount != null)))
                    .SingleOrDefaultAsync(cancellationToken);
                if (source.Status == SourceStatus.Succeeded || SavedItem is not null)
                {
                    justAdded = items.FirstOrDefault(item => item.SourceId == id && item.Date >= today)
                        ?? items.FirstOrDefault(item => item.SourceId == id);
                }
            }
            if (SavedItem is { IsUncertain: true, EventCount: 0, PaymentCount: 0 })
            {
                // Nothing confirmed was added, so a note can be completed and sent again without duplicates.
                NoteText = source?.Note;
            }
            else if (SavedItem is null && source is not null && source.Status != SourceStatus.Succeeded)
            {
                NoteText = source.Note;
                if (ForExtraction(source.Status, id, source.MediaType) is { } problem)
                {
                    Notice = problem with { IsNote = source.Note is not null };
                }
            }
        }
        Calendar = new HomeCalendar(today, month, items, justAdded);
    }

    private static Problem Unreadable(string? detail) => new("Nie można odczytać pliku",
        "Plik jest uszkodzony, zabezpieczony hasłem albo ma nieobsługiwany format. Obsługujemy PDF, PNG, JPG i WebP. Nie został zapisany ani nigdzie wysłany. Wybierz inny plik.",
        "M14 3H7a2 2 0 0 0-2 2v14a2 2 0 0 0 2 2h10a2 2 0 0 0 2-2V8z M14 3v5h5M9.8 12l4.4 4.4M14.2 12l-4.4 4.4", Detail: detail);

    private static Problem? ForExtraction(SourceStatus status, Guid id, string? mediaType) => status switch
    {
        SourceStatus.MissingKey => new("Brakuje klucza OpenRouter",
            mediaType is null
                ? "Notatka jest zapisana, ale bez klucza aplikacja nie może jej odczytać. Dodaj klucz w lokalnej konfiguracji według README, uruchom aplikację ponownie i dodaj notatkę jeszcze raz."
                : "Plik jest zapisany, ale bez klucza aplikacja nie może go odczytać. Dodaj klucz w lokalnej konfiguracji według README, uruchom aplikację ponownie i prześlij plik jeszcze raz.",
            "M12.5 15.5a4.5 4.5 0 1 1-9 0 4.5 4.5 0 0 1 9 0z M11.3 12.2l8.2-8.2M16 7.5l3 3", id),
        SourceStatus.NoEligibleRoute when mediaType == "application/pdf" => new("Natywny odczyt PDF jest niedostępny",
            "Żaden dostawca, który spełnia wymagania, nie może teraz odczytać oryginalnego pliku PDF. Aplikacja nie próbuje wtedy OCR ani dostawców ze słabszą ochroną danych. Spróbuj później albo zmień model lub dostawcę w lokalnej konfiguracji.",
            "M14 3H7a2 2 0 0 0-2 2v14a2 2 0 0 0 2 2h10a2 2 0 0 0 2-2V8z M14 3v5h5M9 14.5h6", id),
        SourceStatus.NoEligibleRoute => new("Żaden dostawca nie spełnia wymagań",
            "OpenRouter nie znalazł dla tego modelu dostawcy, który nie przechowuje danych i odpowiada w wymaganym formacie. Sprawdź model i dostawcę w lokalnej konfiguracji albo spróbuj później.",
            "M21 12a9 9 0 1 1-18 0 9 9 0 0 1 18 0z M5.7 5.7l12.6 12.6", id),
        SourceStatus.InvalidOutput when mediaType == "application/pdf" => new("Nie udało się odczytać tego PDF-a",
            "Natywny odczyt nie mógł przetworzyć tego pliku PDF. Przyczyna nie jest znana. Spróbuj ponownie później albo zmień model lub dostawcę w lokalnej konfiguracji.",
            "M12 4 2.8 20h18.4zM12 10v4.5M12 17.2v.1", id),
        SourceStatus.InvalidOutput => new("Model zwrócił błędną odpowiedź",
            "Odpowiedź była niepełna albo miała nieprawidłową strukturę, więc została odrzucona. " +
            (mediaType is null ? "Treść notatki jest nadal w polu: dodaj ją jeszcze raz." : "Prześlij plik jeszcze raz."),
            "M12 4 2.8 20h18.4zM12 10v4.5M12 17.2v.1", id),
        SourceStatus.Uncertain => new("Nie ma pewności co do wydarzenia",
            mediaType is null
                ? "Z notatki nie da się jednoznacznie odczytać wydarzenia albo jego daty. Jej treść jest nadal w polu: dopisz, co i kiedy się odbędzie, i dodaj ją jeszcze raz."
                : "Z pliku nie da się jednoznacznie odczytać wydarzenia albo jego daty. Prześlij wyraźniejszy plik, w którym widać pełną datę.",
            "M21 12a9 9 0 1 1-18 0 9 9 0 0 1 18 0z M9.5 9.5a2.5 2.5 0 1 1 3.6 2.2c-.8.4-1.1.9-1.1 1.8M12 16.8v.1", id),
        SourceStatus.OpenRouterUnauthorized => new("OpenRouter odrzucił klucz",
            "Sprawdź klucz OpenRouter w lokalnej konfiguracji.",
            "M12.5 15.5a4.5 4.5 0 1 1-9 0 4.5 4.5 0 0 1 9 0z M11.3 12.2l8.2-8.2M16 7.5l3 3M16.5 16l4 4M20.5 16l-4 4", id),
        SourceStatus.OpenRouterInsufficientCredit => new("Brakuje środków w OpenRouter",
            "Doładuj saldo w OpenRouter.",
            "M5 5.5h14a2 2 0 0 1 2 2v9a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-9a2 2 0 0 1 2-2z M3 10h18M6.5 14.5h4", id),
        SourceStatus.OpenRouterRateLimited => new("Przekroczono limit zapytań do OpenRouter",
            "Spróbuj później.",
            "M4.5 18a9 9 0 1 1 15 0 M12 13l4-4", id),
        SourceStatus.OpenRouterTimeout => new("Upłynął czas oczekiwania na odpowiedź OpenRouter",
            "Spróbuj później.",
            "M21 12a9 9 0 1 1-18 0 9 9 0 0 1 18 0z M12 7v5l3.5 2", id),
        SourceStatus.OpenRouterConnectionFailed => new("Nie udało się połączyć z OpenRouter",
            "Sprawdź połączenie z internetem i spróbuj później.",
            "M2.5 9.5a14 14 0 0 1 19 0 M6 13.2a9 9 0 0 1 12 0 M9.3 16.6a4.2 4.2 0 0 1 5.4 0 M12 20v.1 M4 3.5l16 17", id),
        _ => null,
    };
}

public sealed record Problem(string Title, string Body, string Path, Guid? SourceId = null, string? Detail = null, bool ReturnToForm = false, bool IsNote = false);

public sealed record UpcomingPayments(DateOnly Today, IReadOnlyList<UpcomingPayment> Items);

public sealed record UpcomingPayment(Payment Payment, DateOnly Due, bool IsNote)
{
    public string SourceLink => IsNote ? $"/notes/{Payment.SourceId:D}" : $"/sources/{Payment.SourceId:D}";
}

public sealed record SavedItemNotice(ItemFacts Item, bool IsUncertain, int EventCount, int PaymentCount)
{
    public string TypeLabel => Item.TypeRejection is not null ? "Typ odrzucony" : Item.TypeName ?? "Bez typu";
}
