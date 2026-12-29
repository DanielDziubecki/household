using System.Collections.Concurrent;
using System.Diagnostics;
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
    [Fact]
    public async Task RecordedRequestsKeepHouseholdAndCallbackDetailsOutOfDiagnostics()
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
        using var app = new IntakeHost(postgres.ConnectionString, services =>
        {
            services.Configure<GoogleOptions>(GoogleDefaults.AuthenticationScheme, options => options.BackchannelHttpHandler = google);
            services.AddRazorPages(options => options.Conventions.ConfigureFilter(new HostingTests.ThrowOnItemsRequest()));
            services.AddSingleton<ILoggerProvider>(logs);
            services.AddOpenTelemetry().WithTracing(tracing => tracing.AddProcessor(traces));
        }, new Dictionary<string, string?> { ["Authentication:AllowedEmails"] = email }, realSignIn: true);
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

    private sealed class CaptureTraces : BaseProcessor<Activity>
    {
        public ConcurrentQueue<string> Spans { get; } = [];

        public override void OnEnd(Activity data) => Spans.Enqueue(string.Join('\n', new[] { data.OperationName, data.DisplayName, data.Status.ToString(), data.StatusDescription }
            .Concat(data.TagObjects.Select(tag => $"{tag.Key}={tag.Value}"))
            .Concat(data.Events.SelectMany(entry => new[] { entry.Name }.Concat(entry.Tags.Select(tag => $"{tag.Key}={tag.Value}"))))));
    }
}
