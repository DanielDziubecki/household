# Set up Household on Railway EU

**A build without private items shows all saved data to every allowed account.**
Keep only the configured household owner on the allowlist while such a build can serve.
On the privacy-capable build, each account sees only its own items, and the configured owner also sees the items saved before cutover.
Use only invented household data for setup and verification; the existing documents move separately in #64, only after the access and privacy checks below pass.
Before that move, also rehearse a restore with [the restore checklist](RAILWAY_RESTORE.md).

## Set up the project and sign-in

1. Install Railway CLI 5.71.0 or newer, Node 22 or newer, npm and Git, then run `railway login` on your own computer.
   Work in a checkout with the deployed change on `origin/main`, and give Railway's GitHub app access to `DanielDziubecki/household`.
2. For the first setup in the intended Railway workspace, run `scripts/railway-bootstrap.sh --create` in a terminal.
   If the dedicated `household` project already exists, use `railway link` to link it to this checkout and run `scripts/railway-bootstrap.sh` without `--create`.
   Keep only the `production` environment, with `app` and `postgres` in EU West (Amsterdam).
   The script provisions a private PostgreSQL 17 volume and an app shell, and prints the generated HTTPS address and exact Google callback before prompting for any secrets.
   `postgres` is a plain image service, not Railway's own PostgreSQL template: the template starts version 18 in the workspace's default region with a public proxy.
3. While the script waits, open [Google Auth Platform](https://console.cloud.google.com/auth/clients) and create an OAuth client of type **Web application** for the Railway app.
   Under **Authorized redirect URIs**, copy the exact printed `https://<generated-domain>/signin-google` URI, without a trailing slash.
   Configure the consent screen for your Google accounts and keep the client ID and secret on your own computer until you enter them at the hidden prompts.
   No local Household `.env` or local Google callback is needed for Railway.
4. Enter the following at the script's hidden prompts; it stores them only as Railway variables on `app` in `production` and skips values it already has.
   To replace a value later, use that service's **Variables** tab, not a file, an issue, a terminal argument or a factory credential.

   | Railway app variable | Value |
   | --- | --- |
   | `Authentication__Google__ClientId` | ID of the Web application client for the exact Railway callback. |
   | `Authentication__Google__ClientSecret` | Secret of the same client. |
   | `Authentication__AllowedEmails` | Start with the household owner's address only. |
   | `Authentication__LegacyOwnerEmail` | The same owner's Google email address, which must stay on the allowlist. |
   | `OpenRouter__ApiKey` | Your app-only OpenRouter key, never the factory key. |

   The infrastructure sets `ConnectionStrings__Household` from private `postgres` references, `PORT=8080`, `ASPNETCORE_URLS`, `AllowedHosts`, `Database__MigrateOnStartup=false` and `Hosting__BehindHttpsProxy=true`.
   `AllowedHosts` includes the generated app domain and `healthcheck.railway.app`; do not use a wildcard.
   The plain image service has no public TCP proxy; as a safeguard, the script still checks and removes any it finds before it deploys the app.
   Do not add a public domain or TCP proxy to `postgres`, and do not copy any of its credential values into the app variables.
5. Once all five values are in Railway, read the plan the script shows (Railway redacts variable values in it) and confirm the deployment at the final prompt.
   Once `app` is connected to GitHub, turn off its automatic GitHub deploys in Railway so only intentional deploys and the factory's post-merge deploy run.
   Create a Railway project token scoped to `production` and enter it in the factory's secret store, not in this checkout.
   Configure the factory's `products/household/deploy.yml` to deploy only `app` from the merged commit, and to run the argument list `["scripts/smoke.sh"]` with `E2E_BASE_URL` set to the HTTPS app address.
   This smoke check makes two anonymous GETs, expecting `200` at `/health` and a redirect to `/sign-in` from `/`; it never signs in or reads source data.

## Cut over an existing deployment to private items

1. Before merging the privacy change, Daniel must enter `Authentication__LegacyOwnerEmail` on `app` in Railway and set `Authentication__AllowedEmails` to that owner alone.
   Verify the owner-only allowlist is effective on every pre-privacy build serving traffic, including refusal of access from any previously allowed second session; setting a variable for a future build is not enough.
   The legacy owner setting is a stable binding for existing records, not a way to transfer ownership.
2. After merge, the factory deploys the new commit automatically.
   Railway runs `--migrate` before starting the new app, then checks `/health` before switching traffic.
   A missing, invalid or unlisted legacy owner fails pre-deploy before any schema change, leaving the old, owner-only build serving.
   Check the deploy record for migration, health and traffic switch in that order; do not remove a live setting to simulate failure.
3. Enable the second approved address only after that migration succeeds and only the privacy-capable build serves.
   Add the address to `Authentication__AllowedEmails` without replacing the owner, and check both accounts in separate browser sessions using only invented notes and files.
   Each session should see and open its own records, get no matches for the other account's invented search marker, and get the same response for the other account's item or original link as for a missing one.

## Verify the first deployment, with invented data only

- Run bootstrap again in the linked checkout and check that it reused the same project, environment, database, app and HTTPS address and printed no variable values.
- In Railway confirm both services and the database volume are in EU West, and `postgres` has neither a public domain nor a TCP proxy.
- Open the app on a phone over HTTPS, and sign in as an approved account.
- In the browser's network view, check the Google redirect URI is HTTPS, and the session, correlation, antiforgery and payment confirmation cookies carry `Secure`.
- Check that `X-Robots-Tag: noindex, nofollow` appears on pages, redirects and static files, and on an invented source link.
- Redeploy and reopen Home in the same browser without signing in again.

### Check that a failed migration leaves the old app serving

The new image runs `dotnet Household.Web.dll --migrate` before it starts serving, and Railway waits for the new version's `/health` to pass before sending it traffic.
A migration must remain compatible with the currently serving version, such as adding a table or a nullable or defaulted column; do not remove or rename schema that the old app still uses.
Do not undo a successful schema change as part of rolling back the app.

1. Observe a successful deployment with a compatible change and confirm the order: pre-deploy migration, successful health check, then traffic on the new version.
2. With the old app running and only invented data present, temporarily replace only the password reference in the app's `ConnectionStrings__Household` with a wrong password and deploy the app.
   Do not change the PostgreSQL service or its password.
   A wrong database name does not prove failure: the migrator may create that database.
3. Check Railway marks the new deployment failed at pre-deploy and the old app still answers `/health` and opens Home in an already signed-in browser.
   The migration diagnostic should be a fixed failure message without a connection string or exception details.
4. Restore the app's password reference `${{postgres.POSTGRES_PASSWORD}}` and deploy again; check that migration, health and traffic switch succeed.

A failed factory smoke check does not automatically roll back the app in this single environment.
If the new version is serving but unusable, use **Rollback** only to a known-good privacy-capable build, or fix forward, and recheck health and signed-in access.
Before the second account has ever been enabled, a rollback to a pre-privacy build is allowed only after verifying that the rollback target itself enforces owner-only access before it receives traffic.
If you cannot verify that on the target before switching traffic, do not roll back to it.
Once the second account has been enabled, no pre-privacy build may serve the live database again, even if the second account is removed from the allowlist.
Leave the schema in place.

### Mandatory gate before real import

1. While signed in as an approved account, create an invented note and a dummy document and copy a direct `/sources/{id}` link to the dummy document.
2. Ask someone outside the Household allowlist, using a fresh browser session, to try Google sign-in and then open that direct link.
   Google must let them through to Household: if Google OAuth consent is in **Testing** mode, add that person as a Google test user, not as a Household allowed account.
   A rejection at Google's consent screen tests Google, not Household.
   Check Household says **Brak dostępu**, the source link returns to sign-in, and neither attempt shows any household data.
3. With the same invented content, exercise search with a made-up marker and a failed Google callback.
   Inspect Railway's app, deploy and edge HTTP logs (including any request route or query fields) for the note, search, names, email addresses, callback code, state and errors, and for secrets, exception details or stack traces.
   Do not copy raw log entries or callback URLs anywhere.
   If the platform records sensitive request details, disable or resolve that logging and repeat the check before importing anything real.

Do not import real household data until the outsider and log checks are both clean.
