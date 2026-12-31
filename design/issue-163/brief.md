# Design brief for #163

Written by the factory's UX designer (ADR-063). Build the screens in `mockup/` with the tokens in `tokens.css`; the screenshots are in `screens/`.

## Direction
Keeping an answer is a small, calm step after reading it. The answer stays the largest thing in the card, and saving happens in one fixed place below its sources. **Tokens are unchanged** from the approved style (#157), and both themes work through `theme.css`. I ran nothing, so check the look in the factory's screenshots.

## Screens
- **home-answer:** below the sources, an outlined pill "Zapisz jako notatkę" with a bookmark and the line "Zobaczysz ją tylko Ty." The outline sets it apart from the tinted sources and the black send button.
- **home-saved:** a white slip with a black tick replaces the button: "Zapisano jako notatkę" and the link "Otwórz notatkę". The question, answer and sources stay.
- **save-states:** comparison sheet, not an app screen. It shows saving, lost connection, expired result, lost source, invalid payload, and a note with no sources left.
- **note:** the label is "Zapisana odpowiedź". The footer says this is the answer from the moment of saving, not text the user typed. Sources lie in the quieter layer below, like a saved page does today.
- **note-source-gone (Ciemny):** a long answer with literal `<b>` text. One source still opens. "Część źródeł nie jest już dostępna." gives no title, date or count.
- **item:** the sharing panel becomes a lock and one sentence on why the answer stays private, with no button. Usuń stays below.

## Tokens in use
- `font-size-title` for the answer; `small` + `ink-soft` for hints and source details.
- `tint` for sources, `white` for the confirmation, `card-quiet` for the source layer.
- `attention` only when saving failed. A source missing from an old note is not an error, so it isn't yellow.
- `space-touch` is the height of the button and the note link.

## Inspiration
I worked from Awwwards descriptions, not a study of the sites. MONOLOG: one statement leads. Minimalistic Portfolio: nothing superfluous, so one action and one line. Tirus: a record stays with what it belongs to, so sources sit directly under the answer. The reference URLs are built from the slugs the tool returned.

## Keep exactly
1. Polish texts, and the order question → answer → sources → save.
2. New rules are in `save.css`: Ask and note rules go to `home.css`, the last rule to `item.css`. `app.css` repeats existing styles; don't copy it.
3. In place, replace only `#ask-keep`. Don't clear a question being typed or scroll the page.
4. Refusals (expired, lost source, invalid) replace the button, because retrying can't work. Never say which source was lost. A lost connection keeps the button and points to Zapisane, because the note may already exist.
5. Announce "Zapisano jako notatkę." in `#ask-status`; problems are `role="alert"`. If focus was on the button, move it to "Otwórz notatkę", or to the refusal.
6. The button uses `.undo` for the existing busy state: same size, ring, "Zapisuję…".
7. No button for Nie wiem, failures, the limit or an answer without sources.
8. The answer is escaped text; an address in it is never a link. Only `.ask-source` rows link, with #157's destinations. Mockup links are placeholders.
9. If all sources are gone, keep the heading "Źródła" and show "Źródła tej odpowiedzi nie są już dostępne."
10. Ordinary notes and their caption don't change.

## Title
The spec stores no title, so Zapisane and the item page show "Bez tytułu", as for other notes without one. Popraw dane stays available. Using the question as the title would make saved answers easier to find, but it is outside this ticket.

### Screens

**Answer that can be saved**: Home with a verified answer, two sources (one long title) and the outlined button Zapisz jako notatkę below them. The address in the answer is plain text.

`mockup/home-answer.html`; screenshots `screens/home-answer-desktop.png`, `screens/home-answer-mobile.png`

**Saved in place**: The same Home after saving: a white confirmation with a link to the new note replaces the button; the question, answer and sources stay.

`mockup/home-saved.html`; screenshots `screens/home-saved-desktop.png`, `screens/home-saved-mobile.png`

**Saving states, side by side**: Comparison sheet, not an app screen: saving, lost connection, expired result, lost source, invalid payload, and the note page's text when no source is left.

`mockup/save-states.html`; screenshots `screens/save-states-desktop.png`, `screens/save-states-mobile.png`

**Saved answer as a note**: The reopened private note in Jasny: the answer as literal text, a caption saying it is a snapshot, and a separate layer with two source links.

`mockup/note.html`; screenshots `screens/note-desktop.png`, `screens/note-mobile.png`

**Saved answer with a missing source, Ciemny**: The dark theme with a long answer and markup shown as text. One source still opens; the other is mentioned without a link or any details.

`mockup/note-source-gone.html`; screenshots `screens/note-source-gone-desktop.png`, `screens/note-source-gone-mobile.png`

**Saved answer in item details**: The item page opened from Zapisane: Pokaż źródło leads to the note, a lock panel explains why it can't be shared, and Usuń stays available.

`mockup/item.html`; screenshots `screens/item-desktop.png`, `screens/item-mobile.png`

### References (inspiration only, from Awwwards)

- [MONOLOG](https://www.awwwards.com/sites/monolog): One statement carries the view and everything around it stays quiet. The answer stays the largest text, and saving never competes with it.
- [Minimalistic Portfolio](https://www.awwwards.com/sites/minimalistic-portfolio): Its description promises nothing superfluous and no clutter. Saving is therefore one outlined button and one short line, with no dialog or extra fields.
- [Tirus: Voice Notes & Tasks](https://www.awwwards.com/sites/tirus-voice-notes-tasks): Its description says a record is kept with the client it belongs to. Here the sources lie directly under the saved answer as one connected layer.

