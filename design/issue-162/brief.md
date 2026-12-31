# Design brief for #162

Written by the factory's UX designer (ADR-063). Build the screens in `mockup/` with the tokens in `tokens.css`; the screenshots are in `screens/`.

## Direction
A calculated answer reads like a receipt: the question, **what was counted**, one large result, then the rows it came from. It extends #157's Ask card. **Tokens are unchanged**, so both themes work.

## Order in the card
1. Question, small and grey (as in #157).
2. `.ask-scope`: what was counted, built by code from the intent, for example "Niezapłacone rachunki z terminem 1–31 stycznia 2027". It is ink, not grey, so a misread question is easy to spot. Always name the status, period and title filter that were used.
3. `.ask-figure`: the result in `display` size, larger than #157's quoted answers. Results in words use `title` size (`.words`).
4. `.ask-rows`: one tinted block. Each row is one link to `/items/{id}`.

## Screens
- **home-total:** January total and its two bills.
- **home-due (Ciemny):** this week's unpaid bills, earliest due first, with a long title and the existing "po terminie" and "dzisiaj" pills. An unknown amount says "Nie ustalono".
- **home-date:** a date range as the result, with its start day and time below.
- **answer-kinds (sheet):** event count, two currencies, several matching dates, overdue.
- **answer-gaps (sheet):** partial total, no known amounts, and three empty results.

The sheets show only the part of the card below the field. Their small state names are not part of the app.

## Rules behind the states
- **Currencies:** one figure each, side by side, wrapping on a phone. With more than one, add "Każda waluta jest policzona osobno."
- **Partial total:** yellow "Suma częściowa" above the figure, and "Nie doliczono rachunków bez kwoty lub waluty: N." below. Those rows stay in the list. This is the only new use of `attention`.
- **No known amount:** "Nie da się policzyć sumy", never 0. A saved zero is shown as 0,00 zł.
- **Empty:** "0 wydarzeń", "Nie ma takich rachunków" or "Nie ma zapisanej daty", always with the scope line, no rows and no yellow.
- **Several dates match:** show the count and list every date; don't pick one.
- **Two events from one item:** one row with the item's title and a line per event, so the item is linked once. Bills from one item in a total work the same way, with each amount in its line. In a due list every bill keeps its own row, as the spec asks.
- **More than five rows:** the first five, then a native `<details>` "Pokaż pozostałe (N)". This is my choice, to keep Do zapłaty close on a phone.
- **"Nie wiem"**, limit, failure and waiting stay exactly as #157 built them.

## Tokens in use
`display` + `medium` for the result; `body` + `medium` for the scope; `small` + `ink-soft` for row details; `tint` + `radius-control` for the row block; `space-touch` as the minimum row height; tabular figures for amounts.

## Inspiration
From Hole money: plain, native-looking money figures with little decoration around them. I had only its Awwwards description, not a view of its screens, and built the reference URL from the site slug.

## Keep exactly
1. Order: question → scope → result → rows. Never show a result without its scope line.
2. Polish texts, with correct plurals (1 rachunek, 3 rachunki, 5 rachunków; 1 wydarzenie, 4 wydarzenia, 0 wydarzeń).
3. The new hint under Zapytaj: "Odpowiedzi z notatek, zapisanych stron, wydarzeń i rachunków, które widzisz."
4. The status line announces scope and result together, once. #157's behaviour stays: clear the field after an answer, keep focus, don't scroll.
5. Reuse the app's formats: `ItemModel.Amount`, `EventDateRange.Label`, `HomeCalendar.DayLabel` (add the year when it isn't this year) and "bez podanej godziny".
6. Move `answer.css` to `home.css`. `app.css` only repeats existing styles: don't copy it. Mockup links are placeholders.

### Screens

**Total to pay in January**: Home in Jasny with a calculated total: what was counted, the sum, and the two bills it comes from, each linking to its item.

`mockup/home-total.html`; screenshots `screens/home-total-desktop.png`, `screens/home-total-mobile.png`

**What is due this week, Ciemny**: The unpaid list in due order in the dark theme: overdue, due today with a long title, and a bill with an unknown amount.

`mockup/home-due.html`; screenshots `screens/home-due-desktop.png`, `screens/home-due-mobile.png`

**When is the camp**: A date answer for an event lasting several days, with its start day and time and a link to the item.

`mockup/home-date.html`; screenshots `screens/home-date-desktop.png`, `screens/home-date-mobile.png`

**Kinds of calculated answers, side by side**: Comparison sheet: an event count with two events from one item, totals in two currencies with more than five rows, several matching dates, and overdue bills.

`mockup/answer-kinds.html`; screenshots `screens/answer-kinds-desktop.png`, `screens/answer-kinds-mobile.png`

**Missing data and empty results, side by side**: Comparison sheet: a partial total, no known amounts, zero events, no matching bills and no saved date.

`mockup/answer-gaps.html`; screenshots `screens/answer-gaps-desktop.png`, `screens/answer-gaps-mobile.png`

### References (inspiration only, from Awwwards)

- [Hole money – finance manager](https://www.awwwards.com/sites/hole-money-finance-manager): Its description of a simple, native, minimalist finance manager: let the money figure lead and keep decoration away from it. Here the figure always sits under a sentence saying what was counted.

