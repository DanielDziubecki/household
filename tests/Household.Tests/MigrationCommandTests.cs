using System.Diagnostics;
using Npgsql;
using Xunit;

namespace Household.Tests;

public sealed class MigrationCommandTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task MigrationCommandCreatesSchemaWithoutSignInOrHttpAndReappliesNothing()
    {
        var database = await EmptyDatabaseAsync("command_success");

        var first = await RunAppAsync(database, migrate: true);

        Assert.Equal(0, first.ExitCode);
        Assert.DoesNotContain("Now listening", first.Output, StringComparison.Ordinal);
        Assert.Contains("sources", await TablesAsync(database));
        var history = await MigrationHistoryAsync(database);
        Assert.Contains(history, id => id.EndsWith("_PersistDataProtectionKeys", StringComparison.Ordinal));

        var second = await RunAppAsync(database, migrate: true);

        Assert.Equal(0, second.ExitCode);
        Assert.DoesNotContain("Now listening", second.Output, StringComparison.Ordinal);
        Assert.Equal(history, await MigrationHistoryAsync(database));
    }

    [Theory]
    [InlineData("conflicting table")]
    [InlineData("wrong password")]
    [InlineData("unreachable host")]
    public async Task MigrationFailurePrintsOnlyAFixedDiagnostic(string failure)
    {
        var database = failure switch
        {
            "conflicting table" => await DatabaseWithConflictingTableAsync(),
            "wrong password" => new NpgsqlConnectionStringBuilder(postgres.ConnectionString) { Password = Guid.NewGuid().ToString("N") }.ConnectionString,
            _ => UnreachableDatabase,
        };

        var result = await RunAppAsync(database, migrate: true);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal("Household database migration failed.", result.Output.Trim());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StartupFailureReportsNoDetailsForAnUnreachableDatabaseOrMissingSignIn(bool configureSignIn)
    {
        var result = await RunAppAsync(UnreachableDatabase, migrate: false, configureSignIn: configureSignIn);

        Assert.Equal(1, result.ExitCode);
        if (configureSignIn)
        {
            Assert.Equal("Household startup failed.", result.Output.Trim());
        }
        else
        {
            Assert.StartsWith("Household cannot start without sign-in. Missing or empty settings: Authentication:Google:ClientId", result.Output, StringComparison.Ordinal);
            Assert.DoesNotContain("Exception", result.Output, StringComparison.Ordinal);
            Assert.Single(result.Output.Trim().Split('\n'));
        }
    }

    [Fact]
    public async Task StartingWithMigrationsOffServesHealthWithoutCreatingTables()
    {
        var database = await EmptyDatabaseAsync("startup_no_migration");
        using var app = new IntakeHost(database, settings: new Dictionary<string, string?> { ["Database:MigrateOnStartup"] = "false" }, realSignIn: true);
        using var browser = app.CreateClient();

        using var health = await browser.GetAsync(new Uri("/health", UriKind.Relative), Ct);

        Assert.Equal(System.Net.HttpStatusCode.OK, health.StatusCode);
        Assert.Empty(await TablesAsync(database));
    }

    [Fact]
    public async Task StartingWithoutAMigrationOverrideInitializesTheDatabase()
    {
        var database = await EmptyDatabaseAsync("startup_default");
        using var app = new IntakeHost(database, realSignIn: true);
        using var browser = app.CreateClient();

        using var health = await browser.GetAsync(new Uri("/health", UriKind.Relative), Ct);

        Assert.Equal(System.Net.HttpStatusCode.OK, health.StatusCode);
        Assert.Contains("sources", await TablesAsync(database));
    }

    private static string UnreachableDatabase => "Host=127.0.0.1;Port=1;Database=unreachable-marker;Username=invented;Timeout=2";

    private async Task<string> DatabaseWithConflictingTableAsync()
    {
        var database = await EmptyDatabaseAsync("command_conflict");
        await using var connection = new NpgsqlConnection(database);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("CREATE TABLE sources (note text); INSERT INTO sources VALUES ('stored-marker');", connection);
        await command.ExecuteNonQueryAsync(Ct);
        return database;
    }

    private async Task<string> EmptyDatabaseAsync(string name)
    {
        await using var connection = new NpgsqlConnection(postgres.ConnectionString);
        await connection.OpenAsync(Ct);
        await using var create = name switch
        {
            "command_success" => new NpgsqlCommand("CREATE DATABASE command_success", connection),
            "command_conflict" => new NpgsqlCommand("CREATE DATABASE command_conflict", connection),
            "startup_no_migration" => new NpgsqlCommand("CREATE DATABASE startup_no_migration", connection),
            "startup_default" => new NpgsqlCommand("CREATE DATABASE startup_default", connection),
            _ => throw new ArgumentOutOfRangeException(nameof(name)),
        };
        await create.ExecuteNonQueryAsync(Ct);
        return new NpgsqlConnectionStringBuilder(postgres.ConnectionString) { Database = name }.ConnectionString;
    }

    private static Task<string[]> TablesAsync(string database) => ReadStringsAsync(database, history: false);

    private static Task<string[]> MigrationHistoryAsync(string database) => ReadStringsAsync(database, history: true);

    private static async Task<string[]> ReadStringsAsync(string database, bool history)
    {
        await using var connection = new NpgsqlConnection(database);
        await connection.OpenAsync(Ct);
        await using var command = history
            ? new NpgsqlCommand("SELECT \"MigrationId\" FROM \"__EFMigrationsHistory\" ORDER BY \"MigrationId\"", connection)
            : new NpgsqlCommand("SELECT table_name FROM information_schema.tables WHERE table_schema = 'public' ORDER BY table_name", connection);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var rows = new List<string>();
        while (await reader.ReadAsync(Ct))
        {
            rows.Add(reader.GetString(0));
        }
        return [.. rows];
    }

    private static async Task<(int ExitCode, string Output)> RunAppAsync(string database, bool migrate, bool configureSignIn = false)
    {
        var start = new ProcessStartInfo("dotnet", migrate ? [typeof(Program).Assembly.Location, "--migrate"] : [typeof(Program).Assembly.Location])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = AppContext.BaseDirectory,
        };
        start.Environment["DOTNET_ENVIRONMENT"] = "Production";
        start.Environment["ASPNETCORE_ENVIRONMENT"] = "Production";
        start.Environment["ASPNETCORE_URLS"] = "http://127.0.0.1:0";
        start.Environment["Logging__LogLevel__Microsoft.Hosting.Lifetime"] = "Information";
        start.Environment["ConnectionStrings__Household"] = database;
        start.Environment["Authentication__Google__ClientId"] = configureSignIn ? "startup-client-marker" : "";
        start.Environment["Authentication__Google__ClientSecret"] = configureSignIn ? Guid.NewGuid().ToString("N") : "";
        start.Environment["Authentication__AllowedEmails"] = configureSignIn ? "startup-address@example.com" : "";
        using var process = Process.Start(start) ?? throw new InvalidOperationException("The app process did not start.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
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
}
