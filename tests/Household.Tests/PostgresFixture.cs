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

    public async ValueTask InitializeAsync() => await _database.StartAsync();

    public ValueTask DisposeAsync() => _database.DisposeAsync();
}
