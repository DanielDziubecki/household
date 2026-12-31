# Household

Household is a private, Polish-language calendar for documents and notes.
It opens only for the Google accounts you list, whether you run it locally or [set it up on Railway EU](docs/SIGN_IN_AND_RAILWAY.md).

## Start locally

Sign-in needs a Google OAuth client of your own, set up once:

1. In the [Google Cloud console](https://console.cloud.google.com/auth/clients), create an OAuth client of type **Web application**.
   While its consent screen is in testing, add each account you want to use as a test user.
2. Add this exact authorized redirect URI: `http://127.0.0.1:8080/signin-google`.
3. Create a `.env` file next to `compose.yaml` with the client's ID and secret, and the accounts to let in, separated by commas:

```dotenv
HOUSEHOLD_GOOGLE_CLIENT_ID=
HOUSEHOLD_GOOGLE_CLIENT_SECRET=
HOUSEHOLD_AUTH_ALLOWED_EMAILS=first@example.com
HOUSEHOLD_AUTH_LEGACY_OWNER_EMAIL=first@example.com
```

`.env` is ignored by Git and excluded from the Docker build.
Do not share it or paste expanded Compose configuration into an issue.

Then, from the checkout, with Docker running and Docker Compose installed:

```sh
docker compose up --build
```

Open <http://127.0.0.1:8080> (not `localhost`: Google returns to the registered address) and choose **Zaloguj się przez Google**.
If a sign-in setting is missing or empty, or the legacy owner is not a single address on the allowlist, the app does not start; `docker compose logs app` names the setting.
The legacy owner gets access to existing records and can add types to the household catalog; do not change this binding to transfer ownership.
Household asks Google only for basic identity, e-mail and profile, never for Gmail.
A session lasts 30 days, is extended by use and survives a restart or update of the app; **Wyloguj się** on Home ends it.
To add or remove an account other than the legacy owner, edit `HOUSEHOLD_AUTH_ALLOWED_EMAILS` and run the start command again: a removed account is signed out on its next request.
For an existing deployment, follow the [two-account cutover and rollback rules](docs/SIGN_IN_AND_RAILWAY.md#cut-over-an-existing-deployment-to-private-items) before allowing anyone else in.

Compose starts the .NET 10 app and PostgreSQL, and the app initializes the database on startup.
The web port is bound to IPv4 loopback; PostgreSQL has no published host port.
No OpenRouter key is required to open Home.
Do not expose this stack to a network: it uses plain HTTP.

## Configure OpenRouter on this computer

In the same `.env` file, set `HOUSEHOLD_OPENROUTER_API_KEY` to your own **app-only** OpenRouter key.
Leave it empty for keyless use; never use the factory key.
Compose passes this value only to the app container, at runtime.

The local provider and model can also be set in `.env`, for example:

```dotenv
HOUSEHOLD_OPENROUTER_PROVIDER=google-vertex
HOUSEHOLD_OPENROUTER_MODEL=anthropic/claude-haiku-5.5
```

These are the defaults.
Use an OpenRouter provider slug and a model that supports the uploaded file and structured outputs.
Run the start command again after changing settings so Compose recreates the app with the new configuration.

## Verify with invented documents

1. First open Home with no key.
   Use `docker compose ps` to check that the web port is bound to `127.0.0.1` and that the database has no host binding.
   Submit an invented readable file: Home should say **Nie udało się odczytać danych**, offer links to the original file and the saved item, and not add an event.
   `docker compose logs app` should show one warning with `MissingKey`.
2. Configure your app key locally.
   Make an invented PDF with two distinct events and two payments (for example a fictional insurance policy with an inspection, a coverage start date and two instalments).
   Submit it with **Dodaj do kalendarza**.
   Open **Zobacz odczytane dane** and check the type, facts and both payments.
   Both confirmed events should appear on Home, and **Pokaż źródło** should open the same original PDF from each.
   Try an invented photo, screenshot or note separately in the same box.
   A date without a time stays date-only.
   Use invented data, not a household document, for this check.
3. Record the current Warsaw intake day and the expected next Friday before uploading `tests/Household.Tests/Fixtures/dentist.png`.
   Check **Zdrowie** and Friday at **17:00** Warsaw time, then submit the same text as a note and check that it gives the same type, day and time.
   Also try a keepsake photo without a document or other subject matter, and a photo about a matter outside the catalog (for example a fictional dog training schedule).
   Check **Zdjęcia i pamiątki** and **Bez typu**, respectively.
   For the second, Home should show **Wybierz typ** with a suggested type: accept it, submit a similar item, and check that it gets the approved type.
   The automated test freezes the Warsaw date at 14 January 2026 and stubs the provider; this walk checks the configured provider's interpretation.
4. From Home, open **Zapisane**.
   Search for a word in a title or note, choose a stored type or **Bez typu**, and check that both filters apply.
   Open a row and follow **Pokaż źródło**.
   Return and choose **Wyczyść**: the full list should include the unread file from the first step, marked **Nie udało się odczytać danych**.
5. Note the links and stop the stack with `docker compose down` (without `-v`).
   Run the start command again.
   The events, item details and source links should still work.
   Switch themes at 375 px and reload; the preference is stored in this browser, not the database.

Submit either one file or one nonblank note.
PDFs (including scanned and multipage PDFs), PNG, JPG and WebP are checked by content.
Uploads are limited to 10 MiB and images to 20 megapixels to bound local processing.
A PDF is accepted when it opens without a password and at least one page loads; it does not need extractable text.
Print or copy restrictions and small structural faults do not block it, and the original bytes are saved and sent unchanged.
A PDF that needs an opening password or has no readable page is neither saved nor sent.
A readable file or note stays in local PostgreSQL even if extraction fails.
Uncertain facts show their reasons on the item, and unresolved event dates stay out of the calendar.
The migration keeps existing originals and calendar events; downgrading the schema is refused once it contains extracted item facts, saved type suggestions or approved types that the old schema cannot store.

### Check an owner-restricted PDF after a merge

This manual check does not block a merge.
The automated tests use a stubbed transport, so they do not show whether a real model and provider can read a restricted PDF.

1. On your own computer, configure your **app-only** OpenRouter key as described above.
   Never use the factory key.
2. Submit `tests/Household.Tests/Fixtures/owner-restricted.pdf`.
   It is an invented school meeting on 14 February 2030 at 17:00 that opens without a password but restricts printing and copying.
3. Record the model, the provider and the outcome (the event that was added, or the status name in the warning that `docker compose logs app` shows) as a comment on [issue #21](https://github.com/DanielDziubecki/household/issues/21).
   Do not include credentials or raw responses.
4. If the route is unavailable, so the warning names `NoEligibleRoute`, record the check as inconclusive.

### Privacy and cost

Each extraction sends the original file or note to OpenRouter as source data using the configured app key and only the configured provider.
`provider.zdr: true` restricts routing to zero-data-retention endpoints; `provider.require_parameters: true` restricts routing to endpoints that support required parameters, including the requested JSON schema.
The flags serve different purposes and both are required.
PDFs are passed as files with the explicit `native` engine; neither OCR nor text extraction is used as a fallback.
If no eligible route can handle a request, Household says the file or note was not read and logs `NoEligibleRoute` instead of trying a weaker route.

Ask on Home first sends only the question and today's date, and the model says whether it asks for a count, dates, a total or what is due.
Household calculates those answers itself from the saved events and payments you can see; neither the rows nor the result go to the model.
For any other question, and when no saved event or payment has the title you asked about, Ask on Home sends the question and a bounded set of excerpts from visible notes, saved pages and their current saved fields, using the same app key and only the configured zero-data-retention route, without fallbacks or tools.
The model then writes the answer and quotes its sources; Household shows it only when every quote and number stands in a source you can still see, and the model does not calculate values.
All calls for one question count as one question, and their reported costs are added together.
The household shares a fixed limit of 100 paid question attempts and 50 paid file transcription attempts per Warsaw day.
A paid attempt uses a slot before it is sent, and reported cost is recorded afterward without reserving money.
The usage ledger does not store questions, answers, excerpts, accounts, or source identifiers.

The names and descriptions of all types, including those you approved, go with every extraction on the same zero-data-retention route.
Suggestions you have not approved are never sent.

Reported snapshot (2026-12-27) for `anthropic/claude-haiku-5.5`: **US$0.10 input** and **US$0.50 output** per million tokens.
Of the two reported zero-retention endpoints, Google Vertex listed structured outputs and Amazon Bedrock did not.
This is a dated observation, not current pricing or a guarantee of route availability, PDF support, or cost.
Check OpenRouter's current terms and routes before using real data.

## Keyless tests and browser review

With the .NET 10 SDK and Docker, `make check` runs the PostgreSQL-backed intake and storage tests.
The Railway backup integration tests also need `python3` on the test host.
The checks do not need a real key or a Google account.

For browser review, run the test project (not the shipped app).
It signs you in with an invented identity and uses a disposable database, without contacting Google; the shipped app has no such mode.

```sh
dotnet run --project tests/Household.Tests -- --browser-review
```

Open the printed loopback URL and set the viewport to 375 px.
In `tests/Household.Tests/Fixtures/`, submit `event-document.pdf`, `event-photo.jpg`, `event-screenshot.png` and `event-screenshot.jpg` separately with **Dodaj do kalendarza**.
Each adds two invented events, the first dated tomorrow in Warsaw.
Open **Zobacz odczytane dane** and check the type, two events and two payments.
Return to Home and open **Pokaż źródło** from an event in the list below the month grid; it should open the submitted file.
Submit a multiline note containing `<b>skierowanie</b>` and check that its source displays those characters and preserves the line breaks.
Use both month arrows and check that the month changes while the event list stays the same.
Select a day with a dot and check that the list starts on that day, then use **Dziś** to start it from today again.
Check **Jasny** and **Ciemny** with the keyboard and reload.

Under **Do zapłaty**, one submitted file gives two rows in due-date order, each with its own date and amount.
The overdue row reads **po terminie**, and both **Pokaż źródło** links open that file.
In both themes, tab through each link and **Oznacz jako zapłacone** button.
Mark the overdue row paid: only that row should disappear, and the card should show its title and due date with a **Cofnij** button.
Use **Cofnij** to restore the row to its original position.
Mark it paid again and reload instead: the confirmation should disappear and the row should stay paid.
These actions only change the status in Household; no money moves.

To undo that paid mark later, follow **Szczegóły** from the file's calendar event back to the same item.
At 375 px in **Jasny** and **Ciemny**, check that **Zapłacono**, **Nie zapłacono** and **Cofnij** fit in the payments card without horizontal scrolling.
Tab to **Cofnij** on the paid row and press Enter.
Only that row should change to **Nie zapłacono** and take focus without scrolling.
Without JavaScript, the form instead reopens the item at the updated row.
Return to Home and check that the payment reappears.

To check permanent deletion at 375 px in **Jasny** and **Ciemny**, use a fresh invented file or note for each run.
Tab to **Usuń** on its detail page and press Enter.
Check the original-file or note warning, then tab to **Anuluj** and press Enter to return to the same item.
Open the confirmation again and activate **Usuń na zawsze** with the keyboard.
Check that the item is gone from **Zapisane** and the old detail address shows **Nie znaleziono tej pozycji**, with no horizontal scrolling at any step.

For the type decision, restart with `untyped` after `--browser-review`: submit a file, accept the suggestion, then submit again to see the duplicate reason, correct the name, or pick an existing type.
With `untyped-second` the invented account is not the household owner: it can only pick a type from the list.

Try a blank note, a note plus a file, and `protected.pdf` or `unsupported.heic`.
Check that the corresponding Polish notice appears, with no new event.
To see a failed reading, restart with `missing-key`, `no-route` or `invalid` after `--browser-review` and submit a file or note.
All three show **Nie udało się odczytać danych**; the review console prints a warning with the status name (`MissingKey`, `NoEligibleRoute` or `InvalidOutput`).
For uncertain facts, restart with `uncertain` and follow **Zobacz odczytane dane** to see the reasons.
Check there is no horizontal scrolling.
Stop with Ctrl+C; the test host disposes its PostgreSQL container.
None of these scenarios makes an OpenRouter call.

To automate the 375 px walk, first build the test project and install its matching Playwright Chromium with `pwsh tests/Household.Tests/bin/Debug/net10.0/playwright.ps1 install chromium`.
Then run `dotnet run --project tests/Household.Tests -- --browser-check`.
This optional browser check uses the same keyless Kestrel host and fixtures, with a fixed Warsaw date to exercise the December–January transition.
