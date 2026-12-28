# Design brief for #37

Written by the factory's UX designer (ADR-063). Build the screens in `mockup/` with the tokens in `tokens.css`; the screenshots are in `screens/`.

## Direction: the same sky, one new last line per payment
All tokens are unchanged from the approved design (#14). The item page keeps its layout. Each payment row gains one closing line: the status on the left and, only when paid, `Cofnij` on the right.

Status is a shape plus words, never colour alone:
- **Nie zapłacono**: an open ring, regular weight, soft ink.
- **Zapłacono**: the same ring filled black with a white tick, semibold.

A paid amount also steps back to soft ink, so what is still owed stands out. There is no green or red. Yellow (`attention`) still means only uncertain data.

## Screens
- **`item-mixed.html`** (Jasny): a school trip with three payments, two paid and one not. The unpaid one has a long title that wraps.
- **`item-undone.html`** (Ciemny): the same item after `Cofnij` on "Autokar i nocleg". Only that row changed: open ring, black amount, no button. The first payment stays paid.
- **`item-uncertain.html`**: a paid payment with an unread amount and an unpaid one with an unread date. The yellow pills and reasons stay as today; paid status is separate, on its own line.

An item without payments keeps today's "Nie znaleziono płatności."

## Keep exactly
1. The labels "Zapłacono", "Nie zapłacono" and "Cofnij". Every payment row has a status.
2. The status line comes last in the row. On a phone it spans the full row width, so status and button fit side by side. On desktop it starts under the payment's name and ends at the right edge, under the amount.
3. `Cofnij` is a soft `tint` pill, 44 px high, black on hover, with the app's existing focus outline. It matches "Oznacz jako zapłacone" on Home, the action it reverses.
4. Hidden text after `Cofnij` names the payment for screen readers. The icons are `aria-hidden`.
5. Row order never changes with status, so an undone payment stays where it was.
6. No horizontal scrolling at 375 px.

## For the developer
- `payment-state.css` holds everything new; add its rules to `wwwroot/item.css`. The mockup's `home.css`, `item.css` and `theme.css` repeat the app's own styles; don't copy them over the app's files.
- Add `is-paid` to the `li` when `IsPaid` is true. Keep the row's existing `id` and `data-source`.
- The mockup forms only link between pages. Add `method="post"`, the handler, the hidden payment ID and the antiforgery token.
- Redirect to `/items/{id}#payment-{paymentId}`. It is the same item, but the browser returns to the changed row instead of the top of a long phone page. The rows already have these IDs and a `scroll-margin-top`.
- There is no confirmation step or success banner: the row itself shows the result.

## Tokens
`ink` for the paid mark and hover, `ink-soft` for the unpaid status and paid amounts, `white` for the tick, `tint` for the button. Status and button use `font-size-small`; the button height is `space-touch`.

## References
Awwwards had little that fits. I read only the text descriptions of the two sites listed, not their pages. The tools gave their slugs, so I built the page addresses from those.

## Please check
I could not render the pages. In the screenshots, look first at the status line at 390 px and at the paid amounts in Ciemny.

### Screens

**Item with paid and unpaid payments, Jasny**: Three payments on one item: two paid, each with its own Cofnij button, and one unpaid with a long title that wraps and no button.

`mockup/item-mixed.html`; screenshots `screens/item-mixed-desktop.png`, `screens/item-mixed-mobile.png`

**The same item after Cofnij, Ciemny**: The dark theme after undoing the second payment: only that row is now unpaid and has no button; the first payment stays paid.

`mockup/item-undone.html`; screenshots `screens/item-undone-desktop.png`, `screens/item-undone-mobile.png`

**Paid status next to uncertain data**: A paid payment with an unread amount and an unpaid one with an unread date, showing that paid status stays separate from the yellow uncertainty pills and reasons.

`mockup/item-uncertain.html`; screenshots `screens/item-uncertain-desktop.png`, `screens/item-uncertain-mobile.png`

### References (inspiration only, from Awwwards)

- [Hole money – finance manager](https://www.awwwards.com/sites/hole-money-finance-manager): From its text description only: a native, minimalist approach to personal money. Here that means plain rows with a quiet status mark and no green or red.
- [Everbright Legacy Law](https://www.awwwards.com/sites/everbright-legacy-law): From its text description only: each person's bio carries its own message button. Here each paid payment carries its own Cofnij, inside the row it changes.

