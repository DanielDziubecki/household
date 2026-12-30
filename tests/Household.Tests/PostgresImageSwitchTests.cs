using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Volumes;
using Testcontainers.PostgreSql;
using Xunit;

namespace Household.Tests;

public sealed class PostgresImageSwitchTests
{
    private const string Mount = "/var/lib/postgresql/data";
    private const string PlainImage = "postgres:17-alpine";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task PgvectorImageReopensExistingAlpineVolumeWithoutChangingDataOrTextIndex()
    {
        await using var volume = new VolumeBuilder().Build();
        await volume.CreateAsync(Ct);
        var password = Guid.NewGuid().ToString("N");
        await using (var before = Database(PlainImage, volume, password))
        {
            await before.StartAsync(Ct);
            await QueryAsync(before, """
                CREATE EXTENSION amcheck;
                CREATE TABLE sources (id int PRIMARY KEY, title text NOT NULL, original bytea);
                CREATE INDEX sources_title_idx ON sources (title);
                INSERT INTO sources VALUES (1, 'Łódź', decode('0064deff', 'hex')),
                    (2, 'Zamek', NULL), (3, 'Ćwiczenia', NULL), (4, 'Żuraw', NULL), (5, 'Alfa', NULL);
                SELECT bt_index_check('sources_title_idx', true);
                """);
            await before.StopAsync(Ct);
        }

        await using var after = Database(await RailwayImages.PostgresAsync(), volume, password);
        await after.StartAsync(Ct);
        Assert.Equal("17", await QueryAsync(after, "SELECT current_setting('server_version_num')::int / 10000"));
        Assert.Equal("1|Łódź|0064deff\n2|Zamek|\n3|Ćwiczenia|\n4|Żuraw|\n5|Alfa|",
            await QueryAsync(after, "SELECT id, title, encode(original, 'hex') FROM sources ORDER BY id"));
        await QueryAsync(after, "SELECT bt_index_check('sources_title_idx', true)");
        Assert.Equal("5", await QueryAsync(after, """
            BEGIN;
            CREATE EXTENSION vector;
            SELECT '[1,2]'::vector <-> '[4,6]'::vector;
            ROLLBACK;
            """));
        Assert.Equal("0", await QueryAsync(after, "SELECT count(*) FROM pg_extension WHERE extname = 'vector'"));
    }

    private static PostgreSqlContainer Database(string image, IVolume volume, string password) =>
        new PostgreSqlBuilder(image)
            .WithDatabase("household")
            .WithUsername("household")
            .WithPassword(password)
            .WithEnvironment("PGDATA", $"{Mount}/pgdata")
            .WithVolumeMount(volume, Mount)
            .WithCreateParameterModifier(container =>
            {
                var bindings = container.HostConfig?.PortBindings ?? throw new InvalidOperationException("Missing PostgreSQL port binding.");
                bindings["5432/tcp"][0].HostIP = "127.0.0.1";
            })
            .Build();

    private static async Task<string> QueryAsync(PostgreSqlContainer database, string sql)
    {
        var result = await database.ExecAsync([
            "sh", "-c", "PGPASSWORD=\"$POSTGRES_PASSWORD\" exec psql \"$@\"", "psql",
            "-h", "127.0.0.1", "-XAtq", "-v", "ON_ERROR_STOP=1", "-U", "household", "-d", "household", "-c", sql,
        ], Ct);
        Assert.True(result.ExitCode == 0, result.Stderr);
        return result.Stdout.Trim();
    }
}
