# Design brief for #89

Written by the factory's UX designer (ADR-063). Build the screens in `mockup/` with the tokens in `tokens.css`; the screenshots are in `screens/`.

# Private items: what each account sees on Home (#89)

## Direction: one clear question
All tokens are unchanged from the approved style. Privacy adds no badge, lock or banner: each person simply sees their own Home. The only new layout is in `Wybierz typ` for the second account, which can assign a type but can't add one. Its panel asks one question, "Który typ pasuje?", with the list and one black button already open.

## Screens
- **`home-second.html`** (Jasny): the second account's untyped items. The first has a long title and a proposal outside the list, shown as a quiet note under the list. The second has no proposal, so it has no note.
- **`home-second-problem.html`** (Ciemny): a submit with no type chosen (yellow message under the list), and a direct Accept or Approve on the caller's own item (yellow message above the question).
- **`home-second-empty.html`** (Jasny): an account with nothing saved, while the other account has items. It is the existing first-use Home, without the type card or any hint that other data exists.
- **`home-owner.html`** (Jasny): the configured owner's card, unchanged, for comparison.

The calendar and payment cards are shortened and the intake card is left out. Neither changes in this ticket.

## Keep exactly
1. The second account never sees `Zaakceptuj typ`, `Popraw`, `Wpisz typ`, "Propozycja nowego typu" or "Wpisz własny typ".
2. Its form is always visible, not inside `details`. On desktop the list and button share a line; on a phone the button is full width below.
3. The note: "Propozycja spoza listy: **name**. Nowe typy dodaje osoba, która prowadzi Household." Show it only when the proposed name could be added. If the name matches an existing type, preselect that type and omit the note.
4. The refusal for Accept or Approve on the caller's own item: "Nie dodano typu. Wybierz jeden z listy."
5. Someone else's item looks exactly like a missing one. Keep `_ItemMissing` and its text as they are. Never write "brak dostępu", "prywatne" or "należy do innej osoby".
6. Counts, filter options and empty states describe only the caller's items, with no "hidden items" line.

## For the developer
- Add `picker.css` to the end of `wwwroot/untyped.css`. `app.css` repeats existing styles; don't copy it.
- In `_UntypedItem.cshtml`, branch on the owner role. Reuse the `Pick` form with its antiforgery token, `data-type-action="pick"`, `data-busy` and all catalog types; some mockup lists are shortened.
- The new panel has no `.choices`. After a refusal without an invalid field, `region-fetch.js` looks for focus targets there, so add the panel's `select` as a fallback.
- Link the note to the list with `aria-describedby`; when there is an error, include its ID too.

## Tokens
`tint` for the panel, `ink` and `white` for the button, `ink-soft` for the note, `attention` only for refusals. The question uses `font-size-title`; the note uses `font-size-small`.

## Reference and checks
Awwwards had no close match. I used only the text description of the site listed, and built its page address from the slug the tool gave. I could not render the pages: in the screenshots, check first the list and button on one line at 1440 px, and the long title at 390 px.

### Screens

**Second account: choose a type, Jasny**: Home for the account that can't add types: an open list and one button per untyped item, with a long title, a proposal outside the list, and an item without a proposal.

`mockup/home-second.html`; screenshots `screens/home-second-desktop.png`, `screens/home-second-mobile.png`

**Second account: refused type actions, Ciemny**: Two refusals on the caller's own items: a submit with no type chosen, and a direct attempt to add a new type. Shows the dark theme.

`mockup/home-second-problem.html`; screenshots `screens/home-second-problem-desktop.png`, `screens/home-second-problem-mobile.png`

**Second account: nothing saved yet, Jasny**: The existing empty Home for an account with no items while the other account has some. Nothing hints that other data exists.

`mockup/home-second-empty.html`; screenshots `screens/home-second-empty-desktop.png`, `screens/home-second-empty-mobile.png`

**Owner: type card unchanged, Jasny**: The configured owner still sees the proposal with Zaakceptuj typ, Popraw and Wybierz istniejący typ. Shown for comparison.

`mockup/home-owner.html`; screenshots `screens/home-owner-desktop.png`, `screens/home-owner-mobile.png`

### References (inspiration only, from Awwwards)

- [Everbright Legacy Law](https://www.awwwards.com/sites/everbright-legacy-law): From its text description only: large type and the main action always within reach. Here that became one large question with the list and button already open.

