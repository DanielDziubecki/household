# Design brief for #127

Written by the factory's UX designer (ADR-063). Build the screens in `mockup/` with the tokens in `tokens.css`; the screenshots are in `screens/`.

# Paste a screenshot into Home intake (#127)

## Direction
The approved style and all tokens are unchanged. Pasting is a second, equal way to attach a file, so it sits inside the existing tinted box. A waiting image becomes the one bright object in that box: a white tray with the whole screenshot, its name and `Usuń`. The black submit button stays the only strong action.

## Screens
- **`home.html`** (Jasny): `Wybierz plik` and `Wklej zrzut ekranu` are two white pills of equal width, one under the other. File name and limits move below both.
- **`home-pasted.html`** (Jasny): the tray appears between `albo` and the picker. The picker loses its large icon but stays usable for replacing the image.
- **`home-reading.html`** (Ciemny): after submit. The existing progress strip names the file `Wklejony obraz`.
- **`home-no-image.html`** (Jasny): the clipboard had no image. The yellow message is directly below the button, and the chosen PDF with a long name stays.
- **`paste-states.html`**: a comparison sheet, not an app screen. Tall phone screenshot, no preview possible, refused access, no clipboard support, note and image together.

The calendar and payments are shortened in the mockup.

## Keep exactly
1. Order in the box: note, `albo`, tray, picker, paste button, clipboard message, file name and limits. Tab order follows it.
2. The paste button, tray and message are outside `.file`, because the invisible file input covers that whole area.
3. The preview shows the whole image, never cropped, at most 224 px high.
4. Tray text: `Wklejony obraz` / `Zostanie wysłany dopiero, gdy wybierzesz „Dodaj do kalendarza”.` Hide the second line once submitted.
5. The visible label `Usuń` has the accessible name `Usuń wklejony obraz`. Image alt: `Podgląd wklejonego obrazu`.
6. While an image waits, `#file-name` reads `Nowy plik lub obraz zastąpi wklejony.` Choosing a file removes the tray and shows the file's name as today.
7. If the image can't be displayed: `Nie można pokazać podglądu.` It can still be sent or removed.
8. No image: `W schowku nie ma obrazu` / `Skopiuj zrzut ekranu i spróbuj ponownie albo wybierz plik.`
9. Refused: `Brak dostępu do schowka` / `Zezwól przeglądarce na wklejanie i spróbuj ponownie albo wybierz plik.`
10. The clipboard message goes away on the next paste, tap, file choice or submit.
11. Without clipboard-read support the button is `hidden`, not disabled.
12. Pasting doesn't move focus. If the tray is off screen, scroll it into view. After `Usuń`, focus goes to the file picker.
13. Announce in `#intake-status`: `Wklejono obraz. Możesz go wysłać albo usunąć.` and `Usunięto wklejony obraz.`

## For the developer
- `paste.css` holds all new CSS; add it to the end of `intake.css`. `app.css` repeats existing styles and `sheet.css` is only for the mockup: don't copy either. `show-focus` imitates `:focus-visible`.
- `#file-name` and `#file-limit` move from `.file-face` to the new `.file-foot`. The `chosen` class then goes on `.file-foot`, which `fileName.parentElement` already gives.
- The clipboard message reuses `.action-problem` with `role="alert"`. The either-or message is the existing one.

## Tokens
`white` for the tray and pills, `tint` behind the preview and for `Usuń`, `ink` for hover and focus, `ink-soft` for hints, `attention` only for the clipboard and intake problems. All targets are at least `space-touch` (44 px) high.

## References and checks
Awwwards searches for upload and image-preview patterns found nothing, and the form and app results gave nothing I used, so no reference is listed. I could not render the pages. In the screenshots, check first that the two pills align and that the tray's name and `Usuń` fit on one line at 390 px.

### Screens

**Home with the paste button, Jasny**: Nothing attached yet, in a browser that can read the clipboard: Wybierz plik and Wklej zrzut ekranu are two equal pills, with the file name and limits below.

`mockup/home.html`; screenshots `screens/home-desktop.png`, `screens/home-mobile.png`

**Pasted image waiting, Jasny**: One pasted screenshot is pending: whole-image preview, the label Wklejony obraz, Usuń, and a line saying it is sent only with the usual button. The picker can still replace it.

`mockup/home-pasted.html`; screenshots `screens/home-pasted-desktop.png`, `screens/home-pasted-mobile.png`

**Pasted image being read, Ciemny**: After submit: the button shows Odczytuję… and the existing progress strip names the file Wklejony obraz. Also shows the dark theme.

`mockup/home-reading.html`; screenshots `screens/home-reading-desktop.png`, `screens/home-reading-mobile.png`

**No image in the clipboard, Jasny**: After tapping the paste button with no image: a plain Polish message directly below the focused button, while the chosen PDF with a long name stays selected.

`mockup/home-no-image.html`; screenshots `screens/home-no-image-desktop.png`, `screens/home-no-image-mobile.png`

**Reference sheet: paste states**: Not an app screen. Compares a tall phone screenshot, an image without a preview, refused clipboard access, a browser without clipboard read, and the existing either-or message for a note plus an image.

`mockup/paste-states.html`; screenshots `screens/paste-states-desktop.png`, `screens/paste-states-mobile.png`

