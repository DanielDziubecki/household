# Document intake, calendar and payments

## Role
Dodaj accepts one PDF, image or typed note and keeps the original; Kalendarz, the start page, lists events whose rows link to item details.
Płatności lists dated unpaid payments (including overdue ones) in due-date order or shows a Polish explanation.
Item detail shows saved rows, extracted facts and uncertainty reasons and lets Daniel correct them; an item that fits no type waits in Dokumenty as "Bez typu" until Daniel approves a new type or picks an existing one.

## How to get there
- `src/Household.Web/Pages/Add.cshtml(.cs)`: intake and its receipt at `/add`; `Calendar/EventJump.cs` builds the receipt's link to the saved event.
  `Index.cshtml(.cs)` is Kalendarz, and `Data/VisibleEvents.cs` is the ordered event read both pages use.
  `Note.cshtml(.cs)` shows saved notes without interpreting markup.
- `src/Household.Web/Calendar/HomeCalendar.cs` and `Pages/_HomeCalendar.cshtml`: the browsable Warsaw month grid and paged timeline from the selected day share one region.
  `wwwroot/` holds calendar styles and the tokens for Household's single dark appearance.
- `src/Household.Web/Pages/Payments.cshtml(.cs)` loads `_UpcomingPayments.cshtml` at `/payments` and handles the paid and `Cofnij` forms.
  Enhanced submissions replace only the payment region; native submissions redirect to `/payments` and show the paid confirmation once.
- `src/Household.Web/Pages/Items.cshtml(.cs)`: `/items` is Dokumenty: the saved sources visible to the signed-in account with reading status, text search and a stored-type filter, beside the items that wait for a type.
- `src/Household.Web/Pages/Item.cshtml(.cs)`: `/items/{id}` shows saved rows alongside extracted facts or the reading status and links to the original, even without extracted facts.
  Only the item's own account sees the sharing panel (`_Sharing.cshtml`) and the link to `ItemDelete.cshtml(.cs)`, also without extracted facts.
  `ItemEdit.cshtml(.cs)` and `ItemEditValidation.cs` let Daniel add, edit and remove events and payments on any saved item, including when extraction produced no facts; extracted-fact controls use the current type catalog.
- `src/Household.Web/Extraction/DocumentFormat.cs`: content checks and media types.
  `IEventExtractor` is the substitution boundary; `OpenRouterEventExtractor` owns routing, `TypeCatalog` is the built-in and approved types plus the name rules, and `ItemOutput` validates and normalizes the model result.
- `src/Household.Web/Pages/UntypedItems.cs` and `_UntypedItem(s).cshtml`: the "Wybierz typ" card in Dokumenty; its Accept, Approve and Pick handlers are in `Items.cshtml.cs`.
  `PendingTypes.AwaitingType` decides which items wait, for the card and for the count in the navigation.
  `Data/ItemTypeStore.cs` saves an approved type and its assignment together.
- `src/Household.Web/Data/SourceStore.cs`: source identity, exclusivity, readback and permanent deletion via database cascades.
  `HouseholdDbContext.cs` and `Data/Migrations/` define the source, item facts, event, payment and type catalog schema.
  `Program.cs` serves `/sources/{id}`.

## How to verify
- `make check` runs the PostgreSQL-backed tests in `tests/Household.Tests/`.
- `README.md`: Compose, the real-provider walk and `--browser-check` for the pages, saved items and keyboard corrections at 375 px without a credential.

## Keep in mind
- Save the original first and anchor relative dates to the saved instant in Europe/Warsaw.
  Draft changes apply in one save; the original stays unchanged, and manual rows on unread items do not change reading status.
  The timeline links dated events to item details even without extracted facts; undated events stay on the item.
  A paid mark survives unless its date, amount or currency changes.
- Only Daniel's approval adds a type; a suggestion is stored apart and never sent to the model.
  Typed and "Typ odrzucony" items stay out of the card.
- PdfPig's lenient mode turns a missing page object into a blank page, so a page count or a loaded page alone does not prove a PDF is readable.
- Intake and paid Ask transcription send PDFs to OpenRouter's native engine; Ask reads usable PDF text locally first.
  Never relax either routing flag and never log source bytes, model payloads, or credentials.
