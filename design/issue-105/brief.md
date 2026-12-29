# Design brief for #105

Written by the factory's UX designer (ADR-063). Build the screens in `mockup/` with the tokens in `tokens.css`; the screenshots are in `screens/`.

# Pick any day in Home's month (#105)

## Direction: three marks, three shapes
All tokens are unchanged from the approved style. The month card keeps its layout, and every day becomes a round link. Each mark has its own shape, so they work without colour and can share one day:
- **Dot** under the number, plus a heavier number: the day has events.
- **Ring** inside the circle: the selected day.
- **Filled black circle**: today.

The tinted seven-day band and its key stay. `Dziś` is a white pill to the left of the arrows, so the arrows don't move. The final look of the merged calendar belongs to #107.

## Screens
- **`home.html`** (Jasny): 20 December, a past day without events, is selected. The list starts at 28 December with a long title. Dots on 3 and 15 December stay.
- **`home-today.html`** (Ciemny): after `Dziś`. 29 December has the fill, ring and dot together.
- **`home-other-month.html`** (Jasny): January after the next arrow. There is no ring and the whole month is listed.
- **`home-nothing-after.html`** (Jasny): 20 January is selected with no later events. One sentence replaces the list; earlier dots stay.
- **`day-states.html`**: a comparison sheet, not an app screen. It shows ten day states, including focus and loading, and the failure message.

The seven-day card is unchanged. Payments are shortened and intake is left out of the mockup.

## Keep exactly
1. The ring is 2 px, inset by `space-xs`. The 3 px focus outline stays outside the circle, so a selected and focused day shows two separate rings.
2. The dot sits at `bottom: space-s`, inside the ring.
3. On today, the ring and dot turn white through `currentColor`.
4. Every day, arrow and `Dziś` is 2.75rem high (44 px). Day links may narrow slightly at 375 px.
5. Accessible name order: `29 grudnia, dzisiaj, wybrany, pokaż wydarzenia`, leaving out what doesn't apply. `aria-current="date"` is only for today.
6. `Dziś` is always visible and looks the same when today is already selected.
7. Empty text: `Od tego dnia do końca miesiąca nie ma wydarzeń.` A month with no events keeps its current text.
8. No visible line explains the selection. The hidden table caption does: `Dni miesiąca. Wybierz dzień, aby zobaczyć wydarzenia od tego dnia do końca miesiąca.`

## For the developer
- `days.css` holds all new app CSS. Rules 1 and 2 go into `calendar.css`, replacing the old `.days a…` and `.days [aria-current]` rules. Rule 3 goes into `feedback.css`. Keep the rule order.
- `app.css` repeats existing styles and `sheet.css` serves only the sheet. Don't copy either.
- Classes: `has-events` and `selected` on the day link, `to-today` on `Dziś`. Keep the `<span>` inside `Dziś`; the existing loading style fades it.
- Giving `Dziś` `data-direction="today"` lets the existing focus code tell it from today's cell, which has the same address.
- Reuse the alert under `.month-head`, with the day in its title: `Nie udało się wczytać: 15 grudnia`.

## Tokens
`ink` for the ring, dot and today's fill; `white` for the selected day's background and `Dziś`; `tint` for the band; `attention` only for a failure. `Dziś` uses `font-size-small` and `font-weight-semibold`.

## Reference and checks
Awwwards had no calendar match. I used only the text description of the site listed, and built its page address from the slug the tool gave. I could not render the pages. In the screenshots, check first the month name beside `Dziś` and the arrows at 390 px, then the dot inside the ring on 29 December.

### Screens

**Past day without events selected, Jasny**: 20 December is selected and has no events. The list starts with the next event, 28 December, whose long title wraps. Earlier event days keep their dots.

`mockup/home.html`; screenshots `screens/home-desktop.png`, `screens/home-mobile.png`

**After Dziś, Ciemny**: Today, 29 December, is selected and has an event, so the fill, ring and dot appear together. The list starts today. Shows the dark theme.

`mockup/home-today.html`; screenshots `screens/home-today-desktop.png`, `screens/home-today-mobile.png`

**Another month after the arrow, Jasny**: January 2027 while the selected day is in December: no day has a ring and the whole month is listed.

`mockup/home-other-month.html`; screenshots `screens/home-other-month-desktop.png`, `screens/home-other-month-mobile.png`

**No events from the selected day, Jasny**: 20 January is selected and the month has only earlier events. One sentence replaces the list and the earlier dots stay.

`mockup/home-nothing-after.html`; screenshots `screens/home-nothing-after-desktop.png`, `screens/home-nothing-after-mobile.png`

**Reference sheet: day states and failure**: Not an app screen. Compares ten day states, including focus and loading, and shows the message when a day can't be loaded.

`mockup/day-states.html`; screenshots `screens/day-states-desktop.png`, `screens/day-states-mobile.png`

### References (inspiration only, from Awwwards)

- [SevenGrid](https://www.awwwards.com/sites/sevengrid): From its text description only: a calm grid of days that you tap directly. Here every day of the month became a tap target, with quiet shape marks instead of extra colours.

