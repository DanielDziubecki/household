using System.Collections.Concurrent;
using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Household.Web.Extraction;
using Xunit;

namespace Household.Tests;

// HttpClient.DefaultProxy is process-wide; isolate the proxy control from other tests.
[CollectionDefinition("Page fetch proxy", DisableParallelization = true)]
public sealed class PageFetchProxyIsolation;

[Collection("Page fetch proxy")]
public sealed class PublicPageFetcherTests
{
    private static CancellationToken TestCancellation => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("relative/path")]
    [InlineData("https://")]
    [InlineData("https://public.example/path%not-an-escape")]
    [InlineData("ftp://public.example/page")]
    [InlineData("https://person@public.example/page")]
    [InlineData("https://@public.example/page")]
    [InlineData("https://public.example:80/page")]
    [InlineData("http://public.example:443/page")]
    [InlineData("http://intranet/page")]
    [InlineData("http://LOCALHOST./page")]
    [InlineData("http://hidden.localhost/page")]
    [InlineData("http://hidden.LOCAL./page")]
    [InlineData("http://hidden\u3002LOCAL./page")]
    [InlineData("http://hidden.internal/page")]
    [InlineData("http://hidden.home.ARPA./page")]
    public async Task InvalidUrlsAreRejectedBeforeDnsOrDial(string url)
    {
        var fetcher = new PublicPageFetcher(new PageFetchNetwork(
            (_, _) => throw new InvalidOperationException("Rejected URL reached DNS"),
            (_, _) => throw new InvalidOperationException("Rejected URL reached the dialer")));

        var result = await fetcher.FetchAsync(url, TestCancellation);

        Assert.Equal(PageFetchFailure.RejectedUrl, result.Failure);
        Assert.Null(result.Page);
    }

    [Theory]
    [InlineData("0.0.0.0")]
    [InlineData("10.1.2.3")]
    [InlineData("100.127.255.255")]
    [InlineData("127.0.0.1")]
    [InlineData("169.254.169.254")]
    [InlineData("172.31.1.2")]
    [InlineData("192.168.1.2")]
    [InlineData("192.0.0.8")]
    [InlineData("192.0.2.1")]
    [InlineData("192.88.99.1")]
    [InlineData("198.19.1.2")]
    [InlineData("198.51.100.1")]
    [InlineData("203.0.113.1")]
    [InlineData("224.0.0.1")]
    [InlineData("255.255.255.255")]
    [InlineData("::")]
    [InlineData("::1")]
    [InlineData("::ffff:127.0.0.1")]
    [InlineData("::ffff:192.168.1.2")]
    [InlineData("64:ff9b::a00:1")]
    [InlineData("100::1")]
    [InlineData("2001::1")]
    [InlineData("2001:db8::1")]
    [InlineData("2002:a00:1::1")]
    [InlineData("3fff::1")]
    [InlineData("fc00::1")]
    [InlineData("fd00::1")]
    [InlineData("fe80::1")]
    [InlineData("ff02::1")]
    public async Task DeniedAddressesNeverReachTheDialerAsLiteralsOrInMixedAnswers(string address)
    {
        var denied = IPAddress.Parse(address);
        var dnsCalls = new List<string>();
        var fetcher = new PublicPageFetcher(new PageFetchNetwork((host, _) =>
        {
            dnsCalls.Add(host);
            return Task.FromResult<IPAddress[]>([IPAddress.Parse("8.8.8.8"), denied]);
        }, (_, _) => throw new InvalidOperationException("Denied address reached the dialer")));
        var literal = denied.AddressFamily == AddressFamily.InterNetworkV6 ? $"[{address}]" : address;

        foreach (var url in new[] { $"http://{literal}/page", "http://public.example/page" })
        {
            var result = await fetcher.FetchAsync(url, TestCancellation);
            Assert.Equal(PageFetchFailure.RejectedAddress, result.Failure);
            Assert.Null(result.Page);
        }
        Assert.Equal(["public.example"], dnsCalls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EmptyOrFailedResolutionDoesNotDial(bool dnsFails)
    {
        var fetcher = new PublicPageFetcher(new PageFetchNetwork(
            (_, _) => dnsFails ? throw new SocketException((int)SocketError.HostNotFound) : Task.FromResult<IPAddress[]>([]),
            (_, _) => throw new InvalidOperationException("Unresolved host reached the dialer")));

        var result = await fetcher.FetchAsync("https://public.example/page", TestCancellation);

        Assert.Equal(PageFetchFailure.ResolutionFailed, result.Failure);
        Assert.Null(result.Page);
    }

    [Fact]
    public async Task HostnameTooLongForDnsFailsSafelyWithoutDialing()
    {
        var label = new string('a', 60);
        var fetcher = new PublicPageFetcher(PageFetchNetwork.Production with
        {
            Dial = (_, _) => throw new InvalidOperationException("Unresolvable host reached the dialer"),
        });

        var result = await fetcher.FetchAsync($"https://{label}.{label}.{label}.{label}.{label}.example/page", TestCancellation);

        Assert.Null(result.Page);
        Assert.Contains(result.Failure, new PageFetchFailure?[] { PageFetchFailure.RejectedUrl, PageFetchFailure.ResolutionFailed });
    }

    [Fact]
    public async Task RedirectedGetReturnsDecodedPageWithoutSendingCookiesOrUsingDefaultProxy()
    {
        await using var proxy = new PageServer((_, _) => Reply(200, "proxy control"u8.ToArray()));
        var oldProxy = HttpClient.DefaultProxy;
        HttpClient.DefaultProxy = new WebProxy($"http://127.0.0.1:{proxy.Port}");
        try
        {
            using var ordinary = new HttpClient();
            Assert.Equal("proxy control", await ordinary.GetStringAsync("http://begin.example/control", TestCancellation));
            var bytes = "Invented page: żółta kartka."u8.ToArray();
            await using var final = new PageServer((_, _) => Reply(200, Gzip(bytes), "Content-Encoding: gzip\r\nContent-Type: text/html; charset=utf-8\r\n"));
            await using var begin = new PageServer((_, _) => Reply(302, [], "Location: http://begin.example/done?value=sample\r\nSet-Cookie: fixture=value; Path=/\r\n"));
            var dns = new List<string>();
            var fetcher = new PublicPageFetcher(LocalNetwork(begin, host =>
            {
                dns.Add(host);
                return [IPAddress.Loopback];
            }, (endpoint, cancellationToken) => DialLocal(dns.Count == 2 ? final : begin, endpoint, cancellationToken)));

            var result = await fetcher.FetchAsync("http://begin.example:80/start", TestCancellation);

            Assert.Null(result.Failure);
            var page = Assert.IsType<PublicPage>(result.Page);
            Assert.Equal(bytes, page.Bytes);
            Assert.Equal("http://begin.example/done?value=sample", page.FinalUrl.AbsoluteUri);
            Assert.Equal("text/html; charset=utf-8", page.ContentType);
            Assert.Equal(["begin.example", "begin.example"], dns);
            AssertRequest(begin, "GET /start HTTP/1.1");
            AssertRequest(final, "GET /done?value=sample HTTP/1.1");
            Assert.Equal(1, proxy.Accepted);
        }
        finally
        {
            HttpClient.DefaultProxy = oldProxy;
        }
    }

    [Theory]
    [InlineData("public.example", true, true)]
    [InlineData("other.example", true, false)]
    [InlineData("public.example", false, false)]
    public async Task HttpsRequiresBothTrustedChainAndMatchingName(string certificateName, bool trusted, bool succeeds)
    {
        using var root = CreateRoot("Fixture root");
        using var outsideRoot = CreateRoot("Outside fixture trust");
        using var key = RSA.Create(2048);
        var request = new CertificateRequest($"CN={certificateName}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName(certificateName);
        request.CertificateExtensions.Add(san.Build());
        var now = DateTimeOffset.UtcNow;
        using var issued = request.Create(trusted ? root : outsideRoot, now.AddMinutes(-5), now.AddDays(1), [1]);
        using var certificate = issued.CopyWithPrivateKey(key);
        var chainPolicy = new X509ChainPolicy { TrustMode = X509ChainTrustMode.CustomRootTrust, RevocationMode = X509RevocationMode.NoCheck };
        chainPolicy.CustomTrustStore.Add(root);
        await using var server = new PageServer((_, _) => Reply(200, "tls fixture"u8.ToArray()), certificate);
        var fetcher = new PublicPageFetcher(LocalNetwork(server) with { ChainPolicy = chainPolicy });

        var result = await fetcher.FetchAsync("https://public.example:443/page", TestCancellation);
        await server.WaitForClosedConnectionAsync(TestCancellation);

        if (succeeds)
        {
            Assert.Equal("tls fixture"u8.ToArray(), Assert.IsType<PublicPage>(result.Page).Bytes);
            AssertRequest(server, "GET /page HTTP/1.1");
        }
        else
        {
            Assert.Null(result.Page);
            Assert.Equal(PageFetchFailure.NetworkError, result.Failure);
            Assert.Empty(server.Requests);
        }
        Assert.Equal(1, server.Accepted);
    }

    [Theory]
    [InlineData("http", "8.8.8.8", 80)]
    [InlineData("https", "2606:4700:4700::1111", 443)]
    [InlineData("http", "::ffff:8.8.8.8", 80)]
    public async Task PublicAnswersAreDialedByIpAndMismatchedPeerReceivesNoBytes(string scheme, string answer, int port)
    {
        await using var unexpectedPeer = new PageServer((_, _) => Reply(200, []), observeFirstByte: true);
        var dns = new List<string>();
        var dials = new ConcurrentQueue<IPEndPoint>();
        var fetcher = new PublicPageFetcher(new PageFetchNetwork((host, _) =>
        {
            dns.Add(host);
            return Task.FromResult<IPAddress[]>([IPAddress.Parse(answer)]);
        }, (endpoint, cancellationToken) =>
        {
            dials.Enqueue(endpoint);
            return DialLocal(unexpectedPeer, endpoint, cancellationToken);
        }));

        var result = await fetcher.FetchAsync($"{scheme}://public.example/path", TestCancellation);
        await unexpectedPeer.WaitForClosedConnectionAsync(TestCancellation);

        Assert.Equal(PageFetchFailure.PeerMismatch, result.Failure);
        Assert.Null(result.Page);
        Assert.Equal(["public.example"], dns);
        var expectedIp = IPAddress.Parse(answer.StartsWith("::ffff:", StringComparison.Ordinal) ? "8.8.8.8" : answer);
        Assert.Equal(new IPEndPoint(expectedIp, port), Assert.Single(dials));
        Assert.Equal(1, unexpectedPeer.Accepted);
        Assert.Equal(0, Assert.Single(unexpectedPeer.FirstReads));
    }

    [Theory]
    [InlineData(301)]
    [InlineData(302)]
    [InlineData(303)]
    [InlineData(307)]
    [InlineData(308)]
    public async Task RelativeRedirectResolvesAndDialsTheSameHostAgain(int status)
    {
        await using var server = new PageServer((request, _) => request.StartsWith("GET /area/start ", StringComparison.Ordinal)
            ? Reply(status, [], "Location: ./next?fixture=yes\r\n") : Reply(200, "redirect fixture"u8.ToArray()));
        var calls = new ConcurrentQueue<string>();
        var fetcher = new PublicPageFetcher(LocalNetwork(server, host =>
        {
            calls.Enqueue(host);
            return [IPAddress.Loopback];
        }, (endpoint, cancellationToken) =>
        {
            calls.Enqueue(endpoint.ToString());
            return DialLocal(server, endpoint, cancellationToken);
        }));

        var result = await fetcher.FetchAsync("http://public.example/area/start", TestCancellation);

        Assert.Equal("http://public.example/area/next?fixture=yes", Assert.IsType<PublicPage>(result.Page).FinalUrl.AbsoluteUri);
        Assert.Equal(["public.example", "127.0.0.1:80", "public.example", "127.0.0.1:80"], calls);
        Assert.Equal(2, server.Accepted);
    }

    [Theory]
    [InlineData("Location: /rebound\r\n", PageFetchFailure.RejectedAddress, 2)]
    [InlineData("Location: http://127.0.0.2/rejected\r\n", PageFetchFailure.RejectedAddress, 1)]
    [InlineData("Location: //hidden.INTERNAL./blocked\r\n", PageFetchFailure.RejectedUrl, 1)]
    [InlineData("Location: http://@other.example/blocked\r\n", PageFetchFailure.RejectedUrl, 1)]
    [InlineData("Location: http://other.example:81/blocked\r\n", PageFetchFailure.RejectedUrl, 1)]
    [InlineData("Location: http://[broken\r\n", PageFetchFailure.InvalidRedirect, 1)]
    [InlineData("Location: /invalid%escape\r\n", PageFetchFailure.InvalidRedirect, 1)]
    [InlineData("", PageFetchFailure.InvalidRedirect, 1)]
    public async Task RejectedRedirectsNeverConnectToTheNextServer(string location, PageFetchFailure expected, int expectedResolutions)
    {
        await using var rejected = new PageServer((_, _) => Reply(200, []));
        await using var start = new PageServer((_, _) => Reply(302, [], location));
        var resolves = 0;
        var dials = 0;
        var fetcher = new PublicPageFetcher(LocalNetwork(start, _ => ++resolves == 1 ? [IPAddress.Loopback] : [IPAddress.Parse("10.2.3.4")],
            (endpoint, cancellationToken) => DialLocal(Interlocked.Increment(ref dials) == 1 ? start : rejected, endpoint, cancellationToken)));

        var result = await fetcher.FetchAsync("http://public.example/start", TestCancellation);

        Assert.Equal(expected, result.Failure);
        Assert.Null(result.Page);
        Assert.Equal(expectedResolutions, resolves);
        Assert.Equal(1, dials);
        Assert.Equal(1, start.Accepted);
        Assert.Equal(0, rejected.Accepted);
    }

    [Fact]
    public async Task FourthRedirectIsNotResolvedOrConnected()
    {
        await using var beyond = new PageServer((_, _) => Reply(200, []));
        var requests = 0;
        await using var start = new PageServer((_, _) => Reply(302, [], Interlocked.Increment(ref requests) == 4
            ? "Location: http://beyond.example/unvisited\r\n" : "Location: /next\r\n"));
        var hosts = new List<string>();
        var dials = 0;
        var fetcher = new PublicPageFetcher(LocalNetwork(start, host =>
        {
            hosts.Add(host);
            return [IPAddress.Loopback];
        }, (endpoint, cancellationToken) => DialLocal(Interlocked.Increment(ref dials) <= 4 ? start : beyond, endpoint, cancellationToken)));

        var result = await fetcher.FetchAsync("http://public.example/start", TestCancellation);

        Assert.Equal(PageFetchFailure.RedirectLimit, result.Failure);
        Assert.Null(result.Page);
        Assert.Equal(4, start.Accepted);
        Assert.Equal(4, dials);
        Assert.Equal(["public.example", "public.example", "public.example", "public.example"], hosts);
        Assert.Equal(0, beyond.Accepted);
    }

    [Fact]
    public async Task RedirectsShareTheOriginalDeadline()
    {
        var clock = new FetchClock();
        var initialRequest = NewSignal();
        var redirect = NewSignal();
        var nextRequest = NewSignal();
        await using var server = new PageServer(async (request, stream, cancellationToken) =>
        {
            if (request.StartsWith("GET /start ", StringComparison.Ordinal))
            {
                initialRequest.TrySetResult();
                await redirect.Task.WaitAsync(cancellationToken);
                await stream.WriteAsync(Reply(302, [], "Location: /stalled\r\n"), cancellationToken);
            }
            else
            {
                nextRequest.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }
        });
        var fetcher = new PublicPageFetcher(LocalNetwork(server), TimeSpan.FromSeconds(1), clock);
        var fetch = fetcher.FetchAsync("http://public.example/start", TestCancellation);
        await initialRequest.Task.WaitAsync(TimeSpan.FromSeconds(5), TestCancellation);
        clock.Advance(TimeSpan.FromMilliseconds(700));
        redirect.SetResult();
        await nextRequest.Task.WaitAsync(TimeSpan.FromSeconds(5), TestCancellation);

        clock.Advance(TimeSpan.FromMilliseconds(350));
        var result = await fetch.WaitAsync(TimeSpan.FromSeconds(5), TestCancellation);

        Assert.Equal(PageFetchFailure.TimedOut, result.Failure);
        Assert.Null(result.Page);
    }

    [Theory]
    [InlineData("dns")]
    [InlineData("dial")]
    [InlineData("body")]
    public async Task CallerCancellationStopsStalledNetworkWorkWithoutReturningPartialContent(string blockedAt)
    {
        var blocked = NewSignal();
        var stopped = NewSignal();
        await using var server = new PageServer(async (_, stream, cancellationToken) =>
        {
            await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 100\r\n\r\npartial"u8.ToArray(), cancellationToken);
            blocked.TrySetResult();
            try
            {
                if (await stream.ReadAsync(new byte[1], cancellationToken) == 0)
                {
                    stopped.TrySetResult();
                }
            }
            catch (IOException)
            {
                stopped.TrySetResult();
            }
        });
        var inputs = LocalNetwork(server) with
        {
            Resolve = async (_, cancellationToken) =>
            {
                if (blockedAt == "dns")
                {
                    await StallAsync();
                }
                return [IPAddress.Loopback];

                async Task StallAsync() => await WaitForCancellationAsync(blocked, stopped, cancellationToken);
            },
            Dial = async (endpoint, cancellationToken) =>
            {
                if (blockedAt == "dial")
                {
                    await WaitForCancellationAsync(blocked, stopped, cancellationToken);
                }
                return await DialLocal(server, endpoint, cancellationToken);
            },
        };
        using var caller = CancellationTokenSource.CreateLinkedTokenSource(TestCancellation);
        var fetcher = new PublicPageFetcher(inputs);
        var fetch = fetcher.FetchAsync("http://public.example/start", caller.Token);
        await blocked.Task.WaitAsync(TimeSpan.FromSeconds(5), TestCancellation);

        await caller.CancelAsync();
        var result = await fetch.WaitAsync(TimeSpan.FromSeconds(5), TestCancellation);
        await stopped.Task.WaitAsync(TimeSpan.FromSeconds(5), TestCancellation);

        Assert.Equal(PageFetchFailure.Cancelled, result.Failure);
        Assert.Null(result.Page);
    }

    [Fact]
    public async Task CallerCancellationClosesTheSocketDuringTlsNegotiation()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var inputs = new PageFetchNetwork((_, _) => Task.FromResult<IPAddress[]>([IPAddress.Loopback]),
            (_, token) => PageFetchNetwork.Production.Dial((IPEndPoint)listener.LocalEndpoint, token), IPAddress.Loopback.Equals);
        using var caller = CancellationTokenSource.CreateLinkedTokenSource(TestCancellation);
        using var guard = CancellationTokenSource.CreateLinkedTokenSource(TestCancellation);
        guard.CancelAfter(TimeSpan.FromSeconds(5));
        var fetch = new PublicPageFetcher(inputs).FetchAsync("https://public.example/start", caller.Token);
        using var connection = await listener.AcceptTcpClientAsync(guard.Token);
        await using var stream = connection.GetStream();
        var buffer = new byte[8192];
        Assert.True(await stream.ReadAsync(buffer, guard.Token) > 0);
        Assert.Equal(0x16, buffer[0]); // TLS handshake record; the server will not answer.

        await caller.CancelAsync();
        var result = await fetch.WaitAsync(guard.Token);
        using var closeGuard = CancellationTokenSource.CreateLinkedTokenSource(guard.Token);
        closeGuard.CancelAfter(TimeSpan.FromSeconds(2));
        try
        {
            while (await stream.ReadAsync(buffer, closeGuard.Token) > 0) { }
        }
        catch (IOException)
        {
            // Some TCP stacks reset rather than gracefully close the connection.
        }

        Assert.Equal(new PageFetchResult(null, PageFetchFailure.Cancelled), result);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task EnforcesBothByteCapsOnChunkedInput(bool gzip, bool exactlyAtDownloadedLimit)
    {
        var downloadLimit = 2 * 1024 * 1024;
        var body = gzip ? Gzip(new byte[4 * 1024 * 1024 + 1]) : new byte[downloadLimit + (exactlyAtDownloadedLimit ? 0 : 1)];
        await using var server = new PageServer((_, _) => Chunked(body, gzip ? "Content-Encoding: gzip\r\n" : ""));
        var fetcher = new PublicPageFetcher(LocalNetwork(server));

        var result = await fetcher.FetchAsync("http://public.example/start", TestCancellation);

        if (exactlyAtDownloadedLimit)
        {
            Assert.Equal(downloadLimit, Assert.IsType<PublicPage>(result.Page).Bytes.Length);
        }
        else
        {
            Assert.Null(result.Page);
            Assert.Equal(gzip ? PageFetchFailure.DecodedTooLarge : PageFetchFailure.DownloadTooLarge, result.Failure);
        }
    }

    [Theory]
    [InlineData("status", PageFetchFailure.HttpError)]
    [InlineData("network", PageFetchFailure.NetworkError)]
    [InlineData("encoding", PageFetchFailure.InvalidEncoding)]
    [InlineData("invalid gzip", PageFetchFailure.InvalidEncoding)]
    [InlineData("truncated gzip", PageFetchFailure.InvalidEncoding)]
    [InlineData("empty gzip", PageFetchFailure.InvalidEncoding)]
    [InlineData("trailing junk", PageFetchFailure.InvalidEncoding)]
    public async Task UnreadableResponsesReturnOnlyASafeCategory(string scenario, PageFetchFailure expected)
    {
        await using var server = new PageServer((_, _) => scenario switch
        {
            "status" => Reply(503, "invented upstream failure"u8.ToArray()),
            "network" => "HTTP/1.1 200 OK\r\nContent-Length: 100\r\n\r\npartial"u8.ToArray(),
            "encoding" => Reply(200, "invented unsupported body"u8.ToArray(), "Content-Encoding: deflate\r\n"),
            "invalid gzip" => Reply(200, "invented invalid gzip"u8.ToArray(), "Content-Encoding: gzip\r\n"),
            "truncated gzip" => Reply(200, Gzip("invented truncated gzip"u8.ToArray())[..^4], "Content-Encoding: gzip\r\n"),
            "trailing junk" => Reply(200, [.. Gzip("invented gzip"u8.ToArray()), .. "junk"u8], "Content-Encoding: gzip\r\n"),
            _ => Reply(200, [], "Content-Encoding: gzip\r\n"),
        });
        var fetcher = new PublicPageFetcher(LocalNetwork(server));

        var result = await fetcher.FetchAsync("http://public.example/start", TestCancellation);

        Assert.Equal(new PageFetchResult(null, expected), result);
    }

    [Fact]
    public async Task ValidConcatenatedGzipReturnsTheContentOfEveryMember()
    {
        byte[] gzip = [.. Gzip("first "u8.ToArray()), .. Gzip("second"u8.ToArray())];
        await using var server = new PageServer((_, _) => Reply(200, gzip, "Content-Encoding: gzip\r\n"));
        var fetcher = new PublicPageFetcher(LocalNetwork(server));

        var result = await fetcher.FetchAsync("http://public.example/page", TestCancellation);

        Assert.Equal("first second"u8.ToArray(), Assert.IsType<PublicPage>(result.Page).Bytes);
    }

    [Fact]
    public async Task EveryHopSendsTheSamePlainUserAgentToServersThatRefuseRequestsWithoutOne()
    {
        await using var server = new PageServer((request, _) =>
            !request.Contains("\nUser-Agent: ", StringComparison.Ordinal) ? Reply(403, [])
            : request.StartsWith("GET /start ", StringComparison.Ordinal) ? Reply(302, [], "Location: /page\r\n")
            : Reply(200, "readable"u8.ToArray()));
        var fetcher = new PublicPageFetcher(LocalNetwork(server));

        var result = await fetcher.FetchAsync("http://public.example/start", TestCancellation);

        Assert.Equal("readable"u8.ToArray(), Assert.IsType<PublicPage>(result.Page).Bytes);
        Assert.Equal(2, server.Requests.Count);
        Assert.All(server.Requests, request =>
        {
            Assert.Contains("\nUser-Agent: Household/1.0\n", request, StringComparison.Ordinal);
            Assert.Contains("\nAccept: text/html\n", request, StringComparison.Ordinal);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnreachableFirstAddressFallsBackToTheNextVettedOneWithoutResolvingAgain(bool stalls)
    {
        await using var server = new PageServer((_, _) => Reply(200, "second address"u8.ToArray()));
        var unreachable = IPAddress.Parse("2606:4700:4700::1111");
        var clock = new FetchClock();
        var stalled = NewSignal();
        var resolves = 0;
        var dials = new ConcurrentQueue<IPAddress>();
        var fetcher = new PublicPageFetcher(LocalNetwork(server, _ =>
        {
            resolves++;
            return [unreachable, IPAddress.Loopback];
        }, async (endpoint, cancellationToken) =>
        {
            dials.Enqueue(endpoint.Address);
            if (endpoint.Address.Equals(unreachable))
            {
                if (!stalls)
                {
                    throw new SocketException((int)SocketError.NetworkUnreachable);
                }
                await WaitForCancellationAsync(stalled, NewSignal(), cancellationToken);
            }
            return await DialLocal(server, endpoint, cancellationToken);
        }), TimeSpan.FromSeconds(10), clock);

        var fetch = fetcher.FetchAsync("http://public.example/page", TestCancellation);
        if (stalls)
        {
            await stalled.Task.WaitAsync(TimeSpan.FromSeconds(5), TestCancellation);
            clock.Advance(TimeSpan.FromSeconds(6));
        }
        var result = await fetch.WaitAsync(TimeSpan.FromSeconds(5), TestCancellation);

        Assert.Equal("second address"u8.ToArray(), Assert.IsType<PublicPage>(result.Page).Bytes);
        Assert.Equal([unreachable, IPAddress.Loopback], dials);
        Assert.Equal(1, resolves);
    }

    [Fact]
    public async Task EveryUnreachableAddressIsTriedOnceAndThenTheFetchFails()
    {
        IPAddress[] answers = [IPAddress.Parse("2606:4700:4700::1111"), IPAddress.Parse("8.8.8.8"), IPAddress.Parse("1.1.1.1")];
        var dials = new ConcurrentQueue<IPAddress>();
        var fetcher = new PublicPageFetcher(new PageFetchNetwork((_, _) => Task.FromResult(answers), (endpoint, _) =>
        {
            dials.Enqueue(endpoint.Address);
            throw new SocketException((int)SocketError.ConnectionRefused);
        }));

        var result = await fetcher.FetchAsync("http://public.example/page", TestCancellation);

        Assert.Equal(new PageFetchResult(null, PageFetchFailure.NetworkError), result);
        Assert.Equal(answers, dials);
    }

    [Fact]
    public async Task AttemptsOnSeveralAddressesShareTheOriginalDeadline()
    {
        var clock = new FetchClock();
        TaskCompletionSource[] stalled = [NewSignal(), NewSignal()];
        var dials = 0;
        var fetcher = new PublicPageFetcher(new PageFetchNetwork(
            (_, _) => Task.FromResult<IPAddress[]>([IPAddress.Parse("2606:4700:4700::1111"), IPAddress.Parse("8.8.8.8")]),
            async (_, cancellationToken) =>
            {
                await WaitForCancellationAsync(stalled[dials++], NewSignal(), cancellationToken);
                throw new InvalidOperationException("A stalled dial went on without cancellation");
            }), TimeSpan.FromSeconds(10), clock);
        var fetch = fetcher.FetchAsync("http://public.example/page", TestCancellation);
        await stalled[0].Task.WaitAsync(TimeSpan.FromSeconds(5), TestCancellation);
        clock.Advance(TimeSpan.FromSeconds(6));
        await stalled[1].Task.WaitAsync(TimeSpan.FromSeconds(5), TestCancellation);

        clock.Advance(TimeSpan.FromSeconds(4));
        var result = await fetch.WaitAsync(TimeSpan.FromSeconds(5), TestCancellation);

        Assert.Equal(new PageFetchResult(null, PageFetchFailure.TimedOut), result);
        Assert.Equal(2, dials);
    }

    [Theory]
    [InlineData("8.8.8.8", PageFetchFailure.PeerMismatch)]
    [InlineData("127.0.0.1", PageFetchFailure.NetworkError)]
    public async Task NoOtherAddressIsTriedAfterAPeerMismatchOrOnceConnected(string first, PageFetchFailure expected)
    {
        // The server closes every connection without an answer.
        await using var server = new PageServer((_, _) => []);
        var dials = new ConcurrentQueue<IPAddress>();
        var fetcher = new PublicPageFetcher(LocalNetwork(server, _ => [IPAddress.Parse(first), IPAddress.Parse("1.1.1.1")],
            (endpoint, cancellationToken) =>
            {
                dials.Enqueue(endpoint.Address);
                return DialLocal(server, endpoint, cancellationToken);
            }));

        var result = await fetcher.FetchAsync("http://public.example/page", TestCancellation);

        Assert.Equal(new PageFetchResult(null, expected), result);
        Assert.Equal(IPAddress.Parse(first), Assert.Single(dials));
    }

    [Fact]
    public async Task RedirectLocationWithPolishLettersIsReadAsUtf8()
    {
        await using var server = new PageServer((request, _) => request.StartsWith("GET /start ", StringComparison.Ordinal)
            ? Reply(302, [], "Location: /zaj\u0119cia\r\n") : Reply(200, []));
        var fetcher = new PublicPageFetcher(LocalNetwork(server));

        var result = await fetcher.FetchAsync("http://public.example/start", TestCancellation);

        Assert.Equal("http://public.example/zaj%C4%99cia", Assert.IsType<PublicPage>(result.Page).FinalUrl.AbsoluteUri);
        Assert.StartsWith("GET /zaj%C4%99cia HTTP/1.1\n", server.Requests.Last(), StringComparison.Ordinal);
    }

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static async Task WaitForCancellationAsync(TaskCompletionSource blocked, TaskCompletionSource stopped, CancellationToken cancellationToken)
    {
        blocked.TrySetResult();
        try
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        }
        finally
        {
            stopped.TrySetResult();
        }
    }

    private sealed class FetchClock : TimeProvider
    {
        private readonly Lock _lock = new();
        private readonly List<DeadlineTimer> _timers = [];
        private TimeSpan _elapsed;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            lock (_lock)
            {
                var timer = new DeadlineTimer(callback, state, _elapsed + dueTime);
                _timers.Add(timer);
                return timer;
            }
        }

        public void Advance(TimeSpan amount)
        {
            lock (_lock)
            {
                _elapsed += amount;
                foreach (var timer in _timers.Where(timer => timer.Due <= _elapsed).ToArray())
                {
                    timer.Fire();
                }
            }
        }

        private sealed class DeadlineTimer(TimerCallback callback, object? state, TimeSpan due) : ITimer
        {
            private int _firedOrDisposed;
            public TimeSpan Due { get; } = due;
            public void Fire()
            {
                if (Interlocked.Exchange(ref _firedOrDisposed, 1) == 0)
                {
                    callback(state);
                }
            }
            public bool Change(TimeSpan dueTime, TimeSpan period) => throw new NotSupportedException();
            public void Dispose() => Interlocked.Exchange(ref _firedOrDisposed, 1);
            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }

    private static byte[] Chunked(byte[] body, string headers) =>
        [.. Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nTransfer-Encoding: chunked\r\nConnection: close\r\n{headers}\r\n{body.Length.ToString("X", CultureInfo.InvariantCulture)}\r\n"), .. body, .. "\r\n0\r\n\r\n"u8];

    private static X509Certificate2 CreateRoot(string name)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest($"CN={name}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true));
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(2));
    }

    private static void AssertRequest(PageServer server, string line)
    {
        var request = Assert.Single(server.Requests);
        Assert.StartsWith(line + "\n", request, StringComparison.Ordinal);
        Assert.Contains("\nAccept-Encoding: gzip\n", request, StringComparison.Ordinal);
        Assert.DoesNotContain("\nCookie:", request, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("\nAuthorization:", request, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("\nProxy-Authorization:", request, StringComparison.OrdinalIgnoreCase);
    }

    internal static PageFetchNetwork LocalNetwork(PageServer server, Func<string, IPAddress[]>? resolve = null,
        Func<IPEndPoint, CancellationToken, ValueTask<Socket>>? dial = null) => new(
        (host, _) => Task.FromResult(resolve is null ? [IPAddress.Loopback] : resolve(host)),
        dial ?? ((endpoint, cancellationToken) => DialLocal(server, endpoint, cancellationToken)), address => address.Equals(IPAddress.Loopback));

    internal static async ValueTask<Socket> DialLocal(PageServer server, IPEndPoint endpoint, CancellationToken cancellationToken)
    {
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            await socket.ConnectAsync(new IPEndPoint(server.Address, server.Port), cancellationToken);
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    internal static byte[] Gzip(byte[] bytes)
    {
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionMode.Compress, leaveOpen: true))
        {
            gzip.Write(bytes);
        }
        return output.ToArray();
    }

    internal static byte[] Reply(int status, byte[] body, string headers = "") =>
        [.. Encoding.UTF8.GetBytes($"HTTP/1.1 {status.ToString(CultureInfo.InvariantCulture)} Fixture\r\nConnection: close\r\nContent-Length: {body.Length.ToString(CultureInfo.InvariantCulture)}\r\n{headers}\r\n"), .. body];

    internal sealed class PageServer : IAsyncDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _serving;
        private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _accepted;

        public PageServer(Func<string, CancellationToken, byte[]> answer, X509Certificate2? certificate = null, bool observeFirstByte = false, IPAddress? address = null)
            : this(async (request, stream, cancellationToken) => await stream.WriteAsync(answer(request, cancellationToken), cancellationToken), certificate, observeFirstByte, address) { }

        public PageServer(Func<string, Stream, CancellationToken, Task> answer, X509Certificate2? certificate = null, bool observeFirstByte = false, IPAddress? address = null)
        {
            Address = address ?? IPAddress.Loopback;
            _listener = new TcpListener(Address, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _serving = ServeAsync(answer, certificate, observeFirstByte);
        }

        public IPAddress Address { get; }
        public int Port { get; }
        public int Accepted => Volatile.Read(ref _accepted);
        public ConcurrentQueue<string> Requests { get; } = [];
        public ConcurrentQueue<int> FirstReads { get; } = [];

        public Task WaitForClosedConnectionAsync(CancellationToken cancellationToken) => _closed.Task.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);

        private async Task ServeAsync(Func<string, Stream, CancellationToken, Task> answer, X509Certificate2? certificate, bool observeFirstByte)
        {
            var cancellationToken = _stop.Token;
            try
            {
                while (true)
                {
                    using var client = await _listener.AcceptTcpClientAsync(cancellationToken);
                    Interlocked.Increment(ref _accepted);
                    try
                    {
                        await using var network = client.GetStream();
                        if (observeFirstByte)
                        {
                            FirstReads.Enqueue(await network.ReadAsync(new byte[1], cancellationToken));
                            continue;
                        }
                        await using var tls = certificate is null ? null : new SslStream(network);
                        if (tls is not null)
                        {
                            await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = certificate }, cancellationToken);
                        }
                        var stream = (Stream?)tls ?? network;
                        using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
                        if (await reader.ReadLineAsync(cancellationToken) is not { } line)
                        {
                            continue;
                        }
                        var request = new StringBuilder(line).Append('\n');
                        while (await reader.ReadLineAsync(cancellationToken) is { Length: > 0 } header)
                        {
                            request.Append(header).Append('\n');
                        }
                        var text = request.ToString();
                        Requests.Enqueue(text);
                        await answer(text, stream, cancellationToken);
                    }
                    catch (Exception exception) when (exception is IOException or System.Security.Authentication.AuthenticationException)
                    {
                        // Some tests deliberately terminate the connection during TLS or a body read.
                    }
                    finally
                    {
                        _closed.TrySetResult();
                    }
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        }

        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync();
            await _serving;
            _listener.Stop();
            _stop.Dispose();
        }
    }
}
