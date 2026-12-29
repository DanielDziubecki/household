# Back up and restore PostgreSQL on Railway

Walk this checklist once after [the first deployment](SIGN_IN_AND_RAILWAY.md) and before any real household data is imported.
It confirms the daily backup schedule that `.railway/railway.ts` sets, proves with invented records that one can be restored, and leaves an empty database for the import.

**Never use this checklist once real data is in the database: it restores over the data and then deletes it.**
If a check fails, stop there, leave everything as it is, [record the result](#record-the-result) and do not import real data.

## 1. Check the plan and confirm daily backups

- [ ] In the Railway project `household`, environment `production`, open the `postgres` service and find the backups of its volume.
- [ ] Check that this project offers both a **daily** backup schedule and a **restore** action for a backup.
      If either is missing, record **blocked** and stop; do not change the Railway plan without deciding that separately.
- [ ] Check that the daily schedule shows as active; it comes from `.railway/railway.ts`, so there is nothing to turn on here.
      If it is not active, record **blocked** and stop.

## 2. Save invented records

- [ ] Confirm from the deployment and import history that this database has only ever held invented data.
      One account's **Zapisane** and Home cannot establish what is in the database.
      If you see anything real, or are not sure, record **blocked** and stop.
- [ ] Do not merge or deploy app changes until the rehearsal is over, and ask the other allowed person not to add anything.
- [ ] Open a shell in the database container with `railway ssh --service postgres --environment production`, then run `psql -U "$POSTGRES_USER" -d "$POSTGRES_DB"`.
      The user and the database are both `household`.
      Do not add a public domain or TCP proxy for this.
- [ ] Note the migration and sign-in key row IDs privately, as the baseline for step 5.
      Never select the `Xml` column: it holds key material.

      ```sql
      SELECT "MigrationId" FROM "__EFMigrationsHistory" ORDER BY 1;
      SELECT "Id" FROM data_protection_keys ORDER BY 1;
      ```

- [ ] In the app, submit `tests/Household.Tests/Fixtures/dentist.png` from this repository; it is an invented appointment.
- [ ] Check that the item is in **Zapisane**, its event is on the calendar and **Pokaż źródło** opens the picture.
      Note the title, date and time privately.

## 3. Restore a daily backup

- [ ] Wait for the first **daily** backup that started after you saved the item, and check that it completed.
      This can take a day; a manual backup does not prove that the schedule works.
- [ ] Delete the invented item in the app, so that it can only come back from the backup.
- [ ] Check again that nothing real was added, then choose **restore** on that backup.
      Review the change Railway proposes: it may touch only the `postgres` volume.
      Deploy it if Railway asks.
- [ ] Wait until Railway reports the restore completed and `postgres` is running.
      Check which volume is now mounted at `/var/lib/postgresql/data`: Railway may mount a new one and keep the old one detached.

## 4. Read it back

- [ ] Open the hosted app as the same account that saved the invented item and check that it is in **Zapisane** again with the same title.
- [ ] Check that its event is on the calendar with the same date and time.
- [ ] Open **Pokaż źródło** and compare the picture with the original `dentist.png`.

A missing or unreadable item, event or file is a **fail**, even if Railway reports success.

## 5. Empty the database for the import

- [ ] Confirm the restored backup is from the invented-data rehearsal and no real data was added.
      One account's **Zapisane** and Home cannot establish that the database is safe to empty.
      If not sure, stop: do not run the next command.
- [ ] Connect with `psql` as in step 2 and delete the household records.
      Do not add `CASCADE`, and do not drop the database, wipe the volume or touch any other table.

      ```sql
      TRUNCATE sources, item_facts, events, payments, type_suggestions, approved_types;
      ```

- [ ] Check that all six counts are 0.

      ```sql
      SELECT (SELECT count(*) FROM sources) AS sources,
             (SELECT count(*) FROM item_facts) AS item_facts,
             (SELECT count(*) FROM events) AS events,
             (SELECT count(*) FROM payments) AS payments,
             (SELECT count(*) FROM type_suggestions) AS type_suggestions,
             (SELECT count(*) FROM approved_types) AS approved_types;
      ```

- [ ] Run the two ID queries from step 2 again and check that every ID from the baseline is still there.
      An extra key ID is fine: the app adds keys over time.
- [ ] Check that the volume now mounted on `postgres` shows an **active daily schedule**, and turn it on if the restore left it off.
- [ ] If you run `scripts/railway-bootstrap.sh` after a restore, read its plan first and stop if it would replace or remove that volume.

The database is now ready for the import in #64.
Never restore a backup from before the import once real data is in: it would bring back the invented or empty database.

## Record the result

Comment on [issue #63](https://github.com/DanielDziubecki/household/issues/63) with one line: `pass`, `fail` or `blocked`, and for the last two the step that stopped you, for example `fail: step 4, source file`.
The repository is public, so add no record contents, files, screenshots, row IDs, credentials, connection strings or key material.
