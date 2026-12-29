# Design brief for #108

Written by the factory's UX designer (ADR-063). Build the screens in `mockup/` with the tokens in `tokens.css`; the screenshots are in `screens/`.

# A failed reading, said plainly

The look doesn't change: all tokens are identical to the newest approved design (#61). The work is in the words, one new link and one removed paragraph. A failed reading now answers three questions in order: what happened, is my file safe, what can I do next.

## Screens
- **`home-file-unread.html`** (Jasny): the yellow strip under `Dodaj do kalendarza` after a file could not be read. Bold title, bold `Nie dodano wydarzenia.`, one short paragraph, then two links. The card ends with the strip; the paragraph about the database and providers is gone and nothing replaces it.
- **`home-note-unread.html`** (Ciemny): the same strip for a note. The text stays in the field above, and the message says so.
- **`home-type.html`** (Jasny): `Wybierz typ` with no usable suggestion and the new sentence under `Brak propozycji`. It also shows the intake card at rest, ending with the button.
- **`items-unread.html`** (Jasny): a file and a note with the same title and triangle. `Odczyt nie został dokończony` and `Część danych jest niepewna` keep their own words and icons.
- **`item-unread.html`** (Jasny): where `Otwórz zapisaną pozycję` leads for a file. `Popraw dane` is on this page, as the message promises.
- **`item-reasons.html`** (Ciemny): a partly read item with the reworded reasons, each in its existing place.

All eight failures look the same on purpose. The cause goes to the log, not the screen.

## Keep exactly
1. Title `Nie udało się odczytać danych` and the existing warning triangle for every general status, on Home, `/items` and the item page.
2. The file and note texts as in the mockup, with `Popraw dane` in Polish quotation marks.
3. Link order: the original first (`Pokaż zapisany plik` or `Pokaż zapisaną notatkę`), then `Otwórz zapisaną pozycję`. Both are plain underlined links of equal weight, at least `space-touch` high.
4. The links share one line where they fit and take two lines on a phone. Never shorten their text.
5. Rejected files (damaged, protected, too large) keep their notice, icon and detail, with no links.
6. The strip stays the only alert, with `role="alert"`. Don't move focus or scroll.

## Reasons
`Odczytano nieprawidłową datę.` and likewise `godzinę`, `kwotę`, `walutę`, `nazwę`; `Odczytano nieprawidłowe imię lub nazwisko.` The mockup shows one rejected type. The other three use the same yellow box: `Odczytano więcej niż jeden typ (2): „A”, „B”.`, `Nie odczytano dopasowania typu.`, `Nie odczytano prawidłowej nazwy typu.` The edit page shows the same sentences in its current layout, so it has no mockup.

## For the developer
- `links.css` holds the only new rule, `.notice-links`: a wrapping row with a `space-m` gap. Put it in `wwwroot/intake.css` and wrap the two links in `_IntakeProblem.cshtml` with it.
- Delete `.privacy` from `home.css`.
- `app.css`, `home.css`, `items.css` and `item.css` in the mockup repeat the app's styles. Don't copy them.
- Mockup links and forms are inert or lead between mockup pages. Keep the real routes.

## Tokens
`attention` marks every problem and nothing else here. The strip uses `radius-control` and `space-m`, its title `body` semibold, the rest `small`.

## Reference and check
I read only the text description of the reference, not its page. I could not render the mockup: in the screenshots, check that the two links share a line at 1440 px and stack at 390 px.

### Screens

**Home after a file could not be read, Jasny**: The yellow strip with the shared title, the file message and two links: the saved file and the saved item. The technical paragraph under the form is gone.

`mockup/home-file-unread.html`; screenshots `screens/home-file-unread-desktop.png`, `screens/home-file-unread-mobile.png`

**Home after a note could not be read, Ciemny**: The same strip with the note message and links. The note's text is still in the field above.

`mockup/home-note-unread.html`; screenshots `screens/home-note-unread-desktop.png`, `screens/home-note-unread-mobile.png`

**Wybierz typ without a suggestion, Jasny**: The new sentence under Brak propozycji, and the intake card at rest, ending with its button and no paragraph below.

`mockup/home-type.html`; screenshots `screens/home-type-desktop.png`, `screens/home-type-mobile.png`

**Zapisane with failed readings, Jasny**: A failed file and a failed note share one plain title. An unfinished reading, an uncertain item and two normal items show the difference.

`mockup/items-unread.html`; screenshots `screens/items-unread-desktop.png`, `screens/items-unread-mobile.png`

**Item page of an unread file, Jasny**: Where Otwórz zapisaną pozycję leads: the same title, the note that the file is saved, Pokaż źródło and Popraw dane.

`mockup/item-unread.html`; screenshots `screens/item-unread-desktop.png`, `screens/item-unread-mobile.png`

**Item page with reworded reasons, Ciemny**: A rejected type and invalid date, time, amount, currency, label and person name, each explained without naming the model.

`mockup/item-reasons.html`; screenshots `screens/item-reasons-desktop.png`, `screens/item-reasons-mobile.png`

### References (inspiration only, from Awwwards)

- [Tirus: Voice Notes & Tasks](https://www.awwwards.com/sites/tirus-voice-notes-tasks): From its text description only: it says in everyday words what happens to a recording and where it stays. Here the failure message likewise says first that the file or note is saved, then what to do next.

