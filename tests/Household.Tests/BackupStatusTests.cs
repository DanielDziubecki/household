using System.Collections.Concurrent;
using System.Net;
using System.Text;
using Household.Web.Backups;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Household.Tests;

public sealed class BackupStatusTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    internal const string ClientName = "BackupStatus";
    private const string Current = "Kopia zapasowa jest aktualna";
    private const string Failed = "Ostatnia kopia zapasowa się nie udała";
    private const string Overdue = "Kopia zapasowa się spóźnia";
    private const string Unverified = "Nie udało się sprawdzić kopii zapasowej";
    private const string SuccessUrl = "GET https://invented-bucket.storage.example.test/postgres-backup/last-success.json";
    private const string FailureUrl = "GET https://invented-bucket.storage.example.test/postgres-backup/last-failure.json";
    private static readonly TimeSpan Watchdog = TimeSpan.FromSeconds(30);
    // The captured worker runs finished between 09:33 and 09:35 UTC; the invented schedule starts them at 09:30.
    private static readonly DateTimeOffset AfterRun = new(2026, 12, 30, 9, 35, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset NextDeadline = new(2026, 12, 31, 10, 0, 0, TimeSpan.Zero);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(null)]
    [InlineData("page")]
    public async Task VerifiedCopyStaysCurrentUntilTheNextRunsDeadlineEvenWithinOneCacheEntry(string? region)
    {
        var storage = new Storage { Answer = Captured("verified") };
        using var home = await Home.OpenAsync(postgres, storage, NextDeadline.AddSeconds(-1));

        AssertOnly(null, await home.ReadAsync(region));
        home.Clock.Now = NextDeadline;
        AssertOnly(Overdue, await home.ReadAsync(region));

        Assert.Equal([FailureUrl, SuccessUrl], storage.Requests.Order());
    }

    [Fact]
    public async Task OlderFailureDoesNotMaskAMissedRun()
    {
        var storage = new Storage { Answer = Captured("failed") };
        using var home = await Home.OpenAsync(postgres, storage, NextDeadline.AddSeconds(-1));

        AssertOnly(Failed, await home.ReadAsync());
        home.Clock.Now = NextDeadline;
        AssertOnly(Overdue, await home.ReadAsync());
    }

    [Fact]
    public async Task MissingStatusIsOverdueAndRememberedForAMinute()
    {
        var storage = new Storage();
        using var home = await Home.OpenAsync(postgres, storage, AfterRun);

        AssertOnly(Overdue, await home.ReadAsync());
        storage.Answer = Captured("verified");
        home.Clock.Now = AfterRun.AddSeconds(59);
        AssertOnly(Overdue, await home.ReadAsync());
        Assert.Equal(2, storage.Requests.Count);
        home.Clock.Now = AfterRun.AddSeconds(60);
        AssertOnly(null, await home.ReadAsync());
        Assert.Equal(4, storage.Requests.Count);
    }

    [Fact]
    public async Task CopyIsCurrentWhenAMissingFailureRecordIsReportedWithoutACode()
    {
        var captured = Captured("verified");
        var storage = new Storage { Answer = name => name == "last-failure.json" ? (HttpStatusCode.NotFound, "") : captured(name) };
        using var home = await Home.OpenAsync(postgres, storage, AfterRun);

        AssertOnly(null, await home.ReadAsync());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("page")]
    public async Task WorkersFailedAttemptWarnsOnlyTheOwnerBelowTheCalendarAndClearsAfterRecovery(string? region)
    {
        var storage = new Storage { Answer = Captured("failed") };
        // The worker kept the record of its earlier verified copy.
        Assert.Equal(Fixture("verified", "last-success.json"), Fixture("failed", "last-success.json"));
        using var home = await Home.OpenAsync(postgres, storage, AfterRun);

        var calendar = await home.ReadAsync(region);
        AssertOnly(Failed, calendar);
        Assert.True(calendar.IndexOf(Failed, StringComparison.Ordinal) > calendar.IndexOf("class=\"none\"", StringComparison.Ordinal));
        var payments = await home.ReadAsync(region, "/payments");
        Assert.Contains("id=\"payments\"", payments, StringComparison.Ordinal);
        Assert.DoesNotContain("class=\"backup", payments, StringComparison.Ordinal);

        using var member = new AuthTests.Browser(home.App);
        await OwnerPrivacyTests.SignInAsync(home.Google, member, OwnerPrivacyTests.SecondSubject, OwnerPrivacyTests.SecondEmail);
        using var memberCalendar = await OwnerPrivacyTests.GetAsync(member, "/", region);
        AssertOnly(null, await memberCalendar.Content.ReadAsStringAsync(Ct));

        storage.Answer = Captured("recovered");
        home.Clock.Now = AfterRun.AddSeconds(60);
        AssertOnly(null, await home.ReadAsync(region));
    }

    [Fact]
    public async Task StartupChecksBothRecordsWithoutBlockingHealth()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var storage = new Storage { Answer = Captured("verified"), Gate = release.Task };
        using var home = await Home.OpenAsync(postgres, storage, AfterRun);
        using var anonymous = new AuthTests.Browser(home.App);

        try
        {
            await storage.WaitForRequestsAsync(2);
            using var health = await anonymous.GetAsync("/health").WaitAsync(Watchdog, Ct);
            Assert.Equal(HttpStatusCode.OK, health.StatusCode);
            Assert.Equal([FailureUrl, SuccessUrl], storage.Requests.Order());
        }
        finally
        {
            release.TrySetResult();
        }
        AssertOnly(null, await home.ReadAsync());
    }

    [Fact]
    public async Task HomeStopsWaitingBeforeSlowStartupReadCompletesAndUsesItsCachedResult()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var storage = new Storage { Answer = Captured("verified"), Gate = release.Task };
        using var home = await Home.OpenAsync(postgres, storage, AfterRun);
        await storage.WaitForRequestsAsync(2);

        try
        {
            var early = home.ReadAsync();
            await home.Clock.WaitForHomeWaitAsync();
            Assert.False(early.IsCompleted);
            home.Clock.Now = AfterRun.AddSeconds(1);
            home.Clock.EndHomeWait();
            AssertOnly(null, await early.WaitAsync(Watchdog, Ct));
        }
        finally
        {
            home.Clock.Now = AfterRun.AddSeconds(2);
            release.TrySetResult();
        }

        AssertOnly(null, await home.ReadAsync().WaitAsync(Watchdog, Ct));
        Assert.Equal([FailureUrl, SuccessUrl], storage.Requests.Order());

        storage.Answer = Captured("failed");
        home.Clock.Now = AfterRun.AddSeconds(61);
        AssertOnly(null, await home.ReadAsync().WaitAsync(Watchdog, Ct));
        Assert.Equal(2, storage.Requests.Count);
        home.Clock.Now = AfterRun.AddSeconds(62);
        AssertOnly(Failed, await home.ReadAsync().WaitAsync(Watchdog, Ct));
        Assert.Equal(4, storage.Requests.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConcurrentColdLoadsShareOneReadEvenWhenOneWaiterCancels(bool afterExpiry)
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var storage = new Storage { Answer = Captured("verified"), Gate = afterExpiry ? Task.CompletedTask : release.Task };
        using var home = await Home.OpenAsync(postgres, storage, AfterRun);
        if (afterExpiry)
        {
            AssertOnly(null, await home.ReadAsync().WaitAsync(Watchdog, Ct));
            home.Clock.Now = AfterRun.AddSeconds(60);
            storage.Gate = release.Task;
        }

        var status = home.App.Services.GetRequiredService<BackupStatus>();
        using var disconnect = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var expectedRequests = afterExpiry ? 4 : 2;
        Task<string> remaining;
        try
        {
            if (!afterExpiry)
            {
                await storage.WaitForRequestsAsync(2);
            }
            var homeWaits = home.Clock.HomeWaits;
            remaining = home.ReadAsync();
            await storage.WaitForRequestsAsync(expectedRequests);
            await home.Clock.WaitForHomeWaitAsync(homeWaits + 1);
            var departing = status.FindAsync(disconnect.Token);
            Assert.False(departing.IsCompleted);

            await disconnect.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => departing.WaitAsync(Watchdog, Ct));
            Assert.False(remaining.IsCompleted);
        }
        finally
        {
            release.TrySetResult();
        }

        AssertOnly(null, await remaining.WaitAsync(Watchdog, Ct));
        AssertOnly(null, await home.ReadAsync().WaitAsync(Watchdog, Ct));
        Assert.Equal(expectedRequests, storage.Requests.Count);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, "<Error><Code>AccessDenied</Code></Error>")]
    [InlineData(HttpStatusCode.NotFound, "<Error><Code>NoSuchBucket</Code></Error>")]
    [InlineData(HttpStatusCode.ServiceUnavailable, "")]
    [InlineData(HttpStatusCode.OK, "not json")]
    [InlineData(HttpStatusCode.OK, "null")]
    [InlineData(HttpStatusCode.OK, """{"status":"succeeded"}""")]
    [InlineData(HttpStatusCode.OK, """{"status":"unexpected","at":"2026-12-30T09:33:36Z"}""")]
    public async Task UnusableAnswerIsNeitherSuccessNorFailureAndIsRememberedForAMinute(HttpStatusCode status, string body)
    {
        var storage = new Storage { Answer = _ => (status, body) };
        using var home = await Home.OpenAsync(postgres, storage, AfterRun);

        AssertOnly(Unverified, await home.ReadAsync().WaitAsync(Watchdog, Ct));
        var sent = storage.Requests.Count;
        Assert.InRange(sent, 1, 2);
        storage.Answer = Captured("verified");
        AssertOnly(Unverified, await home.ReadAsync());
        Assert.Equal(sent, storage.Requests.Count);
        home.Clock.Now = AfterRun.AddSeconds(60);
        AssertOnly(null, await home.ReadAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WithheldResponseWarnsOnlyAfterTheSharedReadDeadline(bool withholdBody)
    {
        const string warning = "Backup status could not be read.";
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var storage = new Storage
        {
            Answer = Captured("verified"),
            Gate = withholdBody ? Task.CompletedTask : release.Task,
            BodyGate = withholdBody ? release.Task : null,
        };
        using var home = await Home.OpenAsync(postgres, storage, AfterRun);

        try
        {
            await storage.WaitForRequestsAsync(2);
            if (withholdBody)
            {
                await storage.BodyRead.WaitAsync(Watchdog, Ct);
            }
            var early = home.ReadAsync();
            await home.Clock.WaitForHomeWaitAsync();
            Assert.False(early.IsCompleted);
            home.Clock.Now = AfterRun.AddSeconds(1);
            home.Clock.EndHomeWait();
            var withoutNotice = await early.WaitAsync(Watchdog, Ct);
            AssertOnly(null, withoutNotice);
            Assert.DoesNotContain(home.Logs.Messages, message => message.Contains(warning, StringComparison.Ordinal));

            home.Clock.Now = AfterRun.AddSeconds(10);
            home.Clock.EndReadDeadline();
            var unverified = await home.ReadAsync().WaitAsync(Watchdog, Ct);
            AssertOnly(Unverified, unverified);
            AssertOnly(Unverified, await home.ReadAsync().WaitAsync(Watchdog, Ct));
            Assert.Equal(2, storage.Requests.Count);
            Assert.Equal(warning, Assert.Single(home.Logs.Messages, message => message.Contains(warning, StringComparison.Ordinal)));
            var diagnostics = string.Join('\n', home.Logs.Messages.Append(withoutNotice).Append(unverified));
            var settings = Settings();
            foreach (var marker in new[] { "storage.example.test", "invented-bucket", "last-success.json", "last-failure.json",
                settings["BackupStatus:AccessKeyId"] ?? "", settings["BackupStatus:SecretAccessKey"] ?? "",
                "OperationCanceledException", "TimeoutException", "exception.stacktrace" })
            {
                Assert.DoesNotContain(marker, diagnostics, StringComparison.OrdinalIgnoreCase);
            }
        }
        finally
        {
            release.TrySetResult();
        }
    }

    [Theory]
    [InlineData("DailyStartUtc", null)]
    [InlineData("DailyStartUtc", "25:00")]
    [InlineData("Endpoint", null)]
    [InlineData("Endpoint", "http://storage.example.test")]
    [InlineData("Bucket", null)]
    [InlineData("AccessKeyId", null)]
    [InlineData("SecretAccessKey", " ")]
    public async Task IncompleteSettingsAreReportedWithoutARequest(string setting, string? value)
    {
        var storage = new Storage { Answer = Captured("verified") };
        using var home = await Home.OpenAsync(postgres, storage, AfterRun, (setting, value));

        AssertOnly(Unverified, await home.ReadAsync());
        Assert.Empty(storage.Requests);
    }

    [Theory]
    [InlineData("false")]
    [InlineData(null)]
    public async Task DisabledCheckShowsNothingAndSendsNothing(string? enabled)
    {
        var storage = new Storage { Answer = Captured("verified") };
        using var home = await Home.OpenAsync(postgres, storage, AfterRun, ("Enabled", enabled));

        AssertOnly(null, await home.ReadAsync());
        Assert.Empty(storage.Requests);
    }

    [Fact]
    public async Task OtherVisitorsAndWidgetUpdatesSeeNothingAndSendNoAdditionalRequests()
    {
        var storage = new Storage { Answer = Captured("verified") };
        using var home = await Home.OpenAsync(postgres, storage, AfterRun);
        await storage.WaitForRequestsAsync(2);
        AssertOnly(null, await home.ReadAsync());
        using var second = new AuthTests.Browser(home.App);
        await OwnerPrivacyTests.SignInAsync(home.Google, second, OwnerPrivacyTests.SecondSubject, OwnerPrivacyTests.SecondEmail);
        using var anonymous = new AuthTests.Browser(home.App);

        foreach (var now in new[] { AfterRun, AfterRun.AddSeconds(60) })
        {
            home.Clock.Now = now;
            AssertOnly(null, await home.ReadAsync("month"));
            AssertOnly(null, await second.ReadAsync("/"));
            using var refused = await anonymous.GetAsync("/");
            Assert.Equal(HttpStatusCode.Redirect, refused.StatusCode);
            Assert.StartsWith("/sign-in", refused.Headers.Location?.OriginalString, StringComparison.Ordinal);
            Assert.Equal([FailureUrl, SuccessUrl], storage.Requests.Order());
        }
    }

    private static void AssertOnly(string? expected, string page)
    {
        Assert.Contains("id=\"month-label\"", page, StringComparison.Ordinal);
        Assert.Equal(expected is null ? [] : [expected],
            new[] { Current, Failed, Overdue, Unverified }.Where(text => page.Contains(text, StringComparison.Ordinal)));
        Assert.Equal(expected is not null, page.Contains("class=\"backup", StringComparison.Ordinal));
        Assert.DoesNotContain("invented-bucket", page, StringComparison.Ordinal);
    }

    /// <summary>What the worker itself wrote to the bucket, copied from runs of its script in <see cref="RailwayBackupTests"/>.</summary>
    internal static string? Fixture(string run, string name)
    {
        var path = HomeClient.FixturePath(Path.Combine("backup-status", run, name));
        return File.Exists(path) ? File.ReadAllText(path) : null;
    }

    private static Func<string, (HttpStatusCode, string)> Captured(string run) => name =>
        Fixture(run, name) is { } body ? (HttpStatusCode.OK, body) : Storage.Missing;

    internal static Dictionary<string, string?> Settings(string bucket = "invented-bucket", string host = "storage.example.test") => new()
    {
        ["BackupStatus:Enabled"] = "true",
        ["BackupStatus:DailyStartUtc"] = "09:30",
        ["BackupStatus:Endpoint"] = $"https://{host}",
        ["BackupStatus:Bucket"] = bucket,
        ["BackupStatus:AccessKeyId"] = string.Join('-', "invented", "reader", "client"),
        ["BackupStatus:SecretAccessKey"] = string.Join('-', "invented", "reader", "credential"),
    };

    private sealed class Home : IDisposable
    {
        private Home(IntakeHost app, AuthTests.FakeGoogle google, StatusClock clock, CaptureLogs logs)
        {
            (App, Google, Clock, Logs) = (app, google, clock, logs);
            Owner = new(app);
        }

        public IntakeHost App { get; }
        public AuthTests.FakeGoogle Google { get; }
        public StatusClock Clock { get; }
        public CaptureLogs Logs { get; }
        private AuthTests.Browser Owner { get; }

        public static async Task<Home> OpenAsync(PostgresFixture postgres, Storage storage, DateTimeOffset now, params (string Name, string? Value)[] changes)
        {
            var settings = Settings();
            foreach (var (name, value) in changes)
            {
                settings[$"BackupStatus:{name}"] = value;
            }
            var google = new AuthTests.FakeGoogle();
            var clock = new StatusClock { Now = now };
            var logs = new CaptureLogs();
            var home = new Home(OwnerPrivacyTests.CreateHost(postgres.NewDatabase(), google, services =>
            {
                services.AddSingleton<TimeProvider>(clock);
                services.AddSingleton<ILoggerProvider>(logs);
                services.Configure<HttpClientFactoryOptions>(ClientName, options =>
                    options.HttpMessageHandlerBuilderActions.Add(builder => builder.PrimaryHandler = storage));
            }, settings), google, clock, logs);
            await OwnerPrivacyTests.SignInAsync(google, home.Owner, OwnerPrivacyTests.OwnerSubject, IntakeHost.AllowedEmail);
            return home;
        }

        public async Task<string> ReadAsync(string? region = null, string path = "/")
        {
            using var response = await OwnerPrivacyTests.GetAsync(Owner, path, region);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync(Ct));
        }

        public void Dispose()
        {
            Owner.Dispose();
            App.Dispose();
        }
    }

    /// <summary>The test moves the time and fires the Home wait and shared deadline independently.</summary>
    private sealed class StatusClock : TimeProvider
    {
        private readonly ConcurrentQueue<Action> _homeWaits = new();
        private readonly ConcurrentQueue<Action> _readDeadlines = new();
        private int _homeWaitCount;
        private long _now;

        public DateTimeOffset Now
        {
            get => new(Volatile.Read(ref _now), TimeSpan.Zero);
            set => Volatile.Write(ref _now, value.UtcTicks);
        }

        public int HomeWaits => Volatile.Read(ref _homeWaitCount);

        public async Task WaitForHomeWaitAsync(int count = 1)
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            limit.CancelAfter(Watchdog);
            while (HomeWaits < count)
            {
                await Task.Delay(10, limit.Token);
            }
        }

        public void EndHomeWait()
        {
            Assert.True(_homeWaits.TryDequeue(out var end));
            end();
        }

        public void EndReadDeadline()
        {
            Assert.True(_readDeadlines.TryDequeue(out var end));
            end();
        }

        public override DateTimeOffset GetUtcNow() => Now;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            if (dueTime == TimeSpan.FromSeconds(1))
            {
                _homeWaits.Enqueue(() => callback(state));
                Interlocked.Increment(ref _homeWaitCount);
            }
            else if (dueTime == TimeSpan.FromSeconds(10))
            {
                _readDeadlines.Enqueue(() => callback(state));
            }
            else
            {
                return base.CreateTimer(callback, state, dueTime, period);
            }
            return base.CreateTimer(callback, state, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>Stands in for the storage service at the HTTP boundary.</summary>
    private sealed class Storage : HttpMessageHandler
    {
        public static readonly (HttpStatusCode, string) Missing = (HttpStatusCode.NotFound, "<Error><Code>NoSuchKey</Code></Error>");
        private readonly TaskCompletionSource _bodyRead = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Func<string, (HttpStatusCode Status, string Body)> Answer { get; set; } = _ => Missing;
        public Task Gate { get; set; } = Task.CompletedTask;
        public Task? BodyGate { get; init; }
        public Task BodyRead => _bodyRead.Task;
        public ConcurrentQueue<string> Requests { get; } = [];

        public async Task WaitForRequestsAsync(int count)
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            limit.CancelAfter(Watchdog);
            while (Requests.Count < count)
            {
                await Task.Delay(10, limit.Token);
            }
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri ?? throw new InvalidOperationException();
            Requests.Enqueue($"{request.Method} {url.GetLeftPart(UriPartial.Path)}");
            await Gate.WaitAsync(cancellationToken);
            var (status, body) = Answer(url.Segments[^1]);
            HttpContent content = BodyGate is { } gate ? new StreamContent(new WithheldStream(_bodyRead, gate))
                : new StringContent(body, Encoding.UTF8, status == HttpStatusCode.OK ? "application/json" : "application/xml");
            // A real server sends the length; the storage client reads an error's code only when it is there.
            content.Headers.ContentLength = Encoding.UTF8.GetByteCount(body);
            return new(status) { RequestMessage = request, Content = content };
        }
    }

    /// <summary>Does not answer a read until the fixture releases it, even when it is cancelled.</summary>
    private sealed class WithheldStream(TaskCompletionSource read, Task gate) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            read.TrySetResult();
            await gate;
            return 0;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
