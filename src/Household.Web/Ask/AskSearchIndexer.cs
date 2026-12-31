using Household.Web.Data;
using Microsoft.EntityFrameworkCore;
using static Household.Web.Ask.AskEvidence;

namespace Household.Web.Ask;

/// <summary>How long indexing waits after refused requests, so a refusing provider isn't sent the same paid text on every sweep. A restart forgets it.</summary>
public sealed class AskIndexingPause(TimeProvider clock)
{
    private static readonly TimeSpan First = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan Longest = TimeSpan.FromMinutes(16);
    private TimeSpan _wait;
    private DateTimeOffset _until;

    internal bool IsActive => clock.GetUtcNow() < _until;

    internal void Refused()
    {
        _wait = _wait == TimeSpan.Zero ? First : _wait * 2 < Longest ? _wait * 2 : Longest;
        _until = clock.GetUtcNow() + _wait;
    }

    internal void Succeeded() => _wait = TimeSpan.Zero;
}

public sealed class AskSearchIndexer(HouseholdDbContext database, AskEmbeddingClient embeddings, AskIndexingPause pause)
{
    private const int SourceBatch = 16;
    private const int EmbeddingBatch = 16;

    /// <summary>Advance a bounded scan of committed sources. Null starts a new sweep on the next pass.</summary>
    public Task<Guid?> RunPassAsync(Guid? after, CancellationToken cancellationToken) => RunPassAsync(after, null, cancellationToken);

    internal async Task<Guid?> RunPassAsync(Guid? after, Action<AskProviderCall>? observe, CancellationToken cancellationToken)
    {
        if (embeddings.ConfiguredRoute() is not { } route)
        {
            return null;
        }
        if (pause.IsActive)
        {
            return after;
        }
        // Indexing is an app-wide job. All user-facing queries still use live account visibility.
        var batch = await new AskEvidence(database).BatchAsync(after, SourceBatch, forIndexing: true, cancellationToken);
        if (batch.Length == 0)
        {
            return null;
        }
        var sourceIds = batch.Select(row => row.Id).ToArray();
        var cached = await database.AskSearchChunks.IgnoreQueryFilters().AsNoTracking()
            .Where(chunk => sourceIds.Contains(chunk.SourceId) && chunk.Model == route.Model)
            .ToDictionaryAsync(chunk => (chunk.SourceId, chunk.Field, chunk.Ordinal), chunk => chunk.Freshness, cancellationToken);
        var pending = batch.SelectMany(Candidates).Select(candidate => (Candidate: candidate, Key: candidate.Freshness()))
            .Where(chunk => !cached.TryGetValue((chunk.Candidate.SourceId, chunk.Candidate.Field, chunk.Candidate.Ordinal), out var old)
                || !old.AsSpan().SequenceEqual(chunk.Key)).Take(EmbeddingBatch + 1).ToArray();
        if (pending.Length > 0)
        {
            var work = pending.Take(EmbeddingBatch).ToArray();
            var response = await embeddings.ReadAsync(route, [.. work.Select(chunk => chunk.Candidate.Text)], AskEmbeddingUse.Indexing, cancellationToken);
            observe?.Invoke(new(response.Vectors is null, response.Cost));
            if (response.Vectors is not { } vectors)
            {
                pause.Refused();
            }
            else
            {
                pause.Succeeded();
                await database.Database.ExecuteSqlAsync($"""
                    INSERT INTO ask_search_chunks ("SourceId", "Field", "Ordinal", "Freshness", "Model", "Embedding")
                    SELECT pending.source, pending.field, pending.ordinal, pending.freshness, {route.Model}, pending.embedding::vector
                    FROM unnest({work.Select(chunk => chunk.Candidate.SourceId).ToArray()},
                        {work.Select(chunk => (int)chunk.Candidate.Field).ToArray()}, {work.Select(chunk => chunk.Candidate.Ordinal).ToArray()},
                        {work.Select(chunk => chunk.Key).ToArray()}, {vectors.Select(AskEmbeddingClient.VectorLiteral).ToArray()})
                        AS pending(source, field, ordinal, freshness, embedding)
                    JOIN (SELECT "Id" FROM sources WHERE "Id" = ANY({sourceIds}) FOR KEY SHARE) AS live ON live."Id" = pending.source
                    ON CONFLICT ("SourceId", "Field", "Ordinal") DO UPDATE SET
                        "Freshness" = excluded."Freshness", "Model" = excluded."Model", "Embedding" = excluded."Embedding"
                    """, cancellationToken);
                if (pending.Length > EmbeddingBatch)
                {
                    // Resume immediately before the first source with more work, including a partially indexed one.
                    var next = Array.IndexOf(sourceIds, pending[^1].Candidate.SourceId);
                    return next == 0 ? after : sourceIds[next - 1];
                }
            }
        }
        // On refusal move on after the pause, then retry on a subsequent sweep rather than blocking all later sources.
        return batch.Length == SourceBatch ? batch[^1].Id : null;
    }
}

internal sealed partial class AskIndexingWorker(IServiceScopeFactory scopes, ILogger<AskIndexingWorker> logger) : BackgroundService
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "Ask indexing pass failed.")]
    private static partial void PassFailed(ILogger logger);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        Guid? after = null;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                after = await scope.ServiceProvider.GetRequiredService<AskSearchIndexer>().RunPassAsync(after, stoppingToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // Provider and database exceptions can include content or configuration values.
                PassFailed(logger);
            }
            await Task.Delay(TimeSpan.FromSeconds(after is null ? 15 : 2), stoppingToken);
        }
    }
}
