# Design brief for #106

Written by the factory's UX designer (ADR-063). Build the screens in `mockup/` with the tokens in `tokens.css`; the screenshots are in `screens/`.

# One list that continues past the month (#106)

## Direction
The approved style and all tokens are unchanged. The grid stays as #105 built it. Below it, the list becomes one timeline with three new parts:
- **A start line** above the list: `Wydarzenia od dzisiaj`. The arrows no longer change the list, so January can sit above a list that starts in December. This line explains why. It replaces #105's rule that no visible line explains the selection.
- **A prominent first event**, full width, one type step below the seven-day card's lead, so that card stays the loudest until #107.
- **`Pokaż więcej`**, a full-width white pill in the style of the month arrows.

## Screens
- **`home.html`** (Jasny): first batch of 10, ending between two events on 9 March. A long title wraps.
- **`home-more.html`** (Jasny): after the next arrow and one more batch. The grid shows January, the list still starts today, focus is on the first added row and the pill is gone.
- **`home-distant.html`** (Ciemny): the only event is in September 2027.
- **`home-jump.html`** (Jasny): after `Przejdź do wydarzenia`. The grid shows May, 22 May has the ring, and the row has `Nowe` and focus.
- **`list-states.html`**: a comparison sheet, not an app screen. Loading, failure, a past event, a new event mid-list, and the empty list.

Payments and intake are shortened in the mockup.

## Keep exactly
1. Start line: `Wydarzenia od dzisiaj` when the list starts today, otherwise `Wydarzenia od 15 grudnia`, with the year when it isn't the current one. It names the start day, not the first event's date.
2. The first event stays an `<li class="row lead">` with the usual row id. It has no date column; its `.when` line holds the full date and time.
3. Rows show the year under the date when it isn't the current one.
4. Past events use `gone` (regular weight), also when first.
5. `Nowe` sits above the title.
6. Focus after loading or a jump goes to the whole row, with the 3 px outline. Loading more must not scroll.
7. The pill is 52 px high and absent when nothing is left. It shows no count.
8. Failure appears below the pill, which stays usable: `Nie udało się wczytać kolejnych wydarzeń` / `Lista się nie zmieniła. Spróbuj jeszcze raz.`
9. Empty: the start line, then `Od wybranego dnia nie ma wydarzeń.`
10. Table caption: `Dni miesiąca. Wybierz dzień, aby zobaczyć wydarzenia od tego dnia.`
11. Announcement: `Pokazano kolejne wydarzenia: 4.`

## For the developer
- `timeline.css` holds all new CSS. Rules 1–3 go at the end of `calendar.css`. For rule 4, add `.more` to the shared busy selectors in `feedback.css`, and put the `.more + .action-problem` rule after `.month > .action-problem`.
- `app.css` repeats existing styles and `sheet.css` is only for the mockup. Don't copy either. `show-focus` imitates `:focus-visible`.
- An event already on the page is only scrolled to and focused; the grid and start line don't change.

## Tokens
`white` for the pill, `ink` for its hover and loading state, `ink-soft` for the start line, `tint` for dividers and `Nowe`, `attention` only for failure. The first event's title uses `font-size-title` on a phone and `font-size-display` on desktop.

## References and checks
Awwwards had no match for a calendar, agenda or load-more list. Two event sites I opened gave nothing I used, so no reference is listed. I could not render the pages. In the screenshots, check first the start line's spacing under the grid, then the focus outline inside the card at 390 px.

### Screens

**First batch from today, Jasny**: The list starts today with a prominent first event and runs past the month into March 2027. Ten events are shown, one title wraps, and Pokaż więcej follows the last row.

`mockup/home.html`; screenshots `screens/home-desktop.png`, `screens/home-mobile.png`

**All events loaded, another month shown, Jasny**: The grid shows January while the list still starts today. Four more events are added, focus is on the first of them, and Pokaż więcej is gone because nothing is left.

`mockup/home-more.html`; screenshots `screens/home-more-desktop.png`, `screens/home-more-mobile.png`

**Only a distant event, Ciemny**: Nothing this week or month: the seven-day card says so, and the list shows the September 2027 event as its first entry with the year. Shows the dark theme.

`mockup/home-distant.html`; screenshots `screens/home-distant-desktop.png`, `screens/home-distant-mobile.png`

**After Przejdź do wydarzenia, Jasny**: A concert in May 2027 was just added. The grid shows May with 22 May selected, the list starts on that date, and the event has the Nowe mark and focus. The receipt with both links is in the intake card.

`mockup/home-jump.html`; screenshots `screens/home-jump-desktop.png`, `screens/home-jump-mobile.png`

**Reference sheet: list states**: Not an app screen. Compares Pokaż więcej while loading and after a failure, a new past event, a new event in the middle of the list, and no events from the selected day.

`mockup/list-states.html`; screenshots `screens/list-states-desktop.png`, `screens/list-states-mobile.png`

