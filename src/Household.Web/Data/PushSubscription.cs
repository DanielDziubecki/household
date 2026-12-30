namespace Household.Web.Data;

/// <summary>One browser that receives notifications for one account. The push address identifies the browser.</summary>
public sealed record PushSubscription(string Endpoint, string AccountKey, string P256dh, string Auth)
{
    public string? VerifiedEmail { get; init; }

    /// <summary>This browser gets the day-before reminder. Shared-item alerts don't depend on it.</summary>
    public bool RemindersEnabled { get; init; } = true;

    /// <summary>Keeps the push address, keys and email out of logs.</summary>
    public override string ToString() => nameof(PushSubscription);
}
