using System.Text.Encodings.Web;
using System.Text.Json;

namespace Household.Web.Extraction;

public sealed record ItemType(string Name, string Description);

/// <summary>The types an item can have now: the built-in ones and those Daniel approved.</summary>
public sealed class TypeCatalog(IEnumerable<ItemType> approved)
{
    public const int MaxNameLength = 100;
    public const int MaxDescriptionLength = 500;

    private static readonly string[] ReservedNames = ["Bez typu", "Inne", "Other"];

    public IReadOnlyList<ItemType> Types { get; } = [.. BuiltInItemTypes.All, .. approved];

    public bool Contains(string? name) => Types.Any(type => type.Name == name);

    /// <summary>Finds the type that already uses this name, ignoring case and outer whitespace.</summary>
    public ItemType? FindSameName(string? name) => Types.FirstOrDefault(type => NameKey(type.Name) == NameKey(name));

    /// <summary>Says in Polish why the name can't be added, or returns null when it can.</summary>
    public string? NameProblem(string? name, string duplicateAdvice)
    {
        var cleaned = CleanName(name);
        if (cleaned.Length == 0)
        {
            return "Wpisz nazwę typu.";
        }
        if (cleaned.Length > MaxNameLength)
        {
            return $"Nazwa może mieć najwyżej {MaxNameLength} znaków.";
        }
        if (ReservedNames.FirstOrDefault(reserved => NameKey(reserved) == NameKey(cleaned)) is { } label)
        {
            return $"Nazwy „{label}” nie można użyć. Wpisz nazwę, która mówi, czego dotyczy typ.";
        }
        return FindSameName(cleaned) is { } existing ? $"Typ „{existing.Name}” już istnieje. {duplicateAdvice}" : null;
    }

    public static string? DescriptionProblem(string? description) => CleanDescription(description).Length switch
    {
        0 => "Wpisz krótki opis. Pomaga rozpoznać ten typ w kolejnych dokumentach.",
        > MaxDescriptionLength => $"Opis może mieć najwyżej {MaxDescriptionLength} znaków.",
        _ => null,
    };

    /// <summary>Keeps the text on one line, because each type is one line of the extraction request.</summary>
    public static string CleanDescription(string? text) => string.Join(' ',
        ReplaceControls(text).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    // Keep ordinary internal spaces distinct while making names round-trip through the picker.
    public static string CleanName(string? name) => ReplaceControls(name).Trim();

    public static string NameKey(string? name) => CleanName(name).ToUpperInvariant();

    private static string ReplaceControls(string? text) =>
        string.Concat((text ?? "").Select(character => char.IsControl(character) ? ' ' : character));

    public string Describe() => string.Join('\n', Types.Select(type =>
        $"- \"{JsonEncodedText.Encode(type.Name, JavaScriptEncoder.UnsafeRelaxedJsonEscaping)}\": {CleanDescription(type.Description)}"));
}
