using System.Globalization;
using Household.Web.Ask;
using Household.Web.Calendar;
using Household.Web.Data;
using Household.Web.Extraction;
using Household.Web.Push;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Household.Web.Pages;

public sealed partial class ItemEditModel(HouseholdDbContext database, ItemTypeStore types, SharedEventAlerts alerts) : PageModel
{
    private static readonly CultureInfo Polish = CultureInfo.GetCultureInfo("pl-PL");
    // The catalog reserves this name; an empty selection explicitly clears the type instead.
    public const string KeepRejected = "Bez typu";

    public string DetailLink { get; private set; } = "";
    public string SourceLink { get; private set; } = "";
    public string IntakeLabel { get; private set; } = "";
    public ItemFacts? Item { get; private set; }
    public TypeCatalog Catalog { get; private set; } = new([]);
    public OtherFacts Facts { get; private set; } = new([], [], []);
    public IReadOnlyList<DraftRow<CalendarEvent>> Events { get; private set; } = [];
    public IReadOnlyList<DraftRow<Payment>> Payments { get; private set; } = [];
    public Dictionary<string, EditError> Errors { get; } = [];
    public string? FormError { get; private set; }
    private readonly Dictionary<string, string> _values = [];

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken cancellationToken)
    {
        if (await LoadAsync(id, cancellationToken) is null)
        {
            return NotFound();
        }
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(Guid id, CancellationToken cancellationToken)
    {
        if (await LoadAsync(id, cancellationToken) is not { } source)
        {
            return NotFound();
        }

        var form = await Request.ReadFormAsync(cancellationToken);
        if (_values.Keys.Where(key => !key.StartsWith("event-", StringComparison.Ordinal) && !key.StartsWith("payment-", StringComparison.Ordinal))
                .Any(key => form[key].Count != 1) ||
            ReadDraft(form, "event", Events, row => row.Id) is not { } events ||
            ReadDraft(form, "payment", Payments, row => row.Id) is not { } payments)
        {
            FormError = "Formularz zawiera wpis z innej pozycji. Otwórz go ponownie.";
            return Page();
        }

        // Accept posted order, but use the saved IDs (not their positions) for identity and ownership.
        _values.Clear();
        foreach (var (key, value) in form)
        {
            _values[key] = value.ToString();
        }
        Events = events;
        Payments = payments;
        var corrected = ReadCorrection(source);
        if (Errors.Count > 0)
        {
            return Page();
        }

        if (source.MediaType is not null)
        {
            await FileAnswerEvidence.RememberReplacedAsync(database, id, events.Select(row => row.Existing).OfType<CalendarEvent>(),
                payments.Select(row => row.Existing).OfType<Payment>(), Facts, corrected, cancellationToken);
        }
        database.Events.RemoveRange(events.Where(row => row.Removed).Select(row => row.Existing).OfType<CalendarEvent>());
        database.Payments.RemoveRange(payments.Where(row => row.Removed).Select(row => row.Existing).OfType<Payment>());
        foreach (var (draft, value) in events.Where(row => !row.Removed).Zip(corrected.Events))
        {
            var row = draft.Existing;
            var updated = new CalendarEvent(row?.Id ?? Guid.NewGuid(), id, value.Label, value.Date, value.Time, value.DateReason)
            {
                EndDate = value.EndDate,
            };
            if (row is null)
            {
                database.Events.Add(updated);
            }
            else
            {
                database.Entry(row).CurrentValues.SetValues(updated);
            }
        }
        foreach (var (draft, value) in payments.Where(row => !row.Removed).Zip(corrected.Payments))
        {
            if (draft.Existing is not { } row)
            {
                database.Payments.Add(new(Guid.NewGuid(), id, value.Label, value.Date, value.DateReason, value.Amount, value.Currency, value.AmountReason));
                continue;
            }
            var changesPaidValues = row.Date != value.Date || row.Amount != value.Amount || row.Currency != value.Currency;
            var entry = database.Entry(row);
            entry.CurrentValues.SetValues(row with
            {
                Title = value.Label,
                Date = value.Date,
                DateReason = value.DateReason,
                Amount = value.Amount,
                Currency = value.Currency,
                AmountReason = value.AmountReason,
                IsPaid = row.IsPaid && !changesPaidValues,
            });
            if (changesPaidValues)
            {
                entry.Property(payment => payment.IsPaid).IsModified = true;
            }
        }
        if (Item is { } item)
        {
            var typeChanged = item.TypeName != corrected.TypeName || item.TypeRejection != corrected.TypeRejection;
            database.Entry(item).CurrentValues.SetValues(ItemFacts.From(id, corrected));
            if (source.Status != corrected.Status)
            {
                // No need to load or write the original file or note just to change its status.
                var sourceRow = new StoredSource { Id = id, Status = corrected.Status };
                database.Attach(sourceRow).Property(row => row.Status).IsModified = true;
            }
            if (typeChanged && await database.TypeSuggestions.SingleOrDefaultAsync(row => row.SourceId == id, cancellationToken) is { } suggestion)
            {
                database.TypeSuggestions.Remove(suggestion);
            }
        }
        await database.SaveChangesAsync(cancellationToken);
        await alerts.TrySendAsync(id, HttpContext);
        return RedirectToPage("/Item", new { id });
    }

    private static List<DraftRow<T>>? ReadDraft<T>(IFormCollection form, string kind, IReadOnlyList<DraftRow<T>> rows, Func<T, Guid> id) where T : class
    {
        var remaining = rows.Select(row => row.Existing).OfType<T>().ToDictionary(id);
        var slots = new SortedSet<int>();
        foreach (var key in form.Keys.Where(key => key.StartsWith(kind + "-", StringComparison.OrdinalIgnoreCase)))
        {
            var start = kind.Length + 1;
            var end = key.IndexOf('-', start);
            if (end < 0 || !int.TryParse(key.AsSpan(start, end - start), NumberStyles.None, CultureInfo.InvariantCulture, out var slot) ||
                slot < 1 || !key.StartsWith(Entry(kind, slot - 1) + "-", StringComparison.Ordinal))
            {
                return null;
            }
            slots.Add(slot);
        }

        var draft = new List<DraftRow<T>>();
        string[] fields = kind == "event" ? ["name", "date", "time", "end-date"] : ["name", "date", "amount", "currency"];
        foreach (var slot in slots)
        {
            var key = Entry(kind, slot - 1);
            var retained = form[key + "-id"];
            var removed = form[key + "-remove"];
            var isRemoved = removed.Count != 0;
            var identity = isRemoved ? removed : retained;
            if (identity.Count != 1 || (isRemoved && retained.Count != 0) ||
                (!isRemoved && fields.Any(field => form[$"{key}-{field}"].Count != 1)))
            {
                return null;
            }
            T? saved = null;
            if ((isRemoved || identity[0] != "") &&
                (!Guid.TryParseExact(identity[0], "D", out var postedId) || !remaining.Remove(postedId, out saved)))
            {
                return null;
            }
            draft.Add(new(key, saved, isRemoved));
        }
        // Missing a saved row is a stale or incomplete form, never an implicit deletion.
        return remaining.Count == 0 ? draft : null;
    }

    private async Task<SourceInfo?> LoadAsync(Guid id, CancellationToken cancellationToken)
    {
        var saved = await (from source in database.Sources
                           where source.Id == id
                           join item in database.Items on source.Id equals item.SourceId into items
                           from item in items.DefaultIfEmpty()
                           select new { Facts = item, Source = new SourceInfo(source.IntakeAt, source.Status, source.MediaType) })
            .SingleOrDefaultAsync(cancellationToken);
        if (saved is null)
        {
            return null;
        }

        Item = saved.Facts;
        DetailLink = $"/items/{id:D}";
        SourceLink = saved.Source.MediaType is null ? $"/notes/{id:D}" : $"/sources/{id:D}";
        IntakeLabel = HomeCalendar.IntakeLabel(saved.Source.IntakeAt);
        if (Item is not null)
        {
            Catalog = await types.LoadCatalogAsync(cancellationToken);
            Facts = Item.ReadOtherFacts();
        }
        var events = await database.Events.Where(row => row.SourceId == id).OrderBy(row => row.Date).ThenBy(row => row.Time)
            .ThenBy(row => row.Id).ToListAsync(cancellationToken);
        var payments = await database.Payments.Where(row => row.SourceId == id).OrderBy(row => row.Date).ThenBy(row => row.Id)
            .ToListAsync(cancellationToken);
        Events = events.Select((row, index) => new DraftRow<CalendarEvent>(Entry("event", index), row, false)).ToArray();
        Payments = payments.Select((row, index) => new DraftRow<Payment>(Entry("payment", index), row, false)).ToArray();
        FillValues();
        return saved.Source;
    }

    public static string Entry(string kind, int index) => FormattableString.Invariant($"{kind}-{index + 1}");
    public string Value(string key) => _values.GetValueOrDefault(key, "");

    public EditField Field(string id, string label, string? hint = null, string? css = null, int rows = 0, bool money = false)
    {
        var error = Errors.GetValueOrDefault(id)?.Message;
        var described = error is null ? hint : string.Join(' ', new[] { id + "-wrong", hint }.OfType<string>());
        return new(id, label, Value(id), described, error, css, rows, money);
    }

    private void FillValues()
    {
        if (Item is { } item)
        {
            _values["type"] = item.TypeRejection is not null ? KeepRejected : item.TypeName ?? "";
            _values["title"] = item.Title ?? "";
            _values["summary"] = item.Summary ?? "";
            _values["people"] = string.Join('\n', Facts.People);
        }
        foreach (var (index, fact) in Facts.Dates.Index())
        {
            var key = Entry("date", index);
            _values[key] = DateText(fact.Date);
            _values[key + "-time"] = TimeText(fact.Time);
        }
        foreach (var (index, fact) in Facts.Amounts.Index())
        {
            var key = Entry("amount", index);
            _values[key] = AmountText(fact.Amount);
            _values[key + "-currency"] = fact.Currency ?? "";
        }
        foreach (var draft in Events)
        {
            if (draft.Existing is not { } entry)
            {
                continue;
            }
            var key = draft.Key;
            _values[key + "-name"] = entry.Title;
            _values[key + "-date"] = DateText(entry.Date);
            _values[key + "-time"] = TimeText(entry.Time);
            _values[key + "-end-date"] = DateText(entry.EndDate);
        }
        foreach (var draft in Payments)
        {
            if (draft.Existing is not { } payment)
            {
                continue;
            }
            var key = draft.Key;
            _values[key + "-name"] = payment.Title;
            _values[key + "-date"] = DateText(payment.Date);
            _values[key + "-amount"] = AmountText(payment.Amount);
            _values[key + "-currency"] = payment.Currency ?? "";
        }
    }

    private static string DateText(DateOnly? date) => date?.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture) ?? "";
    private static string TimeText(TimeOnly? time) => time is { } known ? ItemModel.TimeLabel(known) : "";
    private static string AmountText(decimal? amount) => amount?.ToString("#,0.00##########################", Polish).Replace('\u00a0', ' ') ?? "";

    private sealed record SourceInfo(DateTimeOffset IntakeAt, SourceStatus Status, string? MediaType);
}

public sealed record DraftRow<T>(string Key, T? Existing, bool Removed) where T : class;

public sealed record EditField(string Id, string Label, string Value, string? DescribedBy, string? Error, string? Css, int Rows, bool Money);
public sealed record EditError(string Label, string Message);
