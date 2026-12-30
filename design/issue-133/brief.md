# Design brief for #133

Written by the factory's UX designer (ADR-063). Build the screens in `mockup/` with the tokens in `tokens.css`; the screenshots are in `screens/`.

# Event ranges on Home (#133)

## Direction
The approved Household style, with all tokens unchanged. A range reads on Home exactly as on the item page (#132): the full date range on its own line, one quiet line for the start, and one row per event. The only new CSS is three small rules in `range.css`.

## Month grid
- Every covered day gets the existing dot, semibold number and `, pokaż wydarzenia` cue. Today's fill and the selected ring still combine with it.
- There is no connecting bar. Overlapping ranges would need lanes in 44 px circles, and a bar would compete with today and the selected day. Four dots in a row already read as four days.

## Timeline
**First row (`lead`)**: title, then the full range in the large `.when` line, then `Początek: czwartek, 16:30` in the soft `.time` style.

**Other rows**: the range takes the full line above the title, because it doesn't fit the date column. The title stays in the same column as in every other row. The start line follows the title.

- The range is plain text. Only the start weekday and time sit in `<time datetime>`, so they can't be read as covering the whole range.
- Without a time: `Początek: sobota, bez podanej godziny`.
- One-day events, also those with an equal last day, look exactly as today.

## Wording
Use the existing `EventDateRange.Label`:

| Case | Text |
| --- | --- |
| Same month | 7–10 stycznia 2027 |
| Same year | 30 stycznia – 2 lutego 2027 |
| Across years | 30 grudnia 2026 – 2 stycznia 2027 |

The spec's examples have no spaces around the dash between months. The formatter approved in #132 has them; keep the formatter, so Home and the item page match. A range always shows its year.

## Screens
- **`home.html`** (Jasny): 9 January, inside the 7–10 January trip. The trip is first and all four days are marked.
- **`home-day.html`** (Jasny): 7 January selected. The trip is second after another event that day, still with its full range. The finished one-day event is `gone`; the ongoing trip isn't.
- **`home-new-year.html`** (Ciemny): 1 January selected, with a range from the old year. The January grid marks only 1 and 2 January for it.
- **`range-states.html`**: a comparison sheet, not an app screen. It shows finished and last-day ranges, a new range after `Przejdź do wydarzenia`, and both empty texts.

Payments and intake are shortened in the mockup.

## Keep exactly
1. Add `row-range` only when the last day is after the first. It combines with `lead` and `gone`.
2. `gone` depends on the last day: an event ending today isn't past. It keeps today's look, regular weight, with no new colour.
3. `Nowe` stays directly above the title, so in a range row it sits below the date line.
4. The start line `Wydarzenia od …` still names the selected day, even when the first event began earlier.
5. Row ids, day anchors (on `.day` or `.when`), links, sharing labels and `Pokaż więcej` stay as they are.

## For the developer
Add the rules from `range.css` to `calendar.css`, after the event rows and before the media query. `app.css` and `calendar.css` in the mockup repeat existing styles and `sheet.css` is only for the mockup; don't copy them.

## Tokens
`space-date` stays the date column, `space-xs` separates a range from its title, `ink-soft` is for the start line, and the dot uses the current text colour. No new values.

## Inspiration and checks
Awwwards searches for calendars, event lists and festival programmes gave no comparable screen, so no reference is listed. I could not render the pages. In the screenshots, check first the longest range at 390 px, then the first row's two date lines on desktop.

### Screens

**Home during a range, Jasny**: Today is 9 January, inside the 7–10 January trip. All four days are marked and the trip is the first row with its full range. Further down are a range with a long title and one that crosses into February.

`mockup/home.html`; screenshots `screens/home-desktop.png`, `screens/home-mobile.png`

**First day selected, range in the second row, Jasny**: 7 January is selected. Another event that day comes first and looks past, while the ongoing trip follows as an ordinary row with its full range and does not look past.

`mockup/home-day.html`; screenshots `screens/home-day-desktop.png`, `screens/home-day-mobile.png`

**Range across the new year, Ciemny**: 1 January 2027 is selected while today is 30 December 2026. The January grid marks only the covered January days, and the row shows both original endpoints with their years.

`mockup/home-new-year.html`; screenshots `screens/home-new-year-desktop.png`, `screens/home-new-year-mobile.png`

**Reference sheet: range states**: Not an app screen. Compares finished ranges with one on its last day, a new range after Przejdź do wydarzenia, and the two empty texts on and after a hidden shared range's last day.

`mockup/range-states.html`; screenshots `screens/range-states-desktop.png`, `screens/range-states-mobile.png`

