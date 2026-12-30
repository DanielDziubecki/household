using Npgsql;
using Testcontainers.PostgreSql;
using Xunit;

namespace Household.Tests;

public sealed class PostgresFixture : IAsyncLifetime
{
    private PostgreSqlContainer? _database;
    private PostgreSqlContainer Database => _database ?? throw new InvalidOperationException("PostgreSQL fixture has not been started.");

    public string ConnectionString => Database.GetConnectionString();

    /// <summary>A database of its own; the app creates it when it migrates.</summary>
    public string NewDatabase() => new NpgsqlConnectionStringBuilder(ConnectionString) { Database = $"test_{Guid.NewGuid():N}" }.ConnectionString;

    /// <summary>The same content a backup has. Byte columns are in hex.</summary>
    public async Task<string> DumpAsync(string connectionString)
    {
        var target = new NpgsqlConnectionStringBuilder(connectionString);
        var dump = await Database.ExecAsync(["pg_dump", "--username", target.Username ?? "", target.Database ?? ""], TestContext.Current.CancellationToken);
        Assert.True(dump.ExitCode == 0, dump.Stderr);
        return dump.Stdout;
    }

    public async ValueTask InitializeAsync()
    {
        _database = new PostgreSqlBuilder(await RailwayImages.PostgresAsync())
            .WithPassword(Guid.NewGuid().ToString("N"))
            .WithCreateParameterModifier(container =>
            {
                var bindings = container.HostConfig?.PortBindings ?? throw new InvalidOperationException("Missing PostgreSQL port binding.");
                bindings["5432/tcp"][0].HostIP = "127.0.0.1";
            })
            .Build();
        await _database.StartAsync();
    }

    public async ValueTask DisposeAsync()
    {
        if (_database is not null)
        {
            await _database.DisposeAsync();
        }
    }
}
