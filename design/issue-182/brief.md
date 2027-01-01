# Design brief for #182

Written by the factory's UX designer (ADR-063). Build the screens in `mockup/` with the tokens in `tokens.css`; the screenshots are in `screens/`.

## Direction
**The approved night look from #180, made quieter.** The tokens are exactly those of #180. Yellow still marks where you are and the main action; coral marks real problems. I ran nothing, so check the look in the factory's screenshots.

## Dokumenty
- **Phone:** search is one pill with an icon button, and a small type filter sits under it. By my calculation, with two waiting rows and the overflow line closed, the first saved row starts about 510 px down and ends above the bar (736 px at 375 × 800).
- **Waiting for a type:** each item is a closed row with a one-line title and a hint (`Propozycja: Sport i hobby` or `Brak propozycji`). It opens in place to the full title, counts, links, proposal and buttons. Rows after the second stay under `Pozostałe bez typu: N`.
- **Wide:** decisions on the left, list on the right, the same rhythm as Kalendarz. With nothing to decide or report, the list takes the full width with months at the side, as in #180.
- **After a decision:** the strip names the type and links to the item, also for the last row. Search and filter stay as they were.
- **Refusal:** the row and its form reopen, the reason is in coral by the field or button, and typed values stay.
- **No saved items or no match:** keep today's texts, directly on the sky.

## Count
A yellow number on Dokumenty. On the active yellow pill it turns dark (wide). At zero there is no element. Hidden text reads `, bez typu: 4`.

## Bell
The shape shows the state and there is never visible text: filled = on, crossed out = off or unavailable, coral dot = blocked or not checked, grey outline = checking. Hidden text names the state.
- **On:** only the state, the reminder switch and `Wyłącz powiadomienia`. A failed change adds a coral strip.
- **Off:** today's explanation and a yellow enable button.
- **Blocked:** help and no button, so no new permission prompt.
- The not-configured state looks like `Niedostępne`, with today's text.

## Account
Sign-out comes first, so its place never changes; the Gmail proof is below a line. Problems sit directly under the proof title. Disconnecting still takes two steps. Without Gmail configuration only sign-out is shown.

## Keep exactly
1. Rows, bell and account are native `details` and work without JavaScript. A row refused by the server is rendered `open`.
2. Returning from Google renders the account menu open, with focus on the proof title.
3. `/#notifications` opens the bell panel.
4. Opening one panel closes the other; Escape closes it and returns focus to its button.
5. Panels need a `max-height` above the phone bar and their own scroll. The mockup does not show this.
6. Enter and the icon submit the search. The filter keeps today's submit behaviour: it applies with the search.
7. Touch targets are at least 44 px. Inputs keep their hidden labels.
8. All Polish texts come from the current views, except the closed-row hint and the hidden state and count texts.

## Files
`app.css` is the #180 shell, cut down. `header.css` (count, bell, account) and `documents.css` are new. `sheet.css` is only for the state sheets. `raised` = quiet buttons and the proposal box; `display` = panel state and proposed type; `micro` = bar labels and the count.

## Inspiration
I worked from Awwwards descriptions, not from studying the sites. The Hole money and LifeBinder URLs are built from the slugs the tool returned. Nothing was copied.

### Screens

**Dokumenty**: The normal state: one-line search, small type filter, two closed waiting rows plus two under Pozostałe bez typu, and the saved list by month. The navigation count shows 4 and the bell is on.

`mockup/dokumenty.html`; screenshots `screens/dokumenty-desktop.png`, `screens/dokumenty-mobile.png`

**Dokumenty: an open decision**: A waiting row opened in place to its proposal and buttons, while a search and a type filter are applied to the list. The bell is off.

`mockup/dokumenty-decision.html`; screenshots `screens/dokumenty-decision-desktop.png`, `screens/dokumenty-decision-mobile.png`

**Dokumenty: the last type assigned**: The last waiting row is gone: the confirmation names the new type and links to the item, the count disappears, and the filtered list stays.

`mockup/dokumenty-assigned.html`; screenshots `screens/dokumenty-assigned-desktop.png`, `screens/dokumenty-assigned-mobile.png`

**States of a type decision**: Sheet of open rows: refused name with typed values kept, no proposal, duplicate proposal, the second person's picker after a refusal, refused accept, an item no longer waiting, and a confirmation with others still waiting.

`mockup/decision-states.html`; screenshots `screens/decision-states-desktop.png`, `screens/decision-states-mobile.png`

**Bell and its panel**: The closed bell in its four looks, the short panel when notifications are on, and the panels for off, blocked, not checked, failed reminder change, iPhone installation and unsupported browser.

`mockup/bell-states.html`; screenshots `screens/bell-states-desktop.png`, `screens/bell-states-mobile.png`

**Account menu**: The open menu with sign-out and the connected Gmail proof, then refused consent, expired access, disconnect confirmation before the first read, and the menu without Gmail configuration.

`mockup/account-states.html`; screenshots `screens/account-states-desktop.png`, `screens/account-states-mobile.png`

### References (inspiration only, from Awwwards)

- [Hole money – finance manager](https://www.awwwards.com/sites/hole-money-finance-manager): Its description stresses a native, minimalist look. Idea taken: a healthy setting shows only its state and its control, without explanations.
- [LifeBinder](https://www.awwwards.com/sites/lifebinder): Its description is about organising a family's vital documents into a few categories. Idea taken: the type is the main fact of a waiting document, so the proposed type already shows on the closed row.
- [Dark Burn](https://www.awwwards.com/sites/dark-burn/): Carried over from the approved #180 look: one confident accent on a near-black ground, here used for the count and the switched-on state.

