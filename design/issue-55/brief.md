# Design brief for #55

Written by the factory's UX designer (ADR-063). Build the screens in `mockup/` with the tokens in `tokens.css`; the screenshots are in `screens/`.

# The answer appears where you added it

All tokens are unchanged from the approved design (#53). One new element: a strip directly under `Dodaj do kalendarza`. It shows the reading, then turns into its outcome in the same place and shape. No overlay, toast or percentage: we don't know how long a reading takes, so we don't pretend to.

## Screens
- **`home-reading.html`** (Jasny): the button turns pale and says `Odczytuję…`. The strip shows a turning ring, the full file name and `Możesz dalej korzystać ze strony. Wynik pojawi się tutaj.` Meanwhile January is open, a payment is marked paid and focus is on the month arrow.
- **`home-saved.html`** (Ciemny): the strip says `Zapisano: …`. The new event has the existing `Nowe` mark, the new payment is in the list, `Cofnij` is still there, and the newer note draft keeps its text and focus.
- **`home-too-large.html`** (Jasny): yellow strip, same month, nothing sent, focus still on the button.
- **`outcomes.html`** (Ciemny): a review sheet, **not a page to build**. It shows a note being read, an event outside the view (no jump link), uncertainty, a failed reading, a file plus a note, and a lost response.

## Keep exactly
1. Order: form, strip, privacy text. The strip is outside the form and empty at rest, with no gap. Each new submit clears the old outcome.
2. Tint for progress and success, `attention` yellow for problems. Reuse the Razor notices and their copy; `.intake-feedback` only makes them compact.
3. Leave out `Wróć do formularza` inside the strip: the form is right above it.
4. Type-assignment notices stay above the cards.
5. Show progress at once, without the 200 ms delay from #53. A file name wraps in full; a note is quoted on one line.
6. While reading, only another submit is blocked. The note and file fields stay usable for the next draft.
7. After a saved outcome, clear the submitted note or file only if it is unchanged. Notes that existing rules retain stay.
8. `Przejdź do wydarzenia` appears only when its row is on screen. Update or remove it when the month changes.
9. If the item was deleted during reading, the strip empties silently and the button returns.
10. Never scroll or move focus on completion. The button keeps focus if the owner stayed there.

## Announcements
`#intake-status` is a permanent hidden `role="status"` line, separate from `#action-status`, so month and payment messages can't overwrite it. It announces progress and success. Problems use `role="alert"` on the notice. Announce each outcome once: a success notice inserted by script has no role of its own.

## New copy
- `Odczytuję plik` / `Odczytuję notatkę`; button `Odczytuję…`
- Lost response: **Nie udało się potwierdzić wyniku** / Zanim dodasz to jeszcze raz, sprawdź, czy nie ma tego już na liście. Link: `Otwórz Zapisane`. The item may already be saved, so never claim it was not. Keep the note and file.

## For the developer
- Only `intake.css` is new. Move its rules after `home.css` and `feedback.css`, without the `MOCKUP ONLY` block. `busy-turn` already exists in `feedback.css`. `app.css` repeats the app.
- Wrap the button label in a `span`. While reading, set `aria-busy` and `aria-disabled`, not `disabled`, which drops focus.
- Without JavaScript, Razor renders the same notice in the strip. Use `#intake-feedback` as the target of the form and the redirect, so the page opens there.
- Mockup forms and links are inert. Keep real routes and antiforgery fields.

## Tokens
`tint`, `attention`, `ink` and `ink-soft` for the states; `radius-control` for the strip; `space-m` inside it; `body` semibold for its title and `small` for the rest.

## References and check
I read only the text descriptions of these sites, not their pages or videos. I could not render the mockup: in the screenshots, check the pale button and the long file name at 390 px.

### Screens

**Home while a document is being read, Jasny**: Progress strip with a long file name under the pale, busy button. January is open, a payment is marked paid with Cofnij, and keyboard focus is on the month arrow.

`mockup/home-reading.html`; screenshots `screens/home-reading-desktop.png`, `screens/home-reading-mobile.png`

**Home after a successful reading, Ciemny**: The strip now says Zapisano with its links. The new event and payment are in their widgets; the chosen month, Cofnij and a newer note draft are untouched.

`mockup/home-saved.html`; screenshots `screens/home-saved-desktop.png`, `screens/home-saved-mobile.png`

**Home after choosing a file over 10 MiB, Jasny**: Yellow problem strip beside the form with the existing Polish explanation. Nothing was sent, the month stays and focus remains on the button.

`mockup/home-too-large.html`; screenshots `screens/home-too-large-desktop.png`, `screens/home-too-large-mobile.png`

**Review sheet of the other outcomes, Ciemny**: Not a page to build. Six states of the same strip: a note being read, an event outside the view, uncertain data, a failed reading, a file plus a note, and a lost response.

`mockup/outcomes.html`; screenshots `screens/outcomes-desktop.png`, `screens/outcomes-mobile.png`

### References (inspiration only, from Awwwards)

- [Woday](https://www.awwwards.com/sites/woday): From its text description only: calendar, tasks and notes share one simple workspace. Here a reading runs inside the same page, next to the calendar and payments, instead of taking it over.
- [Hole money – finance manager](https://www.awwwards.com/sites/hole-money-finance-manager): From its text description only: a native, minimalist approach to personal finance. Here progress is one quiet strip and a paler button, with no extra panel or pop-up.

