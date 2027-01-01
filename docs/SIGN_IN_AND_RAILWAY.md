# Set up Household on Railway EU

**A build without private items shows all saved data to every allowed account.**
Keep only the configured household owner on the allowlist while such a build can serve.
On the privacy-capable build, each account sees only its own items and those the other account shares, and the configured owner also sees the items saved before cutover.
Use only invented household data for setup and verification; the existing documents move separately in #64, only after the access and privacy checks below pass.
Before that move, wait for the [isolated restore rehearsal and replacement import gate](RAILWAY_RESTORE.md).

## Set up the project and sign-in

1. Install Railway CLI 5.71.0 or newer, Node 22 or newer, npm and Git, then run `railway login` on your own computer.
   Work in a checkout with the deployed change on `origin/main`, and give Railway's GitHub app access to `DanielDziubecki/household`.
2. For the first setup in the intended Railway workspace, run `scripts/railway-bootstrap.sh --create` in a terminal.
   If the dedicated `household` project already exists, use `railway link` to link it to this checkout and run `scripts/railway-bootstrap.sh` without `--create`, subject to the hold below.
   **Linked setup hold:** Do not run linked bootstrap (including `--gmail-proof`) or apply Railway project configuration from a checkout containing `.railway/postgres/Dockerfile` against the existing hosted deployment until Daniel has separately approved and completed the [database cutover](#cut-over-the-existing-postgresql-17-service-to-pgvector).
   Bootstrap applies the project configuration before it redeploys `app`, so even a routine rerun would switch the database source.
   If `--create` cannot select your workspace, create the dedicated project in the Railway dashboard and link it before rerunning.
   Keep only the `production` environment, with `app`, `postgres` and `postgres-backup` in EU West (Amsterdam).
   The script provisions a private PostgreSQL 17 volume and an app shell, and prints the generated HTTPS address and exact Google callback before prompting for any secrets.
   `postgres` uses our PostgreSQL 17 Alpine Dockerfile, not Railway's own PostgreSQL template: the template starts version 18 in the workspace's default region with a public proxy.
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

   Bootstrap also generates a matching Web Push key pair (`Push__PublicKey` and `Push__PrivateKey`) if neither is set and stores it on `app` without displaying it.
   Run bootstrap again in the linked project to add these keys to an existing deployment only after the linked setup hold is lifted.
   If only one key is set, bootstrap stops before deployment; remove the remaining key in Railway and rerun bootstrap to generate a matching pair.
   Keep an existing pair: replacing it requires browsers to subscribe again.
   The infrastructure sets the Web Push contact (`Push__Subject`) to the app's public HTTPS address.
   The infrastructure sets `ConnectionStrings__Household` from private `postgres` references, `PORT=8080`, `ASPNETCORE_URLS`, `AllowedHosts`, `Database__MigrateOnStartup=false` and `Hosting__BehindHttpsProxy=true`.
   `AllowedHosts` includes the generated app domain and `healthcheck.railway.app`; do not use a wildcard.
   The private database service has no public TCP proxy; as a safeguard, the script still checks and removes any it finds before it deploys the app.
   Do not add a public domain or TCP proxy to `postgres`, and do not copy any of its credential values into the app variables.
5. Once the sign-in settings, OpenRouter key and Web Push pair are in Railway, review the script's fixed setup summary and confirm the deployment at the final prompt.
   Bootstrap hides raw plan and apply diagnostics because they can contain sensitive values, and it does not authorize destructive applies.
   Once `app` is connected to GitHub, turn off its automatic GitHub deploys in Railway so only intentional deploys and the factory's post-merge deploy run.
   Create a Railway project token scoped to `production` and enter it in the factory's secret store, not in this checkout.
   Configure the factory's `products/household/deploy.yml` to deploy only `app` from the merged commit, and to run the argument list `["scripts/smoke.sh"]` with `E2E_BASE_URL` set to the HTTPS app address.
   This smoke check makes two anonymous GETs, expecting `200` at `/health` and a redirect to `/sign-in` from `/`; it never signs in or reads source data.

## Set up the daily private backup

1. In `household` → `production`, confirm that bootstrap provisioned one `postgres-backup` service and one private `household-backups` bucket in Amsterdam.
   If the CLI did not provision the bucket, reuse the existing one or create a private bucket with that name in this environment from the dashboard, then rerun linked setup if needed once the hold is lifted.
   Do not add a public domain or TCP proxy to `postgres-backup` or `postgres`, make bucket objects public, or set a bucket expiry rule; the worker prunes only after publishing a verified copy.
2. In the worker's **Variables** tab, add these as references to the bucket's generated variables using Railway's reference picker, then apply the settings.
   Do not reveal or copy the generated values, put them in a local setup file, or pass them in a command argument.

   | Worker variable | Reference to the bucket's |
   | --- | --- |
   | `BACKUP_BUCKET` | Bucket name |
   | `AWS_ENDPOINT_URL_S3` | HTTPS S3 endpoint |
   | `AWS_DEFAULT_REGION` | S3 signing region |
   | `AWS_ACCESS_KEY_ID` | Access key ID |
   | `AWS_SECRET_ACCESS_KEY` | Secret access key |

   The worker calls the bucket on its own host name, so the bucket's **Credentials** tab must show the virtual-hosted URL style, which new buckets have.
   The `PGHOST`, `PGDATABASE`, `PGUSER` and `PGPASSWORD` references already point to the private `postgres` service; PostgreSQL is reached on port `5432`.
3. Confirm **Cron Schedule** is `0 2 * * *` (02:00 UTC every day) and restart policy is **Never** on `postgres-backup`.
   If the cron setting was not applied, set the same schedule in the service's **Settings** tab.
   It runs once and exits without serving traffic; do not configure a health check or mount the PostgreSQL volume on the worker.

### Backup objects and outcomes

- A run uploads `postgres-backup/runs/<UTC-run-id>/household.dump` (PostgreSQL 17 custom format) and `counts.json` from one read-only database snapshot.
  The manifest has `run_id`, `archive_key` and `tables`, with `schema`, `table` and integer `rows` for each stored user table, including empty tables.
- `postgres-backup/last-success.json` contains `status: succeeded`, UTC `at`, `archive_key` and `manifest_key`, and changes only after both objects match their downloads and the full downloaded archive payload is readable.
  After publication the worker removes only its archive and manifest keys strictly older than 14 days; a retention error is logged separately and does not invalidate the verified copy.
- `postgres-backup/last-failure.json` contains only `status: failed`, UTC `at` and a fixed `reason`: `configuration`, `snapshot`, `dump`, `counts`, `upload`, `verification` or `publish`.
  A failed run preserves the previous verified success and does not prune.
  Use the newer timestamp to identify the latest recorded outcome, without treating an older success as proof of today's run.
  For the 02:00 UTC scheduled window, a fresh failure is a recorded failure; after 02:30 UTC without a fresh outcome, Home calls the run overdue, not failed, until its outcome arrives.

### Verify a scheduled run after deployment

1. Use only invented data; save a dummy file and a verbatim note before 02:00 UTC.
   While the app is idle, navigate to Home in a signed-in browser, and read the document's Navigation Timing `loadEventEnd - startTime` in milliseconds after Load completes.
2. During an actual Railway cron run (not a manual deploy), repeat the navigation once with the same signed-in browser, URL, network and cache settings.
   Check the document at `/` returns HTTP 200 without a sign-in redirect, the calendar renders, and the Load time is no more than 500 ms above idle.
   Check the payment list separately at `/payments`; do not include it in the timing comparison.
   Confirm Railway did not stop or restart `app`, and record only the two durations and pass/fail.
3. Confirm the run exits and `last-success.json` has a fresh timestamp and points to both objects for that run.
   Privately check the matching manifest and its counts against the invented, unchanged inputs; do not publish artifacts or their contents.
   Request the existing status object with no authorization headers or signed URL and confirm access is denied (HTTP 401 or 403).
   Review bootstrap and worker output for data or credential leaks without copying raw logs; the factory smoke check remains anonymous.

### Show the copy's status on the owner's Home

When enabled, the app reads only the two status objects above and shows warnings below the calendar only to the configured owner.
The first check starts in the background at app startup and does not delay readiness.
Do this once the worker has its bucket variables.

1. In `household` → `production` → `app` → **Variables**, add the values below, using the reference picker for the bucket's variables, without revealing or copying them.

   | App variable | Value |
   | --- | --- |
   | `BackupStatus__Enabled` | `true` |
   | `BackupStatus__DailyStartUtc` | `02:00`, the worker's **Cron Schedule** time in UTC as `HH:mm`; change both together. |
   | `BackupStatus__Endpoint` | Reference to the bucket's HTTPS S3 endpoint |
   | `BackupStatus__Bucket` | Reference to the bucket name |
   | `BackupStatus__AccessKeyId` | Reference to the access key ID |
   | `BackupStatus__SecretAccessKey` | Reference to the secret access key |

2. Apply the staged variables and deploy `app`; an app-only redeploy and a later bootstrap keep them.
   Confirm the active deployment lists all six names, without displaying their values.
3. With invented data, verify the scheduled success on the worker as above, redeploy only the app, and open **Kalendarz** as the owner at 375 px.
   Home waits about one second for backup status and shows no backup notice if the check is still running.
   Allow up to about ten seconds for the initial check to finish, then reload and check that no backup warning appears below the calendar.
   **Nie udało się sprawdzić kopii zapasowej** means a setting is missing or invalid, or the app could not read usable status records, including when the storage read reaches its ten-second deadline.
   Completed checks, including failed reads, are cached for 60 seconds; after that, the next full Home load by the owner starts a fresh check.
4. Sign in as the second account and check that Home says nothing about copies.
5. Check **Ostatnia kopia zapasowa się nie udała** only in an isolated setup with invented data and a failure that the worker recorded there; do not break or reschedule the live worker.
6. After the next planned bootstrap, check that the six variables are still there and repeat the Home check in step 3.

## Cut over the existing PostgreSQL 17 service to pgvector

1. Before merging [#158](https://github.com/DanielDziubecki/household/issues/158), confirm the effective factory deploy targets only `app` from the merged commit, does not apply Railway project configuration, and does not rebuild or restart `postgres`.
   Daniel must explicitly approve the merge; that is not approval for the database restart.
2. Before asking Daniel to approve the separate cutover, verify a fresh `last-success.json` and matching archive and manifest from an actual 02:00 UTC scheduled run, confirm a recorded isolated restore `pass` on [#123](https://github.com/DanielDziubecki/household/issues/123), and identify the known-good currently deployed image by digest for rollback.
   Stop if any prerequisite is missing or any vector migration has run.
   Privately capture pre-switch references for existing rows and original file bytes, choosing records that will not change during the check.
3. After Daniel's separate yes, stage only the new source and build settings on the existing `production` → `postgres` service: `main`, root `/.railway/postgres`, Dockerfile `Dockerfile` and watch pattern `/.railway/postgres/**`.
   Verify the effective watch pattern is scoped to the database directory before deploying, so unrelated pushes to `main` do not rebuild or restart `postgres`.
   Verify that the Dockerfile's pinned PG17 Alpine runtime and pgvector donor can build for the hosted architecture.
   Confirm the staged change preserves the private service, region, credentials, database name, attached `postgres-data` volume at `/var/lib/postgresql/data`, and `PGDATA=/var/lib/postgresql/data/pgdata`.
   Apply only this service change and expect a PostgreSQL restart on the same volume; do not dump and reload, reapply the whole project, or change the 02:00 UTC backup schedule or the worker's PostgreSQL 17 client.
4. Check PostgreSQL 17 opens the existing database and compare the selected rows and original bytes against the private references.
   In the same database, connect privately as the role in `app`'s connection settings used by `--migrate`, not as a substitute admin, and run the following in one `psql -X -v ON_ERROR_STOP=1` session without printing credentials.
   Expect `42|0` with `psql -At` (row 42 at distance zero), then `0` for the number of installed `vector` extensions after rollback.

   ```sql
   BEGIN;
   CREATE EXTENSION vector;
   SELECT i, array_fill(i::real, ARRAY[1024])::vector <-> array_fill(42::real, ARRAY[1024])::vector AS distance
   FROM generate_series(1, 2000) AS g(i)
   ORDER BY distance LIMIT 1;
   ROLLBACK;
   SELECT count(*) FROM pg_extension WHERE extname = 'vector';
   ```

5. If any cutover check fails, restore the previous image source on the same service and volume before any vector migration, and recheck the existing database, rows and original bytes.
   Record only pass or fail without data, credentials or raw output.
   Keep [#159](https://github.com/DanielDziubecki/household/issues/159) from merging until Daniel records that the hosted data checks and the migration-role distance probe passed.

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

## Prove Gmail access past day seven (optional)

This checks, with an invented mailbox only, whether the app can still read Gmail more than seven days after one consent.
Without all four `GmailProof__` variables the proof has no card, no endpoints and no background reads, and the app works as usual.

1. Create a new Google account for the test and send it a few invented messages.
   Never add it to `Authentication__AllowedEmails`.
2. In [Google Cloud](https://console.cloud.google.com/), create a separate project for the proof, not the one used for sign-in, and enable the Gmail API in it.
   On its consent screen choose **External** and add the scope `https://www.googleapis.com/auth/gmail.readonly`.
3. Check that Google permits this use before you go on: `gmail.readonly` is a restricted scope and the app reads it on a hosted server.
   Read [when verification is not needed](https://support.google.com/cloud/answer/13464323), the [user data policy](https://developers.google.com/terms/api-services-user-data-policy) and what your own project's verification page asks for.
   If the use is not permitted, stop here and record `imap` in #88.
4. Under **Audience**, set the publishing status to **In production**.
   In **Testing**, Google ends the consent after seven days, so a consent given there is only a rehearsal; connect again after the change.
5. Create an OAuth client of type **Web application** with exactly this redirect URI: `https://domownik.up.railway.app/gmail-proof/callback`.
6. Once the linked setup hold is lifted, run `scripts/railway-bootstrap.sh --gmail-proof` in the linked checkout and enter the values at the hidden prompts, then confirm the deployment.
   It keeps values that Railway already has.

   | Railway app variable | Value |
   | --- | --- |
   | `GmailProof__MailboxEmail` | Address of the test account. |
   | `GmailProof__ClientId` | ID of the client from step 5. |
   | `GmailProof__ClientSecret` | Secret of the same client. |
   | `GmailProof__EncryptionKey` | Generated by the script; a different key makes the saved access unreadable. |

7. Sign out of Household and sign in again with your own account, choose **Połącz skrzynkę testową** in the **Konto** menu in the header, and pick the test account at Google.
   While the app is unverified, Google shows a warning page before the consent.
   Check the **Konto** menu on a phone and choose **Odczytaj teraz** once, to see that the setup works.
   If that read fails, check that the Gmail API is enabled.
8. In Railway's app and edge HTTP logs, look for the test address, the callback's `code` and `state`, message IDs and message text.
   There must be none; do not copy raw log entries anywhere.
9. Redeploy the app at least once, then leave the proof alone: do not connect again.
10. When the menu shows more than seven full days since the connection, wait for the next daily read, without choosing **Odczytaj teraz** that day.
    The proof succeeds when the time of the last successful read is that daily read's, later than day seven, and its count is at least one.
11. In #88 record only `gmail` if the proof succeeded and step 3 permits the use, otherwise only `imap`; no address, mailbox detail or credential.
    For `imap`, choose **Odłącz skrzynkę**, delete `GmailProof__MailboxEmail` in Railway and redeploy, which removes the proof.
    Encrypted copies stay in older backups, so also remove the app's access in the test account's Google settings.

## Verify the first deployment, with invented data only

- Once the linked setup hold is lifted, run bootstrap again in the linked checkout and check that it reused the same project, environment, app, HTTPS address, PostgreSQL service and attached volume, backup worker and private bucket, and printed no variable values.
  Verify the worker still has the same bucket and PostgreSQL variable references without revealing or recording any credential values.
- In Railway confirm the services, database volume and bucket are in EU West, and neither `postgres` nor `postgres-backup` has a public domain or TCP proxy.
- Open the app on a phone over HTTPS, and sign in as an approved account.
- In the browser's network view, check the Google redirect URI is HTTPS, and the session, correlation, antiforgery and payment confirmation cookies carry `Secure`.
- Check that `X-Robots-Tag: noindex, nofollow` appears on pages, redirects and static files, and on an invented source link.
- Redeploy and reopen Home in the same browser without signing in again.

### Check shared-calendar notifications on devices

1. With the push keys deployed, use two approved accounts and invented data only.
   On the receiving account, turn on notifications on Android, on a desktop browser, and on an iPhone or iPad with iOS/iPadOS 16.4 or newer after adding Household to the home screen and opening it from that icon.
2. In the sending account, save a new private item with a dated event such as `Dentysta Oli` on 19 January 2027 at 17:00, then share it.
   Check that each enabled browser gets one alert, the sender gets none, and the locked screens (or the desktop notification area) show `Dentysta Oli` and `19 stycznia 2027` without the time, sender, payment or other details.
   Change the date and share the item again; check that neither action sends another alert.
3. Tap an alert while signed in and verify it opens that item directly.
   For the signed-out check, create a fresh invented alert, sign out on the receiving device without turning off notifications, then tap it and verify Google sign-in returns to that item.
4. Turn off notifications on a receiving device and share a fresh dated item; verify that this device stays silent and any other still-enabled receiving devices get one alert each.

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
   If the platform records sensitive request details, disable or resolve that logging and repeat the check before adding anything real.

Do not add real household data until the outsider and log checks are both clean.
Real data also needs a recorded pass of the [isolated restore rehearsal](RAILWAY_RESTORE.md).
