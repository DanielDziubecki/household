using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authentication.Google;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenTelemetry;
using OpenTelemetry.Trace;
using Xunit;

namespace Household.Tests;

// The application's tracer provider listens to process-wide HTTP activity sources.
[CollectionDefinition("Diagnostics privacy", DisableParallelization = true)]
public sealed class DiagnosticsPrivacyIsolation;

[Collection("Diagnostics privacy")]
public sealed partial class DiagnosticsPrivacyTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static readonly TimeSpan SpanTimeLimit = TimeSpan.FromSeconds(10);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RecordedRequestsKeepHouseholdAndCallbackDetailsOutOfDiagnostics(bool errorSpanEndsLate)
    {
        const string email = "invented-account-marker@example.com";
        const string note = "invented-note-marker";
        const string search = "invented-search-marker";
        const string callbackCode = "invented-callback-code-marker";
        const string callbackState = "invented-callback-state-marker";
        const string callbackError = "invented-callback-error-marker";
        const string queryKey = "invented-query-key-marker";
        var google = new AuthTests.FakeGoogle();
        google.Answer("invented-subject-marker", email, true);
        var logs = new CaptureLogs();
        var traces = new CaptureTraces();
        var errorSpan = new HoldErrorSpan();
        if (!errorSpanEndsLate)
        {
            errorSpan.Release();
        }
        using var app = new IntakeHost(postgres.ConnectionString, services =>
        {
            services.Configure<GoogleOptions>(GoogleDefaults.AuthenticationScheme, options => options.BackchannelHttpHandler = google);
            services.AddRazorPages(options => options.Conventions.ConfigureFilter(new HostingTests.ThrowOnItemsRequest()));
            services.AddSingleton<ILoggerProvider>(logs);
            services.AddOpenTelemetry().WithTracing(tracing => tracing.AddProcessor(errorSpan).AddProcessor(traces));
        }, new Dictionary<string, string?>
        {
            ["Authentication:AllowedEmails"] = email,
            ["Authentication:LegacyOwnerEmail"] = email,
        }, realSignIn: true);
        using var browser = new AuthTests.Browser(app);

        using var failed = await browser.GetAsync($"/signin-google?code={callbackCode}&state={callbackState}&error={callbackError}");
        Assert.Equal("/sign-in?result=failed", failed.Headers.Location?.OriginalString);
        Assert.Contains("Nie udało się zalogować", await browser.ReadAsync(failed.Headers.Location?.OriginalString ?? ""), StringComparison.Ordinal);
        using var signedIn = await browser.SignInAsync();
        Assert.Equal("/", signedIn.Headers.Location?.OriginalString);
        var home = await browser.ReadAsync("/");
        using var saved = await browser.PostAsync("/", new() { ["note"] = note, ["__RequestVerificationToken"] = RequestToken().Match(home).Groups[1].Value });
        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        Assert.Contains(search, await browser.ReadAsync($"/items?q={search}&{queryKey}=1"), StringComparison.Ordinal);
        using var missing = await browser.GetAsync("/invented-path-marker");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        using var error = await browser.GetAsync("/items?throw=1");
        Assert.Equal(HttpStatusCode.InternalServerError, error.StatusCode);
        Assert.Equal("Nie udało się wykonać operacji.", await error.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));

        // A request's span can end after the client has its answer.
        var everySpanFinished = traces.WaitForServerSpansAsync(browser.RequestsSent, SpanTimeLimit);
        if (errorSpanEndsLate)
        {
            Assert.False(everySpanFinished.IsCompleted);
            errorSpan.Release();
        }
        await everySpanFinished;

        Assert.Contains(logs.Messages, message => message.Contains("Google sign-in failed", StringComparison.Ordinal));
        Assert.Contains(traces.Spans, span => span.Contains("http.response.status_code=500", StringComparison.Ordinal));
        Assert.Contains(traces.Spans, span => span.Contains("http.route=items", StringComparison.OrdinalIgnoreCase));
        var diagnostics = string.Join('\n', logs.Messages.Concat(traces.Spans));
        foreach (var marker in new[] { email, note, search, callbackCode, callbackState, callbackError, queryKey, HostingTests.ThrowOnItemsRequest.Error,
            "invented-path-marker", "exception.message", "exception.stacktrace", "   at " })
        {
            Assert.DoesNotContain(marker, diagnostics, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task WaitFailsAtItsTimeLimitWhenOnlyAnotherKindOfSpanFinishedInstead()
    {
        using var source = new ActivitySource($"invented-source-{Guid.NewGuid():N}");
        using var listener = new ActivityListener
        {
            ShouldListenTo = candidate => candidate.Name == source.Name,
            Sample = (ref _) => ActivitySamplingResult.AllData,
        };
        ActivitySource.AddActivityListener(listener);
        using var traces = new CaptureTraces();
        foreach (var (name, kind) in new[] { ("invented-server-span", ActivityKind.Server), ("invented-client-span", ActivityKind.Client) })
        {
            using var span = source.StartActivity(name, kind);
            Assert.NotNull(span);
            span.Stop();
            traces.OnEnd(span);
        }

        var failure = await Assert.ThrowsAnyAsync<Xunit.Sdk.XunitException>(() => traces.WaitForServerSpansAsync(2, TimeSpan.FromMilliseconds(200)))
            .WaitAsync(SpanTimeLimit, TestContext.Current.CancellationToken);

        Assert.Equal("Expected 2 finished server spans within 0.2 s, but 1 finished.", failure.Message);
        Assert.Contains(traces.Spans, span => span.Contains("invented-server-span", StringComparison.Ordinal));
        Assert.Contains(traces.Spans, span => span.Contains("invented-client-span", StringComparison.Ordinal));
    }

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex RequestToken();

    private sealed class CaptureLogs : ILoggerProvider, ILogger
    {
        public ConcurrentQueue<string> Messages { get; } = [];

        public ILogger CreateLogger(string categoryName) => this;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Messages.Enqueue($"{formatter(state, exception)} {exception}");
        public void Dispose() { }
    }

    /// <summary>Holds the end of the status 500 request's span, already answered, until it is released.</summary>
    private sealed class HoldErrorSpan : BaseProcessor<Activity>
    {
        private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Release() => _released.TrySetResult();

        public override void OnEnd(Activity data)
        {
            if (data.GetTagItem("http.response.status_code") is 500)
            {
                // Limited, so a test that fails before the release doesn't leave this thread blocked.
                _released.Task.Wait(SpanTimeLimit);
            }
        }
    }

    private sealed class CaptureTraces : BaseProcessor<Activity>
    {
        private int _serverSpans;

        public ConcurrentQueue<string> Spans { get; } = [];

        public override void OnEnd(Activity data)
        {
            Spans.Enqueue(string.Join('\n', new[] { data.OperationName, data.DisplayName, data.Status.ToString(), data.StatusDescription }
                .Concat(data.TagObjects.Select(tag => $"{tag.Key}={tag.Value}"))
                .Concat(data.Events.SelectMany(entry => new[] { entry.Name }.Concat(entry.Tags.Select(tag => $"{tag.Key}={tag.Value}"))))));
            // Counted only after its text is stored, so a finished wait means the text can be checked.
            if (data.Kind == ActivityKind.Server)
            {
                Interlocked.Increment(ref _serverSpans);
            }
        }

        public async Task WaitForServerSpansAsync(int expected, TimeSpan limit)
        {
            var waited = Stopwatch.StartNew();
            int finished;
            while ((finished = Volatile.Read(ref _serverSpans)) < expected)
            {
                if (waited.Elapsed >= limit)
                {
                    Assert.Fail(string.Create(CultureInfo.InvariantCulture, $"Expected {expected} finished server spans within {limit.TotalSeconds} s, but {finished} finished."));
                }
                await Task.Delay(TimeSpan.FromMilliseconds(20), TestContext.Current.CancellationToken);
            }
        }
    }
}
