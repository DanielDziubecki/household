# Design brief for #187

Written by the factory's UX designer (ADR-063). Build the screens in `mockup/` with the tokens in `tokens.css`; the screenshots are in `screens/`.

## Direction
**One more pill, one quiet sentence.** Dodaj keeps the look approved in #180, #181 and #186, with the same tokens. The phone gets a picture picker between the two existing pills, and a short hint beside the note field it talks about.

I ran nothing, so judge the look from the factory's screenshots.

## Screens
- **Dodaj** (`dodaj`): at 390 px, the file box holds „Wybierz plik”, „Wybierz zdjęcie lub zrzut” (picture icon) and „Wklej zrzut ekranu”. At 1440 px it shows today's desktop controls without the new pill.
- **Nothing was pasted** (`dodaj-podpowiedz`): the note field has the yellow focus ring. Right under it, a raised strip says „Przytrzymaj pole notatki i wybierz „Wklej”.” It is help, not an error: no coral, no heading.
- **Picture chosen** (`dodaj-zdjecie`): the filename replaces „Nie wybrano pliku” in bold white. The box stays dashed with no preview; the yellow frame stays reserved for pasted images.
- **States** (`dodaj-stany`, a design sheet): hint while a pasted image waits, hint gone after a text paste, long filename, no JavaScript.

The 1440 px shots of the hint and picture pages show a wide touch tablet, not a desktop computer.

## Keep exactly
1. Order of pills: plik, zdjęcie, wklej. All are `raised`; yellow fill stays only on „Dodaj do kalendarza” and the current tab.
2. `.picture` uses the same trick as `.file`: a transparent native input over the pill. Its `accept` is exactly `image/png,image/jpeg,image/webp`. It has **no `name`**, so only `#file` belongs to the native form.
3. Ship `.picture` with `hidden`. Show it only under #186's phone rule (coarse pointer), never by screen width.
4. When `.picture` is visible, all three pills widen to 2.75 × `space-date`, so the long label should fit on one line. Otherwise they keep today's width.
5. Either picker replaces the other's file and any pasted image. The name line always shows the one file that will be sent.
6. On phones „Wklej zrzut ekranu” must show even where `navigator.clipboard.read` is missing.
7. `.note-hint` sits under the editor, as an always-present, empty `role="status"`. Add the sentence only if no paste event arrived during the tap. Keep focus in the editor and bring the hint into view with a `nearest` scroll.
8. Remove the hint on any paste event, a new file choice, Usuń, submit, or another tap on the paste button. A late paste event also removes it.
9. The hint never uses the coral `action-problem` strip and never changes the note or the waiting file.
10. The pill's focus ring is the app's own: 3 px `accent`, 3 px away.

## Tokens and files
`raised` = pills and hint; `accent` = hint icon and focus; `text-soft` = limits; `small` = pill and hint text; `radius-field` = hint corners. Nothing new was added.

`app.css` is the existing look. Copy the first two blocks of `picture.css` into `intake.css`; its last block is only for the mockup. The mockup's `.button` inside the file box stands for the app's `.file-pick` and `.paste-button`, so adapt the selectors and include the new pill in their shared rules.

## Inspiration
I worked from Awwwards descriptions, not from studying the sites. Reference URLs are built from the slugs the tool returned. Nothing was copied.

### Screens

**Dodaj: wybór zdjęcia na telefonie**: Dodaj as it opens. On a phone the file box offers three pills, with the new picture picker in the middle. The wide version shows the desktop controls without it.

`mockup/dodaj.html`; screenshots `screens/dodaj-desktop.png`, `screens/dodaj-mobile.png`

**Dodaj: podpowiedź po próbie wklejenia**: The paste button was tapped and no paste event came: the note field is focused and the long-press hint sits right under it. No error is shown.

`mockup/dodaj-podpowiedz.html`; screenshots `screens/dodaj-podpowiedz-desktop.png`, `screens/dodaj-podpowiedz-mobile.png`

**Dodaj: zdjęcie wybrane**: A picture was chosen from the phone: its filename is shown before sending, with no preview. Nothing has been sent yet.

`mockup/dodaj-zdjecie.html`; screenshots `screens/dodaj-zdjecie-desktop.png`, `screens/dodaj-zdjecie-mobile.png`

**Zdjęcie i wklejanie: stany**: Design sheet, not an app screen: hint while a pasted image waits, hint gone after a text paste, a long filename with keyboard focus on the new pill, and the page without JavaScript.

`mockup/dodaj-stany.html`; screenshots `screens/dodaj-stany-desktop.png`, `screens/dodaj-stany-mobile.png`

### References (inspiration only, from Awwwards)

- [Ente Rewind 2026](https://www.awwwards.com/sites/ente-rewind-2026): Its description centres on a promise about your own photos. Idea taken: choosing a picture stays calm and clear, showing which file is waiting before anything is sent.
- [Dark Burn](https://www.awwwards.com/sites/dark-burn): Already a reference for #180, #181 and #186: one confident accent on a near-black ground. Here the new pill stays neutral, so yellow fill still marks the main action.

