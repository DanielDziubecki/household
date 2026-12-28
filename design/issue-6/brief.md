# Design brief for #6

Written by the factory's UX designer (ADR-063). Build the screens in `mockup/` with the tokens in `tokens.css`; the screenshots are in `screens/`.

## Direction: the same calm sky, now with a real calendar
All token values are unchanged from the approved #3 design. The left column becomes two stacked layers: **Najbliższe 7 dni** on top, the **month** under it. Intake keeps its place. Both themes work as before.

The seven-day window is also a soft band across the month grid, so you can see where the two views overlap. Today is the only black circle in the grid. A dot marks a day with events.

## What changes on Home
- "Najbliższe wydarzenie" becomes the lead of the seven-day card: first event large, the rest as rows.
- "Kolejne wydarzenia" and "Minione" go away. Those events are now in their months. **Consequence:** an event more than a week ahead is seen only by browsing to its month.

## Screens
- **`home.html`**: December, today is the 29th. Past events use a lighter weight; a long title wraps.
- **`home-next-month.html`**: January 2027. The top card is identical; the band covers 1–4 January and 5 January is outside it.
- **`home-added.html`** (Ciemny): after an upload dated outside the current month.
- **`home-empty-month.html`**: February, "W wybranym miesiącu nie ma wydarzeń." Arrows and the seven-day card stay.
- **`home-empty-week.html`**: "W tych dniach nie ma wydarzeń"; the month still lists its events.
- **`home-first.html`**: nothing saved yet; the hint moves into the top card.

Phone: seven days, month, intake. Desktop: calendar left, intake right.

## Keep exactly
1. Seven days = today in Warsaw plus six dates, never affected by the chosen month. The range is always shown.
2. Arrows are plain links that work without JavaScript, 44 px, with the target month in their label. The heading always shows the year.
3. The week starts on Monday. Days of neighbouring months stay blank.
4. A day with events links to its first row in the list below; other days are plain text. Put the `day-…` id only on that day's first row.
5. Every event row in both views has "Pokaż źródło" to the same `/sources/{id}`.
6. Band (`soon`), its legend and the black circle appear only when the shown month contains those dates.
7. No horizontal scrolling at 375 px.

## For the developer
- `calendar.css` is the new part. `home.css` repeats the app's shell; remove the old `.nearest`, `.upcoming`, `.past`, `.under` and `.edge` rules once unused.
- Suggested link: `/?month=2027-01#month`. No parameter means the current Warsaw month. Arrows drop `submitted`, so an old notice doesn't return.
- After a successful upload with no `month`, open the new event's month so "Przejdź do wydarzenia" has a target. Use `id="event-new"` once: in the seven-day card if the event is there, otherwise in the month. "Nowe" may show in both.
- Problem notices, the theme script and the intake form stay as they are. The mockup omits the form's `accept`, `method` and antiforgery token; keep the app's.
- In the seven-day rows, show the year when it differs from today's. Month rows don't need it.
- Render the calendar as its own partial. The payments widget (#7) is not drawn here.
- In the mockup, arrows without a drawn target month stay on the page.

## Tokens
`card` for the top layer, `card-quiet` for the month, `tint` for the band and dividers, `ink` for today, `white` for the arrows. `attention` stays reserved for problems.

## References
The Awwwards search had no calendar product. I read only the text descriptions of the two sites listed, not their pages. One suggested a single leading item; the other, date-based browsing with details close by. The layers, band and dots are Household's own.

## Please check
I could not render the pages. In the screenshots, look first at the band's rounded ends and the grid at 390 px.

### Screens

**Home, current month, Jasny**: The next seven days (29 December to 4 January) above December 2026: day grid with today, event dots and the seven-day band, then the month's events including past ones and a long title.

`mockup/home.html`; screenshots `screens/home-desktop.png`, `screens/home-mobile.png`

**Home, browsed to January 2027**: One step forward across the year boundary: the seven-day card is unchanged, 4 January appears in both views and 5 January only in the month.

`mockup/home-next-month.html`; screenshots `screens/home-next-month-desktop.png`, `screens/home-next-month-mobile.png`

**Home after an upload, Ciemny**: The dark theme with the success notice: the calendar opens on the new event's month and marks it Nowe.

`mockup/home-added.html`; screenshots `screens/home-added-desktop.png`, `screens/home-added-mobile.png`

**Home, month without events**: February 2027 has no events and says so in Polish; month arrows and the seven-day events stay available.

`mockup/home-empty-month.html`; screenshots `screens/home-empty-month-desktop.png`, `screens/home-empty-month-mobile.png`

**Home, seven days without events**: The seven-day card says there are no events in its dates, while December still lists its own events.

`mockup/home-empty-week.html`; screenshots `screens/home-empty-week-desktop.png`, `screens/home-empty-week-mobile.png`

**Home before the first document**: Nothing is saved yet: the top card explains what to add, and the month shows an empty grid with its own empty text.

`mockup/home-first.html`; screenshots `screens/home-first-desktop.png`, `screens/home-first-mobile.png`

### References (inspiration only, from Awwwards)

- [miralife.app](https://www.awwwards.com/sites/miralife-app): From its text description only: one headline score leads and the rest supports it. Here the first event of the seven days leads and everything else is quieter.
- [MyChess.Events](https://www.awwwards.com/sites/mychess-events): From its text description only: a place to discover events, each with its details. Here the month grid is for finding a day and the list right below it holds the details and source link.

