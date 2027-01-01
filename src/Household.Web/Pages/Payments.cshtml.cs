using Household.Web.Calendar;
using Household.Web.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Household.Web.Pages;

public sealed class PaymentsModel(HouseholdDbContext database, TimeProvider clock) : PageModel
{
    private const string JustPaidKey = "JustPaidPayment";
    private bool IsPaymentRegionRequest => Request.Headers[IndexModel.RegionHeader] == "payments";

    public UpcomingPayments Payments { get; private set; } = new(default, []);

    public Task OnGetAsync(CancellationToken cancellationToken)
    {
        // Only a page visit consumes the confirmation, not a background read of the list.
        var pageVisit = !Request.Headers.TryGetValue(IndexModel.RegionHeader, out var region) || region == "page";
        return LoadPaymentsAsync(cancellationToken, pageVisit && TempData[JustPaidKey] is Guid id ? id : null);
    }

    public Task<IActionResult> OnPostPaidAsync(Guid id, CancellationToken cancellationToken) =>
        ChangePaymentAsync(id, paid: true, cancellationToken);

    public Task<IActionResult> OnPostUndoPaidAsync(Guid id, CancellationToken cancellationToken) =>
        ChangePaymentAsync(id, paid: false, cancellationToken);

    private async Task<IActionResult> ChangePaymentAsync(Guid id, bool paid, CancellationToken cancellationToken)
    {
        var changed = await database.Payments.Where(payment => payment.Id == id && payment.IsPaid != paid)
            .ExecuteUpdateAsync(update => update.SetProperty(payment => payment.IsPaid, paid), cancellationToken);
        if (IsPaymentRegionRequest)
        {
            if (changed == 0)
            {
                return NotFound();
            }
            await LoadPaymentsAsync(cancellationToken, paid ? id : null);
            return Partial("_UpcomingPayments", Payments);
        }
        if (paid && changed > 0)
        {
            TempData[JustPaidKey] = id;
        }
        return LocalRedirect("/payments");
    }

    private async Task LoadPaymentsAsync(CancellationToken cancellationToken, Guid? justPaid = null)
    {
        var today = HomeCalendar.WarsawDay(clock.GetUtcNow());
        var confirmation = justPaid is { } id
            ? await database.Payments.Where(payment => payment.Id == id && payment.IsPaid)
                .Select(payment => new PaidConfirmation(payment.Id, payment.Title, payment.Date))
                .SingleOrDefaultAsync(cancellationToken)
            : null;
        Payments = new(today, await VisiblePayments.Ordered(database, onlyDue: true)
            .Select(match => new UpcomingPayment(match.Payment, match.Payment.Date.GetValueOrDefault(), match.IsNote))
            .ToListAsync(cancellationToken), confirmation, AnnounceConfirmation: !IsPaymentRegionRequest);
    }
}

public sealed record UpcomingPayments(DateOnly Today, IReadOnlyList<UpcomingPayment> Items, PaidConfirmation? JustPaid = null, bool AnnounceConfirmation = true);

public sealed record PaidConfirmation(Guid Id, string Title, DateOnly? Due);

public sealed record UpcomingPayment(Payment Payment, DateOnly Due, bool IsNote)
{
    public string SourceLink => IsNote ? $"/notes/{Payment.SourceId:D}" : $"/sources/{Payment.SourceId:D}";
}
