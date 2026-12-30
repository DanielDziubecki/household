using System.Buffers.Binary;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Security.Cryptography.X509Certificates;
using OpenTelemetry;

[assembly: InternalsVisibleTo("Household.Tests")]

namespace Household.Web.Extraction;

public enum PageFetchFailure
{
    RejectedUrl,
    RejectedAddress,
    ResolutionFailed,
    NetworkError,
    PeerMismatch,
    InvalidRedirect,
    RedirectLimit,
    HttpError,
    InvalidEncoding,
    Cancelled,
    TimedOut,
    DownloadTooLarge,
    DecodedTooLarge,
}

public sealed record PublicPage(Uri FinalUrl, byte[] Bytes, string? ContentType);

public sealed record PageFetchResult(PublicPage? Page, PageFetchFailure? Failure);

internal sealed record PageFetchNetwork(
    Func<string, CancellationToken, Task<IPAddress[]>> Resolve,
    Func<IPEndPoint, CancellationToken, ValueTask<Socket>> Dial,
    Func<IPAddress, bool>? FixtureAddress = null,
    X509ChainPolicy? ChainPolicy = null)
{
    internal static PageFetchNetwork Production { get; } = new(Dns.GetHostAddressesAsync, DialIpAsync);

    private static async ValueTask<Socket> DialIpAsync(IPEndPoint endpoint, CancellationToken cancellationToken)
    {
        var socket = new Socket(endpoint.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            await socket.ConnectAsync(endpoint, cancellationToken);
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }
}

public sealed class PublicPageFetcher
{
    private const int MaxRedirects = 3;
    private const int MaxDownloadedBytes = 2 * 1024 * 1024;
    private const int MaxDecodedBytes = 4 * 1024 * 1024;
    // An address that doesn't answer must leave time in the budget for the next one.
    private static readonly TimeSpan DialLimitBeforeNextAddress = TimeSpan.FromSeconds(1);
    private readonly PageFetchNetwork _network;
    private readonly TimeSpan _timeLimit;
    private readonly TimeProvider _clock;

    internal PublicPageFetcher(PageFetchNetwork network, TimeSpan? timeLimit = null, TimeProvider? clock = null)
    {
        _network = network;
        _timeLimit = timeLimit ?? TimeSpan.FromSeconds(10);
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<PageFetchResult> FetchAsync(string url, CancellationToken cancellationToken)
    {
        // Unlike other outbound clients, every part of this destination comes from a private note.
        using var noTraces = SuppressInstrumentationScope.Begin();
        using var deadline = new CancellationTokenSource(_timeLimit, _clock);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);
        try
        {
            var result = await FetchWithinBudgetAsync(url, linked.Token);
            linked.Token.ThrowIfCancellationRequested();
            return result;
        }
        // Closing the socket on cancellation can surface as any I/O error, not only as a cancellation.
        catch (Exception) when (linked.IsCancellationRequested)
        {
            return Failed(cancellationToken.IsCancellationRequested ? PageFetchFailure.Cancelled : PageFetchFailure.TimedOut);
        }
    }

    private async Task<PageFetchResult> FetchWithinBudgetAsync(string url, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (ValidUrl(url) is not { } target)
        {
            return Failed(PageFetchFailure.RejectedUrl);
        }
        try
        {
            for (var hop = 0; ; hop++)
            {
                var (addresses, failure) = await ResolveAsync(target, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                if (addresses is null)
                {
                    return Failed(failure ?? PageFetchFailure.ResolutionFailed);
                }
                using var handler = CreateHandler(addresses, target.Port, cancellationToken);
                using var client = new HttpClient(handler, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };
                using var request = new HttpRequestMessage(HttpMethod.Get, target);
                request.Headers.ConnectionClose = true;
                // Many public sites refuse requests without a User-Agent; this one identifies no person, address or host.
                request.Headers.UserAgent.ParseAdd("Household/1.0");
                request.Headers.Accept.ParseAdd("text/html");
                request.Headers.AcceptEncoding.ParseAdd("gzip");
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
                if (response.StatusCode is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther or
                    HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)
                {
                    if (hop == MaxRedirects)
                    {
                        return Failed(PageFetchFailure.RedirectLimit);
                    }
                    if (RedirectTarget(target, response) is not { } next)
                    {
                        return Failed(PageFetchFailure.InvalidRedirect);
                    }
                    if (ValidUrl(next.OriginalString) is null)
                    {
                        return Failed(PageFetchFailure.RejectedUrl);
                    }
                    target = next;
                    continue;
                }
                if (!response.IsSuccessStatusCode)
                {
                    return Failed(PageFetchFailure.HttpError);
                }
                return await ReadPageAsync(target, response.Content, cancellationToken);
            }
        }
        catch (HttpRequestException error) when (error.InnerException is PeerMismatchException)
        {
            return Failed(PageFetchFailure.PeerMismatch);
        }
        catch (InvalidDataException)
        {
            return Failed(PageFetchFailure.InvalidEncoding);
        }
        catch (Exception error) when (error is HttpRequestException or SocketException or IOException)
        {
            return Failed(PageFetchFailure.NetworkError);
        }
    }

    private static PageFetchResult Failed(PageFetchFailure failure) => new(null, failure);

    private static Uri? RedirectTarget(Uri current, HttpResponseMessage response)
    {
        if (!response.Headers.NonValidated.TryGetValues("Location", out var locations) || locations.Count != 1)
        {
            return null;
        }
        var location = locations.First();
        return location.Length > 0 && !MalformedCharacters(location) && Uri.TryCreate(current, location, out var next) ? next : null;
    }

    private SocketsHttpHandler CreateHandler(IPAddress[] addresses, int port, CancellationToken fetchCancellation)
    {
        var connected = false;
        return new()
        {
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.None,
            UseProxy = false,
            UseCookies = false,
            Credentials = null,
            ActivityHeadersPropagator = null,
            MaxResponseDrainSize = 0,
            // Do not let chain building make its own HTTP requests for intermediate certificates.
            SslOptions = new()
            {
                CertificateChainPolicy = _network.ChainPolicy ?? new()
                {
                    DisableCertificateDownloads = true,
                    RevocationMode = X509RevocationMode.NoCheck,
                },
            },
            ConnectCallback = async (_, connectCancellation) =>
            {
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(fetchCancellation, connectCancellation);
                // The handler retries by itself when a server closes without answering; a hop gets only one connection.
                if (connected)
                {
                    throw new IOException();
                }
                var (socket, address) = await DialFirstReachableAsync(addresses, port, linked.Token);
                connected = true;
                if (socket.RemoteEndPoint is not IPEndPoint peer || !Normalize(peer.Address).Equals(address))
                {
                    socket.Dispose();
                    throw new PeerMismatchException();
                }
                // The handler lets an abandoned TLS handshake run on; the end of the fetch must close it.
                fetchCancellation.Register(socket.Dispose);
                return new NetworkStream(socket, ownsSocket: true);
            },
        };
    }

    private async Task<(Socket Socket, IPAddress Address)> DialFirstReachableAsync(IPAddress[] addresses, int port, CancellationToken cancellationToken)
    {
        foreach (var address in addresses[..^1])
        {
            using var limit = new CancellationTokenSource(DialLimitBeforeNextAddress, _clock);
            using var attempt = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, limit.Token);
            try
            {
                return (await _network.Dial(new IPEndPoint(address, port), attempt.Token), address);
            }
            catch (Exception error) when (error is SocketException or OperationCanceledException && !cancellationToken.IsCancellationRequested)
            {
                // No connection was made: try the next vetted address.
            }
        }
        return (await _network.Dial(new IPEndPoint(addresses[^1], port), cancellationToken), addresses[^1]);
    }

    private sealed class PeerMismatchException : IOException;

    private static async Task<PageFetchResult> ReadPageAsync(Uri target, HttpContent content, CancellationToken cancellationToken)
    {
        var gzip = false;
        if (content.Headers.NonValidated.TryGetValues("Content-Encoding", out var encodings))
        {
            var encoding = encodings.Count == 1 ? encodings.First() : null;
            gzip = string.Equals(encoding, "gzip", StringComparison.OrdinalIgnoreCase);
            if (!gzip && !string.Equals(encoding, "identity", StringComparison.OrdinalIgnoreCase))
            {
                return Failed(PageFetchFailure.InvalidEncoding);
            }
        }
        await using var body = await content.ReadAsStreamAsync(cancellationToken);
        using var downloaded = new MemoryStream();
        if (!await CopyWithinLimitAsync(body, downloaded, MaxDownloadedBytes, cancellationToken))
        {
            return Failed(PageFetchFailure.DownloadTooLarge);
        }
        var contentType = content.Headers.ContentType?.ToString();
        if (!gzip)
        {
            return new PageFetchResult(new PublicPage(target, downloaded.ToArray(), contentType), null);
        }
        // Even a member with no decoded bytes needs a header, deflate block and trailer.
        if (downloaded.Length < 20)
        {
            return Failed(PageFetchFailure.InvalidEncoding);
        }
        downloaded.Position = 0;
        await using var decoder = new GZipStream(downloaded, CompressionMode.Decompress, leaveOpen: true);
        using var decoded = new MemoryStream();
        if (!await CopyWithinLimitAsync(decoder, decoded, MaxDecodedBytes, cancellationToken))
        {
            return Failed(PageFetchFailure.DecodedTooLarge);
        }
        if (!EndsWithTrailerOf(downloaded.GetBuffer().AsSpan(0, (int)downloaded.Length), decoded.GetBuffer().AsSpan(0, (int)decoded.Length)))
        {
            return Failed(PageFetchFailure.InvalidEncoding);
        }
        return new PageFetchResult(new PublicPage(target, decoded.ToArray(), contentType), null);
    }

    /// <summary>
    /// GZipStream returns the partial content of a truncated file and ignores trailing data. Its strict mode is a process-wide
    /// switch that would also change PDF reading, so check here that the file ends with the last member's CRC-32 and length.
    /// </summary>
    private static bool EndsWithTrailerOf(ReadOnlySpan<byte> gzip, ReadOnlySpan<byte> decoded)
    {
        var length = BinaryPrimitives.ReadUInt32LittleEndian(gzip[^4..]);
        if (length > decoded.Length)
        {
            return false;
        }
        var crc = uint.MaxValue;
        foreach (var value in decoded[^(int)length..])
        {
            crc ^= value;
            for (var bit = 0; bit < 8; bit++)
            {
                crc = (crc >> 1) ^ (0xEDB88320 & (0 - (crc & 1)));
            }
        }
        return ~crc == BinaryPrimitives.ReadUInt32LittleEndian(gzip[^8..]);
    }

    private static async Task<bool> CopyWithinLimitAsync(Stream input, MemoryStream output, int limit, CancellationToken cancellationToken)
    {
        var buffer = new byte[16 * 1024];
        while (true)
        {
            var remaining = limit - (int)output.Length;
            var read = await input.ReadAsync(buffer.AsMemory(0, Math.Min(buffer.Length, remaining + 1)), cancellationToken);
            if (read == 0)
            {
                return true;
            }
            if (read > remaining)
            {
                return false;
            }
            output.Write(buffer, 0, read);
        }
    }

    private async Task<(IPAddress[]? Addresses, PageFetchFailure? Failure)> ResolveAsync(Uri target, CancellationToken cancellationToken)
    {
        IPAddress[] answers;
        try
        {
            answers = IPAddress.TryParse(target.IdnHost, out var address)
                ? [address] : await _network.Resolve(target.IdnHost, cancellationToken).WaitAsync(cancellationToken);
        }
        // The resolver rejects a name that is too long with an ArgumentException.
        catch (Exception error) when (error is SocketException or ArgumentException)
        {
            return (null, PageFetchFailure.ResolutionFailed);
        }
        if (answers.Length == 0)
        {
            return (null, PageFetchFailure.ResolutionFailed);
        }
        return answers.All(answer => IsPublic(answer) || _network.FixtureAddress?.Invoke(answer) == true)
            ? ([.. answers.Select(Normalize)], null) : (null, PageFetchFailure.RejectedAddress);
    }

    private static IPAddress Normalize(IPAddress address) => address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;

    private static bool IsPublic(IPAddress answer)
    {
        var address = Normalize(answer);
        var bytes = address.GetAddressBytes();
        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            // IPv4 special-use blocks: this is deliberately conservative, including entire protocol assignment blocks.
            return bytes switch
            {
                [0 or 10 or 127 or >= 224, ..] or [100, >= 64 and <= 127, ..] or [169, 254, ..] or [172, >= 16 and <= 31, ..] or
                [192, 168, ..] or [192, 0, 0 or 2, _] or [192, 88, 99, _] or [198, 18 or 19, ..] or
                [198, 51, 100, _] or [203, 0, 113, _] => false,
                _ => true,
            };
        }
        // Only global unicast 2000::/3, excluding protocol assignments, documentation and 6to4.
        return address.AddressFamily == AddressFamily.InterNetworkV6 && address.ScopeId == 0 && bytes switch
        {
            [0x20, 0x01, 0x00 or 0x01, ..] or [0x20, 0x01, 0x0d, 0xb8, ..] or [0x20, 0x02, ..] or [0x3f, 0xff, < 0x10, ..] => false,
            [>= 0x20 and <= 0x3f, ..] => true,
            _ => false,
        };
    }

    private static bool MalformedCharacters(string raw) => raw.Where((c, index) => char.IsWhiteSpace(c) || char.IsControl(c) || c == '\\' ||
        (c == '%' && !(index + 2 < raw.Length && char.IsAsciiHexDigit(raw[index + 1]) && char.IsAsciiHexDigit(raw[index + 2])))).Any();

    private static Uri? ValidUrl(string raw)
    {
        if (MalformedCharacters(raw) ||
            !Uri.TryCreate(raw, UriKind.Absolute, out var url) || url.Scheme is not ("http" or "https") || !url.IsDefaultPort ||
            !raw.AsSpan(url.Scheme.Length).StartsWith("://", StringComparison.Ordinal))
        {
            return null;
        }
        var authority = raw.AsSpan(url.Scheme.Length + 3);
        var end = authority.IndexOfAny('/', '?', '#');
        if ((end < 0 ? authority : authority[..end]).Contains('@'))
        {
            return null;
        }
        if (url.HostNameType is UriHostNameType.IPv4 or UriHostNameType.IPv6)
        {
            return url;
        }
        var host = url.IdnHost.TrimEnd('.').ToLowerInvariant();
        return url.HostNameType == UriHostNameType.Dns && host.Contains('.') &&
            !host.EndsWith(".localhost", StringComparison.Ordinal) && !host.EndsWith(".local", StringComparison.Ordinal) &&
            !host.EndsWith(".internal", StringComparison.Ordinal) && host != "home.arpa" && !host.EndsWith(".home.arpa", StringComparison.Ordinal)
            ? url : null;
    }
}
