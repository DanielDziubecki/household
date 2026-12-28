# Design brief for #47

Written by the factory's UX designer (ADR-063). Build the screens in `mockup/` with the tokens in `tokens.css`; the screenshots are in `screens/`.

# Popraw dane: add and remove rows

## Direction: the same form, now with open ends
Tokens are unchanged from the approved style (#37, #10). The stacked cards, field sizes and single black **Zapisz poprawki** stay. Each list gains one tinted button at its end; each row gains one small action beside its number. Nothing asks for confirmation, because nothing happens until Save.

## Screens
- **`edit.html`** (Jasny): every row state in one draft. Saved rows look as they do today, plus **Usuń**. A saved row marked for removal folds to its number, "Do usunięcia po zapisaniu:" with the struck-through name, and **Przywróć**. A new row carries an outlined **Nowe** / **Nowa** label and empty fields.
- **`edit-errors.html`** (Ciemny): a refused save. The yellow notice links to both wrong fields in a new row. The typed values and the pending payment removal are still there.
- **`edit-unread.html`**: no extracted facts. One reading-width column with a sentence on what can be done, then two empty lists with their add buttons. No type, title, summary or facts fields.
- **`item-unread.html`**: the unread item after saving. The notice and **Pokaż źródło** stay; **Popraw dane** is the quieter second button. Saved rows use today's rows, including uncertain values.

## Keep exactly
1. **Usuń** on a saved row folds it and offers **Przywróć**, which brings back the values typed so far. **Usuń** on a new row discards it at once.
2. **Dodaj wydarzenie** and **Dodaj płatność** are always last in their card, also when the list is empty.
3. Yellow (`attention`) only for uncertain or refused values, never for removal or new rows.
4. Row buttons name their row for screen readers ("Usuń wydarzenie 2"). All targets are at least 44 px high.
5. Focus: after adding, the new **Nazwa**; after removing a saved row, its **Przywróć**; after restoring, its **Usuń**; after discarding a draft, the add button.
6. No horizontal scrolling at 375 px.

## Texts and small rules
- An empty list in the form says "Brak wydarzeń." / "Brak płatności.", since "Nie znaleziono" is wrong once Daniel removes rows himself.
- Show the format hint only when the list has at least one open row.
- Number rows by position; removed rows keep their number until saved.
- On an unread item's page, show a list's card only when it has rows.
- Field errors keep today's wording. A bad row ID uses the same notice with "Formularz zawiera wpis z innej pozycji. Otwórz go ponownie."
- Home needs no new design: its existing **Szczegóły** link now also appears for these events.

## For the developer
- Only `draft.css` is new: append it to `item.css`. `app.css` condenses existing styles; don't copy it.
- The mockup's row buttons are inert and it omits field names, IDs and the antiforgery token.
- If row actions become submit buttons, make sure Enter in a field still saves: the browser uses the first submit button in the form, which would be a **Usuń**.
- Reuse `_EditField` for new rows.
- For items without facts, add `reading` to `.page` and drop the `.home` grid, as in the mockup.

## Tokens
`tint` for add, row and secondary buttons; `ink-soft` for the Nowe outline and removal text; `touch` for button height; `title` for row numbers; `card`, `card-quiet`, `card-faint` for the stack.

## Please check
I could not render the pages. Look first at the row heading with **Nowe** and **Usuń** at 390 px, and the two buttons on the unread item. My few Awwwards searches found nothing that fit this form, so no reference is listed; the design extends the product's own approved screens.

### Screens

**Popraw dane with a draft, Jasny**: A populated item mid-edit: saved rows with Usuń, one saved event marked for removal with Przywróć, a filled new event, an empty new payment, a paid payment, and the add buttons.

`mockup/edit.html`; screenshots `screens/edit-desktop.png`, `screens/edit-mobile.png`

**Refused save, Ciemny**: Nothing was saved: the notice links to a missing name and an impossible date in a new event. The draft is kept, including the pending removal of the only payment. Also shows a long title.

`mockup/edit-errors.html`; screenshots `screens/edit-errors-desktop.png`, `screens/edit-errors-mobile.png`

**Popraw dane for an unread item, empty**: The form without extracted facts: a short explanation, two empty lists, and buttons to add the first event or payment.

`mockup/edit-unread.html`; screenshots `screens/edit-unread-desktop.png`, `screens/edit-unread-mobile.png`

**Unread item with rows added by hand**: Item details after saving: the unread notice and source button stay, Popraw dane is available, and the saved event and payments appear, one of them with an unknown date and amount.

`mockup/item-unread.html`; screenshots `screens/item-unread-desktop.png`, `screens/item-unread-mobile.png`

