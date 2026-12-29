# Design brief for #54

Written by the factory's UX designer (ADR-063). Build the screens in `mockup/` with the tokens in `tokens.css`; the screenshots are in `screens/`.

# The answer appears where you clicked

All tokens are unchanged from #53, and so are its rules: the pressed control answers, only its region changes, no toasts or overlays. This ticket adds feedback for the black main buttons, `Wyczyść` and `Wybierz typ`.

## New pieces
1. **Main button in progress.** It is already black, so it turns white with a black edge at once. After 200 ms a ring and `Szukam…` or `Zapisuję…` appear. `Wyczyść` turns black, as in #53, and shows only the ring.
2. **Confirmation in the list.** The assigned item's place holds a white panel: type, title, link. Only the latest one is shown.
3. **Last item.** The card disappears and the usual white notice takes its place.

## Screens
- `items-busy.html` (Jasny): search in progress, old results still readable.
- `items-problem.html` (Jasny): search failed. Fields keep the new query; count and rows show the previous one.
- `items-no-match.html` (Ciemny): `Znaleziono: 0`, with the clear link in progress.
- `home-choices.html` (Jasny): Accept in progress, a refused blank Pick, and a failed Approve. Shown together only to save pages.
- `home-assigned.html` (Ciemny): an assigned item between two others. The next one now offers the new type.
- `home-last.html` (Jasny): last item assigned; January and the half-written note are untouched.

The empty archive keeps its current look.

## Copy for `#action-status`
| Action | Progress | Done |
| --- | --- | --- |
| Search | Szukam… | Znaleziono: 2. |
| Clear | Wczytuję wszystkie zapisane… | Wszystkie zapisane: 6. |
| Type | Przypisuję typ: {tytuł}… | Przypisano typ {typ}: {tytuł}. |

Errors:
- Search: **Nie udało się wyszukać** / Poniżej są nadal poprzednie wyniki. Spróbuj jeszcze raz.
- Clear: **Nie udało się wyczyścić** / same second line; under the no-match link use: Widok się nie zmienił. Spróbuj jeszcze raz.
- Type: **Nie udało się potwierdzić zmiany** / Spróbuj jeszcze raz albo odśwież stronę, aby zobaczyć aktualny stan. Never claim that nothing was saved.

## Keep exactly
1. Stable targets: `#found` and `#results` on Zapisane, `#types` on Home. `#types` stays in the page when empty. The search form is never replaced.
2. A refusal is not a request failure: use the existing yellow field message, never `action-problem`. A blank Pick stays blank. A refused Accept shows its reason in the item.
3. Error positions: under the search form; under the count row for its `Wyczyść`; under the no-match link; under the button in an open type form; at the end of the choices for Accept. Clear it on retry.
4. Focus: search keeps it on the field or button used. Clear moves it to the count. A refusal moves it to the first wrong field. An assignment moves it to `Zobacz odczytane dane`. Never scroll to the top.
5. If the item was in `Pozostałe bez typu`, keep that group open, with the confirmation inside. If the group is now gone, put it at the end of the list.
6. Announce each outcome once: the visible confirmation has no `role`. Errors use `role="alert"`.
7. No horizontal scrolling at 375 px. With reduced motion the ring does not turn.

## For the developer
- Only part B of `feedback.css` is new: append it to the app's file, without `MOCKUP ONLY`. Load that file on Zapisane after `items.css`. The other CSS repeats the app.
- Wrap the labels of these buttons and clear links in a `<span>`, and give buttons `data-busy`. Use `aria-busy` and `aria-disabled`, not `disabled`.
- Mockup forms are inert. Keep real routes, handlers and antiforgery tokens. Without JavaScript the current page notice stays.

## Tokens
`ink` and `white` for progress, `attention` for errors, `white`, `tint` and `radius-control` for the confirmation.

## Reference and check
I read only the text about the reference; its address is built from its slug. I could not render the mockup: check the ring beside the short label and the confirmation at 390 px.

### Screens

**Zapisane while a search is in progress, Jasny**: The pressed Szukaj turns white with a ring and Szukam…; the search fields, count and all previous rows stay readable. Includes a long title and an unread item.

`mockup/items-busy.html`; screenshots `screens/items-busy-desktop.png`, `screens/items-busy-mobile.png`

**Zapisane when a search fails, Jasny**: A yellow message below the search form; the new query stays in the fields and the previous count and results stay below.

`mockup/items-problem.html`; screenshots `screens/items-problem-desktop.png`, `screens/items-problem-mobile.png`

**Zapisane with no matches, clearing in progress, Ciemny**: The count shows Znaleziono: 0 above Nic nie pasuje, and the pressed clear link is black with a ring.

`mockup/items-no-match.html`; screenshots `screens/items-no-match-desktop.png`, `screens/items-no-match-mobile.png`

**Wybierz typ: in progress, refused and failed, Jasny**: Three items, one state each: Accept in progress, a refused blank Pick with its field message, and a failed Approve that keeps the entered values. Shown together only to save pages.

`mockup/home-choices.html`; screenshots `screens/home-choices-desktop.png`, `screens/home-choices-mobile.png`

**Wybierz typ after a type is assigned, Ciemny**: The confirmation stands where the assigned item was, with focus on its link; the other items stay, and the last one now has the newly added type preselected.

`mockup/home-assigned.html`; screenshots `screens/home-assigned-desktop.png`, `screens/home-assigned-mobile.png`

**Home after the last item gets a type, Jasny**: The Wybierz typ card is gone and a white confirmation takes its place with focus on its link; January and the half-written note are unchanged.

`mockup/home-last.html`; screenshots `screens/home-last-desktop.png`, `screens/home-last-mobile.png`

### References (inspiration only, from Awwwards)

- [Archivio Garonzi](https://www.awwwards.com/sites/archivio-garonzi): From its text description only: an archive read through time. Here the month headings stay the frame of Zapisane while search changes the rows inside it.

