using System.Diagnostics;
using System.Text;
using System.Text.Json;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Configurations;
using DotNet.Testcontainers.Containers;
using Npgsql;
using Testcontainers.PostgreSql;
using Xunit;

namespace Household.Tests;

public sealed class RailwayBackupTests : IAsyncLifetime
{
    private const string Note = "  Invented appliance check\n<verbatim>  ";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private readonly string _sandbox = Directory.CreateTempSubdirectory("household-backup-test-").FullName;
    private readonly PostgreSqlContainer _database = new PostgreSqlBuilder("postgres:17-alpine")
        .WithPassword(Guid.NewGuid().ToString("N"))
        .WithCreateParameterModifier(container =>
        {
            var bindings = container.HostConfig?.PortBindings ?? throw new InvalidOperationException("Missing PostgreSQL port binding.");
            bindings["5432/tcp"][0].HostIP = "127.0.0.1";
        })
        .Build();

    private string Bucket => Path.Combine(_sandbox, "bucket");
    private string Source => new NpgsqlConnectionStringBuilder(_database.GetConnectionString()) { Database = "household" }.ConnectionString;

    public async ValueTask InitializeAsync()
    {
        await _database.StartAsync(Ct);
        await ExecuteAsync(_database.GetConnectionString(), new NpgsqlCommand("CREATE DATABASE household"));
        await ExecuteAsync(Source, new NpgsqlCommand("""
            CREATE TABLE sources (id int PRIMARY KEY, original bytea, note text);
            CREATE SCHEMA fixtures;
            CREATE TABLE fixtures."Other table" (value int NOT NULL);
            CREATE TABLE fixtures.empty (value int NOT NULL);
            INSERT INTO fixtures."Other table" VALUES (9);
            INSERT INTO sources VALUES (1, decode('0064de', 'hex'), NULL);
            """));
        await using var connection = new NpgsqlConnection(Source);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("INSERT INTO sources VALUES (2, NULL, $1)", connection);
        command.Parameters.Add(new NpgsqlParameter { Value = Note });
        await command.ExecuteNonQueryAsync(Ct);
        await InstallTestCommandsAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await _database.DisposeAsync();
        Directory.Delete(_sandbox, recursive: true);
    }

    [Fact]
    public async Task VerifiedCopyRestoresOriginalsAndCountsFromBeforeAConcurrentWrite()
    {
        var result = await RunBackupAsync();

        Assert.Equal(0, result.ExitCode);
        AssertSanitized(result);
        Assert.Equal(3L, await ExecuteAsync(Source, new NpgsqlCommand("SELECT count(*) FROM sources")));
        using var success = ReadJson("postgres-backup/last-success.json");
        Assert.Equal("succeeded", success.RootElement.GetProperty("status").GetString());
        var archive = RequiredString(success.RootElement, "archive_key");
        var manifest = RequiredString(success.RootElement, "manifest_key");
        using var counts = ReadJson(manifest);
        var runId = RequiredString(counts.RootElement, "run_id");
        Assert.Equal($"postgres-backup/runs/{runId}/household.dump", archive);
        Assert.Equal($"postgres-backup/runs/{runId}/counts.json", manifest);
        Assert.Equal(archive, RequiredString(counts.RootElement, "archive_key"));
        Assert.Equal(
            [("fixtures", "Other table", 1L), ("fixtures", "empty", 0L), ("public", "sources", 2L)],
            counts.RootElement.GetProperty("tables").EnumerateArray().Select(table =>
                (RequiredString(table, "schema"), RequiredString(table, "table"), table.GetProperty("rows").GetInt64())));

        await ExecuteAsync(_database.GetConnectionString(), new NpgsqlCommand("CREATE DATABASE restored"));
        await using var dump = File.OpenRead(Path.Combine(Bucket, archive));
        var restore = await RunAsync(PgTool("pg_restore", "--dbname=restored", "--exit-on-error"), dump);
        Assert.Equal(0, restore.ExitCode);
        var restored = new NpgsqlConnectionStringBuilder(Source) { Database = "restored" }.ConnectionString;
        Assert.Equal(2L, await ExecuteAsync(restored, new NpgsqlCommand("SELECT count(*) FROM sources")));
        Assert.Equal(new byte[] { 0, 100, 222 }, await ExecuteAsync(restored, new NpgsqlCommand("SELECT original FROM sources WHERE id = 1")));
        Assert.Equal(Note, await ExecuteAsync(restored, new NpgsqlCommand("SELECT note FROM sources WHERE id = 2")));
        Assert.Equal(9, await ExecuteAsync(restored, new NpgsqlCommand("SELECT value FROM fixtures.\"Other table\"")));
        Assert.Equal(0L, await ExecuteAsync(restored, new NpgsqlCommand("SELECT count(*) FROM fixtures.empty")));
    }

    private const string PreviousSuccess = "postgres-backup/last-success.json";
    private const string PreviousFailure = "postgres-backup/last-failure.json";
    private const string ExpiredArchive = "postgres-backup/runs/20250101T020000.000000Z-00000000000000000000000000000000/household.dump";
    private const string ExpiredManifest = "postgres-backup/runs/20250101T020000.000000Z-00000000000000000000000000000000/counts.json";
    private const string OldRecord = """
        {"status":"succeeded","at":"2025-01-01T02:00:15Z","archive_key":"postgres-backup/runs/20250101T020000.000000Z-00000000000000000000000000000000/household.dump","manifest_key":"postgres-backup/runs/20250101T020000.000000Z-00000000000000000000000000000000/counts.json"}
        """;

    [Fact]
    public async Task SecondWorkerCannotStartACopyWhileTheFirstIsPublishing()
    {
        var paused = Path.Combine(_sandbox, "upload-paused");
        var release = Path.Combine(_sandbox, "release-upload");
        var first = RunBackupAsync("hold-upload");
        (int ExitCode, string Output) result;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            while (!File.Exists(paused) && !first.IsCompleted)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(50), timeout.Token);
            }
            Assert.True(File.Exists(paused));

            var overlapping = await RunBackupAsync();

            Assert.NotEqual(0, overlapping.ExitCode);
            AssertSanitized(overlapping);
            AssertFailureReason("snapshot");
            Assert.Single(ArtifactKeys());
            Assert.False(File.Exists(Path.Combine(Bucket, PreviousSuccess)));
        }
        finally
        {
            File.WriteAllText(release, "continue");
            result = await first;
        }
        Assert.Equal(0, result.ExitCode);
        Assert.Equal(2, ArtifactKeys().Length);
        using var success = ReadJson(PreviousSuccess);
        Assert.Equal("succeeded", RequiredString(success.RootElement, "status"));
    }

    [Theory]
    [InlineData("dump")]
    [InlineData("counts")]
    public async Task DatabaseErrorsDoNotUploadAnyArtifactOrReplaceAVerifiedBackup(string step)
    {
        SeedOldSuccess();

        var result = await RunBackupAsync(step);

        AssertPreserved(result);
        AssertFailureReason(step);
        Assert.Equal([ExpiredArchive, ExpiredManifest], ArtifactKeys());
    }

    [Theory]
    [InlineData("upload", "upload")]
    [InlineData("missing", "verification")]
    [InlineData("manifest-mismatch", "verification")]
    [InlineData("empty", "verification")]
    [InlineData("truncated", "verification")]
    [InlineData("unreadable", "verification")]
    [InlineData("publish", "publish")]
    public async Task UnverifiedOrUnpublishedCopyNeverReplacesSuccessOrPrunes(string fault, string reason)
    {
        SeedOldSuccess();

        var result = await RunBackupAsync(fault);

        AssertPreserved(result);
        AssertFailureReason(reason);
        if (fault == "unreadable")
        {
            Assert.True(File.Exists(Path.Combine(_sandbox, "catalog-readable")));
            Assert.Equal(4, ArtifactKeys().Length);
        }
    }

    [Fact]
    public async Task UnwritableFailureStatusLeavesThePreviousOutcomeAndBackupsAlone()
    {
        const string oldFailure = """{"status":"failed","at":"2025-01-01T02:01:00Z","reason":"snapshot"}""";
        SeedOldSuccess();
        PutObject(PreviousFailure, oldFailure);

        var result = await RunBackupAsync("status-unwritable");

        AssertPreserved(result);
        Assert.Equal(oldFailure, File.ReadAllText(Path.Combine(Bucket, PreviousFailure)));
        Assert.Contains("Backup failure status unavailable.", result.Output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task VerifiedPublicationPrunesOnlyExpiredWorkerArtifactsAndSurvivesCleanupFailure(bool cleanupFails)
    {
        SeedOldSuccess();
        const string oldFailure = """{"status":"failed","at":"2025-01-01T02:01:00Z","reason":"snapshot"}""";
        PutObject(PreviousFailure, oldFailure);

        var result = await RunBackupAsync(cleanupFails ? "retention-fails" : "retention");

        Assert.Equal(0, result.ExitCode);
        AssertSanitized(result);
        using var success = ReadJson(PreviousSuccess);
        Assert.Equal("succeeded", RequiredString(success.RootElement, "status"));
        var archive = RequiredString(success.RootElement, "archive_key");
        var manifest = RequiredString(success.RootElement, "manifest_key");
        Assert.NotEqual(ExpiredArchive, archive);
        Assert.True(File.Exists(Path.Combine(Bucket, archive)));
        Assert.True(File.Exists(Path.Combine(Bucket, manifest)));
        Assert.Equal(oldFailure, File.ReadAllText(Path.Combine(Bucket, PreviousFailure)));
        Assert.Equal("unrelated", File.ReadAllText(Path.Combine(Bucket, "unrelated.txt")));
        var cases = File.ReadAllLines(Path.Combine(_sandbox, "retention-keys"));
        Assert.Equal(cleanupFails, File.Exists(Path.Combine(Bucket, ExpiredArchive)));
        Assert.Equal(cleanupFails, File.Exists(Path.Combine(Bucket, ExpiredManifest)));
        Assert.Equal(cleanupFails, File.Exists(Path.Combine(Bucket, cases[0])));
        Assert.Equal(cleanupFails, File.Exists(Path.Combine(Bucket, cases[1])));
        Assert.All(cases[2..], key => Assert.True(File.Exists(Path.Combine(Bucket, key))));
        Assert.Equal(cleanupFails, result.Output.Contains("Backup retention failed.", StringComparison.Ordinal));
    }

    private void AssertPreserved((int ExitCode, string Output) result)
    {
        Assert.NotEqual(0, result.ExitCode);
        AssertSanitized(result);
        Assert.Equal(System.Text.Encoding.UTF8.GetBytes(OldRecord), File.ReadAllBytes(Path.Combine(Bucket, PreviousSuccess)));
        Assert.Equal("older verified archive", File.ReadAllText(Path.Combine(Bucket, ExpiredArchive)));
        Assert.Equal("older manifest", File.ReadAllText(Path.Combine(Bucket, ExpiredManifest)));
    }

    private void AssertFailureReason(string reason)
    {
        using var status = ReadJson(PreviousFailure);
        Assert.Equal(["at", "reason", "status"], status.RootElement.EnumerateObject().Select(field => field.Name).Order(StringComparer.Ordinal));
        Assert.Equal("failed", RequiredString(status.RootElement, "status"));
        Assert.Equal(reason, RequiredString(status.RootElement, "reason"));
        Assert.EndsWith("Z", RequiredString(status.RootElement, "at"), StringComparison.Ordinal);
        Assert.Equal(TimeSpan.Zero, status.RootElement.GetProperty("at").GetDateTimeOffset().Offset);
    }

    private void SeedOldSuccess()
    {
        PutObject(PreviousSuccess, OldRecord);
        PutObject(ExpiredArchive, "older verified archive");
        PutObject(ExpiredManifest, "older manifest");
    }

    private void PutObject(string key, string value)
    {
        var path = Path.Combine(Bucket, key);
        Directory.CreateDirectory(Path.GetDirectoryName(path) ?? throw new InvalidOperationException());
        File.WriteAllText(path, value);
    }

    private string[] ArtifactKeys() => Directory.EnumerateFiles(Path.Combine(Bucket, "postgres-backup", "runs"), "*", SearchOption.AllDirectories)
        .Select(path => Path.GetRelativePath(Bucket, path)).OrderDescending(StringComparer.Ordinal).ToArray();

    private async Task InstallTestCommandsAsync()
    {
        AddCommand("psql", """
            #!/usr/bin/env bash
            if [[ ${TEST_BACKUP_FAULT:-} == counts && " $* " == *' --single-transaction '* ]]; then
                printf 'SELECT invented_household_marker;\n' | pg-client "$@"
                exit $?
            fi
            """ + "\nexec pg-client \"$@\"");
        AddCommand("pg-client", PgWrapper.Replace("${0##*/}", "psql", StringComparison.Ordinal));
        AddCommand("pg_restore", PgWrapper);
        AddCommand("pg_dump", DumpWrapper);
        AddCommand("pg-dump-real", PgWrapper.Replace("${0##*/}", "pg_dump", StringComparison.Ordinal));
        await File.WriteAllTextAsync(Path.Combine(_sandbox, "corrupt.py"), CorruptPayload, Ct);
        AddCommand("aws", BucketStub);
    }

    private async Task<(int ExitCode, string Output)> RunBackupAsync(string fault = "")
    {
        var start = PgTool("bash", Path.Combine(RailwayImages.RepositoryRoot(), ".railway", "backup", "backup.sh"));
        start.Environment["PATH"] = $"{_sandbox}:{Environment.GetEnvironmentVariable("PATH")}";
        start.Environment["TEST_BUCKET_ROOT"] = Bucket;
        start.Environment["TEST_BACKUP_FAULT"] = fault;
        start.Environment["TEST_BACKUP_DIR"] = _sandbox;
        start.Environment["BACKUP_BUCKET"] = "invented-bucket";
        start.Environment["AWS_ENDPOINT_URL_S3"] = "https://bucket.invalid";
        start.Environment["AWS_DEFAULT_REGION"] = "auto";
        start.Environment["AWS_ACCESS_KEY_ID"] = string.Join('-', "invented", "bucket", "client");
        start.Environment["AWS_SECRET_ACCESS_KEY"] = BucketDiagnostic;
        return await RunAsync(start);
    }

    private static string BucketDiagnostic => string.Join('-', "invented", "bucket", "credential", "marker");

    private void AssertSanitized((int ExitCode, string Output) result)
    {
        Assert.DoesNotContain("Invented appliance check", result.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("invented later write", result.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("invented_household_marker", result.Output, StringComparison.Ordinal);
        Assert.DoesNotContain(BucketDiagnostic, result.Output, StringComparison.Ordinal);
        Assert.DoesNotContain(new NpgsqlConnectionStringBuilder(Source).Password ?? throw new InvalidOperationException(), result.Output, StringComparison.Ordinal);
    }

    private const string PgWrapper = """
        #!/usr/bin/env bash
        exec docker exec -i -e PGHOST=127.0.0.1 -e PGPORT=5432 -e PGDATABASE -e PGUSER -e PGPASSWORD \
            "$TEST_POSTGRES_ID" "${0##*/}" "$@"
        """;

    private const string DumpWrapper = """
        #!/usr/bin/env bash
        set -eu
        psql -X -q -c "INSERT INTO sources VALUES (3, NULL, 'invented later write')"
        case "$TEST_BACKUP_FAULT" in
            dump) exec pg-dump-real --table=invented_household_marker "$@" ;;
            unreadable)
                pg-dump-real --compress=gzip "$@" > "$TEST_BACKUP_DIR/valid.dump"
                python3 "$TEST_BACKUP_DIR/corrupt.py" "$TEST_BACKUP_DIR/valid.dump" > "$TEST_BACKUP_DIR/damaged.dump"
                pg_restore --list < "$TEST_BACKUP_DIR/damaged.dump" > "$TEST_BACKUP_DIR/catalog-readable"
                test -s "$TEST_BACKUP_DIR/catalog-readable"
                cat "$TEST_BACKUP_DIR/damaged.dump"
                ;;
            *) exec pg-dump-real "$@" ;;
        esac
        """;

    private const string CorruptPayload = """
        import pathlib, sys, zlib

        archive = bytearray(pathlib.Path(sys.argv[1]).read_bytes())
        for start in range(len(archive) - 2):
            if archive[start] != 0x78:
                continue
            try:
                payload = zlib.decompress(archive[start:])
            except zlib.error:
                continue
            if b'Invented appliance check' in payload:
                archive[start + 2] = 0x07  # Invalid DEFLATE block, leaving the catalog intact.
                sys.stdout.buffer.write(archive)
                break
        else:
            sys.exit(65)
        """;

    private const string BucketStub = """
        #!/usr/bin/env python3
        import datetime, json, os, pathlib, shutil, sys, time

        root = pathlib.Path(os.environ['TEST_BUCKET_ROOT'])
        fault = os.environ['TEST_BACKUP_FAULT']
        diagnostic = os.environ['AWS_SECRET_ACCESS_KEY']
        print(diagnostic, file=sys.stderr)
        args = sys.argv[1:]
        assert diagnostic not in ' '.join(args)
        # New Railway buckets answer only on their own host name, not on a path of the shared endpoint.
        assert 'addressing_style = virtual' in pathlib.Path(os.environ['AWS_CONFIG_FILE']).read_text()
        operation = args[:2]

        def put(key, text):
            path = root / key
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_text(text)

        if operation == ['s3', 'cp']:
            src, dst = args[2:4]
            uploading = dst.startswith('s3://')
            key = (dst if uploading else src).split('/', 3)[-1]
            source = pathlib.Path(src) if uploading else root / key
            target = root / key if uploading else pathlib.Path(dst)
            is_archive = key.endswith('/household.dump')
            if uploading and not is_archive and fault in ['upload', 'status-unwritable']:
                print(diagnostic)
                sys.exit(1)
            target.parent.mkdir(parents=True, exist_ok=True)
            if not uploading and is_archive and fault == 'missing':
                sys.exit(0)
            shutil.copyfile(source, target)
            if uploading and is_archive and fault == 'hold-upload':
                sandbox = pathlib.Path(os.environ['TEST_BACKUP_DIR'])
                (sandbox / 'upload-paused').touch()
                deadline = time.monotonic() + 30
                while not (sandbox / 'release-upload').exists():
                    if time.monotonic() > deadline:
                        sys.exit(1)
                    time.sleep(0.05)
            if not uploading and not is_archive and fault == 'manifest-mismatch':
                target.write_text('invented_household_marker')
            if not uploading and is_archive and fault in ['empty', 'truncated']:
                target.write_bytes(target.read_bytes()[:(0 if fault == 'empty' else 64)])
            if uploading and is_archive and fault.startswith('retention'):
                prefix, run_id, _ = key.rsplit('/', 2)
                date_format = '%Y%m%dT%H%M%S.%fZ'
                cutoff = datetime.datetime.strptime(run_id.split('-')[0], date_format) - datetime.timedelta(days=14)
                keys = []
                for delta, suffix in [(-1, 'a'), (0, 'b'), (1, 'c')]:
                    time = (cutoff + datetime.timedelta(microseconds=delta)).strftime(date_format)
                    for name in ['household.dump', 'counts.json']:
                        keys.append(f'{prefix}/{time}-{suffix * 32}/{name}')
                keys.append(keys[0].removesuffix('household.dump') + 'other.dump')
                for old in keys:
                    put(old, 'older artifact')
                put('unrelated.txt', 'unrelated')
                pathlib.Path(os.environ['TEST_BACKUP_DIR'], 'retention-keys').write_text('\n'.join(keys))
        elif operation == ['s3api', 'put-object']:
            target = root / args[args.index('--key') + 1]
            if ((target.name == 'last-success.json' and fault == 'publish') or
                    (target.name == 'last-failure.json' and fault == 'status-unwritable')):
                sys.exit(1)
            target.parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(args[args.index('--body') + 1], target)
        elif operation == ['s3api', 'list-objects-v2']:
            prefix = args[args.index('--prefix') + 1]
            keys = (file.relative_to(root).as_posix() for file in root.rglob('*') if file.is_file())
            print(json.dumps({'Contents': [{'Key': key} for key in keys if key.startswith(prefix)]}))
        elif operation == ['s3api', 'delete-object']:
            success = json.loads((root / 'postgres-backup/last-success.json').read_text())
            assert not success['at'].startswith('2025'), 'Must publish before deleting'
            if fault == 'retention-fails':
                sys.exit(1)
            (root / args[args.index('--key') + 1]).unlink()
        else:
            sys.exit(64)
        """;

    public sealed class VectorArchive
    {
        [Fact]
        public async Task NightlyWorkerPublishesVectorBackupThatRestoresInIsolation()
        {
            var postgresImage = await RailwayImages.PostgresAsync();
            await using var workerImage = RailwayImages.BackupWorker();
            await workerImage.CreateAsync(Ct);

            await using var network = new NetworkBuilder().Build();
            await network.CreateAsync(Ct);
            var password = Guid.NewGuid().ToString("N");
            await using var source = Database(postgresImage, password)
                .WithNetwork(network)
                .WithNetworkAliases("source")
                .Build();
            await source.StartAsync(Ct);
            Assert.Equal("/var/lib/postgresql/data", await QueryAsync(source, "SHOW data_directory"));
            await QueryAsync(source, """
                CREATE EXTENSION vector;
                CREATE TABLE sources (id int PRIMARY KEY, original bytea);
                INSERT INTO sources VALUES (1, decode('0064deff', 'hex'));
                CREATE TABLE embeddings (source_id int REFERENCES sources, embedding vector(3));
                INSERT INTO embeddings VALUES (1, '[1,2.5,-3]');
                CREATE SCHEMA fixtures;
                CREATE TABLE fixtures.empty (id int);
                """);

            const string bucketRoot = "/tmp/invented-bucket";
            await using var worker = new ContainerBuilder(workerImage.FullName)
                .WithNetwork(network)
                .WithResourceMapping(Encoding.UTF8.GetBytes(BucketStub), FilePath.Of("/test-bin/aws"),
                    fileMode: UnixFileModes.UserRead | UnixFileModes.UserWrite | UnixFileModes.UserExecute |
                        UnixFileModes.GroupRead | UnixFileModes.GroupExecute | UnixFileModes.OtherRead | UnixFileModes.OtherExecute)
                .WithEnvironment("PATH", "/test-bin:/usr/local/sbin:/usr/local/bin:/usr/sbin:/usr/bin:/sbin:/bin")
                .WithEnvironment("TEST_BUCKET_ROOT", bucketRoot)
                .WithEnvironment("TEST_BACKUP_FAULT", "")
                .WithEnvironment("BACKUP_BUCKET", "invented-bucket")
                .WithEnvironment("AWS_ENDPOINT_URL_S3", "https://bucket.invalid")
                .WithEnvironment("AWS_DEFAULT_REGION", "auto")
                .WithEnvironment("AWS_ACCESS_KEY_ID", string.Join('-', "invented", "bucket", "client"))
                .WithEnvironment("AWS_SECRET_ACCESS_KEY", BucketDiagnostic)
                .WithEnvironment("PGHOST", "source")
                .WithEnvironment("PGPORT", "5432")
                .WithEnvironment("PGDATABASE", "household")
                .WithEnvironment("PGUSER", "household")
                .WithEnvironment("PGPASSWORD", password)
                .WithWaitStrategy(Wait.ForUnixContainer().UntilMessageIsLogged("Backup verified.",
                    wait => wait.WithMode(WaitStrategyMode.OneShot).WithTimeout(TimeSpan.FromSeconds(45))))
                .Build();
            await worker.StartAsync(Ct);
            Assert.Equal(0, await worker.GetExitCodeAsync(Ct));

            using var success = JsonDocument.Parse(await worker.ReadFileAsync($"{bucketRoot}/{PreviousSuccess}", Ct));
            Assert.Equal("succeeded", RequiredString(success.RootElement, "status"));
            var archiveKey = RequiredString(success.RootElement, "archive_key");
            var manifestKey = RequiredString(success.RootElement, "manifest_key");
            using var manifest = JsonDocument.Parse(await worker.ReadFileAsync($"{bucketRoot}/{manifestKey}", Ct));
            var run = RequiredString(manifest.RootElement, "run_id");
            Assert.Equal($"postgres-backup/runs/{run}/household.dump", archiveKey);
            Assert.Equal($"postgres-backup/runs/{run}/counts.json", manifestKey);
            Assert.Equal(archiveKey, RequiredString(manifest.RootElement, "archive_key"));
            var expected = manifest.RootElement.GetProperty("tables").EnumerateArray().Select(table =>
                $"{RequiredString(table, "schema")}|{RequiredString(table, "table")}|{table.GetProperty("rows").GetInt64()}").ToArray();
            Assert.Equal(["fixtures|empty|0", "public|embeddings|1", "public|sources|1"], expected);

            var archive = await worker.ReadFileAsync($"{bucketRoot}/{archiveKey}", Ct);
            await using var restored = Database(postgresImage, Guid.NewGuid().ToString("N"))
                .WithNetwork("none")
                .WithResourceMapping(archive, FilePath.Of("/tmp/household.dump"), fileMode: UnixFileModes.UserRead)
                .Build();
            await restored.StartAsync(Ct);
            var restore = await restored.ExecAsync([
                "pg_restore", "-U", "household", "--dbname=household", "--single-transaction", "--exit-on-error", "/tmp/household.dump",
            ], Ct);
            Assert.True(restore.ExitCode == 0, restore.Stderr);
            Assert.Equal("[1,2.5,-3]", await QueryAsync(restored, "SELECT embedding::text FROM embeddings WHERE source_id = 1"));
            Assert.Equal("0064deff", await QueryAsync(restored, "SELECT encode(original, 'hex') FROM sources WHERE id = 1"));
            var countQueries = await QueryAsync(restored, """
                SELECT format('SELECT %L, %L, count(*) FROM ONLY %I.%I', n.nspname, c.relname, n.nspname, c.relname)
                FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
                WHERE c.relkind = 'r' AND n.nspname !~ '^pg_' AND n.nspname <> 'information_schema'
                ORDER BY n.nspname COLLATE "C", c.relname COLLATE "C"
                """);
            var counts = await QueryAsync(restored, countQueries.Split('\n'));
            Assert.Equal(expected, counts.Split('\n'));
        }

        private static ContainerBuilder Database(string image, string password) => new ContainerBuilder(image)
            .WithEnvironment("POSTGRES_USER", "household")
            .WithEnvironment("POSTGRES_PASSWORD", password)
            .WithWaitStrategy(Wait.ForUnixContainer().UntilCommandIsCompleted("pg_isready", "-h", "127.0.0.1", "-U", "household"));

        private static async Task<string> QueryAsync(IContainer database, params string[] commands)
        {
            var result = await database.ExecAsync([
                "psql", "-XAtq", "-v", "ON_ERROR_STOP=1", "-U", "household", "-d", "household",
                .. commands.SelectMany(command => new[] { "-c", command }),
            ], Ct);
            Assert.True(result.ExitCode == 0, result.Stderr);
            return result.Stdout.Trim();
        }
    }

    private ProcessStartInfo PgTool(string command, params string[] arguments)
    {
        var database = new NpgsqlConnectionStringBuilder(Source);
        var start = command == "bash" ? new ProcessStartInfo(command, arguments)
            : new ProcessStartInfo("docker", ["exec", "-i", "-e", "PGPASSWORD", _database.Id, command, "--username", database.Username ?? "", .. arguments]);
        start.Environment["TEST_POSTGRES_ID"] = _database.Id;
        start.Environment["PGHOST"] = database.Host;
        start.Environment["PGPORT"] = $"{database.Port}";
        start.Environment["PGDATABASE"] = database.Database;
        start.Environment["PGUSER"] = database.Username;
        start.Environment["PGPASSWORD"] = database.Password;
        return start;
    }

    private static async Task<(int ExitCode, string Output)> RunAsync(ProcessStartInfo start, Stream? input = null)
    {
        start.RedirectStandardOutput = true;
        start.RedirectStandardError = true;
        start.RedirectStandardInput = true;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Backup test process did not start.");
        try
        {
            var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
            if (input is not null)
            {
                await input.CopyToAsync(process.StandardInput.BaseStream, timeout.Token);
            }
            process.StandardInput.Close();
            await process.WaitForExitAsync(timeout.Token);
            return (process.ExitCode, await stdout + await stderr);
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(CancellationToken.None);
            }
        }
    }

    private static async Task<object?> ExecuteAsync(string database, NpgsqlCommand command)
    {
        await using var ownedCommand = command;
        await using var connection = new NpgsqlConnection(database);
        await connection.OpenAsync(Ct);
        ownedCommand.Connection = connection;
        return await ownedCommand.ExecuteScalarAsync(Ct);
    }

    private JsonDocument ReadJson(string key) => JsonDocument.Parse(File.ReadAllBytes(Path.Combine(Bucket, key)));

    private static string RequiredString(JsonElement element, string property) =>
        element.GetProperty(property).GetString() ?? throw new InvalidOperationException($"Missing string: {property}");

    private void AddCommand(string name, string script)
    {
        if (OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("The Railway worker tests need Linux or macOS.");
        }
        var path = Path.Combine(_sandbox, name);
        File.WriteAllText(path, script);
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

}
