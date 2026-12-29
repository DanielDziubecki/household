namespace Household.Web.Data;

/// <summary>One browser that receives notifications for one account. The push address identifies the browser.</summary>
public sealed record PushSubscription(string Endpoint, string AccountKey, string P256dh, string Auth)
{
    /// <summary>Keeps the push address and keys out of logs.</summary>
    public override string ToString() => nameof(PushSubscription);
}
