# Design brief for #8

Written by the factory's UX designer (ADR-063). Build the screens in `mockup/` with the tokens in `tokens.css`; the screenshots are in `screens/`.

## Direction: the same calm sky, with one decision above the calendar
All tokens are unchanged from the approved design (#6). Home gains one full-width card, **"Wybierz typ"**, between the notice and the calendar. It appears only while an item has no type and disappears after the last decision.

Each item has two halves: **what was saved** (outlined "Bez typu" pill, title, counts, "Szczegóły", "Pokaż źródło") and **the suggestion** on a tinted panel. The proposed type name is the largest text in the card, with one black button: "Zaakceptuj typ". "Popraw" and "Wybierz istniejący typ" are quieter white pills. On the phone the halves stack.

## Screens
- **`home.html`**: just uploaded, with one event and one payment. Full Home, so you see the card in place.
- **`home-several.html`** (Ciemny): fresh visit, no notice. A long title and an item with no events or payments. Newest first; from the third on, items wait behind "Pozostałe bez typu: 1".
- **`home-edit.html`**: "Popraw" open with both fields changed. An open form hides "Zaakceptuj typ", so only one black button shows per item.
- **`home-duplicate.html`**: the suggestion already exists. The yellow reason is there before any click, there is no accept button, and the picker is open with the matching type selected.
- **`home-refused.html`**: a name taken since the form opened and a blank description, each with its reason under the field. Below it, an item with no usable suggestion: "Brak propozycji" and "Wpisz typ".
- **`home-approved.html`**: the notice confirms the type and the card is gone.

Except for `home.html`, pages shorten Home below the card, and some pickers list fewer types. The app shows the full Home and every current type.

## Keep exactly
1. Accepting is one click, with no confirmation step.
2. An invalid or missing suggestion never shows "Zaakceptuj typ".
3. Yellow (`attention`) is only for something that can't be added. "Bez typu" itself is a normal state and stays outlined.
4. Reasons are visible text tied to the field with `aria-describedby`, never only colour.
5. After a refusal, the same form reopens with what Daniel typed.
6. Everything works without JavaScript: native `details`, forms and `select`.
7. No horizontal scrolling at 375 px.

## Texts for states not drawn
- Reserved name: "Nazwy „Inne” nie można użyć. Wpisz nazwę, która mówi, czego dotyczy typ."
- Blank name: "Wpisz nazwę typu."
- Unknown or empty choice: "Tego typu nie ma na liście. Wybierz inny."
- Accept refused because the name was just taken: show the item as in `home-duplicate.html`.
- After picking an existing type, the notice drops the sentence about a new type.

## For the developer
- Only `untyped.css` is new; load it on Home after `calendar.css`. `app.css` condenses the app's current `theme.css`, `home.css` and `calendar.css` for the mockup: don't copy it.
- Make the card a partial. Use POST with antiforgery tokens; the mockup omits both. Make every `id` and each `details` group `name` unique per item.
- If a refused item is in the "Pozostałe" group, render that group open.
- Suggestion text is encoded, never markup, and may wrap.
- The upload notice stays as it is. "Typ odrzucony" items stay as #5 shows them and don't enter this card.
- Links to the item detail go nowhere useful in the mockup; in the app they open `/items/{id}`.

## Tokens
`card` for the surface, `tint` for the panel and dividers, `ink` for the main button, `white` for quiet buttons and fields, `display` for the type name, `title` for the item.

## Please check
I could not render the pages. Look first at the pills and the open form at 390 px. Awwwards had little that fits: I used one site's text description and did not view its pages.

### Screens

**Home after an upload with no matching type, Jasny**: The full Home: the saved item is Bez typu with its source link, one event and one payment, and a valid suggestion Daniel can accept in one click, edit, or replace with an existing type.

`mockup/home.html`; screenshots `screens/home-desktop.png`, `screens/home-mobile.png`

**Home on a fresh visit with several untyped items, Ciemny**: No upload notice. An item with a long title and no events or payments stays visible with its suggestion; a second item follows and the third waits in a collapsed group.

`mockup/home-several.html`; screenshots `screens/home-several-desktop.png`, `screens/home-several-mobile.png`

**Editing the suggestion**: Popraw is open with a changed name and description; one button saves the type and assigns it to the item.

`mockup/home-edit.html`; screenshots `screens/home-edit-desktop.png`, `screens/home-edit-mobile.png`

**Suggestion that duplicates an existing type**: Before any click, a Polish reason says the type already exists. There is no accept button; the existing type is preselected and editing is still possible.

`mockup/home-duplicate.html`; screenshots `screens/home-duplicate-desktop.png`, `screens/home-duplicate-mobile.png`

**Refused approval, and an item without a suggestion**: After submitting a name that is already taken and a blank description, each field shows its reason. A second item has no usable suggestion and offers writing a type or picking one.

`mockup/home-refused.html`; screenshots `screens/home-refused-desktop.png`, `screens/home-refused-mobile.png`

**Type approved**: The notice confirms the assigned type and item, says the type will be used later, and the Wybierz typ card is gone.

`mockup/home-approved.html`; screenshots `screens/home-approved-desktop.png`, `screens/home-approved-mobile.png`

### References (inspiration only, from Awwwards)

- [Woday](https://www.awwwards.com/sites/woday): From its text description only: calendar, tasks and notes share one simple workspace. Here the type decision happens on Home beside the calendar, not on a separate setup or admin screen.

