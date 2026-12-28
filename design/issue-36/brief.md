# Design brief for #36

Written by the factory's UX designer (ADR-063). Build the screens in `mockup/` with the tokens in `tokens.css`; the screenshots are in `screens/`.

## Direction: a quiet receipt inside the payments card
All tokens are unchanged from the approved design (#35). After a bill is marked paid, a soft tinted panel appears in **Do zapłaty**, between the heading and the list. It says what happened, names the bill with its due date, and offers one white button: **Cofnij**.

It sits in the card, not at the top of the page, because the redirect lands on `/#payments`. On a phone, a notice at the top would be off screen. There is no green and no yellow: yellow still means "look at this", and nothing is wrong here.

## Copy
- Label: **Oznaczono jako zapłacone**
- Title: the saved payment title, in full
- Date: **Termin: 27 listopada**, with the year when it differs from today's
- Button: **Cofnij**, followed by hidden text for screen readers: "oznaczenie jako zapłacone: [title]"

## Screens
- **`home-paid.html`** (Jasny): an overdue trip instalment was just paid. The other instalment, with the same title and a January date, stays in the list. The due date tells them apart.
- **`home-paid-last.html`** (Jasny): the last bill was paid. The panel sits above the unchanged empty message and hint.
- **`home-paid-long.html`** (Ciemny): a long title wraps in full and last year's date shows its year.

After **Cofnij**, or on a reload, the panel is gone and Home looks as approved in #35. Undo shows no second confirmation.

## Keep exactly
1. The panel is a sibling between `.payments-head` and the list or empty message, outside that branch. It is not a list row, so `.pay:first-child` still leads the list.
2. Order: label, title, due date, button. No amount, source link, close button or timer.
3. The title is never cut; it wraps, even with a very long word.
4. Desktop: the button is on the right, vertically centred. Phone: it fills its own row. It is 44 px high.
5. The button is white on the tint, black on hover, with the app's usual focus outline. "Dodaj do kalendarza" stays the only solid black button.
6. `role="status"` wraps only the text, not the form. Don't move focus.
7. No "po terminie" pill in the panel: the bill is no longer overdue.
8. No horizontal scrolling at 375 px.

## For the developer
- The only new CSS is the block between the `#36` comments in `payments.css`. Add it to the app's file. The mockup's `home.css` repeats the app's shell and calendar; don't copy it over.
- Format the date with the same expression as the list rows (`HomeCalendar.DayLabel` plus the year rule).
- Mockup forms omit `method`, the payment ID and the antiforgery token. Add them as in the existing Paid form.
- The check circle is the icon the "Dodano do kalendarza" notice already uses. The undo arrow is new, drawn inline in the same line style.

## Tokens
`tint` for the panel, `white` for the button, `ink` for the title, `ink-soft` for the label and date. `radius-control` and `space-m` padding, like the intake box; `font-size-small` around a `body` semibold title.

## References
Awwwards had no matching confirmation or undo component. I read only the text description of the one site listed. The tools gave its slug; the full address is the one recorded in the #35 brief.

## Please check
I could not render the pages. In the screenshots, look first at the panel in `home-paid-long.html` on desktop, where a long title shares the row with the button.

### Screens

**Home after marking an overdue bill paid, Jasny**: The confirmation names the paid instalment and its due date, with Cofnij. The other instalment with the same title stays in the list below.

`mockup/home-paid.html`; screenshots `screens/home-paid-desktop.png`, `screens/home-paid-mobile.png`

**Home after marking the last bill paid**: The confirmation and Cofnij stay visible above the unchanged empty message and hint.

`mockup/home-paid-last.html`; screenshots `screens/home-paid-last-desktop.png`, `screens/home-paid-last-mobile.png`

**Home after marking a bill with a long title paid, Ciemny**: The dark theme with a long title that wraps in full, a due date from last year with its year, and the undo button beside it.

`mockup/home-paid-long.html`; screenshots `screens/home-paid-long-desktop.png`, `screens/home-paid-long-mobile.png`

### References (inspiration only, from Awwwards)

- [Hole money – finance manager](https://www.awwwards.com/sites/hole-money-finance-manager): From its text description only: a native, minimalist approach to personal money. Here that means the confirmation is a small quiet panel in the card, with no pop-up, celebration or new colour.

