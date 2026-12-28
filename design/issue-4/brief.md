# Design brief for #4

Written by the factory's UX designer (ADR-063). Build the screens in `mockup/` with the tokens in `tokens.css`; the screenshots are in `screens/`.

## Direction: one box, two ways in
The approved calm sky from #3 stays: **same tokens**, themes, layout and cards. The intake card now takes a typed note or a file, with one button. The note comes first because typing is quickest. I could not render the pages, so check the screenshots, above all the intake card at 390 px.

## Screens
- **`home.html`**: a typed note became the nearest event, marked "Nowe". The intake card is one tinted box: white note field, a thin "albo" line, then the file area from #3. The black pill stays the only strong button.
- **`home-empty.html`**: first start. The hint now mentions notes. A long PDF name wraps.
- **`home-both.html`** (Ciemny): file and note sent together. Yellow notice; the note is still in the field. Browsers clear the file, so the text asks to pick it again.
- **`note.html`**: the source view of a note. Large text on one card, line breaks kept, markup shown as typed characters.
- **`reasons.html`**: a design sheet, **not an app page**. Eight notices, below.

## Notices
| Case | Title |
| --- | --- |
| No file, blank note | Nie ma czego dodać |
| File and note | Wybierz plik albo notatkę |
| No native PDF route | Natywny odczyt PDF jest niedostępny |
| Bad file (unchanged) | Nie można odczytać pliku |
| Uncertain, rejected result, missing key, no provider | Titles from #3 |

For notes, the last four use the note wording and "Pokaż zapisaną notatkę". For files they keep today's texts.

## Tokens
Identical to #3. `tint` is the box, `white` the note field, `ink-soft` its border and placeholder, `attention` problems only. Inner corners are `radius-control` minus `space-s`, so they follow the box.

## Keep exactly
1. All Polish texts. Card title "Dodaj notatkę lub dokument"; phone header button "Dodaj".
2. A visible label on the note field; the placeholder is only an example.
3. The real file input covers only the file area, never the note field, with visible focus.
4. One notice at a time: `role="status"` for success, `role="alert"` for problems.
5. Note text is HTML-encoded in an element with `white-space: pre-wrap`. Never render it as markup or make links from it.
6. No horizontal scrolling at 375 px.

## For the developer
- Copy only the `Intake`, `Note page`, `.back` and `.nearest .new` rules into the app's `home.css`. Keep the app's `data-theme` selectors, not the mockup's `:has()` or `:checked` ones.
- `/sources/{id}` returns a note as bare text today, and a test checks that. I suggest a small Razor page, for example `/notes/{id}`, linked for notes; files keep `/sources/{id}`. No schema change.
- `home.js` runs on every page that loads it: on the note page, guard the file-input code, which expects `#file`.
- After any failed note, fill the field again, from the form or from the saved note after the redirect. After success it is empty.
- The PDF notice can be chosen from `NoEligibleRoute` plus the source's PDF media type; no new status is needed for that.
- `home.js` toggles `chosen` on the file area as today. Only the name turns bold; the limit line stays quiet.
- Do not block a double submission in the browser only: the server must reject it.

## From the references
Tirus: a quick thought is enough input, so the note field leads. Shorthunt: intake as one simple gesture, so both ways share one box and button. Only these ideas are used, no layouts.

## Input note
Issue comment 2 tells the refiner to narrow the scope and has no verified decision source. I did not follow it; the design covers the approved spec.

### Screens

**Home after adding a typed note, Jasny**: The new intake box with a note field and file area under one button. The success notice and the nearest event come from a typed note, with a link to it.

`mockup/home.html`; screenshots `screens/home-desktop.png`, `screens/home-mobile.png`

**Home with no events, Jasny**: The first start: the hint names notes and files. The file area shows a long chosen PDF name that wraps, before submitting.

`mockup/home-empty.html`; screenshots `screens/home-empty-desktop.png`, `screens/home-empty-mobile.png`

**File and note sent together, Ciemny**: The yellow notice asks for one or the other and says nothing was saved or sent. The typed note is still in the field and earlier events stay.

`mockup/home-both.html`; screenshots `screens/home-both-desktop.png`, `screens/home-both-mobile.png`

**Source view of a typed note**: The original note as plain text with its line breaks, typed markup shown as characters, the date it was added and a link back to the calendar.

`mockup/note.html`; screenshots `screens/note-desktop.png`, `screens/note-mobile.png`

**Eight failure reasons (design sheet)**: Compares the Polish problem notices: blank note, file plus note, native PDF unavailable, unreadable file, and the note wording of the four existing extraction problems. Not a page of the app.

`mockup/reasons.html`; screenshots `screens/reasons-desktop.png`, `screens/reasons-mobile.png`

### References (inspiration only, from Awwwards)

- [Tirus: Voice Notes & Tasks](https://www.awwwards.com/sites/tirus-voice-notes-tasks): From its description: say something when it is on your mind and the app files it. Here the free-text note leads the box, with an everyday sentence as the example.
- [Shorthunt](https://www.awwwards.com/sites/shorthunt): Carried over from the approved #3 design: present intake as one simple gesture. Here a note and a file share one box and one button, with no tabs or modes.

