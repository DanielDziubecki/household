# Design brief for #104

Written by the factory's UX designer (ADR-063). Build the screens in `mockup/` with the tokens in `tokens.css`; the screenshots are in `screens/`.

# Day-before reminder: one switch and one short message (#104)

## Direction: calm, one choice, one message
All tokens are unchanged from the approved style. `Włączone` and its button stay the main thing in the `Powiadomienia` card. Below a hairline, the reminder is a smaller, dependent choice. The switch uses the card's own language: black with a check mark when on, an outline when off, so its state never depends on colour alone.

## Screens
- **`home-on.html`** (Jasny): notifications and reminders on, the default.
- **`home-reminder-off.html`** (Ciemny): reminders off. The large state still says `Włączone`, because shared-calendar alerts keep coming.
- **`card-states.html`** (review sheet): all notifications off, so no switch; saving; choice not saved; turning everything off failed.
- **`reminder.html`** (review sheet): the push text on an invented lock screen, for one entry, several entries and hidden names. The device draws the real frame and may shorten text.

Calendar and payments are shortened and the intake card is left out; none of them changes.

## Keep exactly
1. **Switch:** `Przypomnij dzień wcześniej`, below it `Jedno powiadomienie o 18:00 o jutrzejszych wydarzeniach i niezapłaconych płatnościach.`
2. **Card, on:** `Damy znać, gdy we wspólnym kalendarzu pojawi się coś nowego. W powiadomieniu zobaczysz nazwę i datę, nigdy kwotę.` Scope: `Te ustawienia dotyczą tylko tej przeglądarki. Na innych urządzeniach zmieniasz je osobno.`
3. **Card, off:** `Włącz, a damy znać o nowościach we wspólnym kalendarzu i przypomnimy dzień wcześniej o wydarzeniach i płatnościach. W powiadomieniu zobaczysz nazwę i datę, nigdy kwotę.` The scope line stays.
4. **Save failed:** `Nie udało się zmienić przypomnienia` / `Przełącznik wrócił do poprzedniego ustawienia. Sprawdź połączenie z internetem i spróbuj ponownie.`
5. **Push, one entry:** title = name, body = `30 grudnia 2026`.
6. **Push, several:** title = first name, body = `30 grudnia 2026 · jeszcze 2 tego dnia`. This replaces the spec's `i jeszcze N` and is correct Polish for every number.
7. **Unsafe name:** title `Wydarzenie` or `Płatność`; the body stays the same.

## For the developer
- Add `remind.css` to `notify.css`. `app.css` repeats existing styles and `sheet.css` serves only the review sheets; copy neither.
- `.remind` is a direct child of the card, after the form, only in the `on` state. `show()` must move it out of the template and remove it again, as it does with `.steps`.
- Use a real checkbox with `role="switch"`. It moves at once and saves without a separate button. While saving, set `aria-busy`, keep focus and ignore further changes. Do not use `disabled`, which loses focus.
- Turning everything off and saving the reminder must not run at the same time.
- On failure, restore the stored choice and show the yellow message inside `.remind`. The next attempt removes it.
- A failed `Wyłącz powiadomienia` shows its message directly after the form, above the switch.
- After saving, announce `Przypomnienia włączone` or `Przypomnienia wyłączone` in `action-status`.
- The whole row is clickable, at least 44 px high.

## Tokens
`ink` and `white` for the switch when on, `ink-soft` for its off outline and the secondary text, `tint` for the hairline, `attention` only for failures.

## References and checks
Awwwards had no close match for a reminder setting. I used two sites from their text descriptions (and Serus's listed palette), without viewing their screenshots, and built their page addresses from the tool's slugs. I could not render the mockups. In the screenshots, check first the switch and its check mark, then the card at 390 px.

### Screens

**Home: reminders on, Jasny**: The Powiadomienia card with notifications on and the new day-before reminder switch on, which is the default.

`mockup/home-on.html`; screenshots `screens/home-on-desktop.png`, `screens/home-on-mobile.png`

**Home: reminders off, Ciemny**: The same card after the member turned reminders off in this browser; notifications stay on, so shared-calendar alerts still come.

`mockup/home-reminder-off.html`; screenshots `screens/home-reminder-off-desktop.png`, `screens/home-reminder-off-mobile.png`

**Card states**: Review sheet: all notifications off with no reminder switch, the choice being saved, the choice not saved with the switch restored, and a failed attempt to turn all notifications off.

`mockup/card-states.html`; screenshots `screens/card-states-desktop.png`, `screens/card-states-mobile.png`

**Reminder text**: Review sheet: the push on an invented lock screen, then the text for one entry, several entries, and an event or payment whose name must be hidden.

`mockup/reminder.html`; screenshots `screens/reminder-desktop.png`, `screens/reminder-mobile.png`

### References (inspiration only, from Awwwards)

- [SevenGrid](https://www.awwwards.com/sites/sevengrid): From its description only: a calm habit tracker where one small tap is the whole interaction. Here the reminder is one switch that saves at once, with no separate settings page or save button.
- [Serus](https://www.awwwards.com/sites/serus): From its description and listed palette only: a privacy tool with a near-white base and a single accent. Here the card stays neutral and yellow appears only when something fails.

