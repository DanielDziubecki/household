# Design brief for #161

Written by the factory's UX designer (ADR-063). Build the screens in `mockup/` with the tokens in `tokens.css`; the screenshots are in `screens/`.

## Direction
Files become one more quiet source in the Ask card (#157, #162). A file answer looks exactly like a note answer; only the source line says **Plik**. The new pieces are a pause footnote on Home and a small panel on the item page. **Tokens are unchanged**, so both themes work.

## Screens
- **home-file-answer (Jasny):** an answer found only inside a policy PDF. The source is one large link to `/items/{id}`, with a long title that wraps and "Plik, dodano …", the wording the app already uses.
- **home-paused (Ciemny):** the card before any question, while paid reading is paused.
- **item-text-missing (Jasny):** saved facts are fine, but Ask has no text from the file. The panel sits in the lead card, between the source line and sharing.
- **item-both-unread (Ciemny):** intake failed too. Its yellow notice stays as it is and the panel sits below the buttons. With no saved facts, leave out "Plik i zapisane dane są bez zmian."
- **file-states (sheet):** a corrected time, two sources, an answer and "Nie wiem" during a pause, both limits at once, and all item reasons. The small state names are not part of the app.

## Pause notice, `.ask-paused`
- It is a footnote under a thin line, not a tinted strip. Strips say what happened to the question; this is about files. The pause icon also sets it apart from the question limit's clock.
- It sits **inside `.ask-body`**, always last, so the existing replacement shows and clears it. `.ask-body` becomes a flex column and the notice has `order: 1`, so it stays last even when the script appends a connection failure.
- Don't give it `data-ask-result` or `role="alert"`. It should stay while a question is running and not interrupt a screen reader.
- Show it only when a file this person can see is waiting because of the cap. Give no count or title.
- When the question limit is also used up, drop "Pytać możesz dalej."

## Item panel, `.ask-unread`
An outline, like the "Bez typu" pill, means something is missing. Yellow stays with failed or uncertain facts, because the saved data here is fine. Title: "„Zapytaj” nie zna treści tego pliku". Reasons:
1. Empty, refused or unreadable: "Nie znaleziono w nim czytelnego tekstu."
2. Truncated or malformed: "Nie udało się go odczytać w całości, więc nic z tego odczytu nie jest używane."
3. Interrupted: "Odczyt został przerwany i nie będzie powtórzony."

Then "Plik i zapisane dane są bez zmian." and, in grey, the way out: add the detail as a note. Files that are read, waiting or paused show no panel. Anyone who can see the item sees it.

## Corrected facts
Show only the current value (12:15). Don't mention the old time or add a "poprawione" label.

## Tokens in use
`small` for both new texts, `body` + `semibold` for the panel title, `ink-soft` for the outline and secondary text, `tint` for the footnote line, `radius-control` for the panel.

## Inspiration
Archivio Garonzi: an archive in near-black and white, where the documents carry the page. That is why files get no new colour or badge. I had only its Awwwards description and palette, not a view of its screens, and built the reference URL from the site slug.

## Keep exactly
1. The Polish texts above, plus the hint "Odpowiedzi z notatek, zapisanych stron, plików, wydarzeń i rachunków, które widzisz."
2. "Nie wiem" now says "w notatkach, zapisanych stronach i plikach, które widzisz". A reply dropped because access was lost looks the same and never says why.
3. #157's behaviour: clear the field after an answer, keep focus, don't scroll.
4. Put `.ask-body` and `.ask-paused` in `home.css`, and `.ask-unread` in `item.css`. `app.css` only repeats existing styles: don't copy it. Mockup links are placeholders.

### Screens

**Answer from a saved PDF**: Home in Jasny with an answer found only inside a saved policy PDF, and its source marked Plik with a long title that wraps.

`mockup/home-file-answer.html`; screenshots `screens/home-file-answer-desktop.png`, `screens/home-file-answer-mobile.png`

**File reading paused, Ciemny**: Home in the dark theme before any question: the daily file limit is used up, and a quiet notice says reading resumes by itself while questions still work.

`mockup/home-paused.html`; screenshots `screens/home-paused-desktop.png`, `screens/home-paused-mobile.png`

**Item whose text Ask could not read**: Item page with good saved facts and a small outlined panel saying why Ask does not know the file's text and what to do about it.

`mockup/item-text-missing.html`; screenshots `screens/item-text-missing-desktop.png`, `screens/item-text-missing-mobile.png`

**Item with no data and no text, Ciemny**: Item page where intake also failed: the existing yellow notice stays, and the separate Ask panel explains the interrupted read.

`mockup/item-both-unread.html`; screenshots `screens/item-both-unread-desktop.png`, `screens/item-both-unread-mobile.png`

**File states, side by side**: Comparison sheet: corrected time, file and note as two sources, an answer and Nie wiem during a pause, both limits at once, and all three item reasons.

`mockup/file-states.html`; screenshots `screens/file-states-desktop.png`, `screens/file-states-mobile.png`

### References (inspiration only, from Awwwards)

- [Archivio Garonzi](https://www.awwwards.com/sites/archivio-garonzi): From its description and near-black and white palette: let the archived documents carry the page. Here files get no new colour or badge, only the word Plik in the source line.

