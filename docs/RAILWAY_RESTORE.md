# Rehearse a restore from the daily backup

This proves that a copy made by the daily schedule restores into a new, private PostgreSQL 17 database, before any real data moves.
The new database is a disposable pgvector-capable container on your computer with no network, so neither the app nor anyone else can connect to it.
From Railway the checklist only downloads three objects from the backup bucket; it never connects to the live database.
Never restore over the running `postgres` service, replace its volume, or change the app's settings to prove that a backup works.

**Go on only after `OK:`.**
If a step doesn't end with `OK:`, or you can't confirm something it asks for, stop: [record](#5-record-the-result-and-clean-up) `blocked` or `fail` with the step's number.
The [real data move](RAILWAY_DATA_MOVE.md#move-the-real-data) then stays closed.

## 1. Check that the rehearsal can start

- The [daily backup](SIGN_IN_AND_RAILWAY.md#set-up-the-daily-private-backup) is set up, and it isn't about to run (02:00 UTC).
- The hosted database held only invented data when the copy was made.
  Once it holds real data, use a copy that a separate schedule made from an invented source, with its own bucket and status objects.
- One invented file was already saved in the app before that copy, and you have its original on your computer, not a download from the app.
  Its ID is the last part of its `/sources/<id>` link.
- If this is an invented vector archive, also keep the table, row identifier and known vector value from before the copy.

If any of these is missing, the result is `blocked`.
Don't add or edit hosted data, or start the backup worker by hand, to get past this step.

## 2. Download the scheduled copy

You need Docker, and this checkout linked to `household` / `production` (`railway status`).
Run every step in one `bash` shell, in the root of the checkout.
The bucket credentials go straight from Railway to the download container; don't print them.

```bash
set -o pipefail
copy=$(mktemp -d "$HOME/household-restore.XXXXXXXX")
fetch() { # download one object of the backup bucket
    railway run --service postgres-backup --environment production -- \
        docker run --rm --user "$(id -u):$(id -g)" -v "$copy:/copy" -e HOME=/tmp -e BACKUP_BUCKET \
        -e AWS_ENDPOINT_URL_S3 -e AWS_DEFAULT_REGION -e AWS_ACCESS_KEY_ID -e AWS_SECRET_ACCESS_KEY \
        -e AWS_RESPONSE_CHECKSUM_VALIDATION=when_required \
        --entrypoint sh amazon/aws-cli:2.27.49 -c 'aws configure set default.s3.addressing_style virtual &&
            aws s3 cp "s3://$BACKUP_BUCKET/postgres-backup/$1" /copy/ --only-show-errors' fetch "$1"
}
fetch last-success.json &&
    run=$(sed -nE 's|.*"archive_key": "postgres-backup/runs/([^"/]+)/household\.dump".*|\1|p' "$copy/last-success.json") &&
    [ -n "$run" ] && fetch "runs/$run/household.dump" && fetch "runs/$run/counts.json" &&
    grep -qF "\"run_id\": \"$run\", \"archive_key\": \"postgres-backup/runs/$run/household.dump\"" "$copy/counts.json" &&
    echo "OK: verified copy $run and its manifest"
```

`last-success.json` names only a copy that the worker has verified.
The run ID starts with the UTC time the worker started.
In Railway, find that run in the history of `postgres-backup` and confirm that the 02:00 UTC schedule started it, not a deploy or a manual run.
If you can't tell, the result is `blocked`; wait for the next scheduled copy.

## 3. Restore into a new private database

Build the same pinned PostgreSQL 17 Alpine Dockerfile used by Railway, Compose and the tests.
The restore uses no source volume and does not preinstall the extension in the new database.

```bash
docker build -t household-postgres-restore .railway/postgres &&
docker run -d --name household-restore --network none -e POSTGRES_HOST_AUTH_METHOD=trust \
    -e POSTGRES_USER=household -e PGUSER=household -e PGDATABASE=household household-postgres-restore &&
    timeout 60 docker exec household-restore sh -c 'until pg_isready -q -h 127.0.0.1; do sleep 1; done' &&
    docker exec -i household-restore pg_restore --dbname=household --single-transaction --exit-on-error < "$copy/household.dump" &&
    echo 'OK: restored'
```

If the name is already taken, an earlier rehearsal wasn't cleaned up: clean up as in step 5 and start again from step 2.

## 4. Compare the counts, invented file and (if present) invented vector

The first command compares every table in the restored database with the manifest, by schema, name and exact row count.
A table that is missing on either side is a difference, also when it is empty.

```bash
query() { docker exec -i household-restore psql -XAtq -v ON_ERROR_STOP=1 "$@"; }
query -v manifest="$(cat "$copy/counts.json")" > "$copy/expected" <<'SQL' &&
SELECT "schema", "table", "rows" FROM json_to_recordset(:'manifest'::json -> 'tables') AS t ("schema" text, "table" text, "rows" bigint)
ORDER BY "schema" COLLATE "C", "table" COLLATE "C";
SQL
query > "$copy/restored" <<'SQL' &&
SELECT format('SELECT %L, %L, count(*) FROM ONLY %I.%I', n.nspname, c.relname, n.nspname, c.relname)
FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
WHERE c.relkind = 'r' AND n.nspname !~ '^pg_' AND n.nspname <> 'information_schema'
ORDER BY n.nspname COLLATE "C", c.relname COLLATE "C"
\gexec
SQL
    [ -s "$copy/expected" ] && diff "$copy/expected" "$copy/restored" && cat "$copy/restored" &&
    echo 'OK: every table has the count in the manifest'
```

Then fill in the invented file's ID and the path of its original:

```bash
id='<id>'
original='<path>'
query -v id="$id" <<< "SELECT encode(\"Bytes\", 'base64') FROM public.sources WHERE \"Id\" = :'id';" | base64 -d > "$copy/file" &&
    [ -s "$original" ] && cmp "$original" "$copy/file" && echo 'OK: the invented file is the same byte for byte'
```

For an invented vector archive, also query the restored vector and compare it with the known value from the source before backup.
For example, if the copied row was `source_id = 1` in `public.embeddings` with the vector `[1,2.5,-3]`:

```bash
value=$(query -c 'SELECT embedding::text FROM public.embeddings WHERE source_id = 1') &&
    [ "$value" = '[1,2.5,-3]' ] && echo 'OK: the invented vector matches'
```

Skip only this vector check for a pre-vector archive.

## 5. Record the result and clean up

Add a comment to [#123](https://github.com/DanielDziubecki/household/issues/123) with the date, the UTC start time of the scheduled run, and the result:

- `pass`, only if you confirmed step 1 and the scheduled start, steps 2 and 3 ended with `OK:`, and step 4 reported both the full table-count and byte checks for a pre-vector archive, or all three checks including vector readback for an invented vector archive;
- otherwise `blocked` or `fail`, with the number of the step.

Leave out file contents, credentials, keys and raw output.
The comment is the only record: never write to the backup bucket, its status objects or its retention.

Then delete the disposable database and the downloaded copy, also after a failure:

```bash
docker rm -f -v household-restore
rm -rf "${copy:?}"
```
