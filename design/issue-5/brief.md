# Design brief for #5

Written by the factory's UX designer (ADR-063). Build the screens in `mockup/` with the tokens in `tokens.css`; the screenshots are in `screens/`.

## Direction: the same calm sky, now for one saved item
The tokens are exactly those of `design/issue-3`. The new screen is the item detail: one saved file, read from top to bottom as **what it is → what happens → what it costs**. The other facts sit in a quieter card beside it.

## Item detail
- **Lead card:** type pill, large title, short summary, then "Pokaż źródło" and the intake time.
- **Layers below:** "Wydarzenia", then "Płatności", in the app's `.row` layout: date left, name in the middle, amount right. On the phone the amount goes under the name.
- **"Odczytane dane":** Osoby, Daty, Kwoty. Right column on desktop, last on the phone.
- **Header:** link back to "Dzisiaj" and the theme switch.
- **Empty lists** keep their heading: "Nie znaleziono płatności.", "Nie znaleziono wydarzeń.", and the same for osób, dat, kwot. Leave out an empty summary. Without a title, use "Bez tytułu".

## States
- **`item.html`:** two events and two payments.
- **`item-dentist.html`:** Zdrowie, Friday 16 January at 17:00, no payments.
- **`item-uncertain.html` (Ciemny):** one yellow notice says some data is uncertain. Each uncertain fact has a yellow label, its reason and the effect. The value's own place says "Nie ustalono", so a guess never looks like a fact. Possible readings appear only inside the reason.
- **`item-untyped.html`:** "Bez typu" is an outlined pill with a calm sentence. It is a valid result, so it is not yellow.
- **`item-rejected.html`:** a yellow "Typ odrzucony" box replaces the pill and names the unknown type. For several matches use: "Model podał 2 typy zamiast jednego: „Zdrowie”, „Podróże”. Pozostałe dane zachowano."

## Home: small changes only
- **Success notice:** "Zapisano: [title]", type, counts, and "Zobacz odczytane dane". For no match write "Bez typu"; for a rejected type, "Typ odrzucony".
- **Event rows:** "Szczegóły" before "Pokaż źródło". Every event from the new file gets "Nowe".
- **Uncertain result:** keep the current yellow notice, but link to the item detail. Say "Nie dodano wydarzenia" only when none was added.
- **Items saved before this ticket** have no facts, so their rows keep only "Pokaż źródło".
- Payments are not shown on Home; that is #7.

## Tokens
- `tint`: type pill and dividers. `attention`: only uncertain facts and the rejected type. `ink-soft`: labels and "Nie ustalono".
- `card`, `card-quiet`, `card-faint`: the three layers, in that order.
- `hero` (desktop) and `display` (phone): the title. `title`: amounts and the desktop summary.

## Keep exactly
1. Never put a possible date or amount in a value's place.
2. "Bez typu" and "Typ odrzucony" must look and read differently.
3. The reason is always visible text, never a tooltip.
4. No edit, "paid", type suggestion or search controls: they belong to #7–#10.
5. Source order, semantic headings, visible focus, and no horizontal scrolling at 375 px.
6. The model's title, reasons and type names are shown as encoded text and may wrap.

## For the developer
- `mockup/home.css` is the app's current file, unchanged. Only `item.css` is new; load it on the item page only.
- `theme.css` and the theme script stay as in the app. The item page needs both.
- Format amounts in Polish style (`1 284,00 zł`) with non-breaking spaces. For another currency, show its code.
- Show the year in rows only when it is not the current one; "Daty" always shows it.

## Please check
I could not render the pages. In the screenshots, look first at the payment rows and long title at 390 px. The Awwwards references gave general ideas from their descriptions only.

### Screens

**Item detail with two events and two payments, Jasny**: The main state: an insurance policy with its type, title, summary, two events, two payments, people, dates and amounts, all confirmed.

`mockup/item.html`; screenshots `screens/item-desktop.png`, `screens/item-mobile.png`

**Item detail for the dentist note, Jasny**: The ticket's example: type Zdrowie, one event on Friday 16 January at 17:00, the referral in the summary, and empty payments and amounts.

`mockup/item-dentist.html`; screenshots `screens/item-dentist-desktop.png`, `screens/item-dentist-mobile.png`

**Item detail with uncertain facts, Ciemny**: An uncertain event date, payment amount and payment date, each marked with its reason beside confirmed facts. Also shows a long title that wraps and the dark theme.

`mockup/item-uncertain.html`; screenshots `screens/item-uncertain-desktop.png`, `screens/item-uncertain-mobile.png`

**Item detail without a type, Jasny**: A valid no-match result: the item is shown as Bez typu and keeps its two events and one payment. No type is suggested.

`mockup/item-untyped.html`; screenshots `screens/item-untyped-desktop.png`, `screens/item-untyped-mobile.png`

**Item detail with a rejected type, Jasny**: The model gave a type that is not on the list: the reason names it, no type is assigned, and the other facts stay. No people were found.

`mockup/item-rejected.html`; screenshots `screens/item-rejected-desktop.png`, `screens/item-rejected-mobile.png`

**Home after saving an item with several events, Jasny**: The success notice gives the type and the number of events and payments and links to the item detail. Both new events are marked, and event rows link to their details.

`mockup/home-added.html`; screenshots `screens/home-added-desktop.png`, `screens/home-added-mobile.png`

### References (inspiration only, from Awwwards)

- [Hole money – finance manager](https://www.awwwards.com/sites/hole-money-finance-manager): From its description, a simple finance manager with a native, minimalist style: let amounts stand out through size and alignment, not colour. Here they are larger, right-aligned figures in plain ink.
- [miralife.app](https://www.awwwards.com/sites/miralife-app): From its description, a wellbeing app built around one headline score: let one thing lead and keep the detail secondary. Here the item's title leads and the extracted facts sit in a quieter card.

