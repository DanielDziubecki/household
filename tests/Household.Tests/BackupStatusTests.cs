using System.Collections.Concurrent;
using System.Net;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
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

        AssertOnly(Current, await home.ReadAsync(region));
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
        AssertOnly(Current, await home.ReadAsync());
        Assert.Equal(4, storage.Requests.Count);
    }

    [Fact]
    public async Task CopyIsCurrentWhenAMissingFailureRecordIsReportedWithoutACode()
    {
        var captured = Captured("verified");
        var storage = new Storage { Answer = name => name == "last-failure.json" ? (HttpStatusCode.NotFound, "") : captured(name) };
        using var home = await Home.OpenAsync(postgres, storage, AfterRun);

        AssertOnly(Current, await home.ReadAsync());
    }

    [Fact]
    public async Task WorkersFailedAttemptShowsBeforeTheDeadlineDespiteAnEarlierCopyAndClearsAfterRecovery()
    {
        var storage = new Storage { Answer = Captured("failed") };
        // The worker kept the record of its earlier verified copy.
        Assert.Equal(Fixture("verified", "last-success.json"), Fixture("failed", "last-success.json"));
        using var home = await Home.OpenAsync(postgres, storage, AfterRun);

        AssertOnly(Failed, await home.ReadAsync());

        storage.Answer = Captured("recovered");
        home.Clock.Now = AfterRun.AddSeconds(60);
        AssertOnly(Current, await home.ReadAsync());
    }

    [Fact]
    public async Task ConcurrentColdLoadsShareOneRead()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var storage = new Storage { Answer = Captured("verified"), Gate = release.Task };
        using var home = await Home.OpenAsync(postgres, storage, AfterRun);

        var loads = Enumerable.Range(0, 4).Select(_ => home.ReadAsync()).ToArray();
        await storage.WaitForRequestsAsync(2);
        release.SetResult();

        Assert.All(await Task.WhenAll(loads), page => AssertOnly(Current, page));
        Assert.Equal([FailureUrl, SuccessUrl], storage.Requests.Order());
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

        AssertOnly(Unverified, await home.ReadAsync());
        var sent = storage.Requests.Count;
        Assert.InRange(sent, 1, 2);
        storage.Answer = Captured("verified");
        AssertOnly(Unverified, await home.ReadAsync());
        Assert.Equal(sent, storage.Requests.Count);
        home.Clock.Now = AfterRun.AddSeconds(60);
        AssertOnly(Current, await home.ReadAsync());
    }

    [Fact]
    public async Task WithheldBodyDelaysHomeByNoMoreThanTheOneSecondBudget()
    {
        var storage = new Storage { Answer = Captured("verified"), WithholdBody = true };
        using var home = await Home.OpenAsync(postgres, storage, AfterRun);

        var load = home.ReadAsync();
        await storage.BodyRead.WaitAsync(Watchdog, Ct);
        Assert.False(load.IsCompleted);
        home.Clock.EndBudget();

        AssertOnly(Unverified, await load.WaitAsync(Watchdog, Ct));
        Assert.Equal(1, home.Clock.Budgets);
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
    public async Task OtherVisitorsAndWidgetUpdatesSeeNothingAndSendNothing()
    {
        var storage = new Storage { Answer = Captured("verified") };
        using var home = await Home.OpenAsync(postgres, storage, AfterRun);
        using var second = new AuthTests.Browser(home.App);
        await OwnerPrivacyTests.SignInAsync(home.Google, second, OwnerPrivacyTests.SecondSubject, OwnerPrivacyTests.SecondEmail);
        using var anonymous = new AuthTests.Browser(home.App);

        AssertOnly(null, await home.ReadAsync("month"));
        AssertOnly(null, await second.ReadAsync("/"));
        using var refused = await anonymous.GetAsync("/");
        Assert.Equal(HttpStatusCode.Redirect, refused.StatusCode);
        Assert.StartsWith("/sign-in", refused.Headers.Location?.OriginalString, StringComparison.Ordinal);
        Assert.Empty(storage.Requests);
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
        private Home(IntakeHost app, AuthTests.FakeGoogle google, StatusClock clock)
        {
            (App, Google, Clock) = (app, google, clock);
            Owner = new(app);
        }

        public IntakeHost App { get; }
        public AuthTests.FakeGoogle Google { get; }
        public StatusClock Clock { get; }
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
            var home = new Home(OwnerPrivacyTests.CreateHost(postgres.NewDatabase(), google, services =>
            {
                services.AddSingleton<TimeProvider>(clock);
                services.Configure<HttpClientFactoryOptions>(ClientName, options =>
                    options.HttpMessageHandlerBuilderActions.Add(builder => builder.PrimaryHandler = storage));
            }, settings), google, clock);
            await OwnerPrivacyTests.SignInAsync(google, home.Owner, OwnerPrivacyTests.OwnerSubject, IntakeHost.AllowedEmail);
            return home;
        }

        public async Task<string> ReadAsync(string? region = null)
        {
            using var response = await OwnerPrivacyTests.GetAsync(Owner, "/", region);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync(Ct));
        }

        public void Dispose()
        {
            Owner.Dispose();
            App.Dispose();
        }
    }

    /// <summary>The test moves the time and ends the one-second budget itself; every other timer is real.</summary>
    private sealed class StatusClock : TimeProvider
    {
        private readonly ConcurrentQueue<Action> _budgets = new();
        private long _now;

        public DateTimeOffset Now
        {
            get => new(Volatile.Read(ref _now), TimeSpan.Zero);
            set => Volatile.Write(ref _now, value.UtcTicks);
        }

        public int Budgets => _budgets.Count;

        public void EndBudget()
        {
            foreach (var end in _budgets)
            {
                end();
            }
        }

        public override DateTimeOffset GetUtcNow() => Now;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            if (dueTime != TimeSpan.FromSeconds(1))
            {
                return base.CreateTimer(callback, state, dueTime, period);
            }
            _budgets.Enqueue(() => callback(state));
            return base.CreateTimer(callback, state, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>Stands in for the storage service at the HTTP boundary.</summary>
    private sealed class Storage : HttpMessageHandler
    {
        public static readonly (HttpStatusCode, string) Missing = (HttpStatusCode.NotFound, "<Error><Code>NoSuchKey</Code></Error>");
        private readonly TaskCompletionSource _bodyRead = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Func<string, (HttpStatusCode Status, string Body)> Answer { get; set; } = _ => Missing;
        public Task Gate { get; init; } = Task.CompletedTask;
        public bool WithholdBody { get; init; }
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
            await Gate;
            var (status, body) = Answer(url.Segments[^1]);
            HttpContent content = WithholdBody ? new StreamContent(new WithheldStream(_bodyRead))
                : new StringContent(body, Encoding.UTF8, status == HttpStatusCode.OK ? "application/json" : "application/xml");
            // A real server sends the length; the storage client reads an error's code only when it is there.
            content.Headers.ContentLength = Encoding.UTF8.GetByteCount(body);
            return new(status) { RequestMessage = request, Content = content };
        }
    }

    /// <summary>Never answers a read, not even when it is cancelled.</summary>
    private sealed class WithheldStream(TaskCompletionSource read) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            read.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, CancellationToken.None);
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
