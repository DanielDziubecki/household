# Design brief for #3

Written by the factory's UX designer (ADR-063). Build the screens in `mockup/` with the tokens in `tokens.css`; the screenshots are in `screens/`.

## Direction: the same calm sky, now for documents
The look stays as in commit `a3751e9fea81`: both themes, switch, layout, cards and token values. Only the words change, from image to file.

**Rebuilt files:** that commit was not in my worktree, so I rebuilt the mockup from the last design comment and your texts. I could not see the old files or screenshots, so small details may differ.

## What changed
- Card title and phone header button: "Dodaj dokument". Prompt: "Upuść tu PDF lub zdjęcie albo wybierz plik z dysku".
- Saved-file links: "Pokaż zapisany plik". Empty state and notices (1), (3), (4), (5) have your new texts; (2) is unchanged.
- The icon in the file area is a page with an arrow, not a picture.
- `home-empty.html` shows a long chosen PDF name, which wraps.

## Screens
- **`home.html` / `home-dark.html`:** identical markup except the selected radio. Success notice, nearest event, "Kolejne wydarzenia" peeking out below, then "Minione". Intake is on the right on desktop, last on the phone.
- **`home-uncertain.html`:** yellow notice in Ciemny; earlier events stay.
- **`home-empty.html`:** the empty text leads the main card, with two empty card edges below.
- **`home-ask.html`:** the question card for a **later ticket. Do not build it here, not even as an inactive field.** Desktop: top right, intake below. Phone: after the nearest event.
- **`reasons.html`:** five notices and the question card's other states. A design sheet, **not an app page**.

## Tokens
- Use plain names: `sky-*`, `card`, `card-quiet`, `card-faint`, `shadow-soft`. Only `theme.css` reads `dark-*`, so later screens get both themes.
- `tint` marks soft areas and quiet buttons. `attention` is for problems only. The one black pill is "Dodaj do kalendarza".

## Keep exactly
1. All Polish texts. No upstream error text.
2. Gradient stops in rem; white text on the sky only in the header.
3. Card opacity: never more transparent, so text keeps AA contrast without blur.
4. The real file input covering its area, with visible focus.
5. One notice at a time: `role="status"` for success, `role="alert"` for problems.
6. Source order and the `.home` grid, which hold the later slot.
7. No horizontal scrolling at 375 px.

## For the developer
- Check the type by content. `accept` is only a hint: a dropped HEIC or a password-protected PDF must reach notice (3).
- "Pokaż źródło" opens the original file, PDF included. Sample links become the stable ones.
- **Limits:** the mockup shows none. If you add a size or page limit, state it with its reason in a small line under the file name, styled like `.file-name`, and use the notice (3) layout when a file exceeds it.
- An inline script in `<head>`, before the CSS, reads `localStorage` and sets `data-theme` on `<html>`. Then check the matching radio; save on change. Drop the mockup's `:has()` selector.
- A script writes the chosen file name, or "Nie wybrano pliku", and toggles `chosen`.
- Add `method`, `enctype` and the antiforgery token.
- Upcoming means today or later in Warsaw. If all are past, the main card says "Brak nadchodzących wydarzeń". Show the year when it is not the current one.

## Add to acceptance
- An invented PDF, PNG, JPG and WebP each produce an event linked to the original file.
- HEIC and a password-protected PDF show notice (3).
- A test checks that a PDF request selects OpenRouter's native engine, with no OCR or text-extraction fallback. No eligible endpoint shows notice (2).
- The real-provider walk uses an invented PDF and an invented image.
- Switching the theme works at 375 px and survives a reload, covered by a test.

## Please check
I could not render the pages. Compare the screenshots with the previous ones, above all the header at 390 px and the file area.

### Screens

**Home after a successful upload, Jasny**: The light default theme: success notice, nearest event, remaining events (new, no time, long title, next year), past events and intake for PDFs and images.

`mockup/home.html`; screenshots `screens/home-desktop.png`, `screens/home-mobile.png`

**Home after a successful upload, Ciemny**: The same page and content in the dark theme; only the selected theme differs.

`mockup/home-dark.html`; screenshots `screens/home-dark-desktop.png`, `screens/home-dark-mobile.png`

**Home after an uncertain result, Ciemny**: The yellow uncertain-result notice in the dark theme: no event added, a link to the saved file, earlier events stay, with a long title in the main card.

`mockup/home-uncertain.html`; screenshots `screens/home-uncertain-desktop.png`, `screens/home-uncertain-mobile.png`

**Home with no events, Jasny**: The first start: the main card says what to add. The file area shows a long chosen PDF name before submitting.

`mockup/home-empty.html`; screenshots `screens/home-empty-desktop.png`, `screens/home-empty-mobile.png`

**Home with the question card, Jasny (later ticket)**: The agreed place for questions: a question, a short answer and two source links, beside the nearest event on desktop and after it on the phone. Not built in this ticket.

`mockup/home-ask.html`; screenshots `screens/home-ask-desktop.png`, `screens/home-ask-mobile.png`

**Five failure reasons and question card states (design sheet)**: Compares the five Polish problem notices with the new file wording, then the question card before asking and with "Nie wiem". Not a page of the app.

`mockup/reasons.html`; screenshots `screens/reasons-desktop.png`, `screens/reasons-mobile.png`

### References (inspiration only, from Awwwards)

- [miralife.app](https://www.awwwards.com/sites/miralife-app): From its description, a wellbeing app with one headline score and an AI chat beside it: let one thing lead and keep the assistant secondary. Here the nearest event leads and the question card is quieter.
- [Shorthunt](https://www.awwwards.com/sites/shorthunt): From its description, 'drop a screenshot and know in seconds': present intake as one simple gesture. Here it is one large file area and one black button.

