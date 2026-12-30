# Move the local household data to Railway

This moves the six household tables from the PostgreSQL on your computer into the empty hosted database, and proves the copy with counts and checksums.
It travels only through `railway ssh` into the `postgres` service; PostgreSQL never gets a public TCP proxy.
Hosted sign-in keys, migration history and schema are left alone, and the local database is only read.

Run the whole procedure with invented data first, then once with the real data.
Every step prints `OK:` or `STOP:`.
**After a `STOP:`, don't run the next step; go to [When a step stops](#when-a-step-stops).**
A stop returns a nonzero status, so a failed step is never a success.

| Table, in import order | Holds |
| --- | --- |
| `sources` | Original files and notes |
| `item_facts` | Extracted facts, one row per source |
| `events`, `payments` | Rows linked to a source |
| `type_suggestions` | Suggestions waiting for a decision, linked to `item_facts` |
| `approved_types` | Types you accepted |

## Before you start

- Set up Railway with [SIGN_IN_AND_RAILWAY.md](SIGN_IN_AND_RAILWAY.md): CLI 5.71.0 or newer, Node 22 or newer, Docker, and this checkout linked to the `household` project.
- Check the link with `railway status`: project `household`, environment `production`.
- Run `railway ssh --service postgres --environment production` once by hand, answer any key or host question, and leave with `exit`.
  The steps below hide such questions.
- Keep one terminal open for a whole run, in the root of the checkout.
- During a run, don't merge, deploy, open the database's **Data** tab or let a scheduled backup start.
- The working folder of a run holds a full dump of the data.
  It is created in your home folder, readable only by you.
  Don't put it in a synced folder, a commit, an issue or a chat, and don't turn on `set -x`.

Load the functions into a `bash` shell; [the last section](#the-functions) lists them.

```sh
bash
```

```sh
awk '/^```bash move$/ { on = 1; next } /^```$/ { on = 0 } on' docs/RAILWAY_DATA_MOVE.md > "$HOME/household-move.sh"
. "$HOME/household-move.sh"
```

## Rehearse with invented data

### 1. Make an invented source

This is a separate Compose project with its own volume, so your real database isn't involved.

```sh
docker compose -p household-rehearsal up -d --wait db
docker compose -p household-rehearsal run --build --rm app dotnet Household.Web.dll --migrate
move_begin rehearsal household-rehearsal
rehearse_seed
```

The seed has a file containing every byte value, a multiline note with markup, facts, linked events, payments (one paid), a pending type suggestion and an approved type.

### 2. Empty and quiesce the hosted side

1. If the hosted app holds invented items from earlier checks, open each one, confirm that it is invented, and delete it with **Usuń** while the app still runs.
2. An invented approved type has no delete button.
   After stopping the app in step 3, remove it by its exact name with `move_delete_type 'Invented name'`.
3. Note the commit of the active `app` deployment in Railway, then stop the app and check that its address no longer opens Household:

   ```sh
   railway down --service app --environment production --yes
   ```

### 3. Check the path

```sh
move_preflight
```

It stops unless all of this holds:

- `postgres` has no public TCP proxy, checked before and after every hosted command from here on;
- script and binary input arrive intact in the `postgres` service of `household` / `production`, and a deliberate remote failure is reported as a failure here;
- PostgreSQL answers on loopback inside the service with its own credentials, and the session settings that keep errors, statements and parameters out of its log are in effect;
- nothing else is connected to either database, and the local `app` is stopped while `db` runs;
- the six tables have the same columns, constraints and indexes on both sides, and are empty on Railway.

### 4. Rehearse the failures

Each of these must end in the `STOP:` described.

**A target that isn't empty.**
The import is refused, and the one invented row is still the only one.

```sh
move_dump
rehearse_occupy_target
move_send
move_restore          # STOP: not empty
rehearse_clear_target
move_target           # OK: all six are empty
```

**A transfer cut short.**
The incomplete file is deleted before any import.

```sh
head -c 1000 "$MOVE_DIR/household.dump" > "$MOVE_DIR/truncated.dump"
move_send "$MOVE_DIR/truncated.dump"   # STOP: incomplete
move_restore                           # STOP: nothing verified to import
move_target                            # OK: all six are empty
```

**A COPY that fails after an earlier table was loaded.**
A copy of the invented source gets a payment title that the hosted column rejects.
The error would normally put that title in the server log.

```sh
rehearse_broken_dump
move_send
move_restore                      # STOP: the import failed
move_target                       # OK: all six are empty, so sources was rolled back
move_check_logs "$MOVE_MARKER"    # OK: no marker, diagnostics or credentials
```

Look back over the terminal too: it must show only `OK:` and `STOP:` lines, with no marker and no PostgreSQL error.

**A readback query that fails.**
The `postgres` maintenance database has no household tables.

```sh
MOVE_DATABASE=postgres move_checksums_local   # STOP: the query failed
```

### 5. Rehearse the move

```sh
move_dump
move_send
move_restore
move_readback      # OK: MATCH
move_check_logs    # OK
```

**A changed byte.**
One byte of the hosted file changes, but no count or length does.

```sh
rehearse_flip_byte
move_readback      # STOP: only sources differs; the source still equals its baseline
```

**An empty table.**
Repeat the move with no pending suggestions; `type_suggestions` must match with a count of 0.

```sh
rehearse_clear_target
rehearse_empty_suggestions
move_preflight
move_dump
move_send
move_restore
move_readback      # OK: MATCH
move_check_logs    # OK
```

### 6. Leave the hosted tables empty

```sh
rehearse_clear_target    # deletes only the seeded IDs and the seeded type
move_target              # OK: all six are empty
move_hosted_unchanged    # OK: schema, sign-in keys and migration history are as before
move_finish
```

Record only the date, the `OK:`/`STOP:` lines, the counts and the checksums of the invented rows, for example on issue #64.
When you no longer need the invented source, remove it by its full name; **never use `-v` on another project**:

```sh
docker compose -p household-rehearsal down -v
```

If you don't move the real data right away, [start the hosted app again](#start-the-hosted-app).

## Move the real data

**Do not start a real move** without a recorded `pass` of the [isolated restore rehearsal](RAILWAY_RESTORE.md); a missing, `blocked` or `fail` result keeps it closed.

Do this only after all three gates have passed:

1. the [outsider and log checks](SIGN_IN_AND_RAILWAY.md#mandatory-gate-before-real-import) of #62;
2. the [isolated restore rehearsal](RAILWAY_RESTORE.md) of a scheduled copy, with its `pass` recorded on #123;
3. the whole rehearsal above, over this same path.

`move_begin real` asks about each one and creates no working folder unless you answer `yes` to all, so no later step can run.

1. Repeat [Empty and quiesce the hosted side](#2-empty-and-quiesce-the-hosted-side).
   Remove only rows you know are invented.
   If you can't tell where a row came from, stop.
2. Find the name of your real Compose project with `docker compose ls --all`, use it below in place of `household`, and stop only its app.
   Don't use `down`: the database must keep running.

   ```sh
   docker compose -p household stop app
   ```

3. Run the steps one at a time, going on only after `OK:`.
   In a new terminal, load the functions first.

   ```sh
   move_begin real household
   move_preflight
   move_dump
   move_send
   move_restore
   move_readback
   move_check_logs
   ```

4. Only when `move_readback` says `MATCH` and `move_check_logs` says `OK:`, [start the hosted app](#start-the-hosted-app).
   Sign in, and open one file, one note, the calendar and the payments.
5. Remove the temporary copies with `move_finish`.
   Leave the local app stopped, so nothing new is saved there, and keep its database volume: never run `down -v` or `docker volume rm` on it.

### Start the hosted app

Deploy the commit you noted when you stopped the app:

```sh
railway redeploy --service app --environment production --commit <noted-commit> --yes
```

Then check that Home opens, and that `postgres` still has no TCP proxy (`move_proxy_off`).

## When a step stops

Keep the hosted app stopped until you know the state of the target.
The local database and its volume are unchanged in every case below, because every local step only reads them.
Run `move_proxy_off` after any stop; if a proxy exists, remove it in Railway before anything else.
No raw error is shown or saved; don't rerun a command without its redirections to see one while real data is involved.
Reproduce the problem with the invented source instead.

| Stopped at | What to do |
| --- | --- |
| `move_preflight` | No data was sent. Fix what the line names and run it again. If the SSH path, the logging settings or the proxy check can't be made to work, don't move anything. |
| `move_dump` | Nothing was sent. Check that the local app is stopped, then run it again. |
| `move_send` | The hosted copy was deleted or never verified, and no import started. Run it again. |
| `move_restore`, or the connection dropped during it | Run `move_target` until it can count the rows. If all six tables are empty, the import was rolled back: go back to `move_send`. If they hold rows, the import may have finished: run `move_readback`, and go on only after `MATCH`. |
| `move_readback` | Run it once more, in case only a query failed. If it still differs, don't start the hosted app and don't try again over those rows. |
| `move_check_logs` | Missing window marks can be a delay: run it again after a minute. If it found a marker, a diagnostic or a credential, don't continue; handle the log as exposed data, and replace the credential if there was one. |

After a mismatch, the next step depends on whose rows are on Railway:

- **Invented rows from this rehearsal:** `rehearse_clear_target`, then `move_target`, then start again from `move_preflight`.
- **Real rows, or rows you don't recognise:** this procedure never deletes them.
  Leave the hosted app stopped and both databases as they are, and decide on the recovery separately, in an issue that contains no data.
  Until then you can use the local app again: `docker compose -p household start app`.
  A later attempt then starts from a new dump.

`move_finish` also cleans up after a stop.
If it can't reach Railway, the hosted copy of the dump is in `/tmp/household-move` of the `postgres` container, outside the volume; run it again once SSH works.

## The functions

A checksum is SHA-256 over the SHA-256 of each row in primary-key order.
A row is all its columns as `jsonb` text in UTC, with file bytes in full as hexadecimal, computed inside each database, so no content leaves it for the comparison.

```bash move
MOVE_TABLES='sources item_facts events payments type_suggestions approved_types'
MOVE_REMOTE=/tmp/household-move
MOVE_MARKER=INVENTEDMARKER64
unset MOVE_DIR MOVE_KIND MOVE_SOURCE MOVE_ID MOVE_SINCE MOVE_DATABASE

move_ok() { printf 'OK: %s\n' "$*" >&2; }
move_stop() { printf 'STOP: %s\n' "$*" >&2; return 1; }

# --- What runs inside each PostgreSQL container -------------------------------------------

# Shared start of every script. The session settings keep content out of the server log.
IFS= read -r -d '' MOVE_PRELUDE <<'SH' || true
set -u
umask 077
export PGHOST=127.0.0.1 PGPORT=5432
export PGUSER="${PGUSER:-$POSTGRES_USER}" PGPASSWORD="${PGPASSWORD:-$POSTGRES_PASSWORD}"
export PGDATABASE="${MOVE_DATABASE:-${PGDATABASE:-$POSTGRES_DB}}"
export PGOPTIONS='-c log_min_messages=panic -c log_min_error_statement=panic -c log_error_verbosity=terse -c log_statement=none -c log_duration=off -c log_min_duration_statement=-1 -c log_min_duration_sample=-1 -c log_transaction_sample_rate=0 -c log_parameter_max_length=0 -c log_parameter_max_length_on_error=0'
sql() { psql -XqAt -v ON_ERROR_STOP=1 2>/dev/null; }
quiet_log() {
    [ "$(sql <<'SQL'
SELECT count(*) FROM (VALUES
    ('log_min_messages', 'panic'), ('log_min_error_statement', 'panic'), ('log_error_verbosity', 'terse'),
    ('log_statement', 'none'), ('log_duration', 'off'), ('log_min_duration_statement', '-1'),
    ('log_min_duration_sample', '-1'), ('log_transaction_sample_rate', '0'), ('log_parameter_max_length', '0'),
    ('log_parameter_max_length_on_error', '0'), ('shared_preload_libraries', ''),
    ('session_preload_libraries', ''), ('local_preload_libraries', '')) AS wanted (name, setting)
JOIN pg_settings USING (name, setting);
SQL
)" = 13 ]
}
alone() { # a connection that was just closed can linger for a moment
    for attempt in 1 2 3; do
        [ "$(sql <<'SQL'
SELECT count(*) FROM pg_stat_activity
WHERE backend_type = 'client backend' AND datname = current_database() AND pid <> pg_backend_pid();
SQL
)" = 0 ] && return 0
        sleep 1
    done
    return 1
}
counts() {
    sql <<'SQL'
SELECT 'sources', count(*) FROM public.sources
UNION ALL SELECT 'item_facts', count(*) FROM public.item_facts
UNION ALL SELECT 'events', count(*) FROM public.events
UNION ALL SELECT 'payments', count(*) FROM public.payments
UNION ALL SELECT 'type_suggestions', count(*) FROM public.type_suggestions
UNION ALL SELECT 'approved_types', count(*) FROM public.approved_types;
SQL
}
SH

# Every hosted script first checks which service it reached.
IFS= read -r -d '' MOVE_IDENTITY <<'SH' || true
[ "${RAILWAY_PROJECT_NAME:-}/${RAILWAY_ENVIRONMENT_NAME:-}/${RAILWAY_SERVICE_NAME:-}" = household/production/postgres ] || exit 20
SH

IFS= read -r -d '' MOVE_CHECKSUMS <<'SH' || true
sql <<'SQL'
SET timezone = 'UTC'; SET bytea_output = 'hex'; SET extra_float_digits = 1;
WITH hashes AS (
    SELECT 1 AS place, 'sources' AS name, count(*) AS rows, string_agg(sha256(convert_to(to_jsonb(t)::text, 'UTF8')), ''::bytea ORDER BY "Id") AS bytes FROM public.sources t
    UNION ALL SELECT 2, 'item_facts', count(*), string_agg(sha256(convert_to(to_jsonb(t)::text, 'UTF8')), ''::bytea ORDER BY "SourceId") FROM public.item_facts t
    UNION ALL SELECT 3, 'events', count(*), string_agg(sha256(convert_to(to_jsonb(t)::text, 'UTF8')), ''::bytea ORDER BY "Id") FROM public.events t
    UNION ALL SELECT 4, 'payments', count(*), string_agg(sha256(convert_to(to_jsonb(t)::text, 'UTF8')), ''::bytea ORDER BY "Id") FROM public.payments t
    UNION ALL SELECT 5, 'type_suggestions', count(*), string_agg(sha256(convert_to(to_jsonb(t)::text, 'UTF8')), ''::bytea ORDER BY "SourceId") FROM public.type_suggestions t
    UNION ALL SELECT 6, 'approved_types', count(*), string_agg(sha256(convert_to(to_jsonb(t)::text, 'UTF8')), ''::bytea ORDER BY "NameKey" COLLATE "C") FROM public.approved_types t
)
SELECT name, rows, encode(sha256(coalesce(bytes, ''::bytea)), 'hex') FROM hashes ORDER BY place;
SQL
SH

IFS= read -r -d '' MOVE_SCHEMA <<'SH' || true
sql <<'SQL'
SELECT line FROM (
    SELECT concat_ws('|', 'server', current_setting('server_version_num')::int / 10000, current_setting('server_encoding')) AS line
    UNION ALL
    SELECT concat_ws('|', c.relname, 'column', a.attname, format_type(a.atttypid, a.atttypmod), a.attnotnull::text,
        a.attidentity::text, a.attgenerated::text, pg_get_expr(d.adbin, d.adrelid))
    FROM pg_class c
    JOIN pg_attribute a ON a.attrelid = c.oid AND a.attnum > 0 AND NOT a.attisdropped
    LEFT JOIN pg_attrdef d ON d.adrelid = c.oid AND d.adnum = a.attnum
    WHERE c.relnamespace = 'public'::regnamespace AND c.relkind IN ('r', 'p', 'v', 'm')
    UNION ALL
    SELECT concat_ws('|', c.relname, 'constraint', k.conname, pg_get_constraintdef(k.oid))
    FROM pg_constraint k JOIN pg_class c ON c.oid = k.conrelid WHERE c.relnamespace = 'public'::regnamespace
    UNION ALL
    SELECT concat_ws('|', tablename, 'index', indexdef) FROM pg_indexes WHERE schemaname = 'public'
    UNION ALL
    SELECT concat_ws('|', c.relname, 'trigger', pg_get_triggerdef(t.oid))
    FROM pg_trigger t JOIN pg_class c ON c.oid = t.tgrelid WHERE NOT t.tgisinternal AND c.relnamespace = 'public'::regnamespace
) AS lines ORDER BY line COLLATE "C";
SQL
SH

IFS= read -r -d '' MOVE_KEYS_AND_HISTORY <<'SH' || true
sql <<'SQL'
SELECT 'data_protection_keys', count(*), encode(sha256(coalesce(string_agg(sha256(convert_to(to_jsonb(t)::text, 'UTF8')), ''::bytea ORDER BY "Id"), ''::bytea)), 'hex') FROM public.data_protection_keys t
UNION ALL
SELECT 'migration_history', count(*), encode(sha256(coalesce(string_agg(sha256(convert_to(to_jsonb(t)::text, 'UTF8')), ''::bytea ORDER BY "MigrationId" COLLATE "C"), ''::bytea)), 'hex') FROM public."__EFMigrationsHistory" t;
SQL
SH

# --- Reaching the two containers ----------------------------------------------------------

move_local() { docker compose -p "$MOVE_SOURCE" exec -T -e MOVE_DATABASE="${MOVE_DATABASE:-}" db "$@" 2>/dev/null; }
move_local_sh() { { printf '%s\n' "$MOVE_PRELUDE"; cat; } | move_local sh -s; }

move_no_proxy() {
    railway tcp-proxy list --service postgres --environment production --json </dev/null 2>/dev/null | node -e '
        const { proxies } = JSON.parse(require("node:fs").readFileSync(0, "utf8"));
        process.exit(Array.isArray(proxies) && proxies.length === 0 ? 0 : 1);
    ' 2>/dev/null || move_stop 'PostgreSQL has a public TCP proxy, or Railway could not confirm that it has none.'
}
move_proxy_off() { move_no_proxy && move_ok 'PostgreSQL has no public TCP proxy.'; }

move_hosted() {
    local result=0
    move_no_proxy || return 1
    railway ssh --service postgres --environment production -- "$@" 2>/dev/null || result=$?
    move_no_proxy || return 1
    return "$result"
}
move_hosted_sh() { { printf '%s\n' "$MOVE_PRELUDE" "$MOVE_IDENTITY"; cat; } | move_hosted sh -s; }

move_started() { [[ -n ${MOVE_DIR:-} && -d $MOVE_DIR ]] || move_stop 'Run move_begin first.'; }
move_sha() { move_local sha256sum < "$1" | cut -d ' ' -f 1; }
move_is_sha() { [[ $1 =~ ^[0-9a-f]{64}$ ]]; }

# --- Steps --------------------------------------------------------------------------------

move_begin() {
    local gate answer
    [[ -z ${MOVE_DIR:-} ]] || { move_stop 'A run is already open; close it with move_finish first.'; return 1; }
    [[ $# == 2 && ( $1 == rehearsal || $1 == real ) ]] || { move_stop 'Usage: move_begin rehearsal|real <compose-project>'; return 1; }
    [[ $1 == rehearsal && $2 == household-rehearsal || $1 == real && $2 != household-rehearsal ]] ||
        { move_stop 'A rehearsal uses the project household-rehearsal, and a real move never does.'; return 1; }
    if [[ $1 == real ]]; then
        for gate in 'the #62 outsider and log checks' 'the isolated restore rehearsal in docs/RAILWAY_RESTORE.md, with its pass recorded on #123' 'the #64 move and readback of invented data on this path'; do
            read -r -p "Passed: $gate? [yes/no] " answer
            [[ $answer == yes ]] || { move_stop "Pending: $gate. No real data moves."; return 1; }
        done
    fi
    MOVE_KIND=$1 MOVE_SOURCE=$2
    MOVE_DIR=$(umask 077 && mktemp -d "$HOME/household-move.XXXXXXXX") || { move_stop 'Could not create a private folder.'; return 1; }
    MOVE_ID=household-move-${MOVE_DIR##*.}
    MOVE_SINCE=$(date -u +%Y-%m-%dT%H:%M:%SZ)
    move_ok "Private working folder: $MOVE_DIR"
}

move_put() { # local file, name on Railway: upload it and compare checksums
    local wanted got
    wanted=$(move_sha "$1") && move_is_sha "$wanted" || return 1
    move_hosted_sh > /dev/null <<SH || return 1
rm -rf $MOVE_REMOTE && mkdir -m 700 $MOVE_REMOTE && : > $MOVE_REMOTE/$2
SH
    move_hosted dd "of=$MOVE_REMOTE/$2" bs=64k < "$1" > /dev/null || return 1
    got=$(move_hosted sha256sum "$MOVE_REMOTE/$2" < /dev/null) || return 1
    [[ ${got%% *} == "$wanted" ]]
}
move_remove_hosted_copy() { move_hosted rm -rf "$MOVE_REMOTE" < /dev/null > /dev/null; }

move_mark_log() { # name of the mark: one harmless line in the PostgreSQL log
    move_hosted_sh > /dev/null <<SH
export PGOPTIONS='-c log_min_messages=log -c log_min_error_statement=panic -c log_error_verbosity=terse -c log_statement=none -c log_duration=off -c log_min_duration_statement=-1'
sql <<'SQL'
DO \$\$ BEGIN RAISE LOG '$MOVE_ID-$1'; END \$\$;
SQL
SH
}

move_target() {
    local rows
    move_started || return 1
    rows=$(move_hosted_sh <<< 'alone && counts') && [[ $(grep -cE '^[a-z_]+\|[0-9]+$' <<< "$rows") == 6 ]] ||
        { move_stop 'Could not count the hosted rows, or something else, such as an unfinished import, is still connected.'; return 1; }
    printf '%s\n' "$rows"
    ! grep -qv '|0$' <<< "$rows" || { move_stop 'The hosted household tables are not empty.'; return 1; }
    move_ok 'All six hosted tables are empty.'
}

move_hosted_state() { move_hosted_sh <<< "$MOVE_SCHEMA" && move_hosted_sh <<< "$MOVE_KEYS_AND_HISTORY"; }

move_hosted_unchanged() {
    move_started || return 1
    move_hosted_state > "$MOVE_DIR/hosted.state.now" && [[ -s $MOVE_DIR/hosted.state ]] ||
        { move_stop 'Could not read the hosted schema, sign-in keys and migration history.'; return 1; }
    cmp -s "$MOVE_DIR/hosted.state" "$MOVE_DIR/hosted.state.now" ||
        { move_stop 'The hosted schema, sign-in keys or migration history changed.'; return 1; }
    move_ok 'The hosted schema, sign-in keys and migration history are unchanged.'
}

move_local_quiet() {
    local running
    running=$(docker compose -p "$MOVE_SOURCE" ps --status running --services 2>/dev/null) || running=
    grep -qx db <<< "$running" && ! grep -qx app <<< "$running" ||
        { move_stop "In Compose project $MOVE_SOURCE, db must run and app must be stopped."; return 1; }
    move_local_sh <<< 'quiet_log && alone' || move_stop 'Something else is connected to the local database, or its session settings do not apply.'
}
move_hosted_quiet() {
    move_hosted_sh <<< 'quiet_log && alone' ||
        move_stop 'Something else is connected to the hosted database, or its logging settings do not apply.'
}

move_preflight() {
    local only="^(server|${MOVE_TABLES// /|})\\|"
    move_started || return 1
    rm -f "$MOVE_DIR"/*.ok
    move_local_quiet || return 1
    move_ok 'The local app is stopped and its database runs.'

    [[ $(move_hosted_sh <<< 'echo reached') == reached ]] ||
        { move_stop 'Could not run a script in the postgres service of household/production over SSH.'; return 1; }
    ! move_hosted_sh <<< 'exit 7' > /dev/null ||
        { move_stop 'A remote failure was reported as a success.'; return 1; }
    head -c 1000000 /dev/urandom > "$MOVE_DIR/probe" && move_put "$MOVE_DIR/probe" probe && move_remove_hosted_copy ||
        { move_stop 'Binary input did not arrive intact over SSH.'; return 1; }
    move_ok 'The SSH path carries scripts, binary input and failures.'

    move_hosted_quiet || return 1
    move_mark_log start || { move_stop 'Could not mark the start of the log window.'; return 1; }
    move_ok 'Loopback access works, logging is restricted, and nothing else is connected.'

    move_local_sh <<< "$MOVE_SCHEMA" > "$MOVE_DIR/local.schema" && move_hosted_state > "$MOVE_DIR/hosted.state" ||
        { move_stop 'Could not read both schemas.'; return 1; }
    grep -E "$only" "$MOVE_DIR/local.schema" > "$MOVE_DIR/local.six"
    grep -E "$only" "$MOVE_DIR/hosted.state" > "$MOVE_DIR/hosted.six"
    [[ $(cut -d '|' -f 1 "$MOVE_DIR/local.six" | sort -u | wc -l) -eq 7 ]] && cmp -s "$MOVE_DIR/local.six" "$MOVE_DIR/hosted.six" ||
        { move_stop 'The household tables differ between the two databases, or one is missing.'; return 1; }
    move_ok 'The six household tables have the same schema on both sides.'

    move_target || return 1
    touch "$MOVE_DIR/preflight.ok"
    move_ok 'Preflight passed.'
}

move_valid_checksums() { # exactly the six tables, in order, each with a count and a checksum
    [[ $(sed -nE 's/^([a-z_]+)\|[0-9]+\|[0-9a-f]{64}$/\1/p' "$1" | tr '\n' ' ') == "$MOVE_TABLES " && $(wc -l < "$1") -eq 6 ]]
}
move_checksums_local() {
    move_started || return 1
    move_local_sh <<< "$MOVE_CHECKSUMS" > "$MOVE_DIR/local.now" && move_valid_checksums "$MOVE_DIR/local.now" ||
        move_stop 'The local readback query failed.'
}
move_checksums_hosted() {
    move_started || return 1
    move_hosted_sh <<< "$MOVE_CHECKSUMS" > "$MOVE_DIR/hosted.now" && move_valid_checksums "$MOVE_DIR/hosted.now" ||
        move_stop 'The hosted readback query failed.'
}

move_dump() {
    move_started || return 1
    [[ -e $MOVE_DIR/preflight.ok ]] || { move_stop 'Preflight has not passed.'; return 1; }
    rm -f "$MOVE_DIR/dump.ok" "$MOVE_DIR/sent.ok"
    move_local_quiet && move_checksums_local && cp "$MOVE_DIR/local.now" "$MOVE_DIR/local.baseline" || return 1
    (umask 077 && move_local_sh > "$MOVE_DIR/household.dump") <<'SH' || { move_stop 'The dump failed.'; return 1; }
exec pg_dump --format=custom --data-only --no-owner --no-privileges \
    --table=public.sources --table=public.item_facts --table=public.events \
    --table=public.payments --table=public.type_suggestions --table=public.approved_types </dev/null 2>/dev/null
SH
    move_checksums_local || return 1
    cmp -s "$MOVE_DIR/local.baseline" "$MOVE_DIR/local.now" || { move_stop 'The local data changed during the dump.'; return 1; }
    move_sha "$MOVE_DIR/household.dump" > "$MOVE_DIR/dump.sha256" && move_is_sha "$(cat "$MOVE_DIR/dump.sha256")" ||
        { move_stop 'Could not checksum the dump.'; return 1; }
    touch "$MOVE_DIR/dump.ok"
    move_ok 'Private dump of the six household tables is ready.'
}

move_send() {
    local file=${1:-$MOVE_DIR/household.dump}
    move_started || return 1
    [[ -e $MOVE_DIR/dump.ok ]] || { move_stop 'There is no complete dump.'; return 1; }
    rm -f "$MOVE_DIR/sent.ok"
    if ! move_put "$file" household.dump || [[ $(move_sha "$file") != "$(cat "$MOVE_DIR/dump.sha256")" ]]; then
        move_remove_hosted_copy || move_stop 'The hosted copy could not be deleted; run move_finish later.'
        move_stop 'The transfer is incomplete, so nothing will be imported.'
        return 1
    fi
    touch "$MOVE_DIR/sent.ok"
    move_ok 'The whole dump arrived.'
}

move_restore() {
    local result=0
    move_started || return 1
    [[ -e $MOVE_DIR/sent.ok ]] || { move_stop 'There is no verified dump on Railway to import.'; return 1; }
    rm -f "$MOVE_DIR/sent.ok"
    { printf 'expected=%s dir=%s tables="%s"\n' "$(cat "$MOVE_DIR/dump.sha256")" "$MOVE_REMOTE" "$MOVE_TABLES"; cat <<'SH'
trap 'rm -rf "$dir"' EXIT
quiet_log && alone || exit 21
[ "$(sha256sum "$dir/household.dump" | cut -d ' ' -f 1)" = "$expected" ] || exit 22
rows=$(counts) || exit 23
[ "$(printf '%s\n' "$rows" | grep -c '|0$')" = 6 ] || exit 24
# The archive may hold the data of the six tables and nothing else; import it parents first.
pg_restore --list "$dir/household.dump" 2>/dev/null </dev/null | grep -v '^;' | grep . > "$dir/found"
[ "$(wc -l < "$dir/found")" -eq 6 ] || exit 25
for table in $tables; do grep " TABLE DATA public $table " "$dir/found" >> "$dir/order" || exit 25; done
pg_restore --single-transaction --exit-on-error --data-only --no-owner --no-privileges \
    --use-list="$dir/order" --dbname="$PGDATABASE" "$dir/household.dump" >/dev/null 2>&1 </dev/null || exit 26
echo imported
SH
    } | move_hosted_sh > "$MOVE_DIR/restore.out" || result=$?
    if [[ $result != 0 || $(cat "$MOVE_DIR/restore.out") != imported ]]; then
        case $result in
            21) move_stop 'Something else is connected to the hosted database, or its logging settings do not apply; nothing was imported.' ;;
            22) move_stop 'The hosted dump is not the one that was sent; nothing was imported.' ;;
            24) move_stop 'The hosted household tables are not empty; nothing was imported.' ;;
            25) move_stop 'The dump holds something other than the six tables; nothing was imported.' ;;
            *) move_stop 'The import failed or its result is unknown. Run move_target.' ;;
        esac
        return 1
    fi
    move_ok 'The import was committed. Run move_readback before using it.'
}

move_readback() {
    local table differs=0
    move_started || return 1
    [[ -e $MOVE_DIR/dump.ok ]] || { move_stop 'There is no source baseline.'; return 1; }
    move_local_quiet && move_hosted_quiet && move_checksums_local && move_checksums_hosted || return 1
    cmp -s "$MOVE_DIR/local.baseline" "$MOVE_DIR/local.now" || { move_stop 'The local data changed after the dump.'; return 1; }
    move_ok 'The local data still equals its baseline.'
    for table in $MOVE_TABLES; do
        printf 'local   %s\nRailway %s\n' "$(grep "^$table|" "$MOVE_DIR/local.now")" "$(grep "^$table|" "$MOVE_DIR/hosted.now")"
        [[ $(grep "^$table|" "$MOVE_DIR/local.now") == "$(grep "^$table|" "$MOVE_DIR/hosted.now")" ]] ||
            { move_stop "$table differs."; differs=1; }
    done
    [[ $differs == 0 ]] || { move_stop 'The databases differ. Do not start the hosted app.'; return 1; }
    move_hosted_unchanged || return 1
    move_ok 'MATCH: every count and checksum is the same on both sides.'
}

move_check_logs() { # optional: an invented marker that must not appear
    local attempt log=${MOVE_DIR:-}/postgres.log end=end-$(date +%s)-$RANDOM
    move_started || return 1
    move_mark_log "$end" || { move_stop 'Could not mark the end of the log window.'; return 1; }
    for attempt in 1 2 3 4 5 6; do
        railway logs --service postgres --environment production --since "$MOVE_SINCE" --lines 5000 --json </dev/null > "$log" 2>/dev/null &&
            grep -q "$MOVE_ID-start" "$log" && grep -q "$MOVE_ID-$end" "$log" && break
        [[ $attempt != 6 ]] || { rm -f "$log"; move_stop 'The PostgreSQL log does not show the whole window.'; return 1; }
        sleep 5
    done
    if grep -qE "(ERROR|FATAL|PANIC|DETAIL|CONTEXT|STATEMENT|HINT|QUERY): |COPY |${1:-$MOVE_MARKER}" "$log"; then
        rm -f "$log"; move_stop 'The PostgreSQL log contains a raw diagnostic or the invented marker.'; return 1
    fi
    railway variable list --service postgres --environment production --json </dev/null 2>/dev/null | node -e '
        const fs = require("node:fs");
        const log = fs.readFileSync(process.argv[1], "utf8");
        const secrets = Object.entries(JSON.parse(fs.readFileSync(0, "utf8")))
            .filter(([name, value]) => /PASSWORD|URL/.test(name) && typeof value === "string" && value).map(([, value]) => value);
        process.exit(secrets.length > 0 && !secrets.some(secret => log.includes(secret)) ? 0 : 1);
    ' "$log" 2>/dev/null || { rm -f "$log"; move_stop 'The PostgreSQL log contains a credential, or this could not be checked.'; return 1; }
    rm -f "$log"
    move_ok 'The PostgreSQL log of this run has no marker, raw diagnostics or credentials.'
}

move_delete_type() { # the exact name of an invented approved type on Railway
    local name
    name=$(printf '%s' "${1:-}" | base64 | tr -d '\n')
    [[ -n $name ]] && move_hosted_sh > /dev/null <<SH || { move_stop 'No approved type with that exact name was deleted.'; return 1; }
[ "\$(sql <<'SQL'
WITH gone AS (DELETE FROM public.approved_types WHERE "Name" = convert_from(decode('$name', 'base64'), 'UTF8') RETURNING 1) SELECT count(*) FROM gone;
SQL
)" = 1 ]
SH
    move_ok 'One approved type was deleted.'
}

move_finish() {
    move_started || return 1
    move_remove_hosted_copy || { move_stop 'Could not delete the hosted copy of the dump. Run move_finish again.'; return 1; }
    rm -rf "$MOVE_DIR" "$HOME/household-move.sh"
    unset MOVE_DIR
    move_ok 'The temporary copies are deleted on both sides.'
}

# --- Invented data only -------------------------------------------------------------------

rehearse_only() { move_started && { [[ $MOVE_KIND == rehearsal ]] || move_stop 'This is for a rehearsal only.'; }; }

rehearse_seed() {
    rehearse_only || return 1
    move_local_sh <<'SH' || { move_stop 'The invented rows were not added; this source may already have them.'; return 1; }
sql <<'SQL'
BEGIN;
INSERT INTO public.sources ("Id", "Bytes", "MediaType", "Note", "IntakeAt", "Status")
SELECT '64000000-0000-4000-8000-000000000001', convert_to('%PDF-1.7 invented', 'UTF8') || decode(repeat(string_agg(lpad(to_hex(n), 2, '0'), '' ORDER BY n), 8000), 'hex'),
    'application/pdf', NULL, '2026-01-14 08:15:30.123456+00', 'Succeeded' FROM generate_series(0, 255) AS n;
INSERT INTO public.sources ("Id", "Bytes", "MediaType", "Note", "IntakeAt", "Status") VALUES
    ('64000000-0000-4000-8000-000000000002', NULL, NULL, E'  w piątek 17:00 dentysta Oli\n<b>skierowanie</b>\t\\N "wymyślone"  \n', '2026-07-01 21:59:59+00', 'Uncertain');
INSERT INTO public.item_facts ("SourceId", "TypeName", "TypeRejection", "Title", "Summary", "OtherFactsJson") VALUES
    ('64000000-0000-4000-8000-000000000001', 'Rachunki i płatności', NULL, 'Wymyślona polisa', 'Dwie raty', '{"People": ["Ola Wymyślona"], "Dates": [], "Amounts": [], "PeopleReasons": [null]}'),
    ('64000000-0000-4000-8000-000000000002', NULL, 'Żaden typ nie pasuje', NULL, NULL, '{"People": [], "Dates": [], "Amounts": []}');
INSERT INTO public.events ("Id", "SourceId", "Title", "Date", "Time", "DateReason") VALUES
    ('64000000-0000-4000-8000-000000000011', '64000000-0000-4000-8000-000000000001', 'Przegląd', '2026-02-01', NULL, NULL),
    ('64000000-0000-4000-8000-000000000012', '64000000-0000-4000-8000-000000000002', 'Dentysta Oli', '2026-07-03', '17:00', NULL),
    ('64000000-0000-4000-8000-000000000013', '64000000-0000-4000-8000-000000000002', 'Kontrola', NULL, NULL, 'Nie podano daty');
INSERT INTO public.payments ("Id", "SourceId", "Title", "Date", "DateReason", "Amount", "Currency", "AmountReason", "IsPaid") VALUES
    ('64000000-0000-4000-8000-000000000021', '64000000-0000-4000-8000-000000000001', 'Rata 1', '2026-02-10', NULL, 120.50, 'PLN', NULL, true),
    ('64000000-0000-4000-8000-000000000022', '64000000-0000-4000-8000-000000000001', 'Rata 2', NULL, 'Nieczytelna data', NULL, NULL, 'Nieczytelna kwota', false);
INSERT INTO public.type_suggestions ("SourceId", "Name", "Description") VALUES
    ('64000000-0000-4000-8000-000000000002', 'Wymyślone wizyty', 'Oczekuje na decyzję');
INSERT INTO public.approved_types ("NameKey", "Name", "Description") VALUES
    ('WYMYŚLONY TYP 64', 'Wymyślony typ 64', 'Tylko do próby');
COMMIT;
SQL
SH
    move_ok 'The invented source is ready.'
}

rehearse_occupy_target() {
    rehearse_only || return 1
    move_hosted_sh <<'SH' || { move_stop 'The invented row was not added.'; return 1; }
sql <<'SQL'
INSERT INTO public.sources ("Id", "Note", "IntakeAt", "Status") VALUES ('64000000-0000-4000-8000-000000000001', 'invented', now(), 'Pending');
SQL
SH
    move_ok 'One invented row is on Railway.'
}

rehearse_broken_dump() { # a copy of the source whose payment title is too long for the hosted column
    rehearse_only || return 1
    { printf 'marker=%s\n' "$MOVE_MARKER"; cat <<'SH'
psql -Xq -v ON_ERROR_STOP=1 -c 'DROP DATABASE IF EXISTS household_broken' -c "CREATE DATABASE household_broken TEMPLATE $PGDATABASE" </dev/null >/dev/null 2>&1 || exit 1
PGDATABASE=household_broken psql -Xq -v ON_ERROR_STOP=1 -c 'ALTER TABLE public.payments ALTER COLUMN "Title" TYPE text' \
    -c "UPDATE public.payments SET \"Title\" = repeat('$marker', 30) WHERE \"Id\" = '64000000-0000-4000-8000-000000000022'" </dev/null >/dev/null 2>&1
SH
    } | move_local_sh || { move_stop 'Could not prepare the broken copy.'; return 1; }
    MOVE_DATABASE=household_broken move_dump
}

rehearse_flip_byte() {
    rehearse_only || return 1
    move_hosted_sh <<'SH' || { move_stop 'The invented file was not changed.'; return 1; }
[ "$(sql <<'SQL'
UPDATE public.sources SET "Bytes" = set_byte("Bytes", 1000, 255 - get_byte("Bytes", 1000)) WHERE "Id" = '64000000-0000-4000-8000-000000000001' RETURNING 'changed';
SQL
)" = changed ]
SH
    move_ok 'One byte of the invented hosted file changed.'
}

rehearse_empty_suggestions() {
    rehearse_only || return 1
    move_local_sh <<'SH' || { move_stop 'The invented suggestion was not deleted.'; return 1; }
sql <<'SQL'
DELETE FROM public.type_suggestions WHERE "SourceId" = '64000000-0000-4000-8000-000000000002';
SQL
SH
    move_ok 'The invented source has no pending suggestion.'
}

rehearse_clear_target() { # the seeded rows only; their linked rows go with them
    rehearse_only || return 1
    move_hosted_sh <<'SH' || { move_stop 'The invented rows were not deleted.'; return 1; }
sql <<'SQL'
BEGIN;
DELETE FROM public.sources WHERE "Id" IN ('64000000-0000-4000-8000-000000000001', '64000000-0000-4000-8000-000000000002');
DELETE FROM public.approved_types WHERE "NameKey" = 'WYMYŚLONY TYP 64';
COMMIT;
SQL
SH
    move_ok 'The invented rows are gone from Railway.'
}
```
