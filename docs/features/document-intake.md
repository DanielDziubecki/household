# Document intake, calendar and payments on Home

## Role
Home accepts one PDF, image or typed note, keeps the original, and shows confirmed source-linked calendar events and dated unpaid payments (including overdue ones) in due-date order, or a Polish explanation. Item detail shows the extracted type and facts, including payments and uncertainty reasons.

## How to get there
- `src/Household.Web/Pages/Index.cshtml(.cs)`: intake, notices, and the ordered calendar event/source read. `Note.cshtml(.cs)` shows saved notes without interpreting markup.
- `src/Household.Web/Calendar/HomeCalendar.cs` and `Pages/_HomeCalendar.cshtml`: the Warsaw seven-day window and browsable month grid and list; `wwwroot/`: calendar styles, design tokens, and browser-local theme.
- `src/Household.Web/Pages/_UpcomingPayments.cshtml` and `wwwroot/payments.css`: the payments card. `IndexModel` loads it for every Home render and `OnPostPaidAsync` sets `Payment.IsPaid`.
- `src/Household.Web/Pages/Item.cshtml(.cs)`: `/items/{id}` shows saved facts and links back to the original.
- `src/Household.Web/Extraction/DocumentFormat.cs`: content checks and media types. `IEventExtractor` is the substitution boundary; `OpenRouterEventExtractor` owns routing, `BuiltInItemTypes` is the catalog, and `ItemOutput` validates and normalizes the model result.
- `src/Household.Web/Data/SourceStore.cs`: source identity, exclusivity and readback. `HouseholdDbContext.cs` and `Data/Migrations/` define the source, item facts, event and payment schema. `Program.cs` serves `/sources/{id}`.

## How to verify
- `make check`: PostgreSQL-backed `HomeCalendarTests`, `HomePaymentTests`, `IntakeFormatsTests`, `PngIntakeTests`, `OpenRouterIntakeTests`, `ItemExtractionTests`, and `SourceStorageTests` in `tests/Household.Tests/`.
- `README.md`: Compose, the real-provider walk, and the test-only Home at 375 px without a credential.

## Keep in mind
- Save the original first and anchor relative dates to the saved instant in Europe/Warsaw. Facts, related records and extraction status are saved together; an event without a confirmed date stays out of the calendar.
- PdfPig's lenient mode turns a missing page object into a blank page, so a page count or a loaded page alone does not prove a PDF is readable.
- PDFs use OpenRouter's native engine. Never relax either routing flag and never log source bytes, model payloads, or credentials.
