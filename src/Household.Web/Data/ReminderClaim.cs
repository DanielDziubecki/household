namespace Household.Web.Data;

/// <summary>The one day-before reminder an account may get on a Warsaw date. Stored before it is sent and never removed.</summary>
public sealed record ReminderClaim(string AccountKey, DateOnly SendDate);
