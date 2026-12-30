# Design brief for #134

Written by the factory's UX designer (ADR-063). Build the screens in `mockup/` with the tokens in `tokens.css`; the screenshots are in `screens/`.

## Direction
The approved Household style, unchanged: same tokens, cards and components as #132. An unreadable last day is a small, separate doubt, never a problem with the whole event. A source with no stated end shows nothing new. The only new CSS is two short rules in `end-doubt.css`.

## Item page (`item-reasons.html`)
- The event keeps its date, title and time. The reason follows as its own `reason` paragraph under the time.
- Texts: "Ostatni dzień: odczytano nieprawidłową datę.", "Ostatni dzień: odczytana data jest wcześniejsza niż początek.", or "Ostatni dzień: " plus the model's own reason.
- Other reasons come first, the last-day reason is always last, each in its own paragraph.
- No yellow "Niepewna data" badge when the first day is known. The badge stays only for an unknown first day, and that event has no last-day reason.
- A range read correctly looks exactly as in #132. The yellow notice at the top stays as it is today.

## Popraw dane (`edit.html`)
- The last-day doubt sits directly above **Ostatni dzień**, so it is read together with the field that fixes it. It uses the existing `doubt` line with the badge **Niepewny ostatni dzień**.
- Drop the "Ostatni dzień: " prefix here, because the badge already says it, and start the sentence with a capital: "Odczytano nieprawidłową datę."
- One quiet hint follows: "Jeśli wydarzenie trwa jeden dzień, wpisz tu tę samą datę co w polu Data." The merged #132 validation accepts an equal date, so this is how a one-day event loses its warning. The hint shows only with the doubt.
- Name, date and time reasons stay above the fields as "Niepewna data", as today, and only when such a reason exists.

## Refused last day (`edit-refused.html`, Ciemny)
Nothing is saved. The summary, the typed value and the error under the field work as in #132. The doubt stays above the field, so the order is: why it was uncertain, what was typed, what is wrong with it.

## After correcting (`item-corrected.html`)
The event becomes "7–10 stycznia 2027" and its last-day reason is gone. "Odczytano nieprawidłową godzinę." and the notice "Część danych jest niepewna" remain. If the last day was the only doubt in the item, the notice disappears too.

## Keep exactly
- Block `last-day-doubt` with id `event-{n}-end-date-doubt`, inside `entry-fields`, just before the last-day field.
- The field's `aria-describedby`: its error if any, `events-hint`, then that id. The Data field refers only to `event-{n}-date-doubt`.
- Copy only `end-doubt.css` to the end of `item.css`. `app.css` repeats existing styles.

## Tokens
No new values. `attention` marks only doubt and errors. `space-s` keeps the doubt closer to its field than to the row above, where the gap is `space-m`. The hint uses `ink-soft` and `font-size-small`.

## Inspiration
Awwwards searches for calendars, planners and form messages returned nothing comparable to these screens, so the design builds on Household's own style and cites no reference.

### Screens

**Item page with uncertain last days**: Every reading result side by side: an invalid last day next to an invalid time, a last day before the start (long title), the model's own reason, a range read correctly, and an event with no known first day.

`mockup/item-reasons.html`; screenshots `screens/item-reasons-desktop.png`, `screens/item-reasons-mobile.png`

**Popraw dane with an uncertain last day**: The correction form: event 2 shows the time reason as today and, separately above its field, the new Niepewny ostatni dzień doubt with a hint for one-day events. Event 1 has no doubt.

`mockup/edit.html`; screenshots `screens/edit-desktop.png`, `screens/edit-mobile.png`

**Popraw dane, last day refused**: Nothing was saved because the typed last day is before the first day. The original doubt, with a long reason that wraps, stays above the field and the error is below it. Dark theme.

`mockup/edit-refused.html`; screenshots `screens/edit-refused-desktop.png`, `screens/edit-refused-mobile.png`

**Item page after correcting the last day**: After saving a valid last day: the event shows 7–10 stycznia 2027 and its last-day reason is gone, while the time reason and the uncertainty notice remain.

`mockup/item-corrected.html`; screenshots `screens/item-corrected-desktop.png`, `screens/item-corrected-mobile.png`

