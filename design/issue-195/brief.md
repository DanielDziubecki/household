# Design brief for #195

Written by the factory's UX designer (ADR-063). Build the screens in `mockup/` with the tokens in `tokens.css`; the screenshots are in `screens/`.

## Direction
**One pill fewer, nothing else new.** Dodaj keeps the look approved in #180, #181, #186 and #187, with identical tokens. On a phone the file box now offers two calm choices: take a file, or paste a screenshot. The space the third pill used simply closes up, so „Dodaj do kalendarza” moves higher.

I ran nothing, so judge the look from the factory's screenshots.

## Screens
- **Empty** (`dodaj`): yellow file icon, the sentence about PDF, photo or screenshot, then „Wybierz plik” and „Wklej zrzut ekranu”. Below: „Nie wybrano pliku” and the limits.
- **Screenshot pasted** (`dodaj-zrzut`): also the result of pasting after choosing a file. The box gets the solid yellow edge and the preview with „Usuń”. No old filename stays; the line reads „Nowy plik lub obraz zastąpi wklejony.”
- **File chosen** (`dodaj-plik`): also the result of choosing a file after pasting. Preview and yellow edge are gone, and the filename is bold white. The sample name is long, to show it wrapping inside the box.
- **Nothing was pasted** (`dodaj-podpowiedz`): the note field has the focus ring, with the long-press hint right under it. It is help, not an error.

At 1440 px, `dodaj`, `dodaj-zrzut` and `dodaj-plik` match the current desktop layout. The hint page at 1440 px shows a wide touch tablet, because a desktop computer never shows the hint. Without JavaScript the page stays as today: a plain note field and only „Wybierz plik”.

## Keep exactly
1. Order: „Wybierz plik”, then „Wklej zrzut ekranu”. Both are `raised`; yellow fill stays only on „Dodaj do kalendarza” and the current tab.
2. Both pills have one width on every device: 100 %, at most 2.25 × `space-date`. This is the app's existing base rule. Delete the 2.75 × rule that came with `.picture`.
3. Delete the `.picture` block whole, with no hidden remains. Keep the parts of shared selectors that serve `.file`, `.paste-button` and `.pasted-remove`: icon size, hover and focus ring.
4. Don't add an icon to „Wybierz plik”, and don't change any text. If #192 changed the picker's text or `accept`, #192 wins over this mockup.
5. The box shows one attachment at a time: a preview or a filename, never both.
6. The solid yellow edge means a pasted image is waiting. A chosen file keeps the dashed edge.
7. Hint, preview, „Usuń” and clipboard error messages keep their current look and behaviour.

## Tokens and files
`raised` = pills, preview tray and hint; `accent` = file icon, staged edge, focus and main action; `text-soft` = supporting lines; `small` = pill text. All values are copied from #187.

`app.css` only restates existing styles so the mockup can stand alone; nothing in it needs copying into the app. In the file box, the mockup's `.button` stands for `.file-pick`, `.paste-button` and `.pasted-remove`, and `.staged` stands for the app's `:has(> .pasted:not([hidden]))` rule.

## Inspiration
Awwwards searches found little that fits this small change. I used only the cached description of one site, already a reference for earlier Dodaj designs, and did not study its pages. Its URL is built from the slug the tool returned.

### Screens

**Dodaj: dwa przyciski**: Dodaj as it opens, with nothing attached. The file box offers exactly two pills: „Wybierz plik” and „Wklej zrzut ekranu”.

`mockup/dodaj.html`; screenshots `screens/dodaj-desktop.png`, `screens/dodaj-mobile.png`

**Dodaj: zrzut wklejony**: A pasted screenshot waits in the preview, also after it replaced a chosen file. Yellow edge, „Usuń”, and no old filename. Nothing has been sent yet.

`mockup/dodaj-zrzut.html`; screenshots `screens/dodaj-zrzut-desktop.png`, `screens/dodaj-zrzut-mobile.png`

**Dodaj: plik wybrany**: A file is chosen, also after it replaced a pasted screenshot. The preview is gone and a long filename wraps in bold white.

`mockup/dodaj-plik.html`; screenshots `screens/dodaj-plik-desktop.png`, `screens/dodaj-plik-mobile.png`

**Dodaj: podpowiedź po próbie wklejenia**: „Wklej zrzut ekranu” was tapped but the browser delivered nothing: the note field is focused and the long-press hint sits right under it.

`mockup/dodaj-podpowiedz.html`; screenshots `screens/dodaj-podpowiedz-desktop.png`, `screens/dodaj-podpowiedz-mobile.png`

### References (inspiration only, from Awwwards)

- [Dark Burn](https://www.awwwards.com/sites/dark-burn): Carried over from the earlier Dodaj designs: one confident accent on a near-black ground. Here both attachment pills stay neutral, so yellow fill still marks only the main action and the current tab.

