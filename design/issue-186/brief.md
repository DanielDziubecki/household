# Design brief for #186

Written by the factory's UX designer (ADR-063). Build the screens in `mockup/` with the tokens in `tokens.css`; the screenshots are in `screens/`.

## Direction
**Nothing new to learn.** On a phone the note field looks exactly like today's field. It now accepts a pasted screenshot, which lands in the yellow preview box from #181. Tokens are those approved in #181, unchanged. All texts are the app's current ones.

I ran nothing, so judge the look from the factory's screenshots.

## Screens
- **Empty** (`notatka`): label, field with the example in soft text, then the file box.
- **Screenshot pasted** (`notatka-zrzut`): the field stays empty and keeps its yellow focus ring. The image appears only in the file box: solid yellow edge, whole image, Usuń, and the sentence that nothing is sent yet.
- **Note and image together** (`notatka-i-obraz`): after submit, the coral strip „Wybierz plik albo notatkę” appears under the button. The note is untouched, line breaks included. The file box is back to its dashed, empty state, because today's flow discards the image here.
- **Field states** (`pole-stany`, a design sheet): desktop textarea beside the phone editor, typing with blank lines and a long address, a long note, cleared after saving, image over the limit.

## Keep exactly
1. The editor carries the existing `note-input` class plus `note-editor`, so both fields share one style. Copy the `.note-editor` rules from `note.css` into `intake.css`.
2. Height: at least 3 × `space-touch`. It grows with the text to 8 × `space-touch`, then scrolls inside, so the main button stays near. From 60rem wide there is no maximum and it stretches with the file box. There is no resize handle.
3. `white-space: pre-wrap` keeps line breaks; `overflow-wrap: anywhere` breaks long addresses.
4. The placeholder is drawn from `aria-placeholder` only while `data-empty` is set. Don't use `:empty`: a cleared editor may still hold a `<br>`. A note with only a line break is not empty.
5. The editor is a `textbox` with `aria-multiline`, named by the visible label. The textarea gets `hidden`, which removes it from view and tab order but still submits `note`. Tapping the label must focus the editor, because a label cannot do that for a `div`.
6. The focus ring is the app's own `:focus-visible`: 3 px `accent`, 3 px away. `.shown-focused` only imitates it for the picture; don't ship it.
7. Pasting an image keeps focus in the editor. Bring the preview into view with today's `nearest` scroll and announce it through the existing status line.
8. No toolbar, paste hint or extra sentence. The #187 picker is not drawn here.
9. In Razor, keep the editor free of template whitespace: `pre-wrap` would show it.

## Tokens and files
`field` + `edge` = the field; `text-soft` = the example; `accent` = focus ring, caret and waiting image; `alert-surface` + `alert` = problems. `app.css` is the part of the approved #180 and #181 look that Dodaj uses. `note.css` holds the field; its last block is only for the mockup.

## Inspiration
I worked from Awwwards descriptions, not from studying the sites. Reference URLs are built from the slugs the tool returned. Nothing was copied.

### Screens

**Dodaj: puste pole notatki**: Dodaj as it opens on a phone: the new editor looks like today's field, with the example text, above the unchanged file box.

`mockup/notatka.html`; screenshots `screens/notatka-desktop.png`, `screens/notatka-mobile.png`

**Dodaj: zrzut wklejony w pole notatki**: After pasting a phone screenshot into the empty field: the field stays empty and focused, and the image waits in the preview with Usuń. Nothing has been sent.

`mockup/notatka-zrzut.html`; screenshots `screens/notatka-zrzut-desktop.png`, `screens/notatka-zrzut-mobile.png`

**Dodaj: notatka i obraz naraz**: After submitting a note together with a pasted image: „Wybierz plik albo notatkę” under the button, the multi-line note intact, and the file box empty again.

`mockup/notatka-i-obraz.html`; screenshots `screens/notatka-i-obraz-desktop.png`, `screens/notatka-i-obraz-mobile.png`

**Pole notatki: stany**: Design sheet, not an app screen: desktop textarea and empty phone editor, typing with blank lines and a long address, a long note that scrolls inside, cleared after saving, image over the limit.

`mockup/pole-stany.html`; screenshots `screens/pole-stany-desktop.png`, `screens/pole-stany-mobile.png`

### References (inspiration only, from Awwwards)

- [Tirus: Voice Notes & Tasks](https://www.awwwards.com/sites/tirus-voice-notes-tasks): Its description is about getting a thought down whenever it comes to mind. Idea taken: the note field stays a plain place to write, with no toolbar or instructions.
- [Dark Burn](https://www.awwwards.com/sites/dark-burn): Already a reference for #180 and #181: one confident accent on a near-black ground. Here yellow marks only focus, the caret, the waiting image and the main action.

