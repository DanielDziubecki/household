"""One verified copy, using an exported read-only snapshot and a private S3 bucket."""

import contextlib
import filecmp
import json
import os
import re
import select
import signal
import subprocess
import tempfile
import time
import uuid
from datetime import datetime, timedelta, timezone
from pathlib import Path


PREFIX = "postgres-backup/"
RUNS = PREFIX + "runs/"
RUN_TIME_FORMAT = "%Y%m%dT%H%M%S.%fZ"
ARTIFACT_KEY = re.compile(
    r"postgres-backup/runs/(\d{8}T\d{6}\.\d{6}Z)-[0-9a-f]{32}/(?:household\.dump|counts\.json)"
)
PSQL = ["psql", "-XAtqv", "ON_ERROR_STOP=1", "--no-password"]
# Count stored rows once, even in inheritance trees; a partitioned parent stores none.
COUNTS_SQL = b"""\
SET TRANSACTION ISOLATION LEVEL REPEATABLE READ READ ONLY;
SET TRANSACTION SNAPSHOT :'backup_snapshot';
SELECT format(
    'SELECT json_build_object(''schema'', %L, ''table'', %L, ''rows'', count(*)) FROM ONLY %I.%I',
    n.nspname, c.relname, n.nspname, c.relname)
FROM pg_catalog.pg_class c JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace
WHERE c.relkind = 'r' AND n.nspname !~ '^pg_' AND n.nspname <> 'information_schema'
ORDER BY n.nspname COLLATE "C", c.relname COLLATE "C"
\\gexec
"""


def utc_now():
    return datetime.now(timezone.utc)


def timestamp():
    return utc_now().isoformat().replace("+00:00", "Z")


def remaining(deadline):
    seconds = deadline - time.monotonic()
    if seconds <= 0:
        raise TimeoutError()
    return seconds


def command(args, deadline, *, input=None, stdin=None, stdout=subprocess.DEVNULL):
    return subprocess.run(
        args, check=True, input=input, stdin=stdin, stdout=stdout,
        stderr=subprocess.DEVNULL, timeout=remaining(deadline),
    ).stdout


@contextlib.contextmanager
def locked_session():
    with subprocess.Popen(PSQL, stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                          stderr=subprocess.DEVNULL) as session:
        try:
            yield session
        finally:
            try:
                session.stdin.close()
                session.wait(timeout=5)
            except (OSError, subprocess.TimeoutExpired):
                session.kill()
                session.wait()


def query_line(session, sql, deadline):
    session.stdin.write(sql + b"\n")
    session.stdin.flush()
    # Read the one-line reply against the same deadline, even if psql stops mid-line.
    result = bytearray()
    while not result.endswith(b"\n"):
        if not select.select([session.stdout], [], [], remaining(deadline))[0]:
            raise TimeoutError()
        chunk = os.read(session.stdout.fileno(), 4096)
        if not chunk:
            raise OSError()
        result.extend(chunk)
    return result.strip()


class Bucket:
    def __init__(self):
        self.name = os.environ.get("BACKUP_BUCKET", "")

    def configured(self):
        return (
            re.fullmatch(r"[a-z0-9][a-z0-9.-]{1,61}[a-z0-9]", self.name)
            and os.environ.get("AWS_ENDPOINT_URL_S3", "").startswith("https://")
            and all(os.environ.get(key) for key in (
                "AWS_ACCESS_KEY_ID", "AWS_SECRET_ACCESS_KEY", "AWS_DEFAULT_REGION",
            ))
        )

    def uri(self, key):
        return f"s3://{self.name}/{key}"

    def copy(self, source, target, deadline):
        command(["aws", "s3", "cp", source, target, "--only-show-errors"], deadline)

    def status(self, name, data, folder, deadline):
        path = folder / name
        write_json(path, data)
        command(["aws", "s3api", "put-object", "--bucket", self.name,
                 "--key", PREFIX + name, "--body", path, "--content-type", "application/json"], deadline)

    def prune(self, before, deadline):
        listing = command(["aws", "s3api", "list-objects-v2", "--bucket", self.name,
                           "--prefix", RUNS, "--output", "json"], deadline, stdout=subprocess.PIPE)
        for entry in json.loads(listing).get("Contents", []):
            key = entry["Key"]
            match = ARTIFACT_KEY.fullmatch(key)
            if not match:
                continue
            try:
                at = datetime.strptime(match[1], RUN_TIME_FORMAT).replace(tzinfo=timezone.utc)
            except ValueError:
                continue
            if at < before:
                command(["aws", "s3api", "delete-object", "--bucket", self.name, "--key", key], deadline)


def write_json(path, data):
    path.write_text(json.dumps(data) + "\n", encoding="utf-8")


FAILED_STEP = (OSError, subprocess.SubprocessError, ValueError, KeyError, TypeError)


def backup(folder):
    reason = "configuration"
    started = utc_now()
    # Allow time to report failure before the scheduled completion deadline.
    deadline = time.monotonic() + 50 * 60
    run_id = started.strftime(RUN_TIME_FORMAT) + "-" + uuid.uuid4().hex
    archive_key = f"{RUNS}{run_id}/household.dump"
    manifest_key = f"{RUNS}{run_id}/counts.json"
    archive = folder / "household.dump"
    manifest = folder / "counts.json"
    bucket = Bucket()
    try:
        if not bucket.configured() or not all(os.environ.get(k) for k in (
            "PGHOST", "PGPORT", "PGDATABASE", "PGUSER", "PGPASSWORD",
        )):
            raise ValueError()

        print("Backup started.", flush=True)
        reason = "snapshot"
        with locked_session() as session:
            # Keep the session-level lock through publication and cleanup, but release the
            # exported snapshot as soon as both local files exist.
            snapshot = query_line(session, b"""
                BEGIN ISOLATION LEVEL REPEATABLE READ READ ONLY;
                SELECT CASE WHEN pg_try_advisory_lock(121, 1) THEN pg_export_snapshot() ELSE 'busy' END;
            """, deadline).decode("ascii")
            if not re.fullmatch(r"[0-9A-Fa-f]+-[0-9A-Fa-f]+-\d+", snapshot):
                raise ValueError()

            reason = "dump"
            with archive.open("wb") as output:
                command(["pg_dump", "--format=custom", "--no-password", "--lock-wait-timeout=5s",
                         "--snapshot", snapshot], deadline, stdout=output)

            reason = "counts"
            rows = command(PSQL + ["--single-transaction", "--file=-", "--set", f"backup_snapshot={snapshot}"],
                           deadline, input=COUNTS_SQL, stdout=subprocess.PIPE)
            write_json(manifest, {"run_id": run_id, "archive_key": archive_key,
                                  "tables": [json.loads(row) for row in rows.splitlines()]})
            if query_line(session, b"ROLLBACK; SELECT 'released';", deadline) != b"released":
                raise ValueError()

            reason = "upload"
            bucket.copy(archive, bucket.uri(archive_key), deadline)
            bucket.copy(manifest, bucket.uri(manifest_key), deadline)

            reason = "verification"
            downloaded = folder / "downloaded.dump"
            downloaded_manifest = folder / "downloaded.json"
            bucket.copy(bucket.uri(archive_key), downloaded, deadline)
            bucket.copy(bucket.uri(manifest_key), downloaded_manifest, deadline)
            if not downloaded.stat().st_size or not filecmp.cmp(archive, downloaded, shallow=False) \
                    or not filecmp.cmp(manifest, downloaded_manifest, shallow=False):
                raise ValueError()
            # A catalog listing can succeed even when a compressed table-data block is broken.
            with downloaded.open("rb") as payload:
                command(["pg_restore", "--exit-on-error", "--file=/dev/null"], deadline, stdin=payload)

            reason = "publish"
            bucket.status("last-success.json", {"status": "succeeded", "at": timestamp(),
                                                "archive_key": archive_key, "manifest_key": manifest_key},
                          folder, deadline)
            print("Backup verified.", flush=True)
            try:
                bucket.prune(started - timedelta(days=14), deadline)
            except FAILED_STEP:
                print("Backup retention failed.", flush=True)
        return 0
    except FAILED_STEP:
        print(f"Backup failed: {reason}.", flush=True)
        if bucket.configured():
            try:
                bucket.status("last-failure.json", {"status": "failed", "at": timestamp(), "reason": reason},
                              folder, time.monotonic() + 20)
            except FAILED_STEP:
                print("Backup failure status unavailable.", flush=True)
        return 1


def interrupted(_signal, _frame):
    raise InterruptedError()


def main():
    os.umask(0o077)
    os.environ.update(PGAPPNAME="household-backup", PGCLIENTENCODING="UTF8", PGCONNECT_TIMEOUT="10",
                      PGOPTIONS="-c lock_timeout=5000 -c idle_in_transaction_session_timeout=3060000",
                      AWS_EC2_METADATA_DISABLED="true", AWS_PAGER="", AWS_CLI_AUTO_PROMPT="off",
                      AWS_REQUEST_CHECKSUM_CALCULATION="when_required",
                      AWS_RESPONSE_CHECKSUM_VALIDATION="when_required")
    signal.signal(signal.SIGTERM, interrupted)
    with tempfile.TemporaryDirectory(prefix="household-backup-") as work:
        folder = Path(work)
        # Railway serves a bucket on its own host name; for a custom endpoint the CLI would put it in the path.
        config = folder / "aws-config"
        config.write_text("[default]\ns3 =\n    addressing_style = virtual\n", encoding="utf-8")
        os.environ["AWS_CONFIG_FILE"] = str(config)
        os.environ["AWS_SHARED_CREDENTIALS_FILE"] = "/dev/null"
        return backup(folder)


if __name__ == "__main__":
    try:
        raise SystemExit(main())
    except Exception:
        # Never let tool errors, paths, or exception messages become worker logs.
        print("Backup could not complete.", flush=True)
        raise SystemExit(1) from None
