using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text.Json;
using Amazon.Runtime;
using Amazon.S3;
using OpenTelemetry;

namespace Household.Web.Backups;

public enum BackupState
{
    Current,
    Failed,
    Overdue,
    Unverified,
}

/// <summary>
/// Reads the two small records that the daily worker (.railway/backup/backup.py) leaves in its private bucket: its last
/// verified copy and its last failure. It never lists the bucket, reads a copy or writes anything.
/// </summary>
public sealed partial class BackupStatus : IDisposable
{
    internal const string ClientName = "BackupStatus";
    internal const string TraceSourceName = "Household.BackupStatus";
    private static readonly ActivitySource Traces = new(TraceSourceName);
    private const string SuccessKey = "postgres-backup/last-success.json";
    private const string FailureKey = "postgres-backup/last-failure.json";
    private static readonly TimeSpan CompletionWindow = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan CacheLifetime = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan HomeWait = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan ReadDeadline = TimeSpan.FromSeconds(10);

    private readonly TimeProvider _clock;
    private readonly ILogger<BackupStatus> _logger;
    private readonly bool _enabled;
    private readonly TimeOnly _dailyStart;
    private readonly string _bucket;
    private readonly Lazy<AmazonS3Client>? _storage;
    private readonly Lock _gate = new();
    private Task<Outcomes?>? _read;
    private DateTimeOffset _expires;

    public BackupStatus(IConfiguration configuration, IHttpClientFactory clients, TimeProvider clock, ILogger<BackupStatus> logger)
    {
        (_clock, _logger) = (clock, logger);
        var section = configuration.GetSection("BackupStatus");
        _enabled = bool.TryParse(section["Enabled"], out var enabled) && enabled;
        _bucket = section["Bucket"]?.Trim() ?? "";
        var accessKey = section["AccessKeyId"]?.Trim();
        var secretKey = section["SecretAccessKey"]?.Trim();
        if (TimeOnly.TryParseExact(section["DailyStartUtc"]?.Trim(), "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out _dailyStart)
            && Uri.TryCreate(section["Endpoint"]?.Trim(), UriKind.Absolute, out var endpoint) && endpoint.Scheme == Uri.UriSchemeHttps
            && _bucket.Length > 0 && !string.IsNullOrEmpty(accessKey) && !string.IsNullOrEmpty(secretKey))
        {
            _storage = new(() => new AmazonS3Client(new BasicAWSCredentials(accessKey, secretKey), new AmazonS3Config
            {
                ServiceURL = endpoint.AbsoluteUri,
                AuthenticationRegion = "auto",
                HttpClientFactory = new StorageClients(clients),
                // One attempt: the next one is the first Home opened after the cached result expires.
                MaxErrorRetry = 0,
                ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED,
            }));
        }
    }

    internal void WarmUp()
    {
        if (_enabled && _storage is not null)
        {
            _ = ReadCachedAsync(_storage);
        }
    }

    /// <summary>Null when checking is disabled or the shared read is still pending after the Home wait.</summary>
    public async Task<BackupState?> FindAsync(CancellationToken cancellationToken)
    {
        if (!_enabled)
        {
            return null;
        }
        if (_storage is null)
        {
            return BackupState.Unverified;
        }
        Outcomes? outcomes;
        try
        {
            outcomes = await ReadCachedAsync(_storage).WaitAsync(HomeWait, _clock, cancellationToken);
        }
        catch (TimeoutException)
        {
            return null;
        }
        if (outcomes is null)
        {
            return BackupState.Unverified;
        }
        // The cache holds the records, not the state: a deadline can pass while they are cached.
        var lastDeadline = _clock.GetUtcNow().UtcDateTime - CompletionWindow;
        var due = lastDeadline.Date + _dailyStart.ToTimeSpan();
        if (due > lastDeadline)
        {
            due = due.AddDays(-1);
        }
        var failed = outcomes.Failed > (outcomes.Verified ?? DateTimeOffset.MinValue);
        var latest = failed ? outcomes.Failed : outcomes.Verified;
        return latest is null || latest.Value.UtcDateTime < due ? BackupState.Overdue
            : failed ? BackupState.Failed : BackupState.Current;
    }

    private Task<Outcomes?> ReadCachedAsync(Lazy<AmazonS3Client> storage)
    {
        lock (_gate)
        {
            // Requests that arrive during a read share it, whatever happens to the request that started it.
            if (_read is null || (_read.IsCompletedSuccessfully && _clock.GetUtcNow() >= _expires))
            {
                _read = ReadAsync(storage);
            }
            return _read;
        }
    }

    private async Task<Outcomes?> ReadAsync(Lazy<AmazonS3Client> storage)
    {
        Outcomes? outcomes = null;
        using (var budget = new CancellationTokenSource(ReadDeadline, _clock))
        {
            try
            {
                var token = budget.Token;
                // Run setup off the caller's thread, and bound the read even if a stalled body ignores cancellation.
                outcomes = await Task.Run(async () =>
                {
                    var verified = FindAsync(storage.Value, SuccessKey, "succeeded", token);
                    var failed = FindAsync(storage.Value, FailureKey, "failed", token);
                    await Task.WhenAll(verified, failed);
                    return new Outcomes(await verified, await failed);
                }, token).WaitAsync(token);
            }
            catch (Exception)
            {
                // The exception can hold the storage address, its answer and request details. Never log it.
                LogReadFailed(_logger);
            }
        }
        lock (_gate)
        {
            _expires = _clock.GetUtcNow() + CacheLifetime;
        }
        return outcomes;
    }

    /// <returns>When the worker finished that run, or null when it has never recorded one.</returns>
    private async Task<DateTimeOffset?> FindAsync(AmazonS3Client storage, string key, string status, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await storage.GetObjectAsync(_bucket, key, cancellationToken);
            var record = await JsonSerializer.DeserializeAsync<Record>(response.ResponseStream, JsonSerializerOptions.Web, cancellationToken);
            return record?.Status == status && record.At is { } at ? at : throw new JsonException();
        }
        // Until its first failure the worker has no failure record, so this is a normal answer, also when it comes without a code.
        catch (AmazonS3Exception exception) when (exception.StatusCode == HttpStatusCode.NotFound && exception.ErrorCode != "NoSuchBucket")
        {
            return null;
        }
    }

    public void Dispose()
    {
        if (_storage is { IsValueCreated: true })
        {
            _storage.Value.Dispose();
        }
    }

    [LoggerMessage(LogLevel.Warning, "Backup status could not be read.")]
    private static partial void LogReadFailed(ILogger logger);

    private sealed record Outcomes(DateTimeOffset? Verified, DateTimeOffset? Failed);

    private sealed record Record(string? Status, DateTimeOffset? At);

    /// <summary>Gives the storage client the app's own transport, which writes no logs and keeps the address out of traces.</summary>
    private sealed class StorageClients(IHttpClientFactory clients) : HttpClientFactory
    {
        public override HttpClient CreateHttpClient(IClientConfig clientConfig) => clients.CreateClient(ClientName);
        public override bool UseSDKHttpClientCaching(IClientConfig clientConfig) => false;
        public override bool DisposeHttpClientsAfterUse(IClientConfig clientConfig) => true;
    }

    /// <summary>
    /// Traces each request with its method and outcome only. The runtime's own span would name the storage's host, which holds
    /// the bucket's name, in its address and in the message of a failed connection, and a recorded exception can't be removed.
    /// </summary>
    internal sealed class TraceWithoutAddressHandler : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            using var span = Traces.StartActivity("Read backup status", ActivityKind.Client);
            span?.SetTag("http.request.method", request.Method.Method);
            using var noRuntimeSpan = SuppressInstrumentationScope.Begin();
            try
            {
                var response = await base.SendAsync(request, cancellationToken);
                span?.SetTag("http.response.status_code", (int)response.StatusCode);
                return response;
            }
            catch (Exception exception)
            {
                span?.SetTag("error.type", exception is HttpRequestException failed ? failed.HttpRequestError.ToString() : exception.GetType().Name);
                span?.SetStatus(ActivityStatusCode.Error);
                throw;
            }
        }
    }
}
