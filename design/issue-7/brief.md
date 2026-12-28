# Design brief for #7

Written by the factory's UX designer (ADR-063). Build the screens in `mockup/` with the tokens in `tokens.css`; the screenshots are in `screens/`.

## Direction: the same sky, one calm list of what to pay
All tokens are unchanged from the approved design. Payments get their own card, **Nadchodzące płatności**. On desktop it opens the right column, above intake. On a phone it sits after the calendar and before intake.

The nearest payment leads with a large amount. Later ones are quieter: due date left, amount right, then the name, the source link and the button. Black marks today here, as in the month grid.

## Screens
- **`home.html`** (Jasny): four payments. Two come from one policy and are separate rows, each linking to the same source. One is due today; one long title wraps.
- **`home-paid.html`** (Ciemny): after marking the 8 January instalment paid. Only that row is gone; the July one stays.
- **`home-uncertain.html`**: a large EUR amount leads, and a payment has a date but no readable amount. It shows "Nie ustalono", "Niepewna kwota" and the stored reason, as on the item page.
- **`home-empty.html`**: "Nie ma nadchodzących płatności." plus one line on how payments get here. No buttons.

## Keep exactly
1. One row per payment entry, never grouped by source, earliest date first.
2. Each row has a date, amount, title, "Pokaż źródło" and "Oznacz jako zapłacone". The hidden text after both labels names the payment for screen readers.
3. Today shows the black "dzisiaj" pill instead of the weekday. Show the year when it differs from today's.
4. The paid button is soft (`tint`), so "Dodaj do kalendarza" stays the page's one solid black button. It turns black on hover. It is 44 px high and fills the row when it wraps on a phone.
5. The first row leads through `:first-child`. All rows share the same markup, so the next payment becomes the lead by itself.
6. A payment with a date but no amount is listed, never hidden. One without a date is not upcoming and stays on the item page.
7. No horizontal scrolling at 375 px.

## Changes outside the card
- The phone header gets a "Płatności" link, because the card sits below a long calendar.
- "Dodaj" now also shows on desktop, because payments push intake down. Remove `.jump { display: none; }` from the desktop rules in the app's `home.css`; `payments.css` hides only "Płatności" there.

## For the developer
- `payments.css` is the new part. The mockup's `home.css` repeats the app's shell and calendar; don't copy it over the app's files.
- Reuse `ItemModel.Amount` for amounts and currency. Link typed notes to `/notes/{id}` and files to `/sources/{id}`, as the calendar does.
- Mockup forms omit `method`, the payment ID and the antiforgery token; add them. Redirecting to `/#payments` after saving keeps the user at the list.
- There is no confirmation step or undo: undo is a non-goal in the spec.
- The mockup's calendar rows omit the app's "Szczegóły" link; keep the app's calendar as it is.

## Tokens
`card` for the surface, `tint` for dividers and the button, `ink` for today and hover, `attention` only for an unread amount. Amounts use `display` for the first row and `title` for the rest, with tabular figures.

## References
Awwwards had little that fits. I read only the text description of the one site listed, not its pages. The tools gave its slug, so I built the page address from that.

## Please check
I could not render the pages. In the screenshots, look first at the phone header (three controls in one row) and at how the paid button wraps at 390 px.

### Screens

**Home with upcoming payments, Jasny**: Four unpaid payments in due-date order: one due today, two instalments from the same source as separate rows, and a long title that wraps.

`mockup/home.html`; screenshots `screens/home-desktop.png`, `screens/home-mobile.png`

**Home after marking one paid, Ciemny**: The dark theme after the 8 January instalment was marked paid: only that row is gone, the other instalment from the same source stays.

`mockup/home-paid.html`; screenshots `screens/home-paid-desktop.png`, `screens/home-paid-mobile.png`

**Home with an unread amount**: A large amount in EUR leads, and a payment with a known date but no readable amount shows Nie ustalono with the reason.

`mockup/home-uncertain.html`; screenshots `screens/home-uncertain-desktop.png`, `screens/home-uncertain-mobile.png`

**Home without upcoming payments**: The empty state after the last visible payment is marked paid: a short Polish message and no payment actions.

`mockup/home-empty.html`; screenshots `screens/home-empty-desktop.png`, `screens/home-empty-mobile.png`

### References (inspiration only, from Awwwards)

- [Hole money – finance manager](https://www.awwwards.com/sites/hole-money-finance-manager): From its text description only: a simple, minimalist, native-feeling approach to personal money. Here that means plain rows where size alone ranks the amounts, with no charts or money colours.

