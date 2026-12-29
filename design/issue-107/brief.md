# Design brief for #107

Written by the factory's UX designer (ADR-063). Build the screens in `mockup/` with the tokens in `tokens.css`; the screenshots are in `screens/`.

# One calendar on Home (#107)

## Direction
The approved style and all tokens are unchanged. The seven-day card, its band and its key are gone. One card remains: a compact month, then its event list. **The nearest event is now the loudest thing in the card.** The month name stays at `title` size on both widths, while the first event is `title` on a phone and `display` on desktop.

The single card uses the near-solid `card` background instead of `card-quiet`. White controls would disappear on it, so Dziś, the arrows, `Pokaż więcej` and the selected day use `tint`.

## Screens
- **`home.html`** (Jasny): six-row May 2027, today 10 May. The nearest event is 12 May, ten rows run into September, then `Pokaż więcej`. One long title wraps.
- **`home-past.html`** (Ciemny): 4 May selected. It has a ring, today a filled circle. The list starts on 4 May; past events use regular weight. 2 May keeps its dot although its row isn't listed.
- **`home-empty.html`** (Jasny): no events at all. A short statement and a hint on how to add one.
- **`home-nothing-after.html`** (Ciemny): events exist, but none from the selected day, 20 June. Uses its own sample data.

Payments and intake are shortened in the mockup; the notifications card is left out.

## The 375 x 800 fold
By calculation, with six week rows and a two-line title, the first event's date ends at about 740 px, or 765 px if the time wraps. I could not render the pages, so the browser check must confirm it. The room comes from:
1. Day rows of exactly 44 px, with no vertical cell padding.
2. `space-s` under the month heading and above the divider, `space-m` below the divider.
3. The year in `small` under the month name.
4. Date and time on one line; the time wraps as one piece when needed.

On a phone the grid extends `space-s` into the card's side padding, so each day keeps a 44 px target.

## Keep exactly
1. Order: month heading and controls, grid, start line, list, `Pokaż więcej`.
2. Dot = has events, ring = selected, filled circle = today. They can combine.
3. Start line, year rule, `Nowe`, row focus and paging failure stay as in #106.
4. No events at all (`HasEvents` is false): `Nie ma jeszcze żadnych wydarzeń.` plus the existing hint. This replaces `Nic jeszcze nie zapisano.`, which is untrue when saved items simply have no dates. Update the Home tests that expect the old text; `/items` keeps it.
5. Events exist, but none in the list: `Od wybranego dnia nie ma wydarzeń.`, without the hint.
6. Phone order: calendar, payments, intake. Desktop: calendar left, the rest right.

## For the developer
- `mockup/calendar.css` is the complete replacement for `wwwroot/calendar.css`.
- In `home.css`, remove the `.week` and `.month` order rules and correct the layout comment. Nothing else there changes.
- `mockup/app.css` repeats existing styles. Don't copy it.
- Busy and error styles in `feedback.css` stay as they are.
- When `Pokaż więcej` finds changed events, replace the card without a message and keep the scroll position. It needs no new visual.

## References and checks
Awwwards had no match for a calendar or agenda. The two event sites I opened gave nothing I used, so none is listed. In the screenshots, check the fold and the contrast between the tinted controls and the card first.

### Screens

**Many events, Jasny**: The single calendar card with a six-row May 2027 above the event list. The nearest event is prominent, ten events run past the month into September, one long title wraps, and Pokaż więcej follows.

`mockup/home.html`; screenshots `screens/home-desktop.png`, `screens/home-mobile.png`

**Past date selected, Ciemny**: 4 May is selected with a ring while today, 10 May, is a filled circle. The list starts on 4 May with past events in regular weight, and the earlier 2 May keeps its dot in the grid.

`mockup/home-past.html`; screenshots `screens/home-past-desktop.png`, `screens/home-past-mobile.png`

**No events at all, Jasny**: The month stays usable without any dots. Below it, a short statement says there are no events yet and a hint explains how to add one. Payments are empty too.

`mockup/home-empty.html`; screenshots `screens/home-empty-desktop.png`, `screens/home-empty-mobile.png`

**No events from the selected day, Ciemny**: June 2027 with 20 June selected. Earlier days keep their dots, but nothing follows the selected day, so the list shows one sentence without the hint.

`mockup/home-nothing-after.html`; screenshots `screens/home-nothing-after-desktop.png`, `screens/home-nothing-after-mobile.png`

