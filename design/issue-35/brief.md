# Design brief for #35

Written by the factory's UX designer (ADR-063). Build the screens in `mockup/` with the tokens in `tokens.css`; the screenshots are in `screens/`.

## Direction: the same calm list, with missed bills marked in yellow
All tokens are unchanged from the approved design (#14, same as #7). The card keeps its place, rows, buttons and large first amount. Two things change: the copy, and a yellow **po terminie** pill beside the date of a missed bill.

Black already means today, here and in the month grid. Yellow (`attention`) already means "look at this" elsewhere in the app. So a missed bill stands out without red and without a new colour. The words carry the meaning; colour only helps you find them.

## Copy, the same in all four states
- Heading: **Do zapłaty**
- Subtitle: **Według terminu**
- Empty message: **Nie ma niezapłaconych płatności z terminem.**
- Empty hint, unchanged: **Płatność z terminem, odczytana z dokumentu lub notatki, pojawi się tutaj.**

## Screens
- **`home.html`** (Jasny, mixed): two overdue bills, oldest first, then one due today, then a future one with its weekday. The oldest leads with the large amount. One long title wraps.
- **`home-overdue.html`** (Ciemny, overdue only): the first bill is from last year, so its date shows the year. The second has no readable amount, so "po terminie" and "Niepewna kwota" appear in one row. The third was due yesterday.
- **`home-upcoming.html`** (Jasny, upcoming only): no pills, just weekdays. The heading and subtitle still fit.
- **`home-empty.html`** (Jasny): the message and hint, with no rows or buttons.

## Keep exactly
1. One list in ascending due-date order. No separate overdue section, count or total.
2. One label after each date: `late` with "po terminie" before today, `now` with "dzisiaj" today, otherwise the weekday with no class. An overdue row shows no weekday.
3. The pill is visible text inside `.due`, right after `<time>`, so screen readers read it with the date.
4. The first row leads through `:first-child`, whatever its status. Overdue rows get no tinted background, border or icon.
5. Show the year when it differs from today's, as now. This matters more with old bills.
6. Source link, paid button, hidden payment names, amount formatting and the unread-amount block stay as they are.
7. No horizontal scrolling at 375 px. If date, pill and amount don't fit on one line, the amount wraps below the date; the pill text itself never breaks.

## For the developer
- The only CSS change is in `payments.css`: `.due .late` joins the `.due .now` rule, which also gains `white-space: nowrap`, and one line gives `.late` its `attention` background and `ink` text.
- The mockup's `home.css` repeats the app's shell and calendar. Don't copy it over the app's files.
- Mockup forms omit `method`, the payment ID and the antiforgery token. Keep the app's existing form.
- The phone header link "Płatności" stays; it still names the card's content.
- Confirmation and undo belong to #36 and are not drawn here.

## Tokens
`attention` with `ink` text for overdue, `ink` with `white` text for today, `ink-soft` for weekdays and the subtitle. The pill uses `font-size-small`, `font-weight-medium`, `space-s` and `radius-pill`, exactly like "dzisiaj".

## References
Awwwards searches returned little that fits. I read only the text description of the one site listed. The tools gave its slug, not its Awwwards address; the address is the one recorded in the #7 brief.

## Please check
I could not render the pages. In the phone screenshots, look first at the second row of `home.html`, where date, pill and a long amount share a narrow line, and at the second row of `home-overdue.html`, which has two yellow pills.

### Screens

**Home with overdue, today's and future payments, Jasny**: The mixed list in due-date order: two overdue bills marked po terminie, one due today, one future bill with its weekday, and a long title that wraps.

`mockup/home.html`; screenshots `screens/home-desktop.png`, `screens/home-mobile.png`

**Home with only overdue payments, Ciemny**: The dark theme with three overdue bills: one from last year with its year shown, one with an unread amount, and one due yesterday.

`mockup/home-overdue.html`; screenshots `screens/home-overdue-desktop.png`, `screens/home-overdue-mobile.png`

**Home with only future payments**: Two future bills with weekday labels and no overdue mark, showing that the same heading and subtitle still fit.

`mockup/home-upcoming.html`; screenshots `screens/home-upcoming-desktop.png`, `screens/home-upcoming-mobile.png`

**Home without unpaid dated payments**: The empty state: what is absent and how a dated payment gets listed, with no rows or payment actions.

`mockup/home-empty.html`; screenshots `screens/home-empty-desktop.png`, `screens/home-empty-mobile.png`

### References (inspiration only, from Awwwards)

- [Hole money – finance manager](https://www.awwwards.com/sites/hole-money-finance-manager): From its text description only: a simple, minimalist, native-feeling approach to personal money. Here that means a missed bill gets one small worded label in a plain row, with no alarm panel or chart.

