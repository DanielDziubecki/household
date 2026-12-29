# Links, forms and timings (issue #60)

Every link and form in the app's pages, layouts, partials and templates, who owns its behaviour, and whether it loads a new document.
Paths are relative to `src/Household.Web/Pages/`.

"In place" means the document stays: `wwwroot/region-fetch.js` replaces a region or the page.
"Native" means the browser does it itself.

## Links

| Where | Link (condition) | Destination | Owner | With scripts |
| --- | --- | --- | --- | --- |
| `Index.cshtml` | Zapisane | `/items` | #59 | In place, page |
| `Index.cshtml` | Płatności, Dodaj | `#payments`, `#intake` | Browser | Native fragment, no reload |
| `Index.cshtml` | Zobacz odczytane dane (type assigned by a native form) | `/items/{id}` | #59 | In place, page |
| `_HomeCalendar.cshtml` | Previous and next month (when there is one) | `/?month=…#month` | #53 | In place, month |
| `_HomeCalendar.cshtml` | Day number (day with events) | `#day-…` | Browser | Native fragment, no reload |
| `_EventSource.cshtml` | Szczegóły (event with details) | `/items/{id}` | #59 | In place, page |
| `_EventSource.cshtml`, `_UpcomingPayments.cshtml`, `_UntypedItem.cshtml` | Pokaż źródło (note) | `/notes/{id}` | #59 | In place, page |
| `_EventSource.cshtml`, `_UpcomingPayments.cshtml`, `_UntypedItem.cshtml` | Pokaż źródło (file) | `/sources/{id}` | Browser | **Native load**: original file |
| `_UntypedItem.cshtml` | Szczegóły | `/items/{id}` | #59 | In place, page |
| `_TypeRegion.cshtml` | Zobacz odczytane dane (after a type decision; two variants, last item or not) | `/items/{id}` | #54 shows it, #59 follows it | In place, page |
| `_IntakeFeedback.cshtml` | Zobacz odczytane dane (item saved) | `/items/{id}` | #55 shows it, #59 follows it | In place, page |
| `_IntakeFeedback.cshtml` | Przejdź do wydarzenia (event in the shown month or week) | `#event-new` | #55 shows it, browser follows it | Native fragment, no reload |
| `_IntakeFeedback.cshtml` | Przejdź do wydarzenia (event in another month, native receipt) | `/?month=…&submitted=…#event-new` | #53 | In place, month |
| `_IntakeProblem.cshtml` | Pokaż zapisaną notatkę (unread note) | `/notes/{id}` | #55 shows it, #59 follows it | In place, page |
| `_IntakeProblem.cshtml` | Pokaż zapisany plik (unread file) | `/sources/{id}` | #55 shows it, browser follows it | **Native load**: original file |
| `_IntakeProblem.cshtml` | Otwórz Zapisane (unconfirmed intake, also cloned from a template) | `/items` | #55 shows it, #59 follows it | In place, page |
| `Items.cshtml` | Dzisiaj | `/` | #59 | In place, page |
| `Items.cshtml` | Row title | `/items/{id}` | #59 | In place, page |
| `Items.cshtml` | Wyczyść (filters with rows), Wyczyść i pokaż wszystkie (no match) | `/items` | #54 | In place, results |
| `Items.cshtml` | Dodaj notatkę lub dokument (empty archive) | `/#intake` | #59 | In place, page |
| `_ItemLayout.cshtml` | Szczegóły (delete confirmation) | `/items/{id}` | #59 | In place, page |
| `_ItemLayout.cshtml` | Dzisiaj (details and missing item) | `/` | #59 | In place, page |
| `Item.cshtml` | Popraw dane (read and unread variants) | `/items/{id}/edit` | #59 | In place, page |
| `Item.cshtml` | Pokaż źródło (note; read and unread variants) | `/notes/{id}` | #59 | In place, page |
| `Item.cshtml` | Pokaż źródło (file; read and unread variants) | `/sources/{id}` | Browser | **Native load**: original file |
| `Item.cshtml` | Usuń | `/items/{id}/delete` | #59 | In place, page |
| `_ItemMissing.cshtml` | Pokaż zapisane (missing item) | `/items` | #59 | In place, page |
| `ItemEdit.cshtml` | Szczegóły, Anuluj | `/items/{id}` | #59 | In place, page |
| `ItemEdit.cshtml` | Pokaż źródło w nowej karcie | `/notes/{id}` or `/sources/{id}` | Browser | **Native new tab**: the draft stays open |
| `ItemEdit.cshtml` | Link to a wrong field (one for each error) | `#{field}` | Browser | Native fragment, no reload |
| `ItemDelete.cshtml` | Anuluj | `/items/{id}` | #59 | In place, page |
| `Note.cshtml` | Wróć do kalendarza | `/` | #59 | In place, page |

`SignIn.cshtml` has no links.

## Forms

| Where | Form (condition) | Action | Owner | With scripts |
| --- | --- | --- | --- | --- |
| `Index.cshtml` | Dodaj do kalendarza | `POST /#intake-feedback` | #55 | In place, notice; then calendar, payments and types |
| `Index.cshtml` | Wyloguj się | `POST /sign-out` | #61 | **Native load**: the session ends |
| `_UpcomingPayments.cshtml` | Oznacz jako zapłacone | `POST /?handler=Paid` | #53 | In place, payments |
| `_UpcomingPayments.cshtml` | Cofnij (just paid) | `POST /?handler=UndoPaid` | #53 | In place, payments |
| `Item.cshtml` | Cofnij (paid row) | `POST /items/{id}?handler=UndoPaid` | #53 | In place, row |
| `_UntypedItem.cshtml` | Zaakceptuj typ (usable suggestion) | `POST /?handler=Accept` | #54 | In place, types |
| `_UntypedItem.cshtml` | Zapisz i przypisz typ | `POST /?handler=Approve` | #54 | In place, types |
| `_UntypedItem.cshtml` | Przypisz wybrany typ | `POST /?handler=Pick` | #54 | In place, types |
| `Items.cshtml` | Szukaj (hidden for an empty archive without filters) | `GET /items` | #54 | In place, results |
| `ItemEdit.cshtml` | Zapisz poprawki | `POST /items/{id}/edit` | **#60** | In place, page: errors at the same address, or details |
| `ItemDelete.cshtml` | Usuń na zawsze | `POST /items/{id}/delete` | **#60** | In place, page: Zapisane as it was left, or whole |
| `SignIn.cshtml` | Zaloguj się przez Google | `POST /sign-in` | #61 | **Native load**: Google's own pages |

The theme switch (every page), the fold-out type choices on Home and the row buttons in `_EditRow.cshtml` and `ItemEdit.cshtml` (#47) send no request.

## Every document load that remains

- Original files at `/sources/{id}`: the browser shows or downloads the file, which is not an app page.
  Back from it loads the app again and restores the entry.
- The new tab from the correction form, and any click with Ctrl, Cmd, Shift, Alt or another mouse button: the user asked the browser for it.
- Signing in and out, and an expired session: any action then goes to `/sign-in`.
- A page that can't be fetched or isn't an app page (for example the address of a note that is gone): the browser loads the address itself, so its own error shows.
  A failed correction or deletion doesn't do this; it shows an error in place and is never sent again by itself.
- Without JavaScript, or when `region-fetch.js` itself doesn't load, every link and form above works natively.
- The user's own reload or typed address.

## Timings

Measured on 2026-12-29 with `dotnet run --project tests/Household.Tests -- --browser-check` in the development sandbox.
Setup: headless Chromium 160 at 375 × 800, app and PostgreSQL 17 on the same machine, about 300 invented items, no AI provider.
A timing runs from the click, submit or history step to the first frame that shows the result (the page, updated content or field error).
The check prints these tables but doesn't fail on speed.
The slowest single run was 143 ms, under the 200 ms limit.

Not timed: links and forms that leave the app's pages (original files, new tab, signing in and out).
The note's reading time in "add a note" is an invented instant answer.

### Pages and history (#59)

| Action | Median | Slowest | Runs |
| --- | --- | --- | --- |
| Home → Zapisane | 78 ms | 110 ms | 18 |
| Zapisane → Home (Dzisiaj) | 123 ms | 141 ms | 6 |
| Home → details (Szczegóły) | 77 ms | 91 ms | 6 |
| Details → Home (Dzisiaj) | 47 ms | 48 ms | 12 |
| Home → note | 62 ms | 63 ms | 6 |
| Note → Home (Wróć do kalendarza) | 47 ms | 49 ms | 6 |
| Zapisane → details | 129 ms | 143 ms | 6 |
| Details → note | 47 ms | 47 ms | 6 |
| Note → details (Back) | 32 ms | 44 ms | 6 |
| Details → Popraw dane | 47 ms | 65 ms | 12 |
| Popraw dane → details (Szczegóły) | 47 ms | 47 ms | 6 |
| Details → delete confirmation | 47 ms | 63 ms | 12 |
| Delete confirmation → details (Szczegóły) | 47 ms | 50 ms | 6 |
| Popraw dane → details (Anuluj) | 47 ms | 49 ms | 6 |
| Delete confirmation → details (Anuluj) | 48 ms | 48 ms | 6 |
| Home: next month | 72 ms | 87 ms | 3 |
| Zapisane: search and type | 80 ms | 94 ms | 3 |
| Filtered Zapisane → whole list (Back) | 49 ms | 71 ms | 3 |
| Zapisane → Home (Back) | 112 ms | 124 ms | 3 |
| Home → Zapisane (Forward) | 57 ms | 71 ms | 3 |
| Whole list → filtered Zapisane (Forward) | 43 ms | 44 ms | 3 |
| Details → filtered Zapisane (Back) | 32 ms | 40 ms | 3 |
| Filtered Zapisane → details (Forward) | 44 ms | 56 ms | 3 |
| Empty Zapisane → Home (/#intake) | 116 ms | 116 ms | 1 |

### Corrections, deletion and the regions of #53–#55

| Action | Median | Slowest | Runs |
| --- | --- | --- | --- |
| Edit: add an event row | 32 ms | 32 ms | 3 |
| Edit: mark a row for removal | 30 ms | 31 ms | 3 |
| Edit: save with an invalid field → errors | 47 ms | 47 ms | 3 |
| Edit: restore a removed row | 30 ms | 30 ms | 3 |
| Edit: discard a new row | 29 ms | 30 ms | 3 |
| Edit: jump from an error to its field | 30 ms | 31 ms | 3 |
| Edit: save valid corrections → details | 46 ms | 46 ms | 3 |
| Delete confirmation: confirm → filtered Zapisane | 63 ms | 64 ms | 3 |
| Home: switch the theme | 28 ms | 29 ms | 3 |
| Home: next month | 45 ms | 46 ms | 3 |
| Home: previous month | 46 ms | 46 ms | 3 |
| Home: jump to a calendar day | 28 ms | 30 ms | 3 |
| Home: jump to payments (Płatności) | 31 ms | 31 ms | 3 |
| Home: jump to intake (Dodaj) | 31 ms | 34 ms | 3 |
| Home: mark as paid | 47 ms | 49 ms | 3 |
| Home: undo a payment | 45 ms | 46 ms | 3 |
| Home: refused type name → error | 46 ms | 47 ms | 3 |
| Home: approve a corrected type | 47 ms | 50 ms | 3 |
| Home: accept a suggested type | 46 ms | 46 ms | 3 |
| Home: pick an existing type | 46 ms | 49 ms | 3 |
| Home: add nothing → error | 45 ms | 46 ms | 3 |
| Home: add a note → saved (invented instant answer) | 53 ms | 69 ms | 3 |
| Home: jump to the new event (Przejdź do wydarzenia) | 29 ms | 30 ms | 3 |
| Details: undo a payment | 45 ms | 45 ms | 3 |
| Zapisane: clear the filters | 53 ms | 54 ms | 3 |
| Zapisane: search without a match | 44 ms | 46 ms | 3 |
| Zapisane: clear after no match | 51 ms | 52 ms | 3 |
| Delete confirmation: confirm → whole Zapisane | 62 ms | 66 ms | 3 |
