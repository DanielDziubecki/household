# Product plan

## One-liner
Household: a private household organizer. Drop in documents, photos, screenshots and notes, or let it read your email; then ask it questions and see upcoming events and payments on one home screen.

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
3. The home screen shows widgets: a calendar with upcoming events and a list of upcoming payments, each linking to its source.
4. A question in Polish gets an answer with links to its sources, or "nie wiem".
5. Email is scanned and matching messages and attachments appear by themselves.
6. Anything uncertain or unreadable is shown with the reason. Nothing fails silently.

A milestone is done when Daniel has used it with real household data, not when tests pass.

## Scope by milestone
### M1 — drop anything in, see it on the calendar
- No setup screen: the app ships with the fixed list of types, and the AI assigns one. When none fits, it suggests a new type (name and short description); the item stays visible without a type until the owner accepts the suggestion or picks a type.
- One input box: PDF, JPG, PNG, screenshot or a typed note.
- AI recognises the type, title, people, dates, amounts and a short summary; the user can correct them and add or remove events and payments even when extraction produced no facts.
- One item can create several events or payments. Example: the note "w piątek 17:00 dentysta Oli, zabrać skierowanie" creates a calendar event.
- Home screen: calendar widget (month view and next 7 days) and upcoming payments widget with "mark as paid".
- List of all items with text search and a filter by type.
- Two looks, "Jasny" and "Ciemny", with a switch on screen; the browser remembers the choice.

### M2 — ask your household
- Question box over all documents, photos, screenshots and notes, with sources in every answer.
- Content questions use hybrid search (RAG); sums and dates are calculated from stored fields, not by the model.
- "Save as note" for a useful answer.

### M3 — email
- Connect Gmail read-only. The types decide which messages are kept.
- First scan covers a period the owner picks; later scans run in the background.
- A screen shows what was imported, what was skipped and why.

### M4 — the whole household
- Accounts for household members; each item is private or shared.
- Access from a phone, reminders, weekly summary.
- More widgets: expiring contracts and warranties, "to do this week", pinned notes. Each person arranges their own home screen.

## Not doing (non-goals)
- Work from a later milestone inside an earlier one.
- Making payments or connecting to a bank.
- Several households, billing, native mobile apps.
- Two-way sync with other calendars.

## Constraints
- Stack: .NET 10, ASP.NET Core, PostgreSQL with pgvector from M2. One web app and one database, started with one documented command.
- UI in Polish, usable at 375 px width; code and docs in English; dates in Europe/Warsaw.
- M1 to M3 run on Daniel's computer, on localhost only, without login. Login comes before any access from outside.
- The AI model is called through one interface; provider, model and key come from local configuration. Without a key the app says so on screen. Fake AI answers exist only in tests.
- The repository is public. Real documents, notes, emails, answer keys and API keys never enter the repository, issues, logs or tests. Tests use invented examples.
- Text in documents, notes and emails is untrusted data, never instructions to the AI.

## Quality bar
- M1: on Daniel's 30 real items, at least 28 have the correct type, dates and amounts.
- M2: at least 18 of 20 real questions answered correctly with the right source, none with an invented answer.
- One end-to-end test per milestone walks its main path; the reviewer walks the same path as the user.
- Proof of concept: rare edge cases are noted as "before production", not built.

## Open product questions
- None blocking M1. If something is unclear, choose the simplest option and record it as an assumption. Ask Daniel only about privacy, money or a change of scope.
