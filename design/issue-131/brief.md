# Design brief for #131

Written by the factory's UX designer (ADR-063). Build the screens in `mockup/` with the tokens in `tokens.css`; the screenshots are in `screens/`.

# Show the saved page and explain a failed read (#131)

## Direction
The approved style and every token are unchanged (same as #134). The note page becomes two layers: your note on top, and the saved page tucked under it, slightly quieter. Yellow now means only "this needs you"; a reading in progress is white or grey.

## Screens
- **`note.html`**: the note as typed (22 px), then `Zapisana treść strony`: one large link with the full address, the saved text (17 px) and a line saying the page may have changed since. Markup shows as text.
- **`note-unread.html`** (Ciemny): the failure notice above the note. No page section, no link.
- **`item-unread.html`**: the failure above the facts, together with the uncertainty message.
- **`home-unread.html`**: the failure with no facts. The note field is empty.
- **`items.html`**: a reading in progress (grey), failed pages (yellow) and a long title.
- **`notices.html`**: a sheet of the remaining messages, not an app screen.

Headers, forms and the item page are shortened (search, sharing, delete, bell, sign-out). Keep what the app has.

## Copy to keep exactly
1. Failure title on Home, item and note: `Nie udało się odczytać strony. Wklej jej treść albo dodaj zrzut ekranu.` In the list: `Nie udało się odczytać strony`. These replace `Nie udało się odczytać danych` for page failures only.
2. The line under that title starts with `Notatka jest zapisana`; each variant is in the mockup.
3. In progress on item and note: `Odczyt jeszcze trwa` / `Notatka jest zapisana. Odśwież za chwilę, aby sprawdzić wynik.` List: `Odczyt jeszcze trwa`. The wording also fits when the page is saved but its facts are not.
4. The Home receipt `Notatka zapisana` stays as it is today.

## Behaviour to keep
- While the page or the note's own words are still being read, every screen shows the in-progress state, even if the page has already failed.
- If the page text is saved but its facts are pending, the note page shows both the in-progress notice and the page section.
- Page failure plus uncertain facts: one notice with both messages. Never refill the note field after a page failure, and leave out the `nadal w polu` line.
- If the page was read but the AI failed, today's messages stay.
- The link opens in a new tab with `rel="noopener noreferrer"`. Show the whole address including `https://`; the mockup omits it only because external URLs aren't allowed there.
- Main stores `LinkAddress` from the note, not a final address after redirects. Use the stored address and add no column.
- Split the saved text on line breaks, one encoded `<p>` per line. Show all of it, with no inner scroll box.
- Plain notes and files look exactly as today.
- Failures keep `role="alert"` on Home.

## CSS and tokens
Only `page-text.css` is new: move the note-page rules to `home.css` and `.state-reading` to `items.css`. The in-progress notice on the item is a plain `.notice` without `problem`. `app.css` repeats existing styles and `sheet.css` serves only the sheet; copy neither. `card-quiet` is the page layer, `tint` the link and the reading state, `attention` only failures and uncertain facts.

## References and checks
I searched Awwwards, but nothing I found shaped this design, so no reference is listed. I could not render the pages: in the screenshots, check first how the long address and the two-sentence title wrap at 390 px.

### Screens

**Note with its saved page, Jasny**: What Pokaż źródło opens after a successful read: the original note, then the saved page text with a link to the page. Includes a long address and markup shown as text.

`mockup/note.html`; screenshots `screens/note-desktop.png`, `screens/note-mobile.png`

**Note whose page could not be read, Ciemny**: The failure sentence above the original note, with no page section and no page link. Also shows the dark theme.

`mockup/note-unread.html`; screenshots `screens/note-unread-desktop.png`, `screens/note-unread-mobile.png`

**Saved item, page not read, uncertain facts, Jasny**: One yellow notice with the page failure and the uncertainty message, above the event, payment and facts taken from the note's own text.

`mockup/item-unread.html`; screenshots `screens/item-unread-desktop.png`, `screens/item-unread-mobile.png`

**Home, page not read and no facts, Jasny**: The failure notice under the form: the note is saved, no event was added, with links to the note and the item. The note field is empty.

`mockup/home-unread.html`; screenshots `screens/home-unread-desktop.png`, `screens/home-unread-mobile.png`

**Saved items with link notes, Jasny**: The list with a reading in progress in grey, failed pages with and without facts in yellow, a fully read link with a long title, and a file.

`mockup/items.html`; screenshots `screens/items-desktop.png`, `screens/items-mobile.png`

**Sheet of the remaining messages, Jasny**: Not an app screen. Home messages for reading in progress, failed with an event and failed with uncertain facts; item and note messages for in progress, and item messages for failed with and without facts.

`mockup/notices.html`; screenshots `screens/notices-desktop.png`, `screens/notices-mobile.png`

