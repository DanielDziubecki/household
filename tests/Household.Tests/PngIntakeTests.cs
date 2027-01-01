using System.Text.Encodings.Web;
using System.Text.RegularExpressions;
using Household.Web.Data;
using Household.Web.Extraction;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Household.Tests;

public sealed class PngIntakeTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task KeylessPngSubmissionPersistsOneEventAndOriginalAcrossHostRestart()
    {
        var ct = TestContext.Current.CancellationToken;
        var bytes = await File.ReadAllBytesAsync(HomeClient.FixturePath("image.png"), ct);
        var intake = new DateTimeOffset(2026, 12, 1, 23, 18, 30, TimeSpan.Zero);
        string link;
        Guid sourceId;
        using (var first = new IntakeHost(postgres.ConnectionString, services =>
        {
            services.AddSingleton<TimeProvider>(new FixedClock(intake));
            services.AddSingleton<IEventExtractor>(new InventedExtractor());
        }))
        using (var client = first.CreateClient())
        {
            var uploaded = await HomeClient.UploadAsync(client, bytes, "not-a-png.bin", ct);
            Assert.Contains("Zapisano: Kontrola pralki", uploaded, StringComparison.Ordinal);
            sourceId = HomeClient.ItemId(uploaded);
            link = $"/sources/{sourceId:D}";
        }

        using var restarted = new IntakeHost(postgres.ConnectionString, services =>
            services.AddSingleton<TimeProvider>(new FixedClock(intake.AddMinutes(1))));
        using var restartedClient = restarted.CreateClient();
        var home = await restartedClient.GetStringAsync(new Uri("/", UriKind.Relative), ct);
        Assert.Contains("<h3>Kontrola pralki</h3>", home, StringComparison.Ordinal);
        Assert.Single(Regex.Matches(home, $"href=\"/items/{sourceId:D}\"", RegexOptions.None, TimeSpan.FromSeconds(1)));
        Assert.Contains("2026-12-09T17:00", home, StringComparison.Ordinal);
        Assert.Contains($"href=\"{HtmlEncoder.Default.Encode(link)}\"", await restartedClient.GetStringAsync(new Uri($"/items/{sourceId:D}", UriKind.Relative), ct), StringComparison.Ordinal);
        using var original = await restartedClient.GetAsync(new Uri(link, UriKind.Relative), ct);
        Assert.Equal("image/png", original.Content.Headers.ContentType?.MediaType);
        Assert.Equal(bytes, await original.Content.ReadAsByteArrayAsync(ct));
        using var scope = restarted.Services.CreateScope();
        var saved = await scope.ServiceProvider.GetRequiredService<HouseholdDbContext>().Sources.IgnoreQueryFilters().SingleAsync(source => source.Id == sourceId, ct);
        Assert.Equal(intake, saved.IntakeAt);
        Assert.Equal(SourceStatus.Succeeded, saved.Status);
    }

    private sealed class FixedClock(DateTimeOffset intake) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => intake;
    }

    private sealed class InventedExtractor : IEventExtractor
    {
        public Task<ExtractionResult> ExtractAsync(byte[] bytes, string mediaType, DateOnly intakeDay, TypeCatalog catalog, CancellationToken cancellationToken) =>
            Task.FromResult(new ExtractionResult(SourceStatus.Succeeded, new ExtractedItem("Dom i naprawy", null, "Kontrola pralki", null, [], [], [],
                [new("Kontrola pralki", new DateOnly(2026, 12, 9), new TimeOnly(17, 0), null)], [])));
    }
}
