# Design brief for #94

Written by the factory's UX designer (ADR-063). Build the screens in `mockup/` with the tokens in `tokens.css`; the screenshots are in `screens/`.

# Gmail proof card on Home (#94)

## Direction: a quiet instrument at the end of Home
Tokens are unchanged from the approved style. The proof is a trial, so its card comes last on Home (after "Dodaj notatkę lub dokument"; right column on desktop) and uses the paler `card-quiet`. The largest text answers Daniel's question: when did a read last work? Yellow appears only when something failed.

The mockup shortens the other cards and leaves out the month and intake cards. They don't change.

## Screens
- **`home.html`**: connected. Time of the last successful read at `font-size-display`, that read's message count, then the connection time and days since. `Odczytaj teraz` is a tinted button, `Odłącz skrzynkę` a quiet underlined control.
- **`home-connect.html`**: not connected. One sentence, which account to choose, the black `Połącz skrzynkę testową` button, and what is stored.
- **`home-refused.html`** (Ciemny): consent rejected, nothing saved.
- **`home-new.html`**: connected but never read, with the disconnect confirmation open.
- **`home-failed.html`**: temporary failure. The previous time and count stay.
- **`home-lost.html`** (Ciemny): access permanently lost. `Połącz ponownie` replaces `Odczytaj teraz`, and the note about daily reads is gone.

## Keep exactly
1. Order: title, yellow panel if any, last read, connection time, note, main action, disconnect.
2. One text for every rejected consent (wrong or unverified account, no mail scope, no token, stale or replayed state). Never show an address, the cause or Google's error. If a grant already exists, the panel sits above its unchanged facts.
3. Failure reasons are fixed app texts, one for temporary failures and one for lost access. A later successful read removes the panel.
4. Disconnect takes two steps with a plain `<details>`, no script. Then the card returns to `home-connect.html`.
5. An empty read shows "0 wiadomości w tym odczycie"; one message is "1 wiadomość w tym odczycie".
6. Without valid proof settings the card is absent, with no placeholder.
7. Targets are at least `space-touch` high, and nothing scrolls sideways at 375 px.

## For the developer
- `gmail-proof.css` holds everything new; load it after `feedback.css`. `app.css` repeats existing styles, so don't copy it.
- Forms are POST with the antiforgery token. Connect leaves for Google and returns to `/#gmail-proof`. Read and disconnect update only this card, like payments, using the existing `data-busy` styles.
- Times are Europe/Warsaw. "8 dni temu" counts full 24-hour periods since consent; "1 dzień temu" for one, "mniej niż dobę temu" before that.
- `role="alert"` is only for the panel shown right after an action, not for a stored failure.

## My choices to check
- The days since consent are derived from the connection time, so day eight is visible without counting.
- `Połącz ponownie` uses the same Connect flow and restarts the count.

## Tokens
`card-quiet` for the card, `tint` for lines, the read button and the confirmation, `attention` for failures, `ink` and `white` for the main button, `ink-soft` for secondary text.

## References
Awwwards had little for a status card. I read only the text descriptions of the two sites listed, not their screenshots, and built their page addresses from the slugs the tools gave.

## Not rendered
I could not render the pages. In the screenshots, look first at the large time at 390 px and the open confirmation in `home-new.html`.

### Screens

**Connected, day eight, Jasny**: The proof card after a successful daily read: last read time, message count, connection time with days since, Read now and Disconnect.

`mockup/home.html`; screenshots `screens/home-desktop.png`, `screens/home-mobile.png`

**Not connected, Jasny**: The card before consent and after disconnecting: what the proof checks, which Google account to choose, the Connect button and what is stored.

`mockup/home-connect.html`; screenshots `screens/home-connect-desktop.png`, `screens/home-connect-mobile.png`

**Consent rejected, Ciemny**: Back from Google with a wrong account, missing mail permission or a stale attempt: one fixed, safe explanation, nothing saved, and Connect again.

`mockup/home-refused.html`; screenshots `screens/home-refused-desktop.png`, `screens/home-refused-mobile.png`

**Connected, no read yet, disconnect open, Jasny**: Right after consent, before the first read. Also shows the opened confirmation that erases the access and the proof result.

`mockup/home-new.html`; screenshots `screens/home-new-desktop.png`, `screens/home-new-mobile.png`

**Last read failed, Jasny**: A temporary failure: the yellow panel gives a safe reason while the previous successful time and count stay unchanged.

`mockup/home-failed.html`; screenshots `screens/home-failed-desktop.png`, `screens/home-failed-mobile.png`

**Access lost, Ciemny**: Google permanently rejects the saved consent: reads have stopped, the last successful read stays visible and the main action becomes Connect again.

`mockup/home-lost.html`; screenshots `screens/home-lost-desktop.png`, `screens/home-lost-mobile.png`

### References (inspiration only, from Awwwards)

- [Hole money – finance manager](https://www.awwwards.com/sites/hole-money-finance-manager): From its text description only: a native, minimalist approach to personal data. Here one large value leads the card and everything else is small, plain text.
- [Status Is UP — Uptime Enablement](https://www.awwwards.com/sites/status-is-up-uptime-enablement): From its text description only: continued uptime as the message itself. Here the last successful read and the days since consent are the headline, not a green light or a chart.

