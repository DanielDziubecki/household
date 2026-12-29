using Npgsql;
using Testcontainers.PostgreSql;
using Xunit;

namespace Household.Tests;

public sealed class PostgresFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _database = new PostgreSqlBuilder("postgres:17-alpine")
        .WithPassword(Guid.NewGuid().ToString("N"))
        .WithCreateParameterModifier(container =>
        {
            var bindings = container.HostConfig?.PortBindings ?? throw new InvalidOperationException("Missing PostgreSQL port binding.");
            bindings["5432/tcp"][0].HostIP = "127.0.0.1";
        })
        .Build();

    public string ConnectionString => _database.GetConnectionString();

    /// <summary>A database of its own; the app creates it when it migrates.</summary>
    public string NewDatabase() => new NpgsqlConnectionStringBuilder(ConnectionString) { Database = $"test_{Guid.NewGuid():N}" }.ConnectionString;

    /// <summary>The same content a backup has. Byte columns are in hex.</summary>
    public async Task<string> DumpAsync(string connectionString)
    {
        var target = new NpgsqlConnectionStringBuilder(connectionString);
        var dump = await _database.ExecAsync(["pg_dump", "--username", target.Username ?? "", target.Database ?? ""], TestContext.Current.CancellationToken);
        Assert.True(dump.ExitCode == 0, dump.Stderr);
        return dump.Stdout;
    }

    public async ValueTask InitializeAsync() => await _database.StartAsync();

    public ValueTask DisposeAsync() => _database.DisposeAsync();
}
