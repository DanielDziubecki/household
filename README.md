# Household

Household is a private, Polish-language calendar for documents on your computer. It runs locally without an account.

## Start locally

From the checkout, with Docker running and Docker Compose installed:

```sh
docker compose up --build
```

Open <http://127.0.0.1:8080>. Compose starts the .NET 10 app and PostgreSQL, and the app initializes the database on startup. The web port is bound to IPv4 loopback; PostgreSQL has no published host port. No key is required to open Home. Do not expose this stack to a network: it has no login.

## Configure OpenRouter on this computer

Create a `.env` file next to `compose.yaml`. Set `HOUSEHOLD_OPENROUTER_API_KEY` there to your own **app-only** OpenRouter key. Leave it empty for keyless use; never use the factory key. Compose passes this value only to the app container, at runtime. `.env` is ignored by Git and excluded from the Docker build. Do not share the file or paste expanded Compose configuration into an issue.

The local provider and model can also be set in `.env`, for example:

```dotenv
HOUSEHOLD_OPENROUTER_PROVIDER=google-vertex
HOUSEHOLD_OPENROUTER_MODEL=anthropic/claude-haiku-5.5
```

These are the defaults. Use an OpenRouter provider slug and a model that supports the uploaded file and structured outputs. Run the start command again after changing settings so Compose recreates the app with the new configuration.

## Verify with invented documents

1. First open Home with no key. Use `docker compose ps` to check that the web port is bound to `127.0.0.1` and that the database has no host binding. Submit an invented readable file: Home should say **Brakuje klucza OpenRouter**, offer its original-file link, and not add an event.
2. Configure your app key locally. Make an invented PDF with one clear future date and time (for example a fictional school meeting), and an invented PNG, JPG or WebP with a different dated event (for example a fictional appliance inspection). Submit each with **Dodaj do kalendarza**. Verify there is one event per file, the dates and any times are correct in Warsaw, and each **Pokaż źródło** link opens the original. A date without a time stays date-only. Use invented data, not a household document, for this check.
3. Note the links and stop the stack with `docker compose down` (without `-v`). Run the start command again. Both events and the same original-file links should still work. Switch themes at 375 px and reload; the preference is stored in this browser, not the database.

PDFs (including scanned and multipage PDFs), PNG, JPG and WebP are checked by content. Uploads are limited to 10 MiB and images to 20 megapixels to bound local processing. A damaged or password-protected PDF is not sent. A readable file stays in local PostgreSQL even if extraction fails, but an uncertain or invalid result never creates an event.

### Privacy and cost

Each extraction sends the file to OpenRouter using the configured app key and only the configured provider. `provider.zdr: true` restricts routing to zero-data-retention endpoints; `provider.require_parameters: true` restricts routing to endpoints that support required parameters, including the requested JSON schema. The flags serve different purposes and both are required. PDFs are passed as files with the explicit `native` engine; neither OCR nor text extraction is used as a fallback. If no eligible route can handle a request, Household shows a reason instead of trying a weaker route.

Reported snapshot (2026-12-27) for `anthropic/claude-haiku-5.5`: **US$0.10 input** and **US$0.50 output** per million tokens. Of the two reported zero-retention endpoints, Google Vertex listed structured outputs and Amazon Bedrock did not. This is a dated observation, not current pricing or a guarantee of route availability, PDF support, or cost. Check OpenRouter's current terms and routes before using real data.

## Keyless tests and browser review

With the .NET 10 SDK and Docker, `make check` runs the PostgreSQL-backed intake and storage tests. It does not need a real key.

For browser review, run the test project (not the shipped app):

```sh
dotnet run --project tests/Household.Tests -- --browser-review
```

Open the printed loopback URL and set the viewport to 375 px. Upload `tests/Household.Tests/Fixtures/image.png` with **Dodaj do kalendarza**. The invented event is dated tomorrow in Warsaw. Open **Pokaż źródło** from **Najbliższe 7 dni** and again from the event's month; both should open the same PNG. Use both month arrows and check that the seven-day range and event stay unchanged and that there is no horizontal scrolling. Check **Jasny** and **Ciemny** with the keyboard and reload. The same host can show the unreadable-file notice with `protected.pdf` or `unsupported.heic` in that directory. For the other notices, stop the host and repeat the command with `missing-key`, `no-route`, `invalid`, or `uncertain` after `--browser-review`, then upload the PNG again. Check the distinct Polish reason, no horizontal scrolling, no upstream payload, and no new event. Stop with Ctrl+C; the test host disposes its PostgreSQL container. None of these scenarios makes an OpenRouter call.

To automate the 375 px walk, first build the test project and install its matching Playwright Chromium with `pwsh tests/Household.Tests/bin/Debug/net10.0/playwright.ps1 install chromium`. Then run `dotnet run --project tests/Household.Tests -- --browser-check`. This optional browser check uses the same keyless Kestrel host and fixtures, with a fixed Warsaw date to exercise the December–January transition.
