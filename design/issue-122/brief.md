# Design brief for #122

Written by the factory's UX designer (ADR-063). Build the screens in `mockup/` with the tokens in `tokens.css`; the screenshots are in `screens/`.

# Backup status on the owner's Home (#122)

## Direction
The approved style and all tokens are unchanged. The status is only as loud as the news: when the copy is fine it is the last quiet line of the page, and when something is wrong it becomes a compact strip above the calendar. The strip is smaller than a card, so the day's events stay the main thing on Home.

## Screens
- **`home.html`** (Jasny), copy is current: one small centred line with a check mark, below the Powiadomienia card. No card and no colour.
- **`home-failed.html`** (Jasny), latest attempt failed: a yellow strip with the warning triangle.
- **`home-overdue.html`** (Ciemny), no attempt recorded in time: the same yellow strip with a clock. Icon and heading both differ from the failure, so the two are not told apart by colour.
- **`home-unverified.html`** (Jasny), status could not be read: a white strip with a question mark. Not knowing is not a failure, so there is no yellow.

On a desktop, heading and sentence share one line where they fit. On a phone the sentence goes below the heading and wraps. The other cards are shortened in the mockup, and the three strip pages leave out intake and Powiadomienia; the real Home keeps everything.

## Keep exactly
1. Fixed copy, with no dates, times or technical words:
   - Current: `Kopia zapasowa jest aktualna`
   - Failed: `Ostatnia kopia zapasowa się nie udała` / `Najnowsze zmiany mogą nie być zabezpieczone. Następna próba ruszy sama o zwykłej porze.`
   - Overdue: `Kopia zapasowa się spóźnia` / `Nowa kopia nie pojawiła się o zwykłej porze. Najnowsze zmiany mogą nie być zabezpieczone.`
   - Not verified: `Nie udało się sprawdzić kopii zapasowej` / `Nie wiemy, czy jest aktualna. Odśwież stronę za kilka minut.`
2. The strip goes inside `main`, after the `Przypisano typ` notice and before the untyped items and `.home`. The quiet line is the last element of `main`, after `_Notifications`.
3. Never show both. For a non-owner, or with the check off, render no element and no empty space.
4. No button, link or close control: there is nothing the owner can do from Home.
5. The strip is a `section` labelled by its `h2`, without `role="alert"` or `role="status"`: it is part of the loaded page, not a reaction to an action. Icons are `aria-hidden`; the words carry the meaning.

## For the developer
`backup.css` holds all new CSS; add it to the end of `home.css`. `app.css` repeats existing styles for the mockup only, so don't copy it. The base class is `.backup`; add `.backup-unknown` for the white one. The quiet line is `.backup-ok`.

## Tokens
- `attention`: failed and overdue only. `white`: not verified. Both are opaque, so the sky never affects the text.
- `ink` for strip text; `ink-soft` for the quiet line, which sits on the light end of the sky in both themes.
- `radius-control` instead of `radius-card` marks the strip as smaller than a card.
- `font-size-body` semibold for the heading, `font-size-small` for the sentence and the quiet line.

## References and checks
Awwwards searches for status, dashboard and notification patterns gave nothing I used, so no reference is listed. I could not render the pages. In the screenshots, check that the strip's icon lines up with its heading and that the text wraps cleanly at 390 px.

### Screens

**Home, copy is current, Jasny**: The normal day: Home looks as it does now, with one quiet line at the very end of the page, Kopia zapasowa jest aktualna.

`mockup/home.html`; screenshots `screens/home-desktop.png`, `screens/home-mobile.png`

**Home, latest copy failed, Jasny**: The latest attempt failed: a compact yellow strip above the calendar with a warning triangle and what it means for the owner.

`mockup/home-failed.html`; screenshots `screens/home-failed-desktop.png`, `screens/home-failed-mobile.png`

**Home, copy is overdue, Ciemny**: No attempt was recorded by the expected time: the yellow strip with a clock and its own wording. Also shows the dark theme.

`mockup/home-overdue.html`; screenshots `screens/home-overdue-desktop.png`, `screens/home-overdue-mobile.png`

**Home, copy could not be checked, Jasny**: The status could not be read: a white strip with a question mark that claims neither success nor failure, while the rest of Home works as usual.

`mockup/home-unverified.html`; screenshots `screens/home-unverified-desktop.png`, `screens/home-unverified-mobile.png`

