using System.Net;
using Household.Web.Data;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Household.Tests;

public sealed class SourceStorageTests : IClassFixture<PostgresFixture>
{
    private readonly PostgresFixture _postgres;

    public SourceStorageTests(PostgresFixture postgres) => _postgres = postgres;

    [Fact]
    public async Task OriginalFileAndVerbatimNoteRoundTripAtStableLinks()
    {
        using var host = new IntakeHost(_postgres.ConnectionString);
        using var client = host.CreateClient();
        using var scope = host.Services.CreateScope();
        await using var database = IntakeHost.OpenDatabaseAsInventedAccount(scope.ServiceProvider);
        var store = new SourceStore(database);
        var ct = TestContext.Current.CancellationToken;
        var intake = new DateTimeOffset(2026, 12, 1, 21, 18, 30, TimeSpan.Zero);
        byte[] bytes = [0, 100, 222];
        const string note = "  Przegląd pralki\nW piątek.  ";
        var file = await store.SaveAsync(bytes, "image/png", null, intake, ct);
        var text = await store.SaveAsync(null, null, note, intake, ct);

        foreach (var id in new[] { file.Id, text.Id })
        {
            var saved = Assert.IsType<StoredSource>(await store.FindAsync(id, ct));
            Assert.Equal(intake, saved.IntakeAt);
            Assert.Equal(SourceStatus.Pending, saved.Status);
        }

        using var fileResponse = await client.GetAsync(file.Link, ct);
        Assert.Equal(HttpStatusCode.OK, fileResponse.StatusCode);
        Assert.Equal("image/png", fileResponse.Content.Headers.ContentType?.MediaType);
        Assert.Equal(bytes, await fileResponse.Content.ReadAsByteArrayAsync(ct));
        using var noteResponse = await client.GetAsync(text.Link, ct);
        Assert.Equal(HttpStatusCode.OK, noteResponse.StatusCode);
        Assert.Equal("text/plain", noteResponse.Content.Headers.ContentType?.MediaType);
        Assert.Equal(note, await noteResponse.Content.ReadAsStringAsync(ct));
    }

    [Fact]
    public async Task RejectsSourcesWithBothOrNeitherRepresentation()
    {
        using var host = new IntakeHost(_postgres.ConnectionString);
        using var scope = host.Services.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<SourceStore>();
        var ct = TestContext.Current.CancellationToken;
        var intake = DateTimeOffset.UtcNow;

        await Assert.ThrowsAsync<ArgumentException>(() => store.SaveAsync([1], "image/png", "note", intake, ct));
        await Assert.ThrowsAsync<ArgumentException>(() => store.SaveAsync(null, null, null, intake, ct));
    }
}
