using Household.Web.Ask;

namespace Household.Web.Data;

// The native vector column is managed by the search migration and accessed with parameterized SQL.
public sealed record AskSearchChunk(Guid SourceId, EvidenceField Field, int Ordinal, byte[] Freshness, string Model);
