# Sign-in and access

## Role
Only Google accounts on the configured allowlist can open Household; every endpoint requires a session unless it allows anonymous access itself.
Sessions last 30 days, are extended by use and survive an app restart, but end on the first request after the account leaves the allowlist.

## How to get there
- `src/Household.Web/Auth/HouseholdAuth.cs`: cookie and Google options, the required settings, the allowlist checks at sign-in and on each request, and `/sign-out`.
- `src/Household.Web/Pages/SignIn.cshtml(.cs)`: the public sign-in and refusal page.
  The sign-out form is in the shared header's **Konto** menu in `_HeaderActions.cshtml`, above the Gmail proof when that is configured.
- `src/Household.Web/Program.cs`: the endpoints that allow anonymous access.
- `src/Household.Web/Mail/GmailProof.cs`: the optional Gmail consent, a separate Google client that never signs anyone in.
  `MailboxConnections.cs` beside it stores mailbox credentials per owner, encrypted with their own key instead of the session key ring.
- `HouseholdDbContext.DataProtectionKeys`: the key ring that keeps cookies readable after a restart.
- `tests/Household.Tests/IntakeHost.cs`: the invented identity for tests and browser review; `realSignIn: true` keeps the app's own sign-in.

## How to verify
- `AuthTests` in `tests/Household.Tests/`: the real pipeline with a fake Google backchannel, and the shipped app as a separate process.
- `--browser-check` (see `README.md`): the sign-in, refusal and sign-out screens at both widths.

## Keep in mind
- Read settings from `IConfiguration` in services or after `Build()`; `IntakeHost` settings are not there earlier.
- The local app runs on plain HTTP, so its cookies must not require HTTPS.
