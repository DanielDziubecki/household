using Household.Web.Calendar;
using Household.Web.Data;
using Household.Web.Extraction;
using Microsoft.EntityFrameworkCore;

namespace Household.Web.Ask;

internal sealed partial class FileTextWorker(IServiceScopeFactory scopes, TimeProvider clock, ILogger<FileTextWorker> logger) : BackgroundService
{
    private const int BatchSize = 5;

    [LoggerMessage(Level = LogLevel.Warning, Message = "Ask file reading pass failed.")]
    private static partial void PassFailed(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Ask could not read one file.")]
    private static partial void FileFailed(ILogger logger);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var recover = true;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                if (recover)
                {
                    var database = scope.ServiceProvider.GetRequiredService<HouseholdDbContext>();
                    // A marker can outlive the process, but sending its original again would spend another request.
                    await database.AskFileTexts.IgnoreQueryFilters().Where(file => file.Outcome == FileTextOutcome.Reading)
                        .ExecuteUpdateAsync(set => set.SetProperty(file => file.Outcome, FileTextOutcome.Interrupted), stoppingToken);
                    recover = false;
                }
                await RunPassAsync(scope.ServiceProvider, stoppingToken);
            }
            catch (Exception exception) when (exception is not (OperationCanceledException or OutOfMemoryException))
            {
                // Provider and database errors can contain private content or configuration values.
                PassFailed(logger);
            }
            await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
        }
    }

    private async Task RunPassAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        var database = services.GetRequiredService<HouseholdDbContext>();
        var transcriber = services.GetRequiredService<OpenRouterFileTranscriber>();
        var usage = services.GetRequiredService<AskUsageStore>();
        var route = transcriber.ConfiguredRoute();
        var today = HomeCalendar.WarsawDay(clock.GetUtcNow());
        var files = database.AskFileTexts.IgnoreQueryFilters();
        var sources = database.Sources.IgnoreQueryFilters();
        var batch = await (from source in sources
                           where source.MediaType == "application/pdf" || (route != null
                               && (source.MediaType == "image/png" || source.MediaType == "image/jpeg" || source.MediaType == "image/webp"))
                           join file in files on source.Id equals file.SourceId into fileTexts
                           from file in fileTexts.DefaultIfEmpty()
                           where file == null || (route != null && (file.Outcome == FileTextOutcome.NeedsTranscription
                               || (file.Outcome == FileTextOutcome.Deferred && file.DeferredDay < today)))
                           orderby source.IntakeAt, source.Id
                           select new { source.Id, source.MediaType, NeedsLocalRead = file == null })
            .Take(BatchSize).ToArrayAsync(cancellationToken);
        foreach (var file in batch)
        {
            AskUsageClaim? claim = null;
            try
            {
                var bytes = await sources.Where(source => source.Id == file.Id && source.Bytes != null
                    && source.Bytes.Length <= DocumentFormat.MaxBytes).Select(source => source.Bytes).SingleOrDefaultAsync(cancellationToken);
                if (file.NeedsLocalRead)
                {
                    var text = bytes is not null && file.MediaType == "application/pdf" ? DocumentFormat.ReadPdfText(bytes, cancellationToken) : null;
                    var outcome = text is not null ? FileTextOutcome.Read : bytes is null or { Length: 0 }
                        ? FileTextOutcome.Unreadable : FileTextOutcome.NeedsTranscription;
                    await AddAsync(file.Id, outcome, text);
                    if (outcome != FileTextOutcome.NeedsTranscription)
                    {
                        continue;
                    }
                }
                if (route is null || bytes is null or { Length: 0 } || file.MediaType is null)
                {
                    continue;
                }
                claim = await usage.TryClaimTranscriptionAsync(file.Id, cancellationToken);
                if (claim is null)
                {
                    continue;
                }
                var result = await transcriber.ReadAsync(route, bytes, file.MediaType, cancellationToken);
                await usage.RecordCostAsync(claim.Id, result.Cost, CancellationToken.None);
                var attempt = files.Where(row => row.SourceId == file.Id && row.ClaimId == claim.Id && row.Outcome == FileTextOutcome.Reading);
                if (result.Outcome == FileTextOutcome.Deferred)
                {
                    // Release only the file marker; the original attempt stays charged to its Warsaw day.
                    await attempt.ExecuteUpdateAsync(set => set.SetProperty(row => row.Outcome, FileTextOutcome.Deferred)
                        .SetProperty(row => row.DeferredDay, claim.Day).SetProperty(row => row.ClaimId, (Guid?)null), cancellationToken);
                }
                else
                {
                    await attempt.ExecuteUpdateAsync(set => set.SetProperty(row => row.Outcome, result.Outcome)
                        .SetProperty(row => row.Text, result.Text), cancellationToken);
                }
            }
            catch (Exception exception) when (exception is not (OperationCanceledException or OutOfMemoryException))
            {
                // One file that can't be saved must not come first in every later pass. Its error can contain the file's text.
                FileFailed(logger);
                database.ChangeTracker.Clear();
                if (claim is null)
                {
                    await AddAsync(file.Id, FileTextOutcome.Invalid, null);
                }
                else
                {
                    await files.Where(row => row.SourceId == file.Id && row.ClaimId == claim.Id && row.Outcome == FileTextOutcome.Reading)
                        .ExecuteUpdateAsync(set => set.SetProperty(row => row.Outcome, FileTextOutcome.Interrupted), cancellationToken);
                }
            }
        }

        // Leaves a row that is already there as it is.
        Task<int> AddAsync(Guid id, FileTextOutcome outcome, string? text) => database.Database.ExecuteSqlAsync($"""
            INSERT INTO ask_file_texts ("SourceId", "Outcome", "Text")
            SELECT "Id", {outcome.ToString()}, {text} FROM sources WHERE "Id" = {id} FOR KEY SHARE
            ON CONFLICT ("SourceId") DO NOTHING
            """, cancellationToken);
    }
}
