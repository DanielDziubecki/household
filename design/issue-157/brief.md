# Design brief for #157

Written by the factory's UX designer (ADR-063). Build the screens in `mockup/` with the tokens in `tokens.css`; the screenshots are in `screens/`.

## Direction
Ask is one quiet line at the top of Home that turns into a clear answer. It uses the existing white card, black pill, tint and yellow. **Tokens are unchanged** from the approved style (#133/#134), and both themes work through `theme.css`.

## Placement
- **Phone:** first card, above the calendar. The calendar is long, so Ask below it would be missed.
- **Desktop:** top of the right column, beside the calendar, above Do zapłaty.
- `.ask` is the first child of `.home`, so reading and focus order match the phone. On desktop, grid rows `auto 1fr` stop a tall calendar from opening a gap under Ask.

## Screens
- **home:** title, one line saying what is searched, a pill field with a round send button inside it. The placeholder is a real question the card can answer.
- **home-asking:** the question stays readable in the field and the send button turns grey in place. A strip with a turning ring says "Szukam odpowiedzi…"; the status line announces it. The rest of Home stays usable.
- **home-answer-note:** the question in small grey, the answer in title size, then one large source link with title, kind and date added. The field is empty for the next question.
- **home-answer-page:** the same in Ciemny, with a long question, answer and source title that wrap. The source says "Zapisana strona".
- **ask-states:** a comparison sheet, not an app screen. Its small state names are not part of the card.

## Outcomes must look different
- **Nie wiem** is a normal answer: same large type, no icon, no yellow, no link. One sentence suggests asking for a single date, time or amount. Use it for no evidence, calculations and rejected answers.
- **Daily limit:** grey strip with a clock. Nothing is broken; it says when to return.
- **Reading failure and missing configuration:** yellow strip with the warning triangle, each with its own text.
- **Blank or too long:** yellow message under the field, like other forms, plus a 2px field border. 300 characters is my proposed limit; the message must match the server's.

## Tokens in use
- `font-size-title` + `weight-medium` only for the answer; `small` + `ink-soft` for the question and source details.
- `radius-pill` for the field, `radius-control` for the source link and strips.
- `attention` only for failures and invalid input.
- `space-touch` is the size of the send button.

## Inspiration
From MONOLOG: one statement leads and everything around it stays quiet. Here the answer is that statement. I worked from its Awwwards description and tags, and built the reference URL from the site slug the tool returned.

## Keep exactly
1. Polish texts, the order question → answer → source, and the placement above.
2. New rules are in `ask.css`; move them to `home.css`. `app.css` only repeats existing styles: don't copy it.
3. The answer is the accepted source text, escaped. Never add model prose.
4. The whole source block is one link: `/notes/{id}` for a note, `/notes/{id}#page-label` for a saved page. Mockup links are placeholders. Without a title, show "Bez tytułu".
5. While waiting: `readonly` field, `aria-busy` and `aria-disabled` on the button, no second request.
6. After an answer, clear the field. After Nie wiem, a failure, the limit or a validation error, keep the question so it can be edited or resent.
7. Announce results in the status line and failures as alerts, once each. Keep focus in the field; don't scroll the page.
8. The field has a visible focus ring and a hidden label; the arrow button is named "Zapytaj".

### Screens

**Home with the Ask card**: The card before a question, in Jasny: first on a phone, top of the right column on desktop.

`mockup/home.html`; screenshots `screens/home-desktop.png`, `screens/home-mobile.png`

**Waiting for an answer**: Progress in the card: the question stays readable, the send button is quiet, and the rest of Home stays usable.

`mockup/home-asking.html`; screenshots `screens/home-asking-desktop.png`, `screens/home-asking-mobile.png`

**Answer from a note**: A short answer with one large link to the saved note; the field is ready for the next question.

`mockup/home-answer-note.html`; screenshots `screens/home-answer-note-desktop.png`, `screens/home-answer-note-mobile.png`

**Answer from a saved page, Ciemny**: The dark theme with a long question, answer and source title that wrap; the link leads to the saved page text.

`mockup/home-answer-page.html`; screenshots `screens/home-answer-page-desktop.png`, `screens/home-answer-page-mobile.png`

**Other results, side by side**: Comparison sheet: Nie wiem, daily limit, reading failure, missing configuration, blank question and too long question.

`mockup/ask-states.html`; screenshots `screens/ask-states-desktop.png`, `screens/ask-states-mobile.png`

### References (inspiration only, from Awwwards)

- [MONOLOG](https://www.awwwards.com/sites/monolog): A statement-driven hierarchy: one sentence carries the view and everything around it stays small and quiet. Here that sentence is the answer.

