# Design brief for #48

Written by the factory's UX designer (ADR-063). Build the screens in `mockup/` with the tokens in `tokens.css`; the screenshots are in `screens/`.

## Direction: one calm sheet, one clear warning
All tokens are unchanged from the approved design (#37). Deleting gets no red: the only strong colour is the app's yellow, used here for the warning. The page asks one large question, shows the item like a slip of paper, then says what will be lost.

## Screens
- **`item.html`**: a quiet `Usuń` link with a bin icon closes the lead card, under a thin line. It stays apart from `Popraw dane` and `Pokaż źródło`, so it is easy to find but hard to hit by accident.
- **`item-unread.html`**: the same link in the same place for an item without extracted facts. `Pokaż źródło` stays the main button.
- **`delete.html`** (Jasny): "Usunąć na zawsze?", the item's title, kind and intake time, the yellow warning, then the two actions.
- **`delete-long.html`** (Ciemny): a long title wraps inside the slip and is never cut.
- **`delete-unread.html`**: "Bez tytułu" with the note icon, "Notatka" and the intake time. The warning says "oryginalną notatkę".
- **`item-missing.html`** (Ciemny): the 404. The file icon is only a dashed outline, with a plain explanation and one way on, `Pokaż zapisane`.

## Keep exactly
1. The copy, including "Tego nie można cofnąć." Only the words for file or note change: "oryginalny plik … z niego" or "oryginalną notatkę … z niej".
2. The order: question, item, warning, what stays, actions. `Usuń na zawsze` is solid black with a bin; `Anuluj` is outlined. On a phone they stack at full width; on desktop they sit side by side.
3. `Usuń` is a link to the confirmation and never deletes by itself. `Anuluj` and `Szczegóły` are links back to the same item.
4. No autofocus on the delete button. Focus outlines stay as in the app.
5. Never show the note's text or a file name on the confirmation.
6. No horizontal scrolling at 375 px.

## For the developer
- `delete.css` holds everything new; add its rules to `wwwroot/item.css`. `app.css` repeats existing app styles; don't copy it.
- The confirmation and the 404 use `page reading`, the app's narrow page.
- The mockup form only links between pages. Add `method="post"`, the route `/items/{id}/delete` and the antiforgery token.
- After deletion, redirect to `/items`. The spec asks for no success message, so none is designed.
- `Pokaż zapisane` goes to `/items`. Serve the missing state with HTTP 404 and the title "Nie znaleziono pozycji". Use the same view when the confirmation page's item is gone.
- The 404 has the same text for a deleted item and a wrong address, because the app cannot tell them apart.
- The theme switch works through the existing `home.js`; the mockup fixes one theme per page.

## Tokens
`tint` for the item slip, `attention` for the warning, `ink` and `white` for the delete button, `ink-soft` for secondary text. Headings use `font-size-display` on phones and `font-size-hero` on desktop. The item name and the warning's first line use `font-size-title`. Links are at least `space-touch` high.

## References
Awwwards had no matching 404 or confirmation pattern. I read only the text descriptions of the two sites listed, not their pages. The tools gave their slugs, so I built the page addresses from those.

## Please check
I could not render the pages. In the screenshots, look first at the long title at 390 px, the `Usuń` line on the item page and the dashed icon on the 404.

### Screens

**Item detail with the delete link, Jasny**: A read file with an event and an unpaid payment; the quiet Usuń link closes the lead card, apart from the everyday actions.

`mockup/item.html`; screenshots `screens/item-desktop.png`, `screens/item-mobile.png`

**Unread note with the delete link, Jasny**: An item without extracted facts: the same Usuń link in the same place, under the main Pokaż źródło button.

`mockup/item-unread.html`; screenshots `screens/item-unread-desktop.png`, `screens/item-unread-mobile.png`

**Delete confirmation for a file, Jasny**: Names the item, warns that the original file goes too and that this cannot be undone, and offers Usuń na zawsze or Anuluj.

`mockup/delete.html`; screenshots `screens/delete-desktop.png`, `screens/delete-mobile.png`

**Delete confirmation with a long title, Ciemny**: The same confirmation in the dark theme, with a long title that wraps instead of being cut.

`mockup/delete-long.html`; screenshots `screens/delete-long-desktop.png`, `screens/delete-long-mobile.png`

**Delete confirmation for an unread note, Jasny**: An item without a title, identified as Bez tytułu plus its kind and intake time; the warning speaks of the original note.

`mockup/delete-unread.html`; screenshots `screens/delete-unread-desktop.png`, `screens/delete-unread-mobile.png`

**Item not found (404), Ciemny**: What the old address of a deleted item shows: a clear Polish explanation and a link to Zapisane.

`mockup/item-missing.html`; screenshots `screens/item-missing-desktop.png`, `screens/item-missing-mobile.png`

### References (inspiration only, from Awwwards)

- [Recto / Verso](https://www.awwwards.com/sites/recto-verso): From its text description only: ordinary things shown as exhibits, on a sheet. Here the item to delete lies on the page as a single slip of paper, so it is clear what will go.
- [Hole money – finance manager](https://www.awwwards.com/sites/hole-money-finance-manager): From its text description only: a native, minimalist approach to personal data. Here that means a plain question, two clear actions and no alarm red.

