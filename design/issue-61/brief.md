# Design brief for #61

Written by the factory's UX designer (ADR-063). Build the screens in `mockup/` with the tokens in `tokens.css`; the screenshots are in `screens/`.

# Sign-in, refusal and sign-out (#61)

## Direction: a calm front door
All tokens are unchanged from the approved style. The sign-in page is the app's own sky with one white card in front, holding one large heading and one black button. A paler card is tucked behind it, like the month under the week on Home, and holds what is worth knowing before going in. Yellow, the app's only strong colour, appears only when someone is refused.

## Screens
- **`sign-in.html`** (Jasny): "Zaloguj się", one sentence on who the app is for, and `Zaloguj się przez Google`. The card behind says that Google passes on only the e-mail address and basic profile data, that Gmail access is not requested, and that a session lasts 30 days and is extended by use.
- **`sign-in-refused.html`** (Jasny): for an unlisted or unverified account, or one with no usable e-mail or ID. The yellow panel has the same text for all of them, so it reveals nothing about the account or the list. The button is `Wybierz inne konto Google`; the card behind says whom to ask for access.
- **`sign-in-failed.html`** (Ciemny): for a cancelled, expired or failed Google flow. The button is `Spróbuj ponownie`. No provider error is shown.
- **`home.html`** (Jasny): Home with `Wyloguj się` last in the header. It is underlined text without a fill, quieter than the links beside it. The cards are shortened; only the header is new.

## Keep exactly
1. The Polish copy, and one refusal text for every account reason. Never show the address, the reason or Google's error.
2. The order: heading, yellow panel (refusals only), button, card behind. The button is full width on a phone and as wide as its text on desktop.
3. The four-colour G stays on a white disc in the black button.
4. On a phone, the theme switch and `Zapisane` share the first row. `Płatności`, `Dodaj` and `Wyloguj się` share the second. `HomeBrowserCheck` asserts the first row and that the page links sit below it.
5. Targets are at least `space-touch` high, focus outlines stay as in the app, and nothing scrolls sideways at 375 px.

## For the developer
- `sign-in.css` holds everything new. Put the `.sign-out` rules in `home.css` and the rest in a new stylesheet for the sign-in page. `app.css` repeats existing styles; don't copy it.
- The mockup's forms only link pages together. `Wyloguj się` is a POST form with the antiforgery token and leads to sign-in.
- `Wybierz inne konto Google` must make Google show its account chooser (`prompt=select_account`); otherwise it may reuse the refused account.
- After removal from the allowlist, send the next request to the plain sign-in page.
- Page titles: "Zaloguj się", "Brak dostępu", "Nie udało się zalogować", each followed by " – Household".
- The theme switch uses the existing `home.js` and the inline theme script, as on other pages.
- Serve `google-g.svg` as a local static file.

## Tokens
`card` for the front card, `card-quiet` for the one behind, `attention` for the refusal, `ink` and `white` for the button, `ink-soft` for secondary text. Headings use `font-size-display` on phones and `font-size-hero` on desktop. `space-peek` sets the overlap of the cards.

## References
Awwwards returned no login pages. I read only the text descriptions of the two sites listed, and built their page addresses from the slugs the tools gave.

## Please check
I could not render the pages. In the screenshots, look first at the second header row on Home at 390 px, the long heading in `sign-in-failed.html` and the G on its white disc.

### Screens

**Sign-in, Jasny**: The public sign-in page: one Google button, and a second card on what Google passes on, no Gmail access and the 30-day session. Also where sign-out leads.

`mockup/sign-in.html`; screenshots `screens/sign-in-desktop.png`, `screens/sign-in-mobile.png`

**Account refused, Jasny**: An unlisted, unverified or incomplete Google account: one clear refusal that reveals no account details, a button to choose another account, and whom to ask for access.

`mockup/sign-in-refused.html`; screenshots `screens/sign-in-refused-desktop.png`, `screens/sign-in-refused-mobile.png`

**Sign-in failed, Ciemny**: The Google flow was cancelled, expired or failed: a plain explanation without provider diagnostics, and a button to try again. Shows the dark theme.

`mockup/sign-in-failed.html`; screenshots `screens/sign-in-failed-desktop.png`, `screens/sign-in-failed-mobile.png`

**Home with sign-out, Jasny**: The Home header with the new Wyloguj się button after the existing controls; the cards below are shortened and unchanged by this ticket.

`mockup/home.html`; screenshots `screens/home-desktop.png`, `screens/home-mobile.png`

### References (inspiration only, from Awwwards)

- [Noren](https://www.awwwards.com/sites/noren): From its text description only: a curtain that marks the way in, as a small gesture of welcome. Here the front card is the door, and a second layer shows from behind it.
- [Hole money – finance manager](https://www.awwwards.com/sites/hole-money-finance-manager): From its text description only: a native, minimalist approach to personal data. Here that means one heading, one button and plain words about what Google passes on.

