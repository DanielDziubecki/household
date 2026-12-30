# Design brief for #130

Written by the factory's UX designer (ADR-063). Build the screens in `mockup/` with the tokens in `tokens.css`; the screenshots are in `screens/`.

# Save link notes first, read in the background (#130)

## Direction
The approved style and all tokens are unchanged (same as #127), and there is no new CSS. The ticket adds no screen, only honest messages in places people already look. Grey means saved, yellow means look here, and no spinner promises an update that won't arrive by itself.

## Screens
- **`home-saved.html`** (Jasny): the receipt right after saving. A grey notice with a tick, one sentence and one link. The field is empty and the calendar is unchanged.
- **`home-unread-facts.html`** (Ciemny): the page failed, but the note's own text gave an event. The notice is yellow and still shows the counts and both links. The calendar opens on the new event, marked `Nowe`.
- **`home-unread.html`** (Jasny): the page failed and the note was only a link.
- **`item-pending.html`** (Jasny): the saved item opened from the receipt before reading ends.
- **`item-unread-facts.html`** (Jasny): the yellow notice sits above the facts and hides none of them.
- **`items-unread.html`** (Jasny): the list with a pending link, a failed page with facts, a failed page without facts, and a fully read link with a long title.

Payments and forms are shortened. After a successful read, the item, calendar and payments look as they do today.

## Copy to keep exactly
1. Receipt: `Notatka zapisana` / `Strona z linku jest jeszcze odczytywana. Wynik pojawi się w zapisanej pozycji.` / link `Otwórz zapisaną pozycję` to `/items/{id}`.
2. Every failed page has the title `Nie udało się odczytać danych` and the existing triangle icon.
3. Home, failed with facts: `Zapisano tylko to, co jest w treści notatki.`, then the existing line `Typ: … Wydarzenia: … Płatności: …` and links `Zobacz odczytane dane` and, when there is a dated event, `Przejdź do wydarzenia`.
4. Home, failed without facts: `Nie dodano wydarzenia.` / `Notatka jest zapisana. Możesz otworzyć zapisaną pozycję, wybrać „Popraw dane” i dodać wydarzenie ręcznie.` / links `Pokaż zapisaną notatkę` and `Otwórz zapisaną pozycję`.
5. Item, pending link: `Odczyt nie został dokończony` / `Notatka jest zapisana. Strona z linku może być jeszcze odczytywana: odśwież za chwilę, aby sprawdzić wynik.`
6. Item, failed with facts: `Poniżej jest tylko to, co odczytano z treści notatki.`
7. Item, failed without facts: keep today's sentence, `Notatka jest zapisana, ale nie ma z niej żadnych odczytanych danych.`

## Behaviour to keep
- The enhanced form and the native `submitted` page render the same receipt. It has no counts, no event link and no refresh of other cards.
- The note is not put back in the field while pending or after a page failure: sending it again would create a second item.
- A page failure wins over success and over `Część danych jest niepewna` in the main notice, on the item and in the list. Doubts on single facts stay beside those facts.
- The list shows one status per item. A failed page with facts keeps its title and type.
- The page address and the reason for the failure are not shown yet; that is #131.
- The receipt has `role="status"` on the native page. In the enhanced form the existing script announces its heading. Failures use `role="alert"` on Home.

## Tokens
`tint` for the receipt, `attention` only for pending or failed reading, `ink` for text and links, `ink-soft` for dates. Links are at least `space-touch` (44 px) high. All mockup CSS repeats existing styles: don't copy it to `wwwroot`.

## References and checks
The Awwwards searches found nothing I used, so none is listed. I could not render the pages. In the screenshots, check first that the two notice links wrap cleanly at 390 px.

### Screens

**Home right after saving a link note, Jasny**: The saved-only receipt while the page is still being read: Notatka zapisana, one sentence and a link to the item. The field is empty and the calendar is unchanged. Same for the enhanced and native form.

`mockup/home-saved.html`; screenshots `screens/home-saved-desktop.png`, `screens/home-saved-mobile.png`

**Home, page not read but the note gave an event, Ciemny**: The yellow unread notice together with the type, counts and links from the note's own text, and the new event in the calendar. Also shows the dark theme.

`mockup/home-unread-facts.html`; screenshots `screens/home-unread-facts-desktop.png`, `screens/home-unread-facts-mobile.png`

**Home, page not read and only a link in the note, Jasny**: The yellow unread notice when nothing was extracted: the note is saved, no event was added, with links to the note and the item.

`mockup/home-unread.html`; screenshots `screens/home-unread-desktop.png`, `screens/home-unread-mobile.png`

**Saved item while its page is being read, Jasny**: What the receipt's link opens before reading ends: the existing unfinished state, with a sentence saying to refresh in a moment. The original is available.

`mockup/item-pending.html`; screenshots `screens/item-pending-desktop.png`, `screens/item-pending-mobile.png`

**Saved item, page not read, facts from the note, Jasny**: The unread notice above the type, summary, event and facts taken from the note's own text; no facts are hidden and payments show the empty state.

`mockup/item-unread-facts.html`; screenshots `screens/item-unread-facts-desktop.png`, `screens/item-unread-facts-mobile.png`

**Saved items with link notes, Jasny**: The list with a pending link, a failed page with facts, a failed page without facts, and a fully read link with a long title that wraps.

`mockup/items-unread.html`; screenshots `screens/items-unread-desktop.png`, `screens/items-unread-mobile.png`

