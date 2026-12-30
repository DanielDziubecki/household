using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using Household.Web.Calendar;
using Household.Web.Data;
using Household.Web.Pages;
using Npgsql;

namespace Household.Web.Extraction;

/// <param name="OwnerKey">The saved source's own owner: the worker has no signed-in account to check.</param>
public sealed record LinkNoteJob(Guid SourceId, string OwnerKey);

/// <summary>Saved link notes waiting to be read. Lost on a restart; the saved notes are not.</summary>
public sealed class LinkNoteJobs
{
    private readonly Channel<LinkNoteJob> _waiting = Channel.CreateUnbounded<LinkNoteJob>();

    public void Add(LinkNoteJob job) => _waiting.Writer.TryWrite(job);

    internal IAsyncEnumerable<LinkNoteJob> ReadAllAsync(CancellationToken cancellationToken) => _waiting.Reader.ReadAllAsync(cancellationToken);
}

/// <summary>Reads each saved link note's page, keeps its text, then adds the extracted facts to the same source. One note at a time.</summary>
public sealed partial class LinkNoteWorker(LinkNoteJobs jobs, IServiceScopeFactory scopes, PublicPageFetcher fetcher, ILogger<LinkNoteWorker> logger) : BackgroundService
{
    /// <summary>The address answered with something other than HTML, such as a PDF.</summary>
    internal const string NotHtml = "NotHtml";
    /// <summary>Reading stopped on an error nobody foresaw.</summary>
    internal const string Unexpected = "Unexpected";
    private const int MaxPageCharacters = 40_000;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await RecoverAsync(stoppingToken);
        await foreach (var job in jobs.ReadAllAsync(stoppingToken))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var services = scope.ServiceProvider;
                await ProcessAsync(job, services.GetRequiredService<SourceStore>(), services.GetRequiredService<ItemTypeStore>(),
                    services.GetRequiredService<IEventExtractor>(), stoppingToken);
            }
            catch (Exception) when (stoppingToken.IsCancellationRequested)
            {
                // Leave the saved work unfinished for the new host, not failed because this one is stopping.
                return;
            }
            catch (Exception exception)
            {
                // An exception message may hold note or page text. Use a fresh scope after a failed save.
                LogJobFailed(logger, exception.GetType().Name);
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<SourceStore>().MarkLinkReadingFailedAsync(job, stoppingToken);
            }
        }
    }

    private async Task RecoverAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        try
        {
            foreach (var job in await scope.ServiceProvider.GetRequiredService<SourceStore>().UnfinishedLinkNotesAsync(cancellationToken))
            {
                jobs.Add(job);
            }
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.UndefinedTable)
        {
            // With startup migrations disabled, the app can serve health checks before it has any tables.
            LogRecoveryWithoutSchema(logger);
        }
    }

    private async Task ProcessAsync(LinkNoteJob job, SourceStore sources, ItemTypeStore types, IEventExtractor extractor, CancellationToken cancellationToken)
    {
        if (await sources.FindUnfinishedLinkNoteAsync(job, cancellationToken) is not { LinkAddress: { } address, Note: { } note } source)
        {
            return;
        }

        var prose = NoteLinkParser.Parse(note).Prose;
        var pageText = source.PageText;
        if (source.PageOutcome == PageOutcome.Pending)
        {
            var (readText, failure, finalAddress) = await ReadPageAsync(address, cancellationToken);
            if (failure is not null)
            {
                LogPageFailed(logger, failure);
            }
            // Kept before the model is asked, so a failed extraction doesn't lose the page.
            if (await sources.SavePageAsync(job, readText, failure, finalAddress, cancellationToken))
            {
                pageText = readText;
            }
            else
            {
                if (await sources.FindUnfinishedLinkNoteAsync(job, cancellationToken) is not
                    { Status: SourceStatus.Pending, PageOutcome: PageOutcome.Read or PageOutcome.Failed } saved)
                {
                    return;
                }
                pageText = saved.PageText;
            }
        }

        var text = ExtractionText(prose, pageText);
        if (string.IsNullOrWhiteSpace(text))
        {
            await sources.SaveReadingAsync(job, new(SourceStatus.InvalidOutput), cancellationToken);
            return;
        }

        var bytes = Encoding.UTF8.GetBytes(text);
        var intakeDay = HomeCalendar.WarsawDay(source.IntakeAt);
        var catalog = await types.LoadCatalogAsync(cancellationToken);
        var result = pageText is null
            ? await extractor.ExtractAsync(bytes, "text/plain", intakeDay, catalog, cancellationToken)
            : await extractor.ExtractPageAsync(bytes, intakeDay, catalog, cancellationToken);
        if (IndexModel.IsFailedReading(result.Status))
        {
            LogReadingFailed(logger, result.Status);
        }
        await sources.SaveReadingAsync(job, result, cancellationToken);
    }

    private static string ExtractionText(string prose, string? pageText)
    {
        if (pageText is null)
        {
            return prose;
        }
        if (pageText.Length > MaxPageCharacters)
        {
            var end = char.IsHighSurrogate(pageText[MaxPageCharacters - 1]) ? MaxPageCharacters - 1 : MaxPageCharacters;
            pageText = pageText[..end];
        }
        return string.IsNullOrWhiteSpace(prose) ? pageText : $"{prose}\n\n{pageText}";
    }

    private async Task<(string? Text, string? Failure, string? FinalAddress)> ReadPageAsync(string address, CancellationToken cancellationToken)
    {
        try
        {
            var fetched = await fetcher.FetchAsync(address, cancellationToken);
            // A stopping app says nothing about the page.
            cancellationToken.ThrowIfCancellationRequested();
            if (fetched.Page is not { } page)
            {
                return (null, fetched.Failure?.ToString() ?? Unexpected, null);
            }
            if (DecodeHtml(page) is not { } html)
            {
                return (null, NotHtml, null);
            }
            var reading = HtmlPageReader.Read(html, "");
            return reading.UnreadableReason is { } reason ? (null, reason.ToString(), null)
                // PostgreSQL text can't hold a NUL, and an escape in the page's JSON-LD can add one.
                : (reading.PageText?.Replace("\0", "", StringComparison.Ordinal), null, page.FinalUrl.AbsoluteUri);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return (null, Unexpected, null);
        }
    }

    private static string? DecodeHtml(PublicPage page)
    {
        _ = MediaTypeHeaderValue.TryParse(page.ContentType, out var type);
        if (type?.MediaType is { } mediaType && !mediaType.Equals("text/html", StringComparison.OrdinalIgnoreCase) &&
            !mediaType.Equals("application/xhtml+xml", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        // Browsers look for a declaration in the first 1024 bytes too.
        var charset = type?.CharSet ?? DeclaredCharset().Match(Encoding.Latin1.GetString(page.Bytes.AsSpan(0, Math.Min(page.Bytes.Length, 1024)))).Groups[1].Value;
        using var reader = new StreamReader(new MemoryStream(page.Bytes), FindEncoding(charset.Trim('"', '\'', ' ')));
        return reader.ReadToEnd();
    }

    private static Encoding FindEncoding(string charset)
    {
        try
        {
            // The provider has the legacy Polish encodings, such as windows-1250 and iso-8859-2.
            return CodePagesEncodingProvider.Instance.GetEncoding(charset) ?? Encoding.GetEncoding(charset);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException)
        {
            return Encoding.UTF8;
        }
    }

    [GeneratedRegex("""<meta[^>]*charset\s*=\s*["']?\s*([\w-]+)""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DeclaredCharset();

    [LoggerMessage(LogLevel.Warning, "Reading a linked page failed: {Failure}.")]
    private static partial void LogPageFailed(ILogger logger, string failure);

    [LoggerMessage(LogLevel.Warning, "Reading failed: {Status}.")]
    private static partial void LogReadingFailed(ILogger logger, SourceStatus status);

    [LoggerMessage(LogLevel.Warning, "Link note recovery skipped because the database schema is not installed.")]
    private static partial void LogRecoveryWithoutSchema(ILogger logger);

    [LoggerMessage(LogLevel.Warning, "Reading a link note stopped: {FailureType}.")]
    private static partial void LogJobFailed(ILogger logger, string failureType);
}
