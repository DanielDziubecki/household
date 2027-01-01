# Design brief for #181

Written by the factory's UX designer (ADR-063). Build the screens in `mockup/` with the tokens in `tokens.css`; the screenshots are in `screens/`.

## Direction
**Household at night, continued.** The tokens are exactly those approved in #180. That ticket also sketched Dodaj and Zapytaj; this one settles them as real pages and adds the missing states. What you act on lies in a card, and answers lie on the night sky. Yellow marks where you are and the main action, and now also an image that is waiting to be sent. Coral still means a problem.

I ran nothing, so judge the look from the factory's screenshots.

## Dodaj (`/add`)
- Note and file are equal choices: side by side on wide screens, stacked on a phone. One yellow button sits below, and the result appears under it in the same card.
- **Pasted screenshot** (`dodaj-zrzut`): this is what Ctrl+V on Kalendarz opens. The drop zone's dashed edge becomes solid yellow, with the whole image on top, Usuń, and the sentence that nothing is sent until you choose Dodaj do kalendarza. The picker and paste button stay below, for replacing it.
- **Result** (`dodaj-wynik`): a strip with the saved title, type and counts, then both links. A long title wraps. Without a dated event there is no Przejdź do wydarzenia.
- **Other outcomes** (`dodaj-stany`): reading, link note, uncertain, unread with the note kept, note and file together, rejected file, clipboard without an image.

## Zapytaj (`/ask`)
- **Start** (`zapytaj`): only the question card. The empty space below is intended, with no invented suggestions.
- **Answer** (`zapytaj-odpowiedz`): the question becomes a quiet caption and the answer is the largest text below it. Sources are lines on the sky, each a full-width link. Saving comes last.
- **Calculated answers:** keep `design/issue-180/mockup/zapytaj.html`, with the sum in `hero` size.
- **Other states** (`zapytaj-stany`): searching, empty question, Nie wiem, saved, save refused, limit, failure, file reading paused.

## Keep exactly
1. Tokens, shell and navigation from #180. Dodaj and Zapytaj get `aria-current="page"`; Zapytaj stays last.
2. All Polish texts are today's texts. Keep the ids `intake`, `intake-feedback`, `ask`, `ask-keep` and the current status and alert roles.
3. The preview and both paste messages sit inside the drop zone. Show the whole image, never cropped.
4. After the jump from Kalendarz, bring the preview into view on a phone. Announce it through the existing status line.
5. Without JavaScript, hide Wklej zrzut ekranu. The result and save outcome use the same strips on the full page.
6. The save outcome replaces the save button in place. The paused-files note is always last.
7. Touch targets are at least 44 px. The yellow focus ring stays, also on the drop zone.
8. The page `h1` already says Dodaj or Zapytaj, so the cards have no second visible title.

## Small follow-ups from #180
- The back link on item pages reads Kalendarz instead of Dzisiaj, with the same arrow and place. If it leads to another page, it uses that page's navigation name.
- The empty Dokumenty button keeps its look and opens `/add`.
- Kalendarz loses both cards; nothing takes their place.

## Tokens and files
`accent` = staged edge and main action; `field` + `edge` = inputs; `raised` = strips and quiet buttons; `alert-surface` + `alert` = problems; `display` = the answer on wide screens, `title` on a phone. `app.css` is the part of #180's CSS these pages use, with slightly tighter strips. `pages.css` holds the new parts; its last block is only for the two state sheets, which are not app screens.

## Inspiration
I worked from Awwwards descriptions and listed colours, not from studying the sites. Reference URLs are built from the slugs the tool returned. Nothing was copied.

### Screens

**Dodaj: wklejony zrzut ekranu**: What Ctrl+V on Kalendarz opens: the screenshot staged in the drop zone, ready to remove, replace or send. Nothing has been submitted.

`mockup/dodaj-zrzut.html`; screenshots `screens/dodaj-zrzut-desktop.png`, `screens/dodaj-zrzut-mobile.png`

**Dodaj: zapisano**: The empty form after a successful save, with the result under the button: a long title, type, counts, and links to the read data and to the event in Kalendarz.

`mockup/dodaj-wynik.html`; screenshots `screens/dodaj-wynik-desktop.png`, `screens/dodaj-wynik-mobile.png`

**Dodaj: pozostałe stany**: Design sheet, not an app screen: reading, link note saved, uncertain data, unread note kept in the field, note and file together, rejected file, clipboard without an image.

`mockup/dodaj-stany.html`; screenshots `screens/dodaj-stany-desktop.png`, `screens/dodaj-stany-mobile.png`

**Zapytaj: początek**: The page as it opens from the navigation: only the question field and the sentence saying where answers come from.

`mockup/zapytaj.html`; screenshots `screens/zapytaj-desktop.png`, `screens/zapytaj-mobile.png`

**Zapytaj: odpowiedź ze źródłami**: An answer in words with the question as its caption, two source links, and saving the answer as a private note.

`mockup/zapytaj-odpowiedz.html`; screenshots `screens/zapytaj-odpowiedz-desktop.png`, `screens/zapytaj-odpowiedz-mobile.png`

**Zapytaj: pozostałe stany**: Design sheet, not an app screen: searching, empty question, Nie wiem, note saved, save refused, daily limit, failure, and file reading paused.

`mockup/zapytaj-stany.html`; screenshots `screens/zapytaj-stany-desktop.png`, `screens/zapytaj-stany-mobile.png`

### References (inspiration only, from Awwwards)

- [Peri A.I. Pet Care Assistant](https://www.awwwards.com/sites/peri-a-i-pet-care-assistant): Its description stresses an approachable way to get the answers people need. Idea taken: Zapytaj opens with one question field, and the answer then reads as one plain, large sentence.
- [Searching for Birds](https://www.awwwards.com/sites/searching-for-birds): Its listed palette is a single strong colour used to tell a story about search. Idea taken: one colour carries one meaning at a time, so yellow marks the image waiting to be sent.
- [Dark Burn](https://www.awwwards.com/sites/dark-burn): Already a reference for #180: a single confident accent on a near-black ground, kept here so the new pages belong to the approved look.

