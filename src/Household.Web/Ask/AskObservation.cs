using static Household.Web.Ask.AskEvidence;

namespace Household.Web.Ask;

// Opt-in, in-memory observation for a single evaluation question. Never sent to a page or a logger.
internal sealed class AskObservation
{
    /// <summary>Null when the question was answered before any passages were selected.</summary>
    public IReadOnlyList<Candidate>? Selected { get; set; }
    public IReadOnlyList<Candidate> Sent { get; set; } = [];
    public List<AskProviderCall> Calls { get; } = [];
}

internal readonly record struct AskProviderCall(bool Failed, decimal? Cost);
