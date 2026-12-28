# Design brief for #10

Written by the factory's UX designer (ADR-063). Build the screens in `mockup/` with the tokens in `tokens.css`; the screenshots are in `screens/`.

## Direction: the same calm sky, with everything saved on one sheet
All tokens are unchanged from the approved design (#8, #35). `/items` is called **"Zapisane"**. A solid search card lies on top of a lighter sheet with the list, using the layering the calendar already has. Months are the large landmarks: beside their items on desktop, above them on the phone. Yellow is the only colour in the list, so problem rows stand out at once.

## Screens
- **`home.html`** (shortened): the header gains the link "Zapisane". On the phone it sits beside the theme switch, with "Płatności" and "Dodaj" on the next line.
- **`items.html`** (Jasny): all 12 items, newest first. Each row has an icon and word for file or note, the title, the intake time and a type pill. Uncertain, failed and pending rows add a yellow status line with an icon and text. One title is long; items without a title say "Bez tytułu" in a quieter weight.
- **`items-filtered.html`** (Ciemny): text and type applied together. Both fields keep their values, the count says "Znaleziono: 2" and "Wyczyść" appears.
- **`items-no-match.html`**: repeats what was searched and offers "Wyczyść i pokaż wszystkie".
- **`items-empty.html`**: nothing saved yet. No search form, just one button to the form on Home.
- **`item-unread.html`**: detail without extracted facts. The reason is on yellow, then "Bez typu", the title, and "Pokaż źródło" as the main button. No facts, events or payments cards.

## Keep exactly
1. The whole row opens `/items/{id}`; the title is the only link in it.
2. Yellow (`attention`) only for uncertain, failed or unfinished reading. "Bez typu" and "Typ odrzucony" are outlined pills.
3. Status is always text, never only colour.
4. Clear is a plain link to `/items`, shown only when a search or filter is active.
5. The form is GET with `q` and `type`, has a "Szukaj" button and works without JavaScript.
6. Type order: "Wszystkie typy", stored types alphabetically in Polish, "Bez typu" last.
7. No horizontal scrolling at 375 px; long titles and type names wrap.

## Texts and states not drawn
- `Pending`: "Odczyt nie został dokończony", in the list and in the detail notice.
- Failed rows use the Home notice title and icon for that status and media type.
- `Uncertain` with facts: "Część danych jest niepewna". Without facts: "Nie ma pewności co do wydarzenia", with the same detail layout as `item-unread.html`.
- Detail notice for a note: "Notatka jest zapisana, ale nie ma z niej żadnych odczytanych danych."
- Older `Succeeded` source without facts: no notice; the lead card as in `item-unread.html`, then its events in today's events card.
- Detail with facts stays as it is.

## For the developer
- `items.css` is new; load it after `home.css`. Add only the last part of `item.css` ("New in #10") to the app's file. `app.css` condenses current app styles for the mockup: don't copy it.
- Group rows by intake month in Europe/Warsaw. The heading carries the year, which the existing `IntakeLabel` leaves out.
- Put "Zapisane" outside the "Na tej stronie" nav, because it leaves the page.
- Encode the search text and titles wherever they appear.
- Links marked `#` stand for `/items/{id}`. The theme switch is static in the mockup.

## Tokens
`card` for search, `card-quiet` for the list, `tint` for dividers and type pills, `ink` for the main button, `display` for months on desktop and `title` on the phone.

## Please check
I could not render the pages. Look first at the Home header and the problem rows at 390 px. Awwwards had little that fits: I used two sites' text descriptions and did not view their pages.

### Screens

**All saved items, Jasny**: Every saved file and note by month, newest first, with type pills, a long title, untitled items, and uncertain, failed and pending rows showing their status.

`mockup/items.html`; screenshots `screens/items-desktop.png`, `screens/items-mobile.png`

**Search and type together, Ciemny**: The word “figi” and the approved type “Zwierzęta domowe” applied together: two results, both fields keep their values, and the clear control is visible.

`mockup/items-filtered.html`; screenshots `screens/items-filtered-desktop.png`, `screens/items-filtered-mobile.png`

**Nothing matches**: A search and type with no result: the page repeats what was searched and offers to clear it and show everything.

`mockup/items-no-match.html`; screenshots `screens/items-no-match-desktop.png`, `screens/items-no-match-mobile.png`

**Nothing saved yet**: The first visit before anything is added: one sentence on what will appear here and a button to the form on Home.

`mockup/items-empty.html`; screenshots `screens/items-empty-desktop.png`, `screens/items-empty-mobile.png`

**Item detail without extracted facts**: A saved PDF that could not be read: the reason, “Bez typu”, the intake time and “Pokaż źródło” as the main button, with no claims about missing facts.

`mockup/item-unread.html`; screenshots `screens/item-unread-desktop.png`, `screens/item-unread-mobile.png`

**Home with the link to all items**: A shortened Home that shows where the new “Zapisane” link sits in the header on desktop and phone.

`mockup/home.html`; screenshots `screens/home-desktop.png`, `screens/home-mobile.png`

### References (inspiration only, from Awwwards)

- [Archivio Garonzi](https://www.awwwards.com/sites/archivio-garonzi): From its text description only: an archive told through time. Here months are the landmarks of the list, so an item can be found by roughly when it was added.
- [Archive for Hans Sleutelaar](https://www.awwwards.com/sites/archive-for-hans-sleutelaar): From its text description only: an archive with an editorial character. Here large type and whitespace, not boxes around each item, give the list its structure.

