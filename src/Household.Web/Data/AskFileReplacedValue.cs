namespace Household.Web.Data;

internal enum FileFactKind { Time, Date, Amount }

/// <summary>A typed value retired by an item correction, used only to filter the original file's Ask evidence.</summary>
internal sealed record AskFileReplacedValue(Guid SourceId, FileFactKind Kind, string Text, string Qualifier);
