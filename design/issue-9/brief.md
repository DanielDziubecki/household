# Design brief for #9

Written by the factory's UX designer (ADR-063). Build the screens in `mockup/` with the tokens in `tokens.css`; the screenshots are in `screens/`.

## Direction: the item page, opened for writing
All tokens are unchanged from the approved design (#35, same as #8). The form keeps the item page's stacked cards and order: item, Wydarzenia, Płatności, then Odczytane dane (on the right on desktop). Daniel finds each value where he saw it.

Source text stays beside the work: **Pokaż źródło w nowej karcie** sits under the heading, so checking the paper doesn't lose typed text. One black button, **Zapisz poprawki**, saves everything.

## Screens
- **`item.html`**: the item page gains one tinted pill, **Popraw dane**, before the source link. Nothing else changes.
- **`edit.html`** (Jasny): two events and two payments, with an approved type selected. The paid payment says that changing its date, amount or currency removes the mark.
- **`edit-uncertain.html`** (Ciemny): each reason stands above the empty field it explains. A long title wraps.
- **`edit-errors.html`**: a yellow notice links to each wrong field; the message sits under the field and quotes what was typed.
- **`edit-rejected.html`**: "Zostaw jako odrzucony" is preselected. Also shows an empty summary and people list, and the no-payments, no-dates and no-amounts texts.

Some pages shorten the type list. The app lists every current type.

## Keep exactly
1. Every field has a visible label. Hints and errors are text tied with `aria-describedby`.
2. Yellow (`attention`) only for uncertain, rejected or refused values.
3. Date and amount fact labels are fixed text, not fields.
4. Dates and times are text fields: `19.01.2027`, `10:30`. A native date picker would drop an impossible date, and AC11 requires keeping it.
5. Hints say that changing Daty or Kwoty doesn't change events or payments.
6. No add or remove buttons.
7. No horizontal scrolling at 375 px.

## Texts not drawn
- Amount without currency: "Wpisz walutę, na przykład PLN."
- Currency without amount: "Wpisz kwotę albo usuń walutę."
- Bad currency: "Waluta to trzy wielkie litery, na przykład PLN."
- Time without date: "Wpisz datę albo usuń godzinę."
- Bad time: "Wpisz godzinę jak 10:30."
- Empty name: "Wpisz nazwę."
- Name too long: "Nazwa może mieć najwyżej 300 znaków."
- Unknown type: "Tego typu nie ma na liście. Wybierz inny."
- Foreign entry: notice "Nie zapisano poprawek" with "Formularz zawiera wpis z innej pozycji. Otwórz go ponownie."

## For the developer
- Only `edit.css` is new; add it to `item.css`. `app.css` condenses existing styles: don't copy it.
- Use POST with an antiforgery token and entry IDs; the mockup omits them, and most field names.
- The title is a two-line `textarea` so long titles stay readable. Turn line breaks into spaces.
- With several events or payments, repeat the fieldset and number the legends in item-page order.
- "Anuluj" and "Szczegóły" return to `/items/{id}` without saving.
- Everything works without JavaScript.

## Tokens
`card`, `card-quiet`, `card-faint` for the stacked cards; `white` with `ink-soft` borders for fields; `tint` for dividers and the edit pill; `title` for entry legends and the title field; `date` as the narrow column for time and currency.

## Please check
I could not render the pages. Look first at the paired fields at 390 px and the payment row on desktop. Awwwards had little that fits: I read only one site's text description. The tools gave its slug; the address is the one recorded in the #35 brief.

### Screens

**Item page with the way into the form**: The existing item page with an approved type, two events and two payments. The only addition is the Popraw dane pill beside the source link.

`mockup/item.html`; screenshots `screens/item-desktop.png`, `screens/item-mobile.png`

**Edit form, Jasny**: The full form filled with current values: type list with an approved type, title, summary, people, facts, two events and two payments, one of them paid with a note on what a change would undo.

`mockup/edit.html`; screenshots `screens/edit-desktop.png`, `screens/edit-mobile.png`

**Edit form with uncertain facts, Ciemny**: The dark theme with a long title. Missing dates and an amount are empty fields, each with its reason above it, so Daniel can fill in what he knows.

`mockup/edit-uncertain.html`; screenshots `screens/edit-uncertain-desktop.png`, `screens/edit-uncertain-mobile.png`

**Refused correction**: Nothing was saved. A notice links to a disallowed type, an impossible date and an ambiguous amount; each field keeps what was typed and explains the problem below it.

`mockup/edit-errors.html`; screenshots `screens/edit-errors-desktop.png`, `screens/edit-errors-mobile.png`

**Edit form for a rejected type**: The rejection reason with the extra preselected option that keeps it, one event, an empty summary and people list, and the empty texts for payments, dates and amounts.

`mockup/edit-rejected.html`; screenshots `screens/edit-rejected-desktop.png`, `screens/edit-rejected-mobile.png`

### References (inspiration only, from Awwwards)

- [Hole money – finance manager](https://www.awwwards.com/sites/hole-money-finance-manager): From its text description only: a simple, native, minimalist approach to personal money. Here that means plain system-like fields in calm groups and one save action.

