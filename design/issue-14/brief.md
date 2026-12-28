# Design brief for #14

Written by the factory's UX designer (ADR-063). Build the screens in `mockup/` with the tokens in `tokens.css`; the screenshots are in `screens/`.

## Direction: the same calm sky, five precise notices
The approved style from #3 stays: same tokens, both themes, same Home layout and yellow alert. This ticket adds only five fixed texts and five icons. The notices are short, so the reason leads and the remedy is one sentence.

## The notice, top to bottom
1. Line icon, 2rem, in ink on `attention` yellow.
2. Title (`font-size-title`, semibold): what happened.
3. "Nie dodano wydarzenia." (semibold): the outcome.
4. The remedy (regular): what to do.
5. "Pokaż zapisany plik": the way back to the original, with a 2.75rem touch height.

## Texts and icons (keep exactly)
| Case | Title | Remedy | Icon |
| --- | --- | --- | --- |
| 401 | OpenRouter odrzucił klucz | Sprawdź klucz OpenRouter w lokalnej konfiguracji. | key with a small cross |
| 402 | Brakuje środków w OpenRouter | Doładuj saldo w OpenRouter. | payment card |
| 429 | Przekroczono limit zapytań do OpenRouter | Spróbuj później. | gauge |
| Timeout | Upłynął czas oczekiwania na odpowiedź OpenRouter | Spróbuj później. | clock |
| No connection | Nie udało się połączyć z OpenRouter | Sprawdź połączenie z internetem i spróbuj później. | crossed-out signal |

429 and timeout share a remedy, so the title and icon tell them apart. The 401 icon extends the existing missing-key icon: same family, different problem.

## Screens
- **`home-key-rejected.html`** (Jasny): 401 on a first start with no events. The alert sits above the unchanged empty state.
- **`home-timeout.html`** (Ciemny): the longest title, which should wrap on the phone. Earlier events stay.
- **`reasons.html`**: all five notices, plus the existing missing-key notice for comparison. A design sheet, **not an app page**; the small labels above the notices exist only there.

## For the developer
- Add five `Problem` entries in `ForExtraction`, each with the source ID. Copy each icon's `d` value from `reasons.html` into `Path`; every new icon is one path, as `Index.cshtml` expects.
- **No change is needed** to `Index.cshtml`, `home.css`, `theme.css` or `tokens.css`. The mockup CSS copies the app's; `.sheet`, `.case` and `.tag` are for the sheet only.
- Leave `Detail` empty, so the alert holds only the title, outcome, remedy and link.
- Add no error code, upstream text, retry button or advice to upload again.
- Keep `role="alert"`, one notice at a time, and the icon `aria-hidden`.
- Existing notices keep their texts and icons.

## Tokens
Identical to #3. `attention` is still used only for problems, and the only black pill is still "Dodaj do kalendarza".

## References
Awwwards searches for calendars and error messages found nothing, so two loose references informed the tone, from their descriptions only. The look comes from #3.

## Please check
I could not render the pages. In the screenshots, look at the five icons at real size and the timeout title at 390 px.

## Noticed, not changed
On a first start the empty state says "Nic jeszcze nie zapisano." while the alert links to a saved file. This wording already exists and is outside this ticket.

### Screens

**Home after a rejected key (401), Jasny**: The 401 notice on a first start with no events: reason, no event added, check the key, link to the saved file. The empty state below is unchanged.

`mockup/home-key-rejected.html`; screenshots `screens/home-key-rejected-desktop.png`, `screens/home-key-rejected-mobile.png`

**Home after a timeout, Ciemny**: The timeout notice, with the longest title, in the dark theme. Earlier events stay as they were.

`mockup/home-timeout.html`; screenshots `screens/home-timeout-desktop.png`, `screens/home-timeout-mobile.png`

**Five OpenRouter failure notices (design sheet)**: Compares the notices for 401, 402, 429, timeout and no connection, beside the existing missing-key notice. Not a page of the app.

`mockup/reasons.html`; screenshots `screens/reasons-desktop.png`, `screens/reasons-mobile.png`

### References (inspiration only, from Awwwards)

- [Ente Rewind 2026](https://www.awwwards.com/sites/ente-rewind-2026): From its description, a playful piece built on a promise about the user's photos: reassure people about their files. Here every failure notice ends with the link to the saved original.
- [Shorthunt](https://www.awwwards.com/sites/shorthunt): From its description, 'drop a screenshot and know in seconds': the answer should be quick to grasp. Here each title names the reason and one sentence gives the remedy.

