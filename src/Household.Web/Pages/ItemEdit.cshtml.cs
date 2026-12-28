using System.Globalization;
using Household.Web.Calendar;
using Household.Web.Data;
using Household.Web.Extraction;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Household.Web.Pages;

public sealed partial class ItemEditModel(HouseholdDbContext database, ItemTypeStore types) : PageModel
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
    public IReadOnlyList<CalendarEvent> Events { get; private set; } = [];
    public IReadOnlyList<Payment> Payments { get; private set; } = [];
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
        if (await LoadAsync(id, cancellationToken) is not { } source || Item is not { } item)
        {
            return NotFound();
        }

        var form = await Request.ReadFormAsync(cancellationToken);
        var expected = _values.Keys.ToArray();
        foreach (var key in expected)
        {
            _values[key] = form[key].ToString();
        }
        if (expected.Any(key => form[key].Count != 1) ||
            form.Keys.Any(key => key.EndsWith("-id", StringComparison.Ordinal) && !_values.ContainsKey(key)) ||
            OrderByPostedIds("event", Events, row => row.Id) is not { } events ||
            OrderByPostedIds("payment", Payments, row => row.Id) is not { } payments)
        {
            FormError = "Formularz zawiera wpis z innej pozycji. Otwórz go ponownie.";
            return Page();
        }

        // The visible order can change between requests; the submitted IDs still identify the same rows.
        Events = events;
        Payments = payments;
        var corrected = ReadCorrection(item, source);
        if (Errors.Count > 0)
        {
            return Page();
        }

        var typeChanged = item.TypeName != corrected.TypeName || item.TypeRejection != corrected.TypeRejection;
        database.Entry(item).CurrentValues.SetValues(ItemFacts.From(id, corrected));
        foreach (var (index, row) in events.Index())
        {
            var value = corrected.Events[index];
            database.Entry(row).CurrentValues.SetValues(row with { Title = value.Label, Date = value.Date, Time = value.Time, DateReason = value.DateReason });
        }
        foreach (var (index, row) in payments.Index())
        {
            var value = corrected.Payments[index];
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
        if (source.Status != corrected.Status)
        {
            // No need to load or write the original file or note just to change its status.
            var sourceRow = new StoredSource { Id = id, Status = corrected.Status };
            database.Attach(sourceRow).Property(row => row.Status).IsModified = true;
        }
        if (typeChanged &&
            await database.TypeSuggestions.FindAsync([id], cancellationToken) is { } suggestion)
        {
            database.TypeSuggestions.Remove(suggestion);
        }
        await database.SaveChangesAsync(cancellationToken);
        return RedirectToPage("/Item", new { id });
    }

    private List<T>? OrderByPostedIds<T>(string kind, IReadOnlyList<T> rows, Func<T, Guid> id)
    {
        var remaining = rows.ToDictionary(id);
        var ordered = new List<T>(rows.Count);
        for (var index = 0; index < rows.Count; index++)
        {
            if (!Guid.TryParse(Value(Entry(kind, index) + "-id"), out var postedId) || !remaining.Remove(postedId, out var row))
            {
                return null;
            }
            ordered.Add(row);
        }
        return ordered;
    }

    private async Task<SourceInfo?> LoadAsync(Guid id, CancellationToken cancellationToken)
    {
        var saved = await (from facts in database.Items
                           join source in database.Sources on facts.SourceId equals source.Id
                           where facts.SourceId == id
                           select new { Facts = facts, Source = new SourceInfo(source.IntakeAt, source.Status, source.MediaType) })
            .SingleOrDefaultAsync(cancellationToken);
        if (saved is null)
        {
            return null;
        }

        Item = saved.Facts;
        DetailLink = $"/items/{id:D}";
        SourceLink = saved.Source.MediaType is null ? $"/notes/{id:D}" : $"/sources/{id:D}";
        IntakeLabel = HomeCalendar.IntakeLabel(saved.Source.IntakeAt);
        Catalog = await types.LoadCatalogAsync(cancellationToken);
        Facts = Item.ReadOtherFacts();
        Events = await database.Events.Where(row => row.SourceId == id).OrderBy(row => row.Date).ThenBy(row => row.Time)
            .ThenBy(row => row.Id).ToListAsync(cancellationToken);
        Payments = await database.Payments.Where(row => row.SourceId == id).OrderBy(row => row.Date).ThenBy(row => row.Id)
            .ToListAsync(cancellationToken);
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
        _values["type"] = Item?.TypeRejection is not null ? KeepRejected : Item?.TypeName ?? "";
        _values["title"] = Item?.Title ?? "";
        _values["summary"] = Item?.Summary ?? "";
        _values["people"] = string.Join('\n', Facts.People);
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
        foreach (var (index, entry) in Events.Index())
        {
            var key = Entry("event", index);
            _values[key + "-id"] = entry.Id.ToString("D");
            _values[key + "-name"] = entry.Title;
            _values[key + "-date"] = DateText(entry.Date);
            _values[key + "-time"] = TimeText(entry.Time);
        }
        foreach (var (index, payment) in Payments.Index())
        {
            var key = Entry("payment", index);
            _values[key + "-id"] = payment.Id.ToString("D");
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

public sealed record EditField(string Id, string Label, string Value, string? DescribedBy, string? Error, string? Css, int Rows, bool Money);
public sealed record EditError(string Label, string Message);
