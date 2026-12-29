# Design brief for #90

Written by the factory's UX designer (ADR-063). Build the screens in `mockup/` with the tokens in `tokens.css`; the screenshots are in `screens/`.

# Sharing an item in one click (#90)

## Direction: one sentence says who sees it
All tokens are unchanged from the approved style. The item's main card gains one quiet panel, between the everyday actions and `Usuń`. It holds a small picture of two people, one sentence and one button. While the item is private, the second person is a dashed outline standing apart. Once it is shared, the two circles are filled and overlap. The sentence always carries the meaning; the picture is decoration.

## Screens
- **`item-private.html`** (Jasny): the owner's private item. "Widzisz to tylko Ty", button `Udostępnij`.
- **`item-shared.html`** (Jasny): just after sharing, with a long title. "Widzi to też druga osoba", button `Przestań udostępniać`, and the confirmation "Udostępniono" below it.
- **`item-unread.html`** (Ciemny): an item with no read data, just after unsharing. Same panel, confirmation "Cofnięto udostępnienie". `Pokaż źródło` stays the only black button.
- **`item-other.html`** (Jasny): the same shared item for the other person. No panel and no `Usuń`; `Popraw dane`, `Pokaż źródło` and payment `Cofnij` work as usual. The card ends after the source line.
- **`share-states.html`**: the panel while saving, after each failure, and shared on a later visit. Its small labels are for review only.

On a phone the button spans the panel's width. On desktop it sits to the right of the sentence.

## Keep exactly
1. All Polish texts as in the mockup. "Druga osoba", never an account name or address.
2. One click each way, with no confirmation dialog.
3. The confirmation appears only right after an action. A later visit shows the panel without it.
4. On failure the sentence, picture and button keep the last known state. The yellow message goes below the button, using the existing text "Nie udało się potwierdzić zmiany".
5. The panel and `Usuń` are absent from the HTML for anyone but the item's owner, even when the viewer runs the household.
6. The other person sees no "shared" label here. Marking shared events on Home belongs to #91.

## For the developer
- Append `share.css` to `wwwroot/item.css`, without its last block (`.states`). `app.css` repeats existing styles; don't copy it.
- `#sharing` is the region to replace, and nothing outside it changes except `#action-status`. The mockup forms are simplified: use a POST with the antiforgery token that sends the requested state.
- The button keeps the class `undo` with `data-busy="Zapisuję…"`, so the existing busy style applies.
- Before a new request, remove the old `.shared-now` and `.action-problem`. `showError` can append to `#sharing`.
- After the swap, move focus to the new button if the old one had it. Announce "Udostępniono." or "Cofnięto udostępnienie." through `#action-status`; `.shared-now` has no live role, so it isn't read twice.
- Without JavaScript the form reloads the page and shows the same confirmation.

## Tokens
`tint` for the panel, `white` for the button, `ink` for people and text, `ink-soft` for the second line and the dashed person, `attention` only for failures. Corners use `radius-control`; the sentence is `font-size-body` in semibold.

## Reference and checks
Awwwards had no close match for a sharing control. I used only the text description of the site listed, and built its page address from the slug the tool gave. I could not render the pages. In the screenshots, check first the panel at 390 px, and `Przestań udostępniać` beside its text at 1440 px.

### Screens

**Owner: private item, Jasny**: Item details for the owner before sharing: the panel says only they can see it and offers Udostępnij. Usuń stays below.

`mockup/item-private.html`; screenshots `screens/item-private-desktop.png`, `screens/item-private-mobile.png`

**Owner: just shared, Jasny**: The same page right after sharing, with a long title: the new sentence, the confirmation Udostępniono and the button Przestań udostępniać.

`mockup/item-shared.html`; screenshots `screens/item-shared-desktop.png`, `screens/item-shared-mobile.png`

**Owner: unread item, just made private, Ciemny**: An item with no read data right after unsharing, with the confirmation Cofnięto udostępnienie. Shows the dark theme.

`mockup/item-unread.html`; screenshots `screens/item-unread-desktop.png`, `screens/item-unread-mobile.png`

**Other person: shared item, Jasny**: What the other account sees: it can correct data, open the source and undo a payment, but has no sharing panel and no Usuń.

`mockup/item-other.html`; screenshots `screens/item-other-desktop.png`, `screens/item-other-mobile.png`

**Sharing panel states, Jasny**: The panel while saving, after a failed share, when already shared on a later visit, and after a failed unshare. The labels are for review only.

`mockup/share-states.html`; screenshots `screens/share-states-desktop.png`, `screens/share-states-mobile.png`

### References (inspiration only, from Awwwards)

- [Recto / Verso](https://www.awwwards.com/sites/recto-verso): From its text description only: one sheet that turns over to show its other side. Here that became one panel that stays in place and shows either of two states.

