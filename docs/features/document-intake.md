# Document intake and calendar Home

## Role
Home accepts one PDF, image or typed note, keeps the original, and shows one source-linked calendar event or a Polish explanation.

## How to get there
- `src/Household.Web/Pages/Index.cshtml(.cs)`: intake, notices, and the ordered calendar event/source read. `Note.cshtml(.cs)` shows saved notes without interpreting markup.
- `src/Household.Web/Calendar/HomeCalendar.cs` and `Pages/_HomeCalendar.cshtml`: the Warsaw seven-day window and browsable month grid and list; `wwwroot/`: calendar styles, design tokens, and browser-local theme.
- `src/Household.Web/Extraction/DocumentFormat.cs`: content checks and media types. `IEventExtractor` is the substitution boundary; `OpenRouterEventExtractor` owns routing and response validation.
- `src/Household.Web/Data/SourceStore.cs`: source identity, exclusivity and readback. `HouseholdDbContext.cs` and `Data/Migrations/`: source and event schema. `Program.cs` serves `/sources/{id}`.

## How to verify
- `make check`: PostgreSQL-backed `HomeCalendarTests`, `IntakeFormatsTests`, `PngIntakeTests`, `OpenRouterIntakeTests`, and `SourceStorageTests` in `tests/Household.Tests/`.
- `README.md`: Compose, the real-provider walk, and the test-only Home at 375 px without a credential.

## Keep in mind
- Save the original first and anchor relative dates to the saved instant in Europe/Warsaw. An event and its success status are saved together.
- PdfPig's lenient mode turns a missing page object into a blank page, so a page count or a loaded page alone does not prove a PDF is readable.
- PDFs use OpenRouter's native engine. Never relax either routing flag and never log source bytes, model payloads, or credentials.
