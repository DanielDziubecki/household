namespace Household.Web.Extraction;

internal static class BuiltInItemTypes
{
    public const string Keepsake = "Zdjęcia i pamiątki";

    private static readonly (string Name, string Description)[] Catalog =
    [
        ("Rachunki i płatności", "Bills, invoices and household payment notices."),
        ("Umowy", "Agreements and obligations not better described by another type."),
        ("Ubezpieczenia", "Insurance policies, premiums and claims."),
        ("Gwarancje i zakupy", "Purchases, receipts, returns and warranties."),
        ("Zdrowie", "People's medical or dental visits, referrals, prescriptions and health records. Not animals."),
        ("Szkoła i przedszkole", "School and preschool notices, meetings, trips and forms."),
        ("Samochód", "Vehicle registration, inspections, service and repairs."),
        ("Dom i naprawy", "Home maintenance, renovations and repairs."),
        ("Urzędy i podatki", "Official correspondence, filings and taxes."),
        ("Podróże", "Trip arrangements, bookings, tickets and itineraries."),
        (Keepsake, "A photo with no document or matter in it (such as a family memory). A photo about a matter outside the catalog is not a keepsake."),
    ];

    public static bool Contains(string name) => Catalog.Any(type => type.Name == name);

    public static string Describe() => string.Join('\n', Catalog.Select(type => $"- {type.Name}: {type.Description}"));
}
