# Design brief for #173

Written by the factory's UX designer (ADR-063). Build the screens in `mockup/` with the tokens in `tokens.css`; the screenshots are in `screens/`.

## Direction
A saved answer should be recognised at a glance by the question that was asked. The question becomes the title, and a filled label "Zapisana odpowiedź" says what the item is. **Tokens are unchanged** from the approved style (#163). I ran nothing, so check the look in the factory's screenshots.

## Screens
- **items:** saved answers sit among ordinary items. They have a filled label and the bookmark from "Zapisz jako notatkę" instead of the pencil. "Bez typu" keeps its outline, because there a type is really missing. Every title is limited to three lines with an ellipsis.
- **item:** today's narrow card: label, question, date, Pokaż źródło, Popraw dane, privacy box, Usuń. No empty sections and no "Żaden z dostępnych typów…" line.
- **item-long (Ciemny)** and **item-unbroken:** a question of about 300 characters is shown whole, one type step smaller, so the buttons stay closer. A question without spaces breaks inside the card.
- **item-added:** after a rename in Popraw dane, with one event and one person added. Only Wydarzenia and Osoby appear; Płatności, Daty and Kwoty stay hidden.
- **item-earlier:** an answer saved before this change: "Bez tytułu" with the new label.

## Tokens in use
- `tint` fills the label; `ink-soft` outlines only "Bez typu".
- Item title: `font-size-display` on phones and `hero` on desktop. Over 80 characters: `title` and `display`.
- `card-quiet` and `space-peek` for an added events layer; `space-l` separates the Odczytane dane card.

## Keep exactly
1. New rules are in `answer-title.css`: part 1 goes to `items.css`, part 2 to `item.css`. `app.css` repeats existing styles; don't copy it.
2. Clamp the `h3`, not the link, and don't give the `h3` a `position`: that would clip the `::after` that makes the whole row open the item. Keyboard focus is drawn around the row.
3. The full title stays in the HTML as escaped text, including literal `<b>`.
4. Add `title-long` to the `h1` only for a saved answer whose title is over 80 characters. Ordinary item pages don't change.
5. The label uses `type` on the item page and `kind` in the list, without `type-none` or `kind-none`. A type chosen in Popraw dane replaces the text.
6. The item page's date line says "Notatka, dodano …", as in Zapisane, so "Zapisana odpowiedź" isn't shown twice.
7. Bookmark path: `M7 4h10v16l-5-4-5 4z`. It is decorative (`aria-hidden`); the label carries the meaning. It also stays when a type is chosen.
8. Keep the narrow page (`reading`) without the `home` wrapper, also when sections have content. Put the facts card directly in `.events`, not in `.side`, which would remove its top margin on desktop.
9. Order: lead, Wydarzenia, Płatności, Odczytane dane. Hide each section, and each group inside Odczytane dane, only when it is empty. A summary added by hand shows under the title, as today.
10. The type filter doesn't change. Home loses only the saved answers from "Wybierz typ", so it has no mockup.

## Inspiration
I worked from the Awwwards descriptions, not a study of the sites. Reference URLs are built from the slugs the tool returned. No layout, text or image was copied. Mockup links are placeholders.

### Screens

**Zapisane with saved answers**: The list with a short question, two very long ones (one without spaces) cut to three lines, literal markup, an earlier answer without a title, and ordinary items for comparison.

`mockup/items.html`; screenshots `screens/items-desktop.png`, `screens/items-mobile.png`

**Saved answer, titled with its question**: The main state: the question as title, the label Zapisana odpowiedź, the simple layout with the privacy box, and no empty sections.

`mockup/item.html`; screenshots `screens/item-desktop.png`, `screens/item-mobile.png`

**Long question, Ciemny**: The dark theme with a question of about 300 characters, shown whole in the smaller title size.

`mockup/item-long.html`; screenshots `screens/item-long-desktop.png`, `screens/item-long-mobile.png`

**Long question without spaces**: About 300 characters with no space: the full title breaks inside the card and causes no sideways scrolling.

`mockup/item-unbroken.html`; screenshots `screens/item-unbroken-desktop.png`, `screens/item-unbroken-mobile.png`

**Renamed answer with added data**: After Popraw dane: a new title, one event and one person. Only the sections and groups with content are shown.

`mockup/item-added.html`; screenshots `screens/item-added-desktop.png`, `screens/item-added-mobile.png`

**Answer saved earlier**: An answer saved before this change still opens and shows Bez tytułu with the label Zapisana odpowiedź.

`mockup/item-earlier.html`; screenshots `screens/item-earlier-desktop.png`, `screens/item-earlier-mobile.png`

### References (inspiration only, from Awwwards)

- [Archivio Garonzi](https://www.awwwards.com/sites/archivio-garonzi): Its description presents an archive through projects, people and places. Idea taken: a record is recognised by its own name first, so the question leads and the kind of item is a quiet label.
- [Los Angeles Public Library](https://www.awwwards.com/sites/los-angeles-public-library): Its description stresses an intuitive site with a warm, distinct identity. Idea taken: a mixed collection stays easy to scan when each kind has a small, consistent sign, here the bookmark.
- [Tirus: Voice Notes & Tasks](https://www.awwwards.com/sites/tirus-voice-notes-tasks): Its description says a note is kept with the client it concerns. Idea taken: a saved note keeps its context, so the answer carries the question it came from.

