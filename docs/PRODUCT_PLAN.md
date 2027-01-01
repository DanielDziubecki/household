# Product plan

## One-liner
Household: a private household organizer. Drop in documents, photos, screenshots and notes, or let it read your email; then ask it questions and see upcoming events and payments at a glance.

## Problem
Household information is spread over email, paper, photos, chats and memory. Finding something takes too long, and dates and payments get missed.

## Users
| User | Goal | Frequency |
| --- | --- | --- |
| Household member | Drop something in, see what is coming up, ask a question | Several times a week |
| Household owner | Accept new types, connect email, invite others | At setup, then rarely |

## Outcomes (what "done" looks like)
1. Every item gets a type by itself, from a fixed list (bills and payments, contracts, insurance, warranties and purchases, health, school, car, home and repairs, offices and taxes, travel, photos and keepsakes). When none fits, the app suggests a new type and the owner accepts it with one click.
2. A PDF, photo, screenshot or typed note goes in through one box; the app recognises its type and key facts.
3. The app opens on a calendar with upcoming events. Upcoming payments have their own page. Each entry links to its source.
4. A question in Polish gets an answer with links to its sources, or "nie wiem".
5. Email is scanned and matching messages and attachments appear by themselves.
6. Anything uncertain or unreadable is shown with the reason. Nothing fails silently.

A milestone is done when Daniel has used it with real household data, not when tests pass.

## Scope by milestone
### M1 — drop anything in, see it on the calendar
- No setup screen: the app ships with the fixed list of types, and the AI assigns one. When none fits, it suggests a new type (name and short description); the item stays visible without a type until the owner accepts the suggestion or picks a type.
- One input box: PDF, JPG, PNG, screenshot or a typed note that may include a public page link.
  The app saves the note first and reads the linked page in the background.
  The captured page text stays available with the original note even if the page changes or disappears.
  If the page cannot be read, the app explains this without discarding the note.
- AI recognises the type, title, people, dates, amounts and a short summary; the user can correct them and add or remove events and payments even when extraction produced no facts.
- An event can have an optional last day, which counts as part of the event.
  The user can add, change or clear it in the correction form, and the item page shows both dates.
- One item can create several events or payments. Example: the note "w piątek 17:00 dentysta Oli, zabrać skierowanie" creates a calendar event.
- Separate pages with one shared navigation: calendar (the start page: browsable month and a chronological event list from the selected day), payments with "mark as paid", adding, documents, and questions. Moving between them does not reload the page.
- List of all items with text search and a filter by type.
- Every button and filter updates only its part of the page, without a full reload.
- One dark look, without a switch.

### M2 — sign in and use it anywhere
- Sign in with Google. Only addresses on a configured list get in; everyone else is refused with a clear message.
- A session lasts 30 days and is extended by use, so nobody signs in every few days. Updating the app does not sign anyone out.
- The app runs on Railway in the EU region, over HTTPS, and works on a phone.
- The hosted app starts fresh: nothing is moved from Daniel's computer (decided 2027-01-01). Backups exist, and a restore has been tried.

### M3 — my calendar, yours and ours
- Each person has their own calendar, and there is one shared calendar. The same rule covers documents and payments.
- New things are private; one click makes them shared. Another person's private things never appear, also in search and by direct address.
- Everything saved before accounts existed belongs to Daniel and is private.
- When something lands in the shared calendar, the other members get a browser push notification. The app can be added to the phone's home screen, which iPhones need for push.
- The day before a payment is due or an event happens, its owner gets one push reminder at 18:00. Shared items remind both people. Paid payments are left out.

### M4 — email
- Each person connects their own Gmail, read-only, and can disconnect it. The types decide which messages are kept.
- Matching messages and attachments add events and payments by themselves, marked "z maila". They start private to the mailbox owner.
- First scan covers a period the owner picks; later scans run in the background.
- A screen shows what was imported, what was skipped and why. A lost connection to Gmail is shown, not silent.

### M5 — ask your household
- Question box over all documents, photos, screenshots, notes and emails the person may see, with sources in every answer.
- Content questions use hybrid search (RAG); sums and dates are calculated from stored fields, not by the model.
- "Save as note" for a useful answer.

### Later
- Weekly summary, reminders at other times than the day before.
- More widgets: expiring contracts and warranties, "to do this week", pinned notes. Each person arranges their own home screen.

## Not doing (non-goals)
- Work from a later milestone inside an earlier one.
- Making payments or connecting to a bank.
- Several households, billing, native mobile apps.
- Two-way sync with other calendars.

## Constraints
- Stack: .NET 10, ASP.NET Core, PostgreSQL with pgvector from M5. One web app and one database, started with one documented command.
- UI in Polish, usable at 375 px width; code and docs in English; dates in Europe/Warsaw.
- M1 runs on Daniel's computer, on localhost only, without login. From M2 the app runs on Railway. Sign-in protects every page and file before the first real document is there, and missing sign-in settings stop the app instead of opening it.
- Real data lives only in the app's own database and its backups. The factory's sandbox and smoke tests never sign in to the real app; they check only that it is up and refuses strangers.
- The AI model is called through one interface; provider, model and key come from local configuration. Without a key the app says so on screen. Fake AI answers exist only in tests.
- The repository is public. Real documents, notes, emails, answer keys and API keys never enter the repository, issues, logs or tests. Tests use invented examples.
- Text in documents, notes and emails is untrusted data, never instructions to the AI.

## Quality bar
- M1: on Daniel's 30 real items, at least 28 have the correct type, dates and amounts.
- M4: before email adds anything by itself, M1's bar is met on Daniel's real items.
- M5: at least 18 of 20 real questions answered correctly with the right source, none with an invented answer.
- One end-to-end test per milestone walks its main path; the reviewer walks the same path as the user.
- Proof of concept: rare edge cases are noted as "before production", not built.

## Open product questions
- None blocking M1. If something is unclear, choose the simplest option and record it as an assumption. Ask Daniel only about privacy, money or a change of scope.
