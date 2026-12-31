using Household.Web.Data;
using Microsoft.EntityFrameworkCore;
using static Household.Web.Ask.AskEvidence;

namespace Household.Web.Ask;

internal sealed class AskSearch(HouseholdDbContext database, AskEvidence evidence)
{
    private const int PassageLimit = 8;
    private const int SourceBatch = 64;

    public async Task<IReadOnlyList<Candidate>> SearchAsync(string question, CancellationToken cancellationToken)
    {
        var words = new AskWords(question);
        if (words.Exact.Length == 0)
        {
            return [];
        }
        return await RankAsync((candidates, token) => WordMatchesAsync(words, candidates, token), cancellationToken);
    }

    public Task<IReadOnlyList<Candidate>> SemanticAsync(string model, float[] vector, CancellationToken cancellationToken) =>
        RankAsync((candidates, token) => VectorMatchesAsync(model, vector, candidates, token), cancellationToken);

    public static IReadOnlyList<Candidate> Combine(IReadOnlyList<Candidate> lexical, IReadOnlyList<Candidate> semantic) =>
        [.. lexical.Select((candidate, rank) => (candidate, rank)).Concat(semantic.Select((candidate, rank) => (candidate, rank)))
            .GroupBy(hit => hit.candidate).OrderByDescending(group => group.Sum(hit => 1.0 / (PassageLimit + hit.rank)))
            .Take(PassageLimit).Select(group => group.Key)];

    private async Task<IReadOnlyList<Candidate>> RankAsync(
        Func<Candidate[], CancellationToken, Task<IEnumerable<(Candidate Candidate, double Score)>>> match, CancellationToken cancellationToken)
    {
        var best = Array.Empty<(Candidate Candidate, double Score)>();
        Guid? after = null;
        while (true)
        {
            // Supply only currently visible and eligible passages to either PostgreSQL ranker.
            var batch = await evidence.BatchAsync(after, SourceBatch, forIndexing: false, cancellationToken);
            var candidates = batch.SelectMany(Candidates).OrderByDescending(candidate => candidate.Added).ThenBy(candidate => candidate.SourceId)
                .ThenBy(candidate => candidate.Field).ThenBy(candidate => candidate.Ordinal).ToArray();
            if (candidates.Length > 0)
            {
                var hits = await match(candidates, cancellationToken);
                best = [.. best.Concat(hits).OrderByDescending(hit => hit.Score).ThenByDescending(hit => hit.Candidate.Added)
                    .ThenBy(hit => hit.Candidate.SourceId).ThenBy(hit => hit.Candidate.Field).ThenBy(hit => hit.Candidate.Ordinal).Take(PassageLimit)];
            }
            if (batch.Length < SourceBatch)
            {
                return [.. best.Select(hit => hit.Candidate)];
            }
            after = batch[^1].Id;
        }
    }

    private async Task<IEnumerable<(Candidate Candidate, double Score)>> WordMatchesAsync(AskWords words, Candidate[] candidates, CancellationToken cancellationToken)
    {
        var matches = await database.Database.SqlQuery<Hit>($"""
            WITH words AS MATERIALIZED (
                SELECT phraseto_tsquery('simple', exact) AS exact,
                    CASE WHEN prefix <> '' THEN to_tsquery('simple', prefix || ':*') END AS prefix,
                    length(CASE WHEN prefix <> '' THEN prefix ELSE exact END) AS letters
                FROM unnest({words.Exact.Select(AskWords.Searchable).ToArray()}, {words.Prefixes}) AS w(exact, prefix)
            )
            SELECT ordinality::int - 1 AS "Index", score AS "Score"
            FROM unnest({candidates.Select(candidate => AskWords.Document(candidate.Text)).ToArray()}) WITH ORDINALITY AS passage(text, ordinality)
            CROSS JOIN LATERAL (SELECT to_tsvector('simple', passage.text) AS terms) AS document
            CROSS JOIN LATERAL (
                SELECT sum(1000000 + letters * 100 + CASE WHEN terms @@ exact THEN 1 ELSE 0 END)::float8 AS score
                FROM words WHERE terms @@ exact OR terms @@ prefix
            ) AS matching
            WHERE score IS NOT NULL
            ORDER BY "Score" DESC, "Index"
            LIMIT {PassageLimit}
            """).ToArrayAsync(cancellationToken);
        return matches.Select(hit => (candidates[hit.Index], hit.Score));
    }

    private async Task<IEnumerable<(Candidate Candidate, double Score)>> VectorMatchesAsync(string model, float[] vector, Candidate[] candidates,
        CancellationToken cancellationToken)
    {
        var literal = AskEmbeddingClient.VectorLiteral(vector);
        var matches = await database.Database.SqlQuery<Hit>($"""
            WITH compatible AS MATERIALIZED (
                SELECT live.ordinality::int - 1 AS "Index", chunk."Embedding"
                FROM unnest({candidates.Select(candidate => candidate.SourceId).ToArray()},
                    {candidates.Select(candidate => (int)candidate.Field).ToArray()}, {candidates.Select(candidate => candidate.Ordinal).ToArray()},
                    {candidates.Select(candidate => candidate.Freshness()).ToArray()}) WITH ORDINALITY AS live(source, field, ordinal, freshness, ordinality)
                JOIN ask_search_chunks AS chunk ON chunk."SourceId" = live.source AND chunk."Field" = live.field
                    AND chunk."Ordinal" = live.ordinal AND chunk."Freshness" = live.freshness
                WHERE chunk."Model" = {model} AND vector_dims(chunk."Embedding") = {vector.Length}
            )
            SELECT "Index", "Score" FROM (
                SELECT "Index", 1 - ("Embedding" <=> {literal}::vector) AS "Score" FROM compatible
            ) AS ranked
            WHERE "Score" > 0 AND "Score" <= 1
            ORDER BY "Score" DESC, "Index"
            LIMIT {PassageLimit}
            """).ToArrayAsync(cancellationToken);
        return matches.Select(hit => (candidates[hit.Index], hit.Score));
    }

    private sealed record Hit(int Index, double Score);
}
