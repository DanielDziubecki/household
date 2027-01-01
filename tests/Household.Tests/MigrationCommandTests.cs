using System.Diagnostics;
using Household.Web.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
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
        var tables = await TablesAsync(database);
        Assert.Contains("sources", tables);
        Assert.Contains("mailbox_connections", tables);
        Assert.Contains("ask_usage", tables);
        var history = await MigrationHistoryAsync(database);
        Assert.Contains(history, id => id.EndsWith("_PersistDataProtectionKeys", StringComparison.Ordinal));
        Assert.Contains(history, id => id.EndsWith("_AddSourceOwnership", StringComparison.Ordinal));
        Assert.Single(history, id => id.EndsWith("_AddMailboxConnections", StringComparison.Ordinal));

        var second = await RunAppAsync(database, migrate: true);

        Assert.Equal(0, second.ExitCode);
        Assert.DoesNotContain("Now listening", second.Output, StringComparison.Ordinal);
        Assert.Equal(history, await MigrationHistoryAsync(database));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    [InlineData("not-an-address")]
    [InlineData("other-owner@example.com")]
    public async Task InvalidLegacyOwnerStopsMigrationAndHttpWithoutRevealingValues(string? owner)
    {
        var database = await EmptyDatabaseAsync("invalid_owner");
        try
        {
            foreach (var (migrate, migrateOnStartup) in new[] { (true, true), (false, true), (false, false) })
            {
                var result = await RunAppAsync(database, migrate, configureSignIn: true, owner, migrateOnStartup);

                Assert.Equal(1, result.ExitCode);
                Assert.Contains("Authentication:LegacyOwnerEmail", result.Output, StringComparison.Ordinal);
                Assert.DoesNotContain("startup-address@example.com", result.Output, StringComparison.Ordinal);
                Assert.DoesNotContain("startup-client-marker", result.Output, StringComparison.Ordinal);
                if (!string.IsNullOrWhiteSpace(owner))
                {
                    Assert.DoesNotContain(owner, result.Output, StringComparison.Ordinal);
                }
                Assert.DoesNotContain("Now listening", result.Output, StringComparison.Ordinal);
                Assert.Empty(await TablesAsync(database));
            }
        }
        finally
        {
            await using var connection = new NpgsqlConnection(postgres.ConnectionString);
            await connection.OpenAsync(Ct);
            await using var drop = new NpgsqlCommand("DROP DATABASE invalid_owner WITH (FORCE)", connection);
            await drop.ExecuteNonQueryAsync(Ct);
        }
    }

    [Fact]
    public async Task ExistingAndPreviousBuildItemsBelongPrivatelyToTheConfiguredOwnerWithContentUnchanged()
    {
        var database = await EmptyDatabaseAsync("ownership_upgrade");
        await using (var old = new HouseholdDbContext(new DbContextOptionsBuilder<HouseholdDbContext>().UseNpgsql(database).Options))
        {
            await old.GetService<IMigrator>().MigrateAsync("20261228211151_PersistDataProtectionKeys", Ct);
        }
        var file = Guid.NewGuid();
        var note = Guid.NewGuid();
        var later = Guid.NewGuid();
        byte[] bytes = [0, 137, 80, 255];
        await using var connection = new NpgsqlConnection(database);
        await connection.OpenAsync(Ct);
        await using (var seed = new NpgsqlCommand("""
            INSERT INTO sources ("Id", "Bytes", "MediaType", "Note", "IntakeAt", "Status") VALUES
                (@file, @bytes, 'image/png', NULL, '2026-12-01 10:00:00+00', 'Uncertain'),
                (@note, NULL, NULL, 'Dawna notatka <literal>', '2026-12-02 11:00:00+00', 'Succeeded');
            INSERT INTO item_facts ("SourceId", "TypeName", "Title", "OtherFactsJson") VALUES
                (@file, 'Zdrowie', 'Dawny plik', '{"People":["Marta Testowa"],"Dates":[],"Amounts":[]}'),
                (@note, NULL, 'Dawny kurs', '{"People":[],"Dates":[],"Amounts":[]}');
            INSERT INTO type_suggestions ("SourceId", "Name", "Description") VALUES (@note, 'Dawne kursy', 'Wymyślone kursy i warsztaty.');
            INSERT INTO events ("Id", "SourceId", "Title", "Date") VALUES (gen_random_uuid(), @note, 'Dawne zajęcia', '2026-12-29');
            INSERT INTO payments ("Id", "SourceId", "Title", "Date", "Amount", "Currency", "IsPaid") VALUES
                (gen_random_uuid(), @file, 'Dawna opłata', '2026-12-30', 25, 'PLN', true),
                (gen_random_uuid(), @note, 'Dawna rata', '2026-12-31', 40, 'PLN', false);
            """, connection))
        {
            seed.Parameters.AddWithValue("file", file);
            seed.Parameters.AddWithValue("note", note);
            seed.Parameters.AddWithValue("bytes", bytes);
            await seed.ExecuteNonQueryAsync(Ct);
        }
        var before = await ContentAsync(connection);
        Assert.Equal(8, before.Length);

        Assert.Equal(0, (await RunAppAsync(database, migrate: true)).ExitCode);
        Assert.Equal(before, await ContentAsync(connection));

        await using (var previousBuild = new NpgsqlCommand("""
            INSERT INTO sources ("Id", "Bytes", "MediaType", "Note", "IntakeAt", "Status")
            VALUES (@later, NULL, NULL, 'Notatka z poprzedniej wersji', '2026-12-03 12:00:00+00', 'Pending')
            """, connection))
        {
            previousBuild.Parameters.AddWithValue("later", later);
            await previousBuild.ExecuteNonQueryAsync(Ct);
        }
        var content = await ContentAsync(connection);
        var history = await MigrationHistoryAsync(database);

        Assert.Equal(0, (await RunAppAsync(database, migrate: true)).ExitCode);
        Assert.Equal(content, await ContentAsync(connection));
        Assert.Equal(history, await MigrationHistoryAsync(database));
        await using (var ownership = new NpgsqlCommand("""
            SELECT count(*) FROM sources WHERE "OwnerKey" = 'legacy-owner' AND NOT "IsShared"
            """, connection))
        {
            Assert.Equal(3L, await ownership.ExecuteScalarAsync(Ct));
        }

        var google = new AuthTests.FakeGoogle();
        using var app = OwnerPrivacyTests.CreateHost(database, google);
        using var second = new AuthTests.Browser(app);
        using var owner = new AuthTests.Browser(app);
        await OwnerPrivacyTests.SignInAsync(google, second, "upgrade-second-subject", OwnerPrivacyTests.SecondEmail);
        await OwnerPrivacyTests.SignInAsync(google, owner, "upgrade-owner-subject", IntakeHost.AllowedEmail);

        Assert.Contains("Nic jeszcze nie zapisano", await second.ReadAsync("/items"), StringComparison.Ordinal);
        Assert.DoesNotContain("Dawn", await second.ReadAsync("/"), StringComparison.Ordinal);
        Assert.DoesNotContain("Dawn", await second.ReadAsync("/payments"), StringComparison.Ordinal);
        foreach (var id in new[] { file, note, later })
        {
            using var hidden = await second.GetAsync($"/sources/{id}");
            Assert.Equal(System.Net.HttpStatusCode.NotFound, hidden.StatusCode);
        }
        Assert.Contains("Wszystkie zapisane: 3", await owner.ReadAsync("/items"), StringComparison.Ordinal);
        var home = await owner.ReadAsync("/");
        Assert.Contains("Dawne zajęcia", home, StringComparison.Ordinal);
        Assert.Contains("Dawne kursy", await owner.ReadAsync("/items"), StringComparison.Ordinal);
        Assert.Contains("Dawna rata", await owner.ReadAsync("/payments"), StringComparison.Ordinal);
        Assert.Equal("Notatka z poprzedniej wersji", await owner.ReadAsync($"/sources/{later}"));
        using var original = await owner.GetAsync($"/sources/{file}");
        Assert.Equal(bytes, await original.Content.ReadAsByteArrayAsync(Ct));
        var editPath = $"/items/{file}/edit";
        using var edited = await owner.SendAsync(HomeClient.CorrectionRequest(editPath, await owner.ReadAsync(editPath), new() { ["title"] = "Poprawiony dawny plik" }));
        Assert.Equal($"/items/{file}", edited.Headers.Location?.OriginalString);
        Assert.Contains("Poprawiony dawny plik", await owner.ReadAsync("/items"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task SubscriptionMigrationAddsAndRemovesOnlyItsOwnTable()
    {
        const string previous = "20261229141630_AddMailboxConnections";
        var database = await EmptyDatabaseAsync("push_subscriptions");
        await using var context = new HouseholdDbContext(new DbContextOptionsBuilder<HouseholdDbContext>().UseNpgsql(database).Options);
        var migrator = context.GetService<IMigrator>();
        await migrator.MigrateAsync(previous, Ct);
        await using var connection = new NpgsqlConnection(database);
        await connection.OpenAsync(Ct);
        await using (var seed = new NpgsqlCommand("""
            INSERT INTO sources ("Id", "Note", "IntakeAt", "Status", "OwnerKey", "IsShared") VALUES
                ('11111111-1111-1111-1111-111111111111', 'Wymyślona notatka', '2026-12-01 10:00:00+00', 'Succeeded', 'google:invented-owner', true);
            INSERT INTO item_facts ("SourceId", "Title", "OtherFactsJson") VALUES
                ('11111111-1111-1111-1111-111111111111', 'Wymyślony kurs', '{"People":[],"Dates":[],"Amounts":[]}');
            INSERT INTO events ("Id", "SourceId", "Title", "Date") VALUES
                (gen_random_uuid(), '11111111-1111-1111-1111-111111111111', 'Wymyślone zajęcia', '2026-12-29');
            INSERT INTO payments ("Id", "SourceId", "Title", "Date", "Amount", "Currency", "IsPaid") VALUES
                (gen_random_uuid(), '11111111-1111-1111-1111-111111111111', 'Wymyślona rata', '2026-12-30', 25, 'PLN', true);
            """, connection))
        {
            await seed.ExecuteNonQueryAsync(Ct);
        }
        var content = await ContentAsync(connection);
        Assert.Equal(4, content.Length);
        var columns = await ColumnsAsync(connection);
        var added = Assert.Single(context.Database.GetMigrations(), id => id.EndsWith("_AddPushSubscriptions", StringComparison.Ordinal));

        await migrator.MigrateAsync(added, Ct);

        Assert.False(context.Database.HasPendingModelChanges());
        Assert.Equal(content, await ContentAsync(connection));
        var upgraded = await ColumnsAsync(connection);
        Assert.Empty(columns.Except(upgraded));
        Assert.All(upgraded.Except(columns), column => Assert.StartsWith("push_subscriptions.", column, StringComparison.Ordinal));
        await using (var previousBuild = new NpgsqlCommand("""
            INSERT INTO push_subscriptions ("Endpoint", "AccountKey", "P256dh", "Auth") VALUES
                ('https://push.example.test/upgrade', 'google:invented-owner', 'invented', 'invented');
            """, connection))
        {
            await previousBuild.ExecuteNonQueryAsync(Ct);
        }

        await migrator.MigrateAsync(previous, Ct);

        Assert.Equal(columns, await ColumnsAsync(connection));
        Assert.Equal(content, await ContentAsync(connection));
        await using var ownership = new NpgsqlCommand("""
            SELECT count(*) FROM sources WHERE "OwnerKey" = 'google:invented-owner' AND "IsShared"
            """, connection);
        Assert.Equal(1L, await ownership.ExecuteScalarAsync(Ct));
    }

    [Fact]
    public async Task AlertMigrationBackfillsOnlySharedDatedItemsAndKeepsExistingContentOnUpgradeAndRollback()
    {
        const string previous = "20261229151500_AddPushSubscriptions";
        var database = postgres.NewDatabase();
        await using var context = new HouseholdDbContext(new DbContextOptionsBuilder<HouseholdDbContext>().UseNpgsql(database).Options);
        var migrator = context.GetService<IMigrator>();
        await migrator.MigrateAsync(previous, Ct);
        await using var connection = new NpgsqlConnection(database);
        await connection.OpenAsync(Ct);
        var shared = await SeedBeforeAlertsAsync(connection);
        var before = await ContentAsync(connection);
        var columns = await ColumnsAsync(connection);

        Assert.Equal(0, (await RunAppAsync(database, migrate: true)).ExitCode);

        Assert.Equal(before, await ContentAsync(connection));
        await using (var claimed = new NpgsqlCommand("""
            SELECT "Id" FROM sources WHERE "SharedEventAlertClaimedAt" IS NOT NULL
            """, connection))
        {
            await using var rows = await claimed.ExecuteReaderAsync(Ct);
            Assert.True(await rows.ReadAsync(Ct));
            Assert.Equal(shared, rows.GetGuid(0));
            Assert.False(await rows.ReadAsync(Ct));
        }
        await using (var subscription = new NpgsqlCommand("""
            SELECT "Endpoint", "AccountKey", "P256dh", "Auth", "VerifiedEmail" FROM push_subscriptions
            """, connection))
        {
            await using var rows = await subscription.ExecuteReaderAsync(Ct);
            Assert.True(await rows.ReadAsync(Ct));
            Assert.Equal("https://push.example.test/before-alerts", rows.GetString(0));
            Assert.Equal("google:invented-owner", rows.GetString(1));
            Assert.Equal("invented-point", rows.GetString(2));
            Assert.Equal("invented-auth", rows.GetString(3));
            Assert.True(await rows.IsDBNullAsync(4, Ct));
            Assert.False(await rows.ReadAsync(Ct));
        }

        await migrator.MigrateAsync(previous, Ct);
        Assert.Equal(columns, await ColumnsAsync(connection));
        Assert.Equal(before, await ContentAsync(connection));
    }

    [Fact]
    public async Task ReminderMigrationKeepsBrowsersOptedInAcceptsTheOldInsertAndRefusesASecondClaimAndRollsBack()
    {
        const string previous = "20261229180549_AddSharedEventAlerts";
        var database = postgres.NewDatabase();
        await using var context = new HouseholdDbContext(new DbContextOptionsBuilder<HouseholdDbContext>().UseNpgsql(database).Options);
        var migrator = context.GetService<IMigrator>();
        await migrator.MigrateAsync(previous, Ct);
        await using var connection = new NpgsqlConnection(database);
        await connection.OpenAsync(Ct);
        await SeedBeforeAlertsAsync(connection);
        var content = await ContentAsync(connection);
        var browsers = await BrowsersAsync(connection);
        var columns = await ColumnsAsync(connection);

        Assert.Equal(0, (await RunAppAsync(database, migrate: true)).ExitCode);

        Assert.Equal(content, await ContentAsync(connection));
        await using var oldInsert = new NpgsqlCommand("""
            INSERT INTO push_subscriptions ("Endpoint", "AccountKey", "P256dh", "Auth", "VerifiedEmail")
            VALUES ('https://push.example.test/old-app', 'google:invented-owner', 'invented-point', 'invented-auth', 'ola@example.test')
            """, connection);
        await oldInsert.ExecuteNonQueryAsync(Ct);
        Assert.Equal(2, await context.PushSubscriptions.CountAsync(row => row.RemindersEnabled, Ct));
        await using var claim = new NpgsqlCommand("""
            INSERT INTO reminder_claims ("AccountKey", "SendDate") VALUES ('google:invented-owner', '2027-01-18')
            """, connection);
        await claim.ExecuteNonQueryAsync(Ct);
        var duplicate = await Assert.ThrowsAsync<PostgresException>(() => claim.ExecuteNonQueryAsync(Ct));
        Assert.Equal(PostgresErrorCodes.UniqueViolation, duplicate.SqlState);
        await context.PushSubscriptions.Where(row => row.Endpoint == "https://push.example.test/old-app").ExecuteDeleteAsync(Ct);

        await migrator.MigrateAsync(previous, Ct);
        Assert.Equal(columns, await ColumnsAsync(connection));
        Assert.Equal(content, await ContentAsync(connection));
        Assert.Equal(browsers, await BrowsersAsync(connection));
    }

    [Fact]
    public async Task EventEndDateMigrationAddsOnlyOneNullableDateAndKeepsThePreviousBuildWorking()
    {
        const string previous = "20261229212500_AddDayBeforeReminders";
        var database = postgres.NewDatabase();
        await using var context = new HouseholdDbContext(new DbContextOptionsBuilder<HouseholdDbContext>().UseNpgsql(database).Options);
        var migrator = context.GetService<IMigrator>();
        await migrator.MigrateAsync(previous, Ct);
        await using var connection = new NpgsqlConnection(database);
        await connection.OpenAsync(Ct);
        await SeedBeforeAlertsAsync(connection);
        var content = await ContentAsync(connection);
        var columns = await ColumnsAsync(connection);
        var rules = await EventRulesAsync(connection);

        var added = Assert.Single(context.Database.GetMigrations(), id => id.EndsWith("_AddEventEndDate", StringComparison.Ordinal));
        await migrator.MigrateAsync(added, Ct);

        Assert.False(context.Database.HasPendingModelChanges());
        Assert.Equal(content, await ContentAsync(connection));
        var upgraded = await ColumnsAsync(connection);
        Assert.Empty(columns.Except(upgraded));
        Assert.Equal("events.EndDate date YES", Assert.Single(upgraded.Except(columns)));
        // Defaults, constraints and indexes of the table: the new column brings none.
        Assert.Equal(rules, await EventRulesAsync(connection));

        await using (var previousInsert = new NpgsqlCommand("""
            INSERT INTO events ("Id", "SourceId", "Title", "Date", "Time", "DateReason")
            SELECT '22222222-2222-2222-2222-222222222222', "Id", 'Zajęcia z poprzedniej wersji', '2026-12-30', '10:30', NULL FROM sources LIMIT 1
            """, connection))
        {
            Assert.Equal(1, await previousInsert.ExecuteNonQueryAsync(Ct));
        }
        await using (var withoutEnd = new NpgsqlCommand("""SELECT count(*) FROM events WHERE "EndDate" IS NULL""", connection))
        {
            Assert.Equal(4L, await withoutEnd.ExecuteScalarAsync(Ct));
        }
        await using (var end = new NpgsqlCommand("""
            UPDATE events SET "EndDate" = '2027-01-02' WHERE "Id" = '22222222-2222-2222-2222-222222222222'
            """, connection))
        {
            await end.ExecuteNonQueryAsync(Ct);
        }
        await using (var previousUpdate = new NpgsqlCommand("""
            UPDATE events SET "Title" = 'Zmienione zajęcia', "Date" = '2026-12-31', "Time" = NULL, "DateReason" = NULL
            WHERE "Id" = '22222222-2222-2222-2222-222222222222'
            """, connection))
        {
            Assert.Equal(1, await previousUpdate.ExecuteNonQueryAsync(Ct));
        }
        await using (var previousRead = new NpgsqlCommand("""
            SELECT "Id", "SourceId", "Title", "Date", "Time", "DateReason", "EndDate" FROM events
            WHERE "Id" = '22222222-2222-2222-2222-222222222222'
            """, connection))
        {
            await using var rows = await previousRead.ExecuteReaderAsync(Ct);
            Assert.True(await rows.ReadAsync(Ct));
            Assert.Equal("Zmienione zajęcia", rows.GetString(2));
            Assert.Equal(new DateOnly(2026, 12, 31), await rows.GetFieldValueAsync<DateOnly>(3, Ct));
            Assert.True(await rows.IsDBNullAsync(4, Ct));
            Assert.Equal(new DateOnly(2027, 1, 2), await rows.GetFieldValueAsync<DateOnly>(6, Ct));
        }
        content = await ContentAsync(connection);

        await migrator.MigrateAsync(previous, Ct);

        Assert.Equal(columns, await ColumnsAsync(connection));
        Assert.Equal(rules, await EventRulesAsync(connection));
        Assert.Equal(content, await ContentAsync(connection));
    }

    private static async Task<string[]> EventRulesAsync(NpgsqlConnection connection)
    {
        await using var command = new NpgsqlCommand("""
            SELECT 'default ' || column_name || ' ' || column_default AS rule FROM information_schema.columns
                WHERE table_name = 'events' AND column_default IS NOT NULL
            UNION ALL SELECT conname || ' ' || pg_get_constraintdef(oid) FROM pg_constraint WHERE conrelid = 'events'::regclass
            UNION ALL SELECT indexdef FROM pg_indexes WHERE tablename = 'events'
            ORDER BY rule
            """, connection);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var rows = new List<string>();
        while (await reader.ReadAsync(Ct))
        {
            rows.Add(reader.GetString(0));
        }
        return [.. rows];
    }

    [Fact]
    public async Task LinkNoteMigrationAddsOnlyNullablePageColumnsAndRollsBackWithoutTouchingSavedItems()
    {
        const string previous = "20261230082500_AddEventEndDate";
        var database = postgres.NewDatabase();
        await using var context = new HouseholdDbContext(new DbContextOptionsBuilder<HouseholdDbContext>().UseNpgsql(database).Options);
        var migrator = context.GetService<IMigrator>();
        await migrator.MigrateAsync(previous, Ct);
        await using var connection = new NpgsqlConnection(database);
        await connection.OpenAsync(Ct);
        await using (var seed = new NpgsqlCommand("""
            INSERT INTO sources ("Id", "Bytes", "MediaType", "Note", "IntakeAt", "Status", "OwnerKey", "IsShared") VALUES
                ('11111111-1111-1111-1111-111111111111', NULL, NULL, 'Notatka https://dawna.example/', '2026-12-01 10:00:00+00', 'Succeeded', 'google:invented-owner', true),
                ('22222222-2222-2222-2222-222222222222', '\x0089ff', 'image/png', NULL, '2026-12-02 10:00:00+00', 'InvalidOutput', 'google:invented-second', false);
            INSERT INTO item_facts ("SourceId", "Title", "OtherFactsJson") VALUES
                ('11111111-1111-1111-1111-111111111111', 'Wymyślony kurs', '{"People":[],"Dates":[],"Amounts":[]}');
            INSERT INTO events ("Id", "SourceId", "Title", "Date") VALUES
                (gen_random_uuid(), '11111111-1111-1111-1111-111111111111', 'Wymyślone zajęcia', '2026-12-29');
            INSERT INTO payments ("Id", "SourceId", "Title", "Date", "Amount", "Currency", "IsPaid") VALUES
                (gen_random_uuid(), '11111111-1111-1111-1111-111111111111', 'Wymyślona rata', '2026-12-30', 25, 'PLN', true);
            """, connection))
        {
            await seed.ExecuteNonQueryAsync(Ct);
        }
        var content = await ContentAsync(connection);
        Assert.Equal(5, content.Length);
        var ownership = await OwnershipAsync(connection);
        var columns = await ColumnsAsync(connection);

        await migrator.MigrateAsync("20261230094500_AddLinkNotePageSnapshot", Ct);

        Assert.Equal(["sources.LinkAddress text YES", "sources.PageFailure text YES", "sources.PageOutcome text YES", "sources.PageText text YES"],
            (await ColumnsAsync(connection)).Except(columns).Order(StringComparer.Ordinal));
        Assert.Equal(content, await ContentAsync(connection));
        Assert.Equal(ownership, await OwnershipAsync(connection));
        await using (var empty = new NpgsqlCommand("""
            SELECT count(*) FROM sources WHERE num_nonnulls("LinkAddress", "PageOutcome", "PageText", "PageFailure") = 0
            """, connection))
        {
            Assert.Equal(2L, await empty.ExecuteScalarAsync(Ct));
        }
        // A page's address and text are no original of their own.
        await using (var invalid = new NpgsqlCommand("""
            INSERT INTO sources ("Id", "IntakeAt", "Status", "LinkAddress", "PageOutcome", "PageText")
            VALUES (gen_random_uuid(), '2026-12-03 10:00:00+00', 'Pending', 'https://nowa.example/', 'Read', 'Tekst strony')
            """, connection))
        {
            var refused = await Assert.ThrowsAsync<PostgresException>(() => invalid.ExecuteNonQueryAsync(Ct));
            Assert.Equal("source_has_one_representation", refused.ConstraintName);
        }

        await migrator.MigrateAsync(previous, Ct);

        Assert.Equal(columns, await ColumnsAsync(connection));
        Assert.Equal(content, await ContentAsync(connection));
        Assert.Equal(ownership, await OwnershipAsync(connection));
    }

    [Fact]
    public async Task AskUsageMigrationAddsOnlyTheContentFreeLedgerAndPreservesSavedPages()
    {
        const string previous = "20261230094500_AddLinkNotePageSnapshot";
        var database = postgres.NewDatabase();
        await using var context = new HouseholdDbContext(new DbContextOptionsBuilder<HouseholdDbContext>().UseNpgsql(database).Options);
        var migrator = context.GetService<IMigrator>();
        await migrator.MigrateAsync(previous, Ct);
        await using var connection = new NpgsqlConnection(database);
        await connection.OpenAsync(Ct);
        await using (var seed = new NpgsqlCommand("""
            INSERT INTO sources ("Id", "Note", "IntakeAt", "Status", "OwnerKey", "IsShared", "LinkAddress", "PageOutcome", "PageText")
            VALUES (gen_random_uuid(), 'Wymyślona notatka', '2026-12-01 10:00:00+00', 'Succeeded', 'google:invented-owner', true,
                'https://workshop.example/test', 'Read', 'Wymyślony zapis strony');
            """, connection))
        {
            Assert.Equal(1, await seed.ExecuteNonQueryAsync(Ct));
        }
        await using var read = new NpgsqlCommand("SELECT to_jsonb(s)::text FROM sources s", connection);
        var source = Assert.IsType<string>(await read.ExecuteScalarAsync(Ct));
        var columns = await ColumnsAsync(connection);
        var added = Assert.Single(context.Database.GetMigrations(), id => id.EndsWith("_AddAskUsage", StringComparison.Ordinal));

        await migrator.MigrateAsync(added, Ct);
        await migrator.MigrateAsync(added, Ct);

        Assert.Single(await MigrationHistoryAsync(database), id => id == added);
        var upgraded = await ColumnsAsync(connection);
        Assert.Empty(columns.Except(upgraded));
        Assert.Equal(["ask_usage.Day date NO", "ask_usage.Id uuid NO", "ask_usage.Operation integer NO", "ask_usage.ReportedCost numeric YES"],
            upgraded.Except(columns).Order(StringComparer.Ordinal));
        Assert.Equal(source, Assert.IsType<string>(await read.ExecuteScalarAsync(Ct)));

        await migrator.MigrateAsync(previous, Ct);

        Assert.Equal(columns, await ColumnsAsync(connection));
        Assert.Equal(source, Assert.IsType<string>(await read.ExecuteScalarAsync(Ct)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PgvectorAndSavedAnswerUpgradeAndRerunPreserveOriginalTextAndRollbackKeepsTheExtension(bool preinstalled)
    {
        const string previous = "20261230174907_AddAskUsage";
        const string vector = "20261231120000_AddPgvectorSearchChunks";
        const string savedAnswers = "20261231130000_AddSavedAnswers";
        const string fileText = "20261231140000_AddAskFileText";
        var database = postgres.NewDatabase();
        await using var context = new HouseholdDbContext(new DbContextOptionsBuilder<HouseholdDbContext>().UseNpgsql(database).Options);
        var migrator = context.GetService<IMigrator>();
        await migrator.MigrateAsync(previous, Ct);
        await using var connection = new NpgsqlConnection(database);
        await connection.OpenAsync(Ct);
        if (preinstalled)
        {
            await using var install = new NpgsqlCommand("CREATE EXTENSION vector", connection);
            await install.ExecuteNonQueryAsync(Ct);
        }
        var id = Guid.NewGuid();
        await using var seed = new NpgsqlCommand("""
            INSERT INTO sources ("Id", "Note", "IntakeAt", "Status", "LinkAddress", "PageOutcome", "PageText")
            VALUES (@id, 'Notatka: żółta łódź', now(), 'Succeeded', 'https://workshop.example/test', 'Read', E'Rozkład\nPoniedziałek');
            """, connection);
        seed.Parameters.AddWithValue("id", id);
        await seed.ExecuteNonQueryAsync(Ct);
        await using var read = new NpgsqlCommand("""SELECT "Note", "PageText" FROM sources WHERE "Id" = @id""", connection);
        read.Parameters.AddWithValue("id", id);
        async Task AssertOriginalAsync()
        {
            await using var rows = await read.ExecuteReaderAsync(Ct);
            Assert.True(await rows.ReadAsync(Ct));
            Assert.Equal("Notatka: żółta łódź", rows.GetString(0));
            Assert.Equal("Rozkład\nPoniedziałek", rows.GetString(1));
        }
        await using var extension = new NpgsqlCommand("SELECT EXISTS (SELECT FROM pg_extension WHERE extname = 'vector')", connection);
        await AssertOriginalAsync();
        var before = await MigrationHistoryAsync(database);

        Assert.Equal(0, (await RunAppAsync(database, migrate: true)).ExitCode);

        var tables = await TablesAsync(database);
        Assert.Contains("ask_search_chunks", tables);
        Assert.Contains("saved_answer_citations", tables);
        Assert.Contains("ask_file_texts", tables);
        Assert.Contains("ask_file_replaced_values", tables);
        Assert.Equal(true, await extension.ExecuteScalarAsync(Ct));
        Assert.False(context.Database.HasPendingModelChanges());
        var upgraded = await MigrationHistoryAsync(database);
        Assert.Equal([.. before, vector, savedAnswers, fileText], upgraded);
        await AssertOriginalAsync();
        Assert.Equal(0, (await RunAppAsync(database, migrate: true)).ExitCode);
        Assert.Equal(upgraded, await MigrationHistoryAsync(database));
        await AssertOriginalAsync();

        await migrator.MigrateAsync(savedAnswers, Ct);

        tables = await TablesAsync(database);
        Assert.Contains("saved_answer_citations", tables);
        Assert.DoesNotContain("ask_file_texts", tables);
        Assert.DoesNotContain("ask_file_replaced_values", tables);
        await AssertOriginalAsync();

        await migrator.MigrateAsync(vector, Ct);

        tables = await TablesAsync(database);
        Assert.Contains("ask_search_chunks", tables);
        Assert.DoesNotContain("saved_answer_citations", tables);
        var withoutSavedAnswers = await MigrationHistoryAsync(database);
        Assert.Equal([.. before, vector], withoutSavedAnswers);
        await AssertOriginalAsync();

        await migrator.MigrateAsync(previous, Ct);

        Assert.DoesNotContain("ask_search_chunks", await TablesAsync(database));
        Assert.Equal(before, await MigrationHistoryAsync(database));
        if (preinstalled)
        {
            Assert.Equal(true, await extension.ExecuteScalarAsync(Ct));
        }
        await AssertOriginalAsync();
    }

    private static async Task<string?> OwnershipAsync(NpgsqlConnection connection)
    {
        await using var command = new NpgsqlCommand("""
            SELECT string_agg("Id" || ' ' || "OwnerKey" || ' ' || "IsShared", ',' ORDER BY "Id") FROM sources
            """, connection);
        return await command.ExecuteScalarAsync(Ct) as string;
    }

    private static async Task<string?> BrowsersAsync(NpgsqlConnection connection)
    {
        await using var command = new NpgsqlCommand("SELECT jsonb_agg(to_jsonb(p))::text FROM push_subscriptions p", connection);
        return await command.ExecuteScalarAsync(Ct) as string;
    }

    internal static async Task<Guid> SeedBeforeAlertsAsync(NpgsqlConnection connection)
    {
        var privateDated = Guid.NewGuid();
        var sharedUndated = Guid.NewGuid();
        var sharedDated = Guid.NewGuid();
        await using var seed = new NpgsqlCommand("""
            INSERT INTO sources ("Id", "Note", "IntakeAt", "Status", "IsShared") VALUES
                (@private, 'Dawne prywatne zajęcia', '2026-12-01 10:00:00+00', 'Pending', false),
                (@undated, 'Dawne zajęcia bez daty', '2026-12-01 10:00:00+00', 'Pending', true),
                (@shared, 'Dawne zajęcia z datą', '2026-12-01 10:00:00+00', 'Pending', true);
            INSERT INTO events ("Id", "SourceId", "Title", "Date") VALUES
                (gen_random_uuid(), @private, 'Prywatne zajęcia', '2026-12-29'),
                (gen_random_uuid(), @undated, 'Zajęcia bez daty', NULL),
                (gen_random_uuid(), @shared, 'Wspólne zajęcia', '2026-12-29');
            INSERT INTO push_subscriptions ("Endpoint", "AccountKey", "P256dh", "Auth") VALUES
                ('https://push.example.test/before-alerts', 'google:invented-owner', 'invented-point', 'invented-auth');
            """, connection);
        seed.Parameters.AddWithValue("private", privateDated);
        seed.Parameters.AddWithValue("undated", sharedUndated);
        seed.Parameters.AddWithValue("shared", sharedDated);
        await seed.ExecuteNonQueryAsync(Ct);
        return sharedDated;
    }

    private static async Task<string[]> ColumnsAsync(NpgsqlConnection connection)
    {
        await using var command = new NpgsqlCommand("""
            SELECT table_name || '.' || column_name || ' ' || data_type || ' ' || is_nullable FROM information_schema.columns
            WHERE table_schema = 'public' ORDER BY 1
            """, connection);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var rows = new List<string>();
        while (await reader.ReadAsync(Ct))
        {
            rows.Add(reader.GetString(0));
        }
        return [.. rows];
    }

    /// <summary>Household content without ownership, delivery metadata and events' last days.</summary>
    private static async Task<string[]> ContentAsync(NpgsqlConnection connection)
    {
        await using var command = new NpgsqlCommand("""
            SELECT (to_jsonb(s) - 'OwnerKey' - 'IsShared' - 'SharedEventAlertClaimedAt'
                - 'LinkAddress' - 'PageOutcome' - 'PageText' - 'PageFailure')::text AS content FROM sources s
            UNION ALL SELECT to_jsonb(i)::text FROM item_facts i
            UNION ALL SELECT to_jsonb(t)::text FROM type_suggestions t
            UNION ALL SELECT (to_jsonb(e) - 'EndDate')::text FROM events e
            UNION ALL SELECT to_jsonb(p)::text FROM payments p
            ORDER BY content
            """, connection);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var rows = new List<string>();
        while (await reader.ReadAsync(Ct))
        {
            rows.Add(reader.GetString(0));
        }
        return [.. rows];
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
            "invalid_owner" => new NpgsqlCommand("CREATE DATABASE invalid_owner", connection),
            "ownership_upgrade" => new NpgsqlCommand("CREATE DATABASE ownership_upgrade", connection),
            "command_success" => new NpgsqlCommand("CREATE DATABASE command_success", connection),
            "command_conflict" => new NpgsqlCommand("CREATE DATABASE command_conflict", connection),
            "startup_no_migration" => new NpgsqlCommand("CREATE DATABASE startup_no_migration", connection),
            "push_subscriptions" => new NpgsqlCommand("CREATE DATABASE push_subscriptions", connection),
            "startup_default" => new NpgsqlCommand("CREATE DATABASE startup_default", connection),
            _ => throw new ArgumentOutOfRangeException(nameof(name)),
        };
        await create.ExecuteNonQueryAsync(Ct);
        return new NpgsqlConnectionStringBuilder(postgres.ConnectionString) { Database = name, Pooling = name != "invalid_owner" }.ConnectionString;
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

    private static async Task<(int ExitCode, string Output)> RunAppAsync(string database, bool migrate, bool configureSignIn = false, string? owner = "STARTUP-ADDRESS@example.com", bool migrateOnStartup = true)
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
        start.Environment["Authentication__AllowedEmails"] = "startup-address@example.com";
        start.Environment["Database__MigrateOnStartup"] = migrateOnStartup.ToString();
        start.Environment.Remove("Authentication__LegacyOwnerEmail");
        if (owner is not null)
        {
            start.Environment["Authentication__LegacyOwnerEmail"] = owner;
        }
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
