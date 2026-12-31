using Microsoft.EntityFrameworkCore;

namespace Household.Web.Data;

internal sealed class VisiblePayment
{
    public required Payment Payment { get; init; }
    public bool IsNote { get; init; }
}

internal static class VisiblePayments
{
    // Date, source intake time and payment ID preserve Home's order, even when dates tie.
    public static IQueryable<VisiblePayment> Ordered(HouseholdDbContext database, bool onlyDue) =>
        from payment in database.Payments.AsNoTracking()
        join source in database.Sources on payment.SourceId equals source.Id
        where !onlyDue || (!payment.IsPaid && payment.Date.HasValue)
        orderby payment.Date, source.IntakeAt, payment.Id
        select new VisiblePayment { Payment = payment, IsNote = source.Note != null };
}
