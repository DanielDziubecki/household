# Document intake, calendar and payments on Home

## Role
Home accepts one PDF, image or typed note, keeps the original, and shows confirmed source-linked calendar events and dated unpaid payments (including overdue ones) in due-date order, or a Polish explanation. Item detail shows the extracted type, facts and uncertainty reasons and lets Daniel correct them; an item that fits no type waits on Home as "Bez typu" until Daniel approves a new type or picks an existing one.

## How to get there
- `src/Household.Web/Pages/Index.cshtml(.cs)`: intake, notices, and the ordered calendar event/source read. `Note.cshtml(.cs)` shows saved notes without interpreting markup.
- `src/Household.Web/Calendar/HomeCalendar.cs` and `Pages/_HomeCalendar.cshtml`: the Warsaw seven-day window and browsable month grid and list; `wwwroot/`: calendar styles, design tokens, and browser-local theme.
- `src/Household.Web/Pages/_UpcomingPayments.cshtml` and `wwwroot/payments.css`: the payments card. `IndexModel` loads it for every Home render, shows a one-time confirmation after a paid mark, and handles `Cofnij` on Home.
- `src/Household.Web/Pages/Items.cshtml(.cs)`: `/items` lists every saved source with reading status, text search and a stored-type filter.
- `src/Household.Web/Pages/Item.cshtml(.cs)`: `/items/{id}` shows saved facts or the reading status and links to the original and to `ItemDelete.cshtml(.cs)`, even without extracted facts. `ItemEdit.cshtml(.cs)` and `ItemEditValidation.cs` provide `/items/{id}/edit` for items with facts, using the current type catalog.
- `src/Household.Web/Extraction/DocumentFormat.cs`: content checks and media types. `IEventExtractor` is the substitution boundary; `OpenRouterEventExtractor` owns routing, `TypeCatalog` is the built-in and approved types plus the name rules, and `ItemOutput` validates and normalizes the model result.
- `src/Household.Web/Pages/UntypedItems.cs` and `_UntypedItem(s).cshtml`: the "Wybierz typ" card; its Accept, Approve and Pick handlers are in `Index.cshtml.cs`. `Data/ItemTypeStore.cs` saves an approved type and its assignment together.
- `src/Household.Web/Data/SourceStore.cs`: source identity, exclusivity, readback and permanent deletion via database cascades. `HouseholdDbContext.cs` and `Data/Migrations/` define the source, item facts, event, payment and type catalog schema. `Program.cs` serves `/sources/{id}`.

## How to verify
- `make check`: PostgreSQL-backed `HomeCalendarTests`, `HomePaymentTests`, `IntakeFormatsTests`, `PngIntakeTests`, `OpenRouterIntakeTests`, `ItemExtractionTests`, `ItemCorrectionTests`, `ItemListTests`, `ItemDeletionTests`, `TypeSuggestionTests`, and `SourceStorageTests` in `tests/Household.Tests/`.
- `README.md`: Compose, the real-provider walk and `--browser-check` for Home, saved items and keyboard corrections at 375 px without a credential.

## Keep in mind
- Save the original first and anchor relative dates to the saved instant in Europe/Warsaw. Corrections update facts, existing event and payment rows, and uncertainty status in one save, without touching the original. An event without a confirmed date stays out of the calendar; a paid mark survives unless its date, amount or currency changes.
- Only Daniel's approval adds a type; a suggestion is stored apart and never sent to the model. Typed and "Typ odrzucony" items stay out of the card.
- PdfPig's lenient mode turns a missing page object into a blank page, so a page count or a loaded page alone does not prove a PDF is readable.
- PDFs use OpenRouter's native engine. Never relax either routing flag and never log source bytes, model payloads, or credentials.
