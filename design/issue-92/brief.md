# Design brief for #92

Written by the factory's UX designer (ADR-063). Build the screens in `mockup/` with the tokens in `tokens.css`; the screenshots are in `screens/`.

# Notifications and the installed app (#92)

## Direction: one bell, one plain answer
All tokens are unchanged from the approved style. A new `Powiadomienia` card closes Home and answers one question in large type: `Włączone` or `Wyłączone`. Under it are one sentence and at most one button. The mark is filled black only when notifications are on. Yellow appears only when an action fails, never for a blocked or unsupported browser.

A bell in the header leads to the card, because the card sits below everything on a phone. It never shows a badge or a prompt.

## Screens
- **`home-off.html`** (Jasny): off, with the black `Włącz powiadomienia` button.
- **`home-on.html`** (Ciemny): on, with the quieter tinted `Wyłącz powiadomienia`.
- **`home-blocked.html`**: permission blocked or just refused. It says where to change it and has no button.
- **`home-install.html`**: iPhone or iPad in a browser tab, with three steps to the installed app.
- **`card-states.html`**: checking, enabling, failed enable, failed disable, unsupported, not configured, and state not read. It is a review sheet, not a page to build.
- **`app-icon.html`**: the icon in three crops and the generic alert text. Also only for review.

Calendar and payments are shortened and the intake card is left out; none of them changes.

## Keep exactly
1. The Polish copy, including the alert: "Nowość we wspólnym kalendarzu" / "Otwórz Household, aby zobaczyć szczegóły."
2. The order: title, state, sentence, scope, button, error. On desktop the button sits on the right and keeps one width in both states.
3. Only pressing `Włącz powiadomienia` asks for permission. The bell only moves to the card.
4. After a failed disable the card still says `Włączone`, with the error below and the button ready to retry.
5. If the public key is missing but this browser is registered, show the "on" state so it can still be turned off.
6. On a phone the bell sits opposite the page title, so the two header rows stay as they are.

## For the developer
- `notify.css` holds everything new for Home. `app.css` repeats existing styles and `preview.css` serves only the review page; copy neither.
- Put the card after `.home` inside `main`, full width. Render it in the checking state, and let `home.js` switch `data-state` and content on load and on `household:page`.
- Reuse `householdRegions.setBusy`, the `.action-problem` markup and `#action-status`. Announce "Powiadomienia włączone" or "Powiadomienia wyłączone". Keep focus on the button; if it disappears after a refusal, move focus to the state line (`tabindex="-1"`).
- Check for iPhone or iPad outside the installed app before the general "unsupported" case.
- Export `household-icon.svg` to the 192 and 512 px PNGs, square and without rounded corners. The drawing fits the maskable safe zone. Use the same artwork for `apple-touch-icon`.
- Manifest: name and short name `Household`; `theme_color` `sky-top`, `background_color` `sky-bottom`.

## Tokens
`font-size-display` for the state, `font-size-small` and `ink-soft` for the scope line. `ink` and `white` for the enable button and the "on" mark; `tint` for the disable button, the other marks and the steps; `attention` for errors. The icon uses the sky colours, with `attention` for the sun.

## References and checks
Awwwards had no close match. I used only the text descriptions and, for Serus, its listed palette, and built both page addresses from the slugs the tools gave. I could not render the pages. In the screenshots, check first the bell beside the title at 390 px, `Potrzebna aplikacja` at 390 px, and the icon.

### Screens

**Home: notifications off, Jasny**: The new Powiadomienia card at the end of Home with the enable button, and the bell in the header that leads to it.

`mockup/home-off.html`; screenshots `screens/home-off-desktop.png`, `screens/home-off-mobile.png`

**Home: notifications on, Ciemny**: The saved state after enabling or on return: a filled bell, Włączone, and a quieter button to turn notifications off. Shows the dark theme.

`mockup/home-on.html`; screenshots `screens/home-on-desktop.png`, `screens/home-on-mobile.png`

**Home: notifications blocked**: Permission is blocked or was just refused: a Polish explanation of where to change it, without a button or another prompt.

`mockup/home-blocked.html`; screenshots `screens/home-blocked-desktop.png`, `screens/home-blocked-mobile.png`

**Home: iPhone or iPad before installing**: Push needs the installed app: three steps to add Household to the home screen and enable notifications there.

`mockup/home-install.html`; screenshots `screens/home-install-desktop.png`, `screens/home-install-mobile.png`

**Other states of the card**: Review sheet: checking, enabling, failed enable, failed disable, unsupported browser, missing push key, and a state that could not be read.

`mockup/card-states.html`; screenshots `screens/card-states-desktop.png`, `screens/card-states-mobile.png`

**App icon and notification text**: Review page: the Household icon large, with rounded corners and cropped to a circle, plus the generic Polish alert without item details.

`mockup/app-icon.html`; screenshots `screens/app-icon-desktop.png`, `screens/app-icon-mobile.png`

### References (inspiration only, from Awwwards)

- [Serus](https://www.awwwards.com/sites/serus): From its listed palette and description only: a near-white base with a single accent for a privacy tool. Here the card stays neutral, and yellow appears only when an action fails.
- [Everbright Legacy Law](https://www.awwwards.com/sites/everbright-legacy-law): From its text description only: large type and the main action always within reach. Here that became the state in large type and a bell in the header that leads to the card.

