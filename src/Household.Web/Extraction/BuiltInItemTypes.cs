namespace Household.Web.Extraction;

internal static class BuiltInItemTypes
{
    public const string Keepsake = "Zdjęcia i pamiątki";

    public static IReadOnlyList<ItemType> All { get; } =
    [
        new("Rachunki i płatności", "Bills, invoices and household payment notices."),
        new("Umowy", "Agreements and obligations not better described by another type."),
        new("Ubezpieczenia", "Insurance policies, premiums and claims."),
        new("Gwarancje i zakupy", "Purchases, receipts, returns and warranties."),
        new("Zdrowie", "People's medical or dental visits, referrals, prescriptions and health records. Not animals."),
        new("Szkoła i przedszkole", "School and preschool notices, meetings, trips and forms."),
        new("Samochód", "Vehicle registration, inspections, service and repairs."),
        new("Dom i naprawy", "Home maintenance, renovations and repairs."),
        new("Urzędy i podatki", "Official correspondence, filings and taxes."),
        new("Podróże", "Trip arrangements, bookings, tickets and itineraries."),
        new(Keepsake, "A photo with no document or matter in it (such as a family memory). A photo about a matter outside the catalog is not a keepsake."),
    ];
}
