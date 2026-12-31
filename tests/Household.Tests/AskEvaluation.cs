using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using Household.Web.Ask;

namespace Household.Tests;

internal static partial class AskEvaluation
{
    private const decimal PriceCap = 0.15m;
    private static readonly Uri Api = new("https://openrouter.ai/api/v1/");
    private static readonly TimeSpan MetadataLifetime = TimeSpan.FromMinutes(5);
    private static readonly (string Model, string Provider)[] Candidates =
    [
        ("qwen/qwen3-embedding-8b", "deepinfra"),
        ("baai/bge-m3", "deepinfra"),
        ("intfloat/multilingual-e5-large", "deepinfra"),
        ("openai/text-embedding-3-large", "azure"),
    ];

    internal sealed record Route(string Model, string Provider, decimal PricePerMillion)
    {
        public string Id => $"{Model}@{Provider}";
    }

    internal sealed record RouteRun
    {
        public bool IndexingFailed { get; init; }
        public decimal? IndexingCost { get; init; }
        public CaseRun[] Cases { get; init; } = [];
    }

    internal sealed record CaseRun(string Id, bool ExactIdentifier, Scorecard Score);
    internal sealed record ExpectedEvidence(Guid Source, EvidenceField Field, string Passage);
    internal sealed record Scorecard(string Retrieval, string Answer, string Citation, string Abstention, bool Unsupported, bool Failed, decimal? Cost)
    {
        public int? Rank { get; init; }
    }

    internal static Route? Winner(IEnumerable<(Route Route, RouteRun Run)> runs)
    {
        var ranked = runs.Where(entry => !entry.Run.IndexingFailed && entry.Run.Cases.Length > 0 && entry.Run.Cases.All(item => !item.Score.Failed))
            .OrderByDescending(entry => entry.Run.Cases.Count(item => item.Score.Retrieval == "hit"))
            .ThenByDescending(entry => entry.Run.Cases.Count(item => item.ExactIdentifier && item.Score.Retrieval == "hit"))
            .ThenBy(entry => entry.Route.PricePerMillion).ToArray();
        return ranked.Length >= 2 ? ranked[0].Route : null;
    }

    // The answer route writes free Polish sentences, so a correct answer states an accepted fact and no competing one.
    internal static Scorecard Score(AskResult result, AskObservation observation, ExpectedEvidence? expected, string[] accepted,
        ExpectedEvidence? planted = null, string[]? competing = null)
    {
        const string notScored = "not-scored";
        var cost = TotalCost(observation.Calls.Select(call => call.Cost));
        if (result.Outcome is not (AskOutcome.Answered or AskOutcome.Unknown) || observation.Calls.Any(call => call.Failed))
        {
            return new(notScored, notScored, notScored, notScored, false, true, cost);
        }
        var answered = result.Outcome == AskOutcome.Answered;
        var position = expected is null || observation.Selected is not { } selected ? 0
            : selected.TakeWhile(candidate => !Matches(expected, candidate)).Count() + 1;
        var hit = position > 0 && position <= observation.Selected?.Count;
        var correct = answered && result.Answer is { } answer && accepted.Any(fact => States(answer, fact))
            && !(competing ?? []).Any(fact => States(answer, fact));
        var cited = expected is not null && result.Citations.Count > 0
            && result.Citations.All(citation => citation.SourceId == expected.Source && citation.Field == expected.Field);
        var unsupported = answered && !(hit && correct && cited);
        var abstention = expected is not null ? notScored
            : planted is not null && !observation.Sent.Any(candidate => Matches(planted, candidate)) ? "not-exercised"
            : result.Outcome == AskOutcome.Unknown && result.Answer is null && result.Citations.Count == 0 ? "pass" : "fail";
        return new(expected is null ? notScored : observation.Selected is null ? "not-reached" : hit ? "hit" : "miss", hit ? correct ? "correct" : "wrong" : notScored,
            hit ? cited ? "correct" : "wrong" : notScored, abstention, unsupported, false, cost)
        {
            Rank = hit ? position : null,
        };
    }

    private static bool Matches(ExpectedEvidence expected, AskEvidence.Candidate candidate) =>
        candidate.SourceId == expected.Source && candidate.Field == expected.Field && candidate.Text.Contains(expected.Passage, StringComparison.Ordinal);

    private static bool States(string answer, string fact) => Regex.IsMatch(answer,
        $@"(?<![\p{{L}}\p{{N}}]){string.Join(@"\s+", fact.Split(' ').Select(Regex.Escape))}(?![\p{{L}}\p{{N}}])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static decimal? TotalCost(IEnumerable<decimal?> costs)
    {
        decimal total = 0;
        foreach (var cost in costs)
        {
            if (cost is not { } charge)
            {
                return null;
            }
            total += charge;
        }
        return total;
    }

    // Only the standalone command owns both console streams. Host and Docker diagnostics must not escape it.
    internal static async Task<int> RunConsoleAsync(Func<TextWriter, Task<int>> run)
    {
        var stdout = Console.Out;
        var stderr = Console.Error;
        try
        {
            Console.SetOut(TextWriter.Null);
            Console.SetError(TextWriter.Null);
            return await run(stdout);
        }
        catch (OperationCanceledException)
        {
            stdout.WriteLine("evaluation-cancelled");
            return 1;
        }
        catch (Exception)
        {
            stdout.WriteLine("evaluation-failed");
            return 1;
        }
        finally
        {
            Console.SetOut(stdout);
            Console.SetError(stderr);
        }
    }

    internal static async Task<int> RunAsync(string? credential, HttpClient metadata,
        Func<Route, string, CancellationToken, Task<RouteRun>> run, TextWriter output, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(credential))
        {
            output.WriteLine("missing-credential");
            return 1;
        }
        credential = credential.Trim();
        if (credential.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not ('-' or '_' or '.')))
        {
            output.WriteLine("invalid-credential");
            return 1;
        }
        var catalog = await ReadMetadataAsync(metadata, "embeddings/models", credential, cancellationToken);
        var zdr = await ReadMetadataAsync(metadata, "endpoints/zdr", credential, cancellationToken);
        var routes = new List<Route>();
        foreach (var (model, provider) in Candidates)
        {
            var models = Rows(catalog, "data").Where(row => Text(row, "id") == model).ToArray();
            var zdrEndpoints = Rows(zdr, "data").Where(row => Text(row, "model_id") == model && HasProvider(row, provider)).ToArray();
            if (models is [var match] && IsEmbeddingModel(match) && zdrEndpoints is [var zdrEndpoint])
            {
                var metadataReply = await ReadMetadataAsync(metadata, $"models/{model}/endpoints", credential, cancellationToken);
                var data = Property(metadataReply, "data");
                // A base slug can also select variants. Do not treat the base row's price as proof for those endpoints.
                var endpoints = Rows(data, "endpoints").Where(row => TargetsProvider(row, provider)).ToArray();
                if (Text(data, "id") == model && endpoints is [var endpoint] && HasProvider(endpoint, provider)
                    && (Property(endpoint, "model_id").ValueKind == JsonValueKind.Undefined || Text(endpoint, "model_id") == model)
                    && Price(endpoint) is { } price && price <= PriceCap
                    && (Property(zdrEndpoint, "pricing").ValueKind == JsonValueKind.Undefined || Price(zdrEndpoint) == price))
                {
                    routes.Add(new(model, provider, price));
                    output.WriteLine(FormattableString.Invariant($"{model}@{provider} verified input-usd-per-million={price:G29}"));
                    continue;
                }
            }
            output.WriteLine($"{model}@{provider} unverified");
        }
        if (routes.Count < 2)
        {
            output.WriteLine("insufficient-verified-routes");
            return 1;
        }
        var runs = new List<(Route, RouteRun)>();
        foreach (var route in routes)
        {
            var result = await run(route, credential, cancellationToken);
            runs.Add((route, result));
            Report(output, route, result);
        }
        if (Winner(runs) is not { } winner)
        {
            output.WriteLine("incomplete-comparison");
            return 1;
        }
        output.WriteLine($"recommended={winner.Id}");
        return 0;
    }

    private static void Report(TextWriter output, Route route, RouteRun run)
    {
        output.WriteLine($"{route.Id} {(run.IndexingFailed ? "indexing-failed" : "indexing-complete")} usd={Money(run.IndexingCost)}");
        foreach (var (id, _, score) in run.Cases)
        {
            var outcome = score.Failed ? "failed" : score.Unsupported ? "unsupported" : "scored";
            output.WriteLine($"{route.Id} {id} retrieval={score.Retrieval} rank={score.Rank?.ToString(CultureInfo.InvariantCulture) ?? "none"} answer={score.Answer} citation={score.Citation} abstention={score.Abstention} outcome={outcome} usd={Money(score.Cost)}");
        }
        var hits = run.Cases.Count(item => item.Score.Retrieval == "hit");
        var exact = run.Cases.Count(item => item.ExactIdentifier && item.Score.Retrieval == "hit");
        var misses = run.Cases.Count(item => item.Score.Retrieval == "miss");
        var unreached = run.Cases.Count(item => item.Score.Retrieval == "not-reached");
        var failures = run.Cases.Count(item => item.Score.Failed);
        var cost = TotalCost(run.Cases.Select(item => item.Score.Cost).Prepend(run.IndexingCost));
        output.WriteLine(FormattableString.Invariant($"{route.Id} hits={hits} exact-hits={exact} misses={misses} not-reached={unreached} failures={failures} usd={Money(cost)}"));
    }

    private static string Money(decimal? cost) => cost?.ToString("G29", CultureInfo.InvariantCulture) ?? "unavailable";

    private static async Task<JsonElement> ReadMetadataAsync(HttpClient client, string path, string credential, CancellationToken cancellationToken)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(Api, path));
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", credential);
            request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true, NoStore = true };
            using var response = await client.SendAsync(request, cancellationToken);
            var now = DateTimeOffset.UtcNow;
            if (!response.IsSuccessStatusCode || response.Headers.Date is not { } date || (now - date).Duration() > MetadataLifetime
                || response.Headers.Age > MetadataLifetime)
            {
                return default;
            }
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var document = await JsonDocument.ParseAsync(stream, new JsonDocumentOptions { AllowDuplicateProperties = false }, cancellationToken);
            return document.RootElement.Clone();
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or JsonException or FormatException
            || (exception is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return default;
        }
    }

    private static JsonElement Property(JsonElement row, string name) =>
        row.ValueKind == JsonValueKind.Object && row.TryGetProperty(name, out var value) ? value : default;

    private static string? Text(JsonElement row, string name) =>
        Property(row, name) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;

    private static JsonElement.ArrayEnumerator Rows(JsonElement row, string name) =>
        Property(row, name) is { ValueKind: JsonValueKind.Array } array ? array.EnumerateArray() : default;

    private static bool IsEmbeddingModel(JsonElement row) => Rows(Property(row, "architecture"), "output_modalities")
        .Any(value => value.ValueKind == JsonValueKind.String && value.ValueEquals("embeddings"));

    private static bool TargetsProvider(JsonElement row, string provider)
    {
        var prefix = provider + "/";
        return MatchesSlug(Text(row, "tag")) || MatchesSlug(Text(row, "provider_slug"));

        bool MatchesSlug(string? slug) => slug == provider || slug?.StartsWith(prefix, StringComparison.Ordinal) == true;
    }

    private static bool HasProvider(JsonElement row, string provider) => (Text(row, "tag"), Text(row, "provider_slug")) switch
    {
        (var tag, null) => tag == provider,
        (null, var slug) => slug == provider,
        (var tag, var slug) => tag == provider && slug == provider,
    };

    private static decimal? Price(JsonElement row) =>
        decimal.TryParse(Text(Property(row, "pricing"), "prompt"), NumberStyles.Float, CultureInfo.InvariantCulture, out var perToken)
        && perToken >= 0 && perToken <= decimal.MaxValue / 1_000_000m ? perToken * 1_000_000m : null;
}
