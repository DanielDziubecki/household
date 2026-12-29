# Design brief for #91

Written by the factory's UX designer (ADR-063). Build the screens in `mockup/` with the tokens in `tokens.css`; the screenshots are in `screens/`.

# Whose event is it? (#91)

## Direction
The approved style and all tokens are unchanged. Two things are added to the calendar card from #107: a quiet ownership line in every event row, and one control where the list starts. The event title stays the loudest thing.

**The label** is plain text with a small picture, under the date and time. It isn't a pill, because pills are controls and `Nowe`. The picture echoes the two circles on the item page (#90): you are always the left circle, the other person the right one, and the filled circle is whoever added the event.
- `Prywatne`: one filled circle.
- `Udostępnione przez Ciebie`: left filled, right outlined.
- `Udostępnione przez drugą osobę`: right filled, left outlined.

The words carry the meaning; the picture only speeds up scanning and is `aria-hidden`. No category uses its own colour.

**The control** sits to the right of `Wydarzenia od…`, below the grid. It reads `Ukryj udostępnione` or `Pokaż udostępnione`. While shared events are hidden it has a 2 px ring, the same mark as the selected day, so an active filter is visible.

## Screens
- **`home.html`** (Jasny): six-row May, all three categories, a long title that wraps, `Pokaż więcej`.
- **`home-hidden.html`** (Ciemny): the same month with shared events hidden. Days with only shared events lose their dot; 18 May keeps its dot because it also has a private event. The next private event becomes the large first row. The unfinished note stays.
- **`home-only-shared.html`** (Jasny): 20 June selected and only shared events follow. `Od wybranego dnia nie ma prywatnych wydarzeń.` The control stays in place.
- **`label-states.html`** (Ciemny): past rows, `Nowe` while hidden, failure and busy. A reference sheet, not an app page.

Payments and intake are shortened; the notifications card is left out.

## The 375 x 800 fold
The control is 44 px high. The start line's old padding gives way to it, so the first event moves down by about 14 px. From the estimates in #107, its date should end at about 754 px, or 779 px if the time wraps. I could not render the pages, so the browser check must confirm this. On a phone the start line may wrap to two lines beside the control; the control's text never wraps.

## Keep exactly
1. Row order: `Nowe`, title, date and time, ownership label, source links. The label goes below the date to protect the fold.
2. The label is on every row, also the first and past ones.
3. The control is always shown and never moves between states.
4. Day dots stay single and don't show the category.
5. Label and control texts as written above.

## For the developer
- `mockup/shared.css` is the only new CSS. Put it in `wwwroot/calendar.css` before the media query, and its last block inside that query. The mockup's `calendar.css` and `app.css` repeat existing styles; don't copy them.
- Wrap `.from` and the control in `.list-head`, which takes over the divider. The control is `<a class="shared-toggle" data-region="month"><span>…</span></a>`.
- Set `data-shared="hidden"` on `#month` only while shared events are hidden; the ring depends on it.
- In `feedback.css`, add `.shared-toggle` to the busy selectors that list `.more`, including the reduced-motion one.
- Progress text: `Ukrywam udostępnione wydarzenia…` or `Pokazuję udostępnione wydarzenia…`.
- On failure, show the message directly after `.list-head`: `Nie udało się ukryć udostępnionych` or `Nie udało się pokazać udostępnionych`, then `Kalendarz się nie zmienił. Spróbuj jeszcze raz.`

## References and checks
Awwwards had no match for a calendar, agenda or filter. The event sites I opened gave nothing I used, so none is listed. In the screenshots, check the start line beside the control at 390 px and the small circles first.

### Screens

**All events, Jasny**: Home with a six-row May 2027 and events of all three categories. Every row has its ownership label, one long title wraps, and the control reads Ukryj udostępnione.

`mockup/home.html`; screenshots `screens/home-desktop.png`, `screens/home-mobile.png`

**Shared events hidden, Ciemny**: The same month with only private events in the list and in the day dots. The control has a ring and reads Pokaż udostępnione; the unfinished note is still there.

`mockup/home-hidden.html`; screenshots `screens/home-hidden-desktop.png`, `screens/home-hidden-mobile.png`

**Only shared events left, Jasny**: June with 20 June selected and shared events hidden. No private event follows, so the list says so in one sentence and the control stays available.

`mockup/home-only-shared.html`; screenshots `screens/home-only-shared-desktop.png`, `screens/home-only-shared-mobile.png`

**Label and control states, Ciemny**: Reference sheet, not an app page: past events with all three labels, a new private event while shared ones are hidden, a failed change, and the control while loading.

`mockup/label-states.html`; screenshots `screens/label-states-desktop.png`, `screens/label-states-mobile.png`

