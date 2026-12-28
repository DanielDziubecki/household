# Design brief for #53

Written by the factory's UX designer (ADR-063). Build the screens in `mockup/` with the tokens in `tokens.css`; the screenshots are in `screens/`.

# Changes happen where you clicked

All tokens are unchanged from the approved design (#48). Nothing moves to a new place: the pressed control answers, then only its region changes. There are no toasts, overlays or skeletons.

## Three moments
1. **In progress.** The pressed control turns black at once and keeps its size and focus. After 200 ms a ring appears, with `Zapisuję…` or `Cofam…` in buttons. Faster actions never flicker. The old content stays fully readable.
2. **Done.** The new content is the visible confirmation. A hidden status line announces it.
3. **Failed.** A yellow message appears below the control, which stays in place and keeps focus.

## Screens
- **`home-busy.html`** (Jasny): the next-month arrow and one paid mark in progress. Both are shown at once only to save a page.
- **`home-paid.html`** (Ciemny): the payment is marked paid and January is open. The notice, `Cofnij` and the half-written note are all still there. Focus is on `Cofnij`.
- **`home-problem.html`** (Jasny): a month and a paid mark that failed, each with its own message.
- **`item-busy.html`** (Jasny), **`item-undone.html`** (Ciemny), **`item-problem.html`** (Jasny): undo in one payment row. After success the row says `Nie zapłacono` and takes focus.

Empty states keep their current look. After the last payment is paid, the confirmation sits above the empty message, as in #36.

## Copy
Announced in `#action-status`:

| Action | Progress | Done |
| --- | --- | --- |
| Month | Wczytuję: styczeń 2027… | Wyświetlono: styczeń 2027. |
| Paid | Zapisuję jako zapłacone: {tytuł}… | Oznaczono jako zapłacone: {tytuł}. |
| Undo | Cofam zapłatę: {tytuł}… | Cofnięto. Nie zapłacono: {tytuł}. |

Errors:
- Month: **Nie udało się wczytać: styczeń 2027** / Wyświetlany miesiąc się nie zmienił. Spróbuj jeszcze raz.
- Payment: **Nie udało się potwierdzić zmiany** / Spróbuj jeszcze raz albo odśwież stronę, aby zobaczyć aktualny stan. A lost response may mean the change was saved, so never claim that it was not.

## Keep exactly
1. One visually hidden `role="status"` line, mounted outside swapped regions. Errors use `role="alert"`. Announce each outcome once.
2. Error positions: under the month heading; under the payment's buttons; inside the confirmation for Home undo; at the end of the item row. Clear an error when its action is tried again.
3. Focus: same arrow, or the month heading if that arrow is gone; paid goes to the new `Cofnij`; Home undo goes to the restored paid button; item undo goes to the row. Move focus without scrolling.
4. `Przejdź do wydarzenia` looks the same. When it reopens a month, it scrolls to the event and focuses its row.
5. `#payments-list` wraps only the list or empty message. The confirmation stays outside it.
6. No horizontal scrolling at 375 px. With reduced motion the ring does not turn.

## For the developer
- Only `feedback.css` is new. Load it on Home and item pages, without its last block, `MOCKUP ONLY`. The other CSS repeats the app.
- While waiting, set `aria-busy="true"` on the control, plus `aria-disabled="true"` on buttons. Don't use `disabled`: it drops focus. Ignore repeat presses in script. The short label comes from `data-busy`.
- Mockup forms and links are inert. Keep the real routes, handlers and antiforgery tokens.

## Tokens
`ink` and `white` for the pressed control, `attention` for errors, `radius-control` for the message, `space-m` and `space-l` for the ring.

## References and check
I read only text about the two sites, not their pages. Hole money's address is built from its slug.

I could not render the mockup. In the screenshots, check the ring and short label in the black buttons, and the item error at 390 px.

### Screens

**Home while an action is in progress, Jasny**: The pressed month arrow and the pressed paid button turn black and show a ring; the old content stays readable. Both are shown at once only to save a page.

`mockup/home-busy.html`; screenshots `screens/home-busy-desktop.png`, `screens/home-busy-mobile.png`

**Home after a paid mark and a month change, Ciemny**: The paid row is gone, the confirmation with Cofnij has focus, and January is open. The saved-item notice and the half-written note are untouched.

`mockup/home-paid.html`; screenshots `screens/home-paid-desktop.png`, `screens/home-paid-mobile.png`

**Home when an action fails, Jasny**: Yellow messages directly below the failed month arrow and the failed paid button; the month and the payment list stay as they were.

`mockup/home-problem.html`; screenshots `screens/home-problem-desktop.png`, `screens/home-problem-mobile.png`

**Item detail while undo is in progress, Jasny**: Only the pressed Cofnij in one payment row shows progress; another paid row and an unpaid row stay unchanged.

`mockup/item-busy.html`; screenshots `screens/item-busy-desktop.png`, `screens/item-busy-mobile.png`

**Item detail after undo, Ciemny**: The updated row says Nie zapłacono, has no Cofnij and holds the keyboard focus; the other rows are unchanged.

`mockup/item-undone.html`; screenshots `screens/item-undone-desktop.png`, `screens/item-undone-mobile.png`

**Item detail when undo fails, Jasny**: The row still says Zapłacono with a usable Cofnij, and a yellow message inside the same row explains what to do.

`mockup/item-problem.html`; screenshots `screens/item-problem-desktop.png`, `screens/item-problem-mobile.png`

### References (inspiration only, from Awwwards)

- [Hole money – finance manager](https://www.awwwards.com/sites/hole-money-finance-manager): From its text description only: a native, minimalist approach to personal finance. Here the pressed button itself reports progress, with no extra panels or pop-ups.
- [Chawan](https://www.awwwards.com/sites/chawan/): From its text description only: one object that opens piece by piece in place. Here one part of the page changes while everything around it stays still.

