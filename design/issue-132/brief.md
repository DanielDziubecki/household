# Design brief for #132

Written by the factory's UX designer (ADR-063). Build the screens in `mockup/` with the tokens in `tokens.css`; the screenshots are in `screens/`.

## Direction
The approved Household style, unchanged: same tokens, cards and components. The last day is a quiet extra line in the form and a clear date line on the item page. There are only four small CSS rules, all in `last-day.css`.

## Popraw dane (`edit.html`)
- Each event has a new field, **Ostatni dzień (opcjonalnie)**, on its own line under Data and Godzina. This way Godzina clearly belongs to the first day.
- On a phone the field is full width. On desktop it is exactly as wide as Data.
- Saved and new rows look the same. An empty field means a one-day event, and clearing it makes the event one day again.
- The hint becomes: "Daty wpisz jak 19.01.2027, a godzinę jak 10:30. Godzina i ostatni dzień mogą zostać puste."

## Errors (`edit-errors.html`, shown in Ciemny)
The existing yellow summary links to each field as "Wydarzenie N: ostatni dzień". The message sits under the field and the typed value stays:
- Before the first day: "Ostatni dzień nie może być przed datą wydarzenia (05.02.2027). Wpisz późniejszy dzień albo zostaw to pole puste."
- Not a date: the existing "Data „31.06.2027” nie istnieje. …" message.
- No first day: "Wpisz datę wydarzenia albo usuń ostatni dzień."
- If Data itself is invalid, show only the Data error, as Godzina does today, unless the last day is also not a date.

## Item page (`item.html`, `item-ranges.html`)
- A range doesn't fit the narrow date column, so it takes the full line above the title. The title stays in the same column as in every other row.
- Under the title: "Początek: środa, 07:45", so the weekday and time aren't read as covering the whole range. Without a time: "Początek: poniedziałek, bez podanej godziny".
- One-day, equal-last-day and undated rows look exactly as today.

## Range wording (shared formatter)
| Case | Text |
| --- | --- |
| Same month | 5–7 lutego 2027 |
| Same year | 28 czerwca – 9 lipca 2027 |
| Across years | 30 grudnia 2026 – 2 stycznia 2027 |

A range always shows its year. Use an en dash: no spaces between two day numbers, spaces otherwise. One-day rows on the item page keep `Model.Day`, which leaves out the current year.

## Keep exactly
- Field id `event-{n}-end-date`, CSS class `last-day-field`, described by `events-hint` plus its error.
- `row row-range` only when the last day is after the first.
- Rules from `last-day.css` go at the end of `item.css`. `app.css` only repeats existing styles, so don't copy it.
- Tokens: `space-date` stays the date column, `space-xs` separates a range from its title, `attention` is only for errors and uncertainty. No new values.

## Inspiration
Awwwards searches for calendars and event programmes returned names and descriptions but no usable views of comparable screens. The design therefore builds on Household's own style and cites no reference.

### Screens

**Popraw dane with the last day**: The correction form with the new optional last-day field: empty on a saved one-day event, filled on a saved range across the new year, and empty on a new row.

`mockup/edit.html`; screenshots `screens/edit-desktop.png`, `screens/edit-mobile.png`

**Popraw dane, last day rejected**: Nothing was saved: the summary links to three last-day errors (before the first day, a date that doesn't exist, no first day), on saved and new rows, with typed values kept. Dark theme.

`mockup/edit-errors.html`; screenshots `screens/edit-errors-desktop.png`, `screens/edit-errors-mobile.png`

**Item page with a saved range**: The same item after saving: one event row for 30 grudnia 2026 – 2 stycznia 2027 with its start time, between two ordinary one-day events.

`mockup/item.html`; screenshots `screens/item-desktop.png`, `screens/item-mobile.png`

**Item page, every range form**: Ranges within a month, across months and across years, with a long title that wraps, no start time, a one-day row and an undated row for comparison. Dark theme.

`mockup/item-ranges.html`; screenshots `screens/item-ranges-desktop.png`, `screens/item-ranges-mobile.png`

