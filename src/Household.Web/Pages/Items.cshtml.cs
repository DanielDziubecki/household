using System.Globalization;
using Household.Web.Calendar;
using Household.Web.Data;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Household.Web.Pages;

public sealed class ItemsModel(HouseholdDbContext database) : PageModel
{
    private static readonly CultureInfo Polish = CultureInfo.GetCultureInfo("pl-PL");

    public const string NoType = "Bez typu";
    public const string SavedAnswer = "Zapisana odpowiedź";
    public IReadOnlyList<SavedRow> Rows { get; private set; } = [];
    public IReadOnlyList<string> StoredTypes { get; private set; } = [];
    public bool HasSources { get; private set; }
    public string SearchText { get; private set; } = "";
    public string SelectedType { get; private set; } = "";
    public bool HasFilters => SelectedType.Length > 0 || !string.IsNullOrWhiteSpace(SearchText);

    public async Task OnGetAsync(string? q, string? type, CancellationToken cancellationToken)
    {
        var saved = await (from source in database.Sources.AsNoTracking()
                           join item in database.Items on source.Id equals item.SourceId into items
                           from item in items.DefaultIfEmpty()
                           orderby source.IntakeAt descending, source.Id
                           select new { source.Id, source.IntakeAt, source.Note, source.Status, source.MediaType, source.PageOutcome, IsSavedAnswer = source.SavedAnswerCitations.Any(), Item = item })
            .ToListAsync(cancellationToken);
        HasSources = saved.Count > 0;
        StoredTypes = saved.Select(row => StoredType(row.Item)).OfType<string>().Distinct()
            .Order(StringComparer.Create(Polish, ignoreCase: true)).ToList();
        SearchText = q ?? "";
        SelectedType = type ?? "";
        var phrase = SearchText.Trim();
        Rows = saved.Where(row => SelectedType.Length == 0 || (StoredType(row.Item) ?? NoType) == SelectedType)
            .Where(row => phrase.Length == 0 || Contains(row.Item?.Title, phrase) || Contains(row.Item?.Summary, phrase)
                || Contains(row.Note, phrase) || row.Item?.ReadOtherFacts().People.Any(person => Contains(person, phrase)) == true)
            .Select(row => new SavedRow(row.Id, row.IntakeAt, row.Note is not null, row.IsSavedAnswer, row.Item,
                ReadingStatus.ForSavedSource(row.Status, row.MediaType, row.Item is not null, row.PageOutcome))).ToList();
    }

    private static string? StoredType(ItemFacts? item) => item?.TypeRejection is null ? item?.TypeName : null;

    private static bool Contains(string? field, string phrase) => field?.Contains(phrase, StringComparison.OrdinalIgnoreCase) == true;

    public static string MonthName(DateOnly month) => month.ToString("MMMM", Polish);

    public sealed record SavedRow(Guid Id, DateTimeOffset IntakeAt, bool IsNote, bool IsSavedAnswer, ItemFacts? Item, ReadingStatus? Status)
    {
        public string Title => Item?.Title ?? "Bez tytułu";
        public string TypeLabel => SavedItemNotice.LabelFor(Item, IsSavedAnswer);
        public bool LacksType => StoredType(Item) is null && !IsSavedAnswer;
        public DateOnly Month
        {
            get
            {
                var day = HomeCalendar.WarsawDay(IntakeAt);
                return new DateOnly(day.Year, day.Month, 1);
            }
        }
    }
}
