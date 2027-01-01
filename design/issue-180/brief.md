# Design brief for #180

Written by the factory's UX designer (ADR-063). Build the screens in `mockup/` with the tokens in `tokens.css`; the screenshots are in `screens/`.

## Direction
**Household at night, with one lit window.** A near-black navy sky warms to blue at the bottom of the page. The app icon's yellow is the only accent: it marks where you are, today, and the main action. Overdue, doubtful and failed things use coral, so yellow never means a warning.

Today's Ciemny is a dark sky with white cards. This is a real dark look, so **the tokens are new and need Daniel's approval**. System font, round controls and type scale stay. I ran nothing, so check the look in the factory's screenshots.

Layout rule: what you act on lies in a card (`surface`); lists lie directly on the sky.

## Shell
- **Phone:** title, date, bell and account on top; five icons with labels in the bottom bar. The active one has a yellow pill, lighter text and heavier weight.
- **Wide:** the same links in the same order in a header pill, with a large page title below.
- Order: Kalendarz, Płatności, Dodaj, Dokumenty, Zapytaj.

## Screens
- **kalendarz:** compact month, then events from the selected day. Dot = events, ring = selected, filled = today. Wide: month left, events right. The owner's backup warning is last.
- **platnosci:** confirmation with Cofnij, overdue, today, a long title, an unknown amount. Wide: one payment per line. Empty list: keep today's text, in `title` size.
- **dodaj:** note and file are equal choices, side by side on wide screens. The result appears under the button.
- **dokumenty:** search, one type decision, then items by month.
- **zapytaj:** the question field, then the answer with the sum as the largest text, and its sources.
- **header-panels:** open bell panel and account menu. The phone version starts with the first screen at 375 × 800: by my calculation the first event's title starts about 500 px down and the bar at 736 px.

## Keep exactly
1. The bar is `position: fixed` in the app; the mockup pins it to the page end so full-page screenshots hide nothing. Add `env(safe-area-inset-bottom)`, bottom page padding and `scroll-padding-bottom`, so content and focus stay above it.
2. `aria-current="page"` on the active link; icons are decorative. Touch targets are at least 44 px.
3. `#month` wraps both the month card and the event list, so the existing region swap still works.
4. `theme-color` and both manifest colours are `night` (#070b16). Set `color-scheme: dark`. Remove the theme attribute, switch and storage code.
5. The account menu is a native `details`, so it works without JavaScript. It holds only Wyloguj się, with its antiforgery token.
6. Healthy backup: show nothing.

## In this ticket (#180)
- Build the shell, Kalendarz, Płatności and the dark look everywhere.
- The bell stays a link to the Powiadomienia section; its panel is for #182.
- Dodaj and Zapytaj as pages are for #181. Type decisions in Dokumenty are for #182, and `/items` keeps its heading Zapisane.
- Until then Kalendarz continues below the calendar: backup warning, type decisions, Zapytaj, Dodaj, Gmail, Powiadomienia. They use the same cards in one column; no receipt goes above the calendar.
- Sign-in, refusal, item and note pages: `surface` cards on the same sky. Sign-in has no navigation; refusal uses `alert-surface`.

## Tokens in use
`raised` = quiet buttons and inner boxes; `field` + `edge` = inputs; `line` = dividers; `accent-ink` = text on yellow; `hero` = wide page titles and the calculated sum; `micro` = bar labels only. `sheet.css` is only for the mockup sheet.

## Inspiration
I worked from Awwwards descriptions and one listed palette, not from studying the sites. Reference URLs are built from the slugs the tool returned. Nothing was copied.

### Screens

**Kalendarz**: Start page with a six-week month, today and a selected day, events from that day (shared, private, several days, long title) and the owner's failed-backup warning below.

`mockup/kalendarz.html`; screenshots `screens/kalendarz-desktop.png`, `screens/kalendarz-mobile.png`

**Płatności**: Payments by due date: the paid confirmation with Cofnij, then overdue, due today, upcoming, a long title and an unknown amount with its reason.

`mockup/platnosci.html`; screenshots `screens/platnosci-desktop.png`, `screens/platnosci-mobile.png`

**Dodaj**: Note or file as two equal choices, with the saved result under the button. Its own page comes in #181.

`mockup/dodaj.html`; screenshots `screens/dodaj-desktop.png`, `screens/dodaj-mobile.png`

**Dokumenty**: Search and type filter, one type decision, and saved items by month, including an item without a type and an uncertain one. Moving type decisions here is #182.

`mockup/dokumenty.html`; screenshots `screens/dokumenty-desktop.png`, `screens/dokumenty-mobile.png`

**Zapytaj**: The question field and a calculated answer with a partial sum, the payments it comes from and saving as a note. Its own page comes in #181.

`mockup/zapytaj.html`; screenshots `screens/zapytaj-desktop.png`, `screens/zapytaj-mobile.png`

**First phone screen, bell panel and account menu**: The open bell panel and open account menu at both widths. On the phone it also shows the first 375 × 800 screen, with the first event starting above the bar.

`mockup/header-panels.html`; screenshots `screens/header-panels-desktop.png`, `screens/header-panels-mobile.png`

### References (inspiration only, from Awwwards)

- [Dark Burn](https://www.awwwards.com/sites/dark-burn): Its listed palette is one near-black and one strong colour. Idea taken: a single confident accent on a dark ground, here the yellow of the lit window in Household's own icon.
- [Hole money – finance manager](https://www.awwwards.com/sites/hole-money-finance-manager): Its description stresses a native, minimalist look for personal finance. Idea taken: payments read as a calm list where the amount and date carry the weight, without boxes around each row.
- [Pear](https://www.awwwards.com/sites/pear-2): Its description says it turns a lot of data into a single daily score. Idea taken: each page leads with one thing, such as the first event, the nearest payment or the calculated sum.

