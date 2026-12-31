using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Household.Web.Extraction;

namespace Household.Web.Ask;

internal enum AskEmbeddingUse { Question, Indexing }

public sealed partial class AskEmbeddingClient(IHttpClientFactory clients, IConfiguration configuration, ILogger<AskEmbeddingClient> logger)
{
    private const string WrongShape = "wrong shape";
    private static readonly Uri Endpoint = new("https://openrouter.ai/api/v1/embeddings");
    internal sealed record Route(AuthenticationHeaderValue Authorization, string Model, string Provider);
    internal sealed record Reading(float[][]? Vectors, decimal? Cost);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Embedding reply refused for {Use}: {Reason}.")]
    private static partial void ReplyRefused(ILogger logger, string use, string reason);

    internal Route? ConfiguredRoute()
    {
        // Independent of extraction and answer settings; neither of those authorizes sending embedding input.
        if (!bool.TryParse(configuration["AskEmbeddings:Enabled"], out var enabled) || !enabled
            || !bool.TryParse(configuration["AskEmbeddings:ZeroRetentionVerified"], out var verified) || !verified)
        {
            return null;
        }
        var key = configuration["AskEmbeddings:ApiKey"]?.Trim();
        var model = configuration["AskEmbeddings:Model"]?.Trim();
        var provider = configuration["AskEmbeddings:Provider"]?.Trim();
        return IsIdentifier(key) && IsIdentifier(model) && IsIdentifier(provider)
            && !model.StartsWith("openrouter/", StringComparison.OrdinalIgnoreCase)
            && !provider.Equals("auto", StringComparison.OrdinalIgnoreCase)
            ? new(new AuthenticationHeaderValue("Bearer", key), model, provider) : null;
    }

    private static bool IsIdentifier([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] string? value) =>
        !string.IsNullOrEmpty(value) && value.All(character => char.IsAsciiLetterOrDigit(character) || character is '/' or '-' or '_' or '.');

    /// <summary>Returns no vectors when the reply is refused, after one warning that names only the use and a fixed reason.</summary>
    internal async Task<Reading> ReadAsync(Route route, string[] input, AskEmbeddingUse use, CancellationToken cancellationToken)
    {
        var payload = new
        {
            model = route.Model,
            input,
            encoding_format = "float",
            provider = new { zdr = true, require_parameters = true, allow_fallbacks = false, only = (string[])[route.Provider] },
        };
        decimal? cost = null;
        string? status = null;
        try
        {
            using var client = clients.CreateClient(OpenRouterEventExtractor.ClientName);
            using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint) { Content = JsonContent.Create(payload) };
            request.Headers.Authorization = route.Authorization;
            using var response = await client.SendAsync(request, cancellationToken);
            status = response.IsSuccessStatusCode ? null : string.Create(CultureInfo.InvariantCulture, $"HTTP status {(int)response.StatusCode}");
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var document = await JsonDocument.ParseAsync(stream, new JsonDocumentOptions { AllowDuplicateProperties = false }, cancellationToken);
            var envelope = document.RootElement;
            cost = ReportedCost(envelope);
            return status is null && envelope.ValueKind == JsonValueKind.Object && envelope.TryGetProperty("error", out _) ? Refused("provider error")
                : status is null && NamesAnotherModel(envelope, route.Model) ? Refused("different model")
                : status is null && ReadVectors(envelope, input.Length) is { } vectors ? new(vectors, cost)
                : Refused(WrongShape);
        }
        // Do not log the exception: it can carry request content, credentials, or the provider's error body.
        catch (JsonException)
        {
            return Refused(WrongShape);
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException)
        {
            return Refused("connection failed");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Refused("timeout");
        }

        Reading Refused(string reason)
        {
            ReplyRefused(logger, use == AskEmbeddingUse.Question ? "question" : "indexing", status ?? reason);
            return new(null, cost);
        }
    }

    private static decimal? ReportedCost(JsonElement envelope) =>
        envelope.ValueKind == JsonValueKind.Object && envelope.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object
        && usage.TryGetProperty("cost", out var price) && price.ValueKind == JsonValueKind.Number
        && price.TryGetDecimal(out var amount) && amount >= 0
            ? amount : null;

    // Providers name the same model with another case or vendor prefix, or without one.
    private static bool NamesAnotherModel(JsonElement envelope, string configured) =>
        envelope.ValueKind == JsonValueKind.Object && envelope.TryGetProperty("model", out var model) && model.ValueKind == JsonValueKind.String
        && !AfterLastSlash(model.GetString() ?? "").Equals(AfterLastSlash(configured), StringComparison.OrdinalIgnoreCase);

    private static string AfterLastSlash(string model) => model[(model.LastIndexOf('/') + 1)..];

    private static float[][]? ReadVectors(JsonElement envelope, int count)
    {
        if (envelope.ValueKind != JsonValueKind.Object || !envelope.TryGetProperty("model", out var model) || model.ValueKind != JsonValueKind.String
            || !envelope.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array || data.GetArrayLength() != count)
        {
            return null;
        }
        var vectors = new float[count][];
        foreach (var row in data.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Object || !row.TryGetProperty("index", out var index)
                || index.ValueKind != JsonValueKind.Number || !index.TryGetInt32(out var position)
                || position < 0 || position >= count || vectors[position] is not null
                || !row.TryGetProperty("embedding", out var array) || array.ValueKind != JsonValueKind.Array
                || array.GetArrayLength() is < 1 or > 16000)
            {
                return null;
            }
            var vector = new float[array.GetArrayLength()];
            var i = 0;
            foreach (var value in array.EnumerateArray())
            {
                if (value.ValueKind != JsonValueKind.Number || !value.TryGetSingle(out var number) || !float.IsFinite(number))
                {
                    return null;
                }
                vector[i++] = number;
            }
            if (!vector.Any(number => number != 0))
            {
                return null;
            }
            vectors[position] = vector;
        }
        return vectors.All(vector => vector.Length == vectors[0].Length) ? vectors : null;
    }

    internal static string VectorLiteral(float[] vector) => $"[{string.Join(',', vector.Select(value => value.ToString("R", CultureInfo.InvariantCulture)))}]";
}
