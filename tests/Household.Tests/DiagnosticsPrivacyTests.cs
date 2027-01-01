using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using Household.Web.Data;
using Household.Web.Extraction;
using static Household.Tests.PublicPageFetcherTests;
using Microsoft.AspNetCore.Authentication.Google;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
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
        var add = await browser.ReadAsync("/add");
        using var saved = await browser.PostAsync("/add", new() { ["note"] = note, ["__RequestVerificationToken"] = RequestToken().Match(add).Groups[1].Value });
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
    public async Task GmailProofKeepsMailboxAndCredentialsOutOfDiagnosticsAndPages()
    {
        const string messageId = "invented-message-id-marker";
        const string snippet = "invented-snippet-marker";
        const string providerError = "invented-provider-error-marker";
        const string code = "invented-proof-callback-code";
        const string consentAccess = "invented-consent-access-marker";
        const string grant = "invented-refresh-marker";
        const string access = "invented-access-marker";
        var gmailFails = false;
        await using var google = new LoopbackGoogle((target, body) => target switch
        {
            "/token" when body.Contains("authorization_code", StringComparison.Ordinal) => (200,
                $$"""{"access_token":"{{consentAccess}}","refresh_token":"{{grant}}","scope":"{{GmailProofTests.Scope}}"}"""),
            "/token" => (200, $$"""{"access_token":"{{access}}"}"""),
            "/v1/userinfo" => (200, $$"""{"email":"{{GmailProofTests.Mailbox}}","email_verified":true}"""),
            _ when gmailFails => (403, $$"""{"error":{"message":"{{providerError}} {{GmailProofTests.Mailbox}}"} }"""),
            _ when target.Contains(messageId, StringComparison.Ordinal) => (200, $$"""{"id":"{{messageId}}","snippet":"{{snippet}}"}"""),
            _ => (200, $$"""{"messages":[{"id":"{{messageId}}"}]}"""),
        });
        var logs = new CaptureLogs();
        var traces = new CaptureTraces();
        var settings = GmailProofTests.ProofSettings();
        using var app = GmailProofTests.Host(postgres.NewDatabase(), settings, services =>
        {
            services.Configure<HttpClientFactoryOptions>("GmailProof", options => options.HttpMessageHandlerBuilderActions.Add(builder =>
                builder.PrimaryHandler = new ToLoopback(google.Port) { InnerHandler = builder.PrimaryHandler }));
            services.AddSingleton<ILoggerProvider>(logs);
            services.AddOpenTelemetry().WithTracing(tracing => tracing.AddProcessor(traces));
        });
        using var browser = new AuthTests.Browser(app, forwardedHttps: true);
        using var signedIn = await browser.SignInAsync();
        var shown = new List<string?>();

        var state = await GmailProofTests.StartProofAsync(browser);
        using var connected = await browser.GetAsync(GmailProofTests.CallbackPath(state));
        shown.AddRange(connected.Headers.Location?.OriginalString, await browser.ReadAsync("/"));
        using var replayed = await browser.GetAsync(GmailProofTests.CallbackPath(state));
        shown.AddRange(replayed.Headers.Location?.OriginalString, await browser.ReadAsync("/"));
        using var read = await GmailProofTests.PostFromHomeAsync(browser, GmailProofTests.Read);
        shown.AddRange(read.Headers.Location?.OriginalString, await browser.ReadAsync("/"));
        Assert.Contains("1 wiadomość w tym odczycie", shown[^1], StringComparison.Ordinal);
        gmailFails = true;
        using var failed = await GmailProofTests.PostFromHomeAsync(browser, GmailProofTests.Read);
        shown.AddRange(failed.Headers.Location?.OriginalString, await browser.ReadAsync("/"));
        Assert.Contains("Ostatnia próba się nie udała", shown[^1], StringComparison.Ordinal);

        Assert.Equal(["/token", "/v1/userinfo", "/token", "/gmail/v1/users/me/messages", $"/gmail/v1/users/me/messages/{messageId}", "/token", "/gmail/v1/users/me/messages"],
            google.Requests.Select(target => target.Split('?')[0]));
        await traces.WaitForServerSpansAsync(browser.RequestsSent, SpanTimeLimit);
        await traces.WaitForClientSpansAsync(google.Requests.Count, SpanTimeLimit);
        Assert.Contains(traces.Spans, span => span.Contains("url.full=https://gmail.googleapis.com/gmail/v1/users/me/messages/{id}", StringComparison.Ordinal));
        Assert.Contains(traces.Spans, span => span.Contains("http.response.status_code=403", StringComparison.Ordinal));
        Assert.Contains(logs.Messages, message => message.Contains("Gmail proof read failed: GoogleUnavailable", StringComparison.Ordinal));
        Assert.Contains(logs.Messages, message => message.Contains("Gmail proof consent rejected: UnknownAttempt", StringComparison.Ordinal));
        var everything = string.Join('\n', logs.Messages.Concat(traces.Spans).Concat(shown));
        foreach (var marker in new[] { messageId, snippet, providerError, code, consentAccess, grant, access, state, GmailProofTests.Mailbox,
            settings["GmailProof:ClientSecret"] ?? "", settings["GmailProof:EncryptionKey"] ?? "", "exception.message", "exception.stacktrace" })
        {
            Assert.DoesNotContain(marker, everything, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task AskKeepsQuestionAnswerSourcesAndUpstreamErrorsOutOfCompletedHttpDiagnostics()
    {
        const string question = "O której jest przegląd Szeptomierz?";
        const string answer = "Przegląd Szeptomierz jest o 16:41.";
        const string source = "Przegląd Szeptomierz zapisano z komentarzem WymyślonyŚlad.";
        const string upstream = "invented-ask-upstream-detail";
        var payloads = new ConcurrentQueue<string>();
        await using var router = new LoopbackGoogle((_, body) =>
        {
            payloads.Enqueue(body);
            return payloads.Count switch
            {
                1 => (200, """{"choices":[{"finish_reason":"stop","message":{"role":"assistant","content":"{\"operation\":\"not_a_calculation\"}"}}],"usage":{"cost":0.002}}"""),
                2 => (200, """{"choices":[{"finish_reason":"stop","message":{"role":"assistant","content":"{\"answer\":\"Szeptomierz o 16:41.\",\"quotes\":[{\"reference\":\"1\",\"text\":\"Przegląd Szeptomierz jest o 16:41.\"}]}"}}],"usage":{"cost":0.01}}"""),
                _ => (403, $$$"""{"error":{"message":"{{{upstream}}}"}}"""),
            };
        });
        var google = new AuthTests.FakeGoogle();
        var logs = new CaptureLogs();
        var traces = new CaptureTraces();
        var settings = HomeAskTests.RouterSettings();
        using var app = OwnerPrivacyTests.CreateHost(postgres.NewDatabase(), google, services =>
        {
            services.Configure<HttpClientFactoryOptions>("OpenRouter", options => options.HttpMessageHandlerBuilderActions.Add(builder =>
                builder.PrimaryHandler = new ToLoopback(router.Port, bufferBody: true) { InnerHandler = builder.PrimaryHandler }));
            services.AddSingleton<ILoggerProvider>(logs);
            services.AddOpenTelemetry().WithTracing(tracing => tracing.AddProcessor(traces));
        }, settings);
        using var owner = new AuthTests.Browser(app);
        await OwnerPrivacyTests.SignInAsync(google, owner, OwnerPrivacyTests.OwnerSubject, IntakeHost.AllowedEmail);
        await OwnerPrivacyTests.SaveAsync(owner, $"{answer}\n{source}");

        using var success = await OwnerPrivacyTests.PostAsync(owner, "/ask?handler=Ask", "ask", new() { ["question"] = question });
        using var failed = await OwnerPrivacyTests.PostAsync(owner, "/ask?handler=Ask", "ask", new() { ["question"] = question });
        var shown = WebUtility.HtmlDecode(await success.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var failure = WebUtility.HtmlDecode(await failed.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Contains("Szeptomierz o 16:41.", shown, StringComparison.Ordinal);
        Assert.Contains("Nie udało się uzyskać odpowiedzi", failure, StringComparison.Ordinal);
        Assert.DoesNotContain(upstream, failure, StringComparison.Ordinal);
        var requests = payloads.Select(payload => AskTransport.Data(System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement>(payload))).ToArray();
        Assert.Equal(3, requests.Length);
        Assert.All(requests, data => Assert.Equal(question, data.GetProperty("question").GetString()));
        Assert.False(requests[0].TryGetProperty("passages", out _));
        Assert.False(requests[2].TryGetProperty("passages", out _));
        Assert.NotNull(AskTransport.Reference(requests[1], answer));
        Assert.NotNull(AskTransport.Reference(requests[1], source));
        await traces.WaitForServerSpansAsync(owner.RequestsSent, SpanTimeLimit);
        await traces.WaitForClientSpansAsync(3, SpanTimeLimit);
        Assert.Contains(traces.Spans, span => span.Contains("http.response.status_code=403", StringComparison.Ordinal));
        var diagnostics = string.Join('\n', logs.Messages.Concat(traces.Spans));
        foreach (var marker in new[] { question, answer, source, "Szeptomierz", upstream, settings["OpenRouter:ApiKey"] ?? "", "exception.message", "exception.stacktrace" })
        {
            Assert.DoesNotContain(marker, diagnostics, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task BackupStatusKeepsStorageDetailsOutOfDiagnosticsAndPages()
    {
        const string bucket = "invented-bucket-marker";
        const string host = "invented-storage-marker.example.test";
        const string archive = "invented-archive-marker";
        const string providerError = "invented-storage-error-marker";
        var unreachable = true;
        var fails = false;
        await using var storage = new LoopbackGoogle((target, _) => target switch
        {
            _ when fails => (403, $"<Error><Code>AccessDenied</Code><Message>{providerError}</Message></Error>"),
            _ when target.Contains("last-success.json", StringComparison.Ordinal) =>
                (200, $$"""{"status":"succeeded","at":"2026-12-27T02:01:00Z","archive_key":"{{archive}}"}"""),
            _ => (404, $"<Error><Code>NoSuchKey</Code><Message>{providerError}</Message></Error>"),
        });
        var google = new AuthTests.FakeGoogle();
        var logs = new CaptureLogs();
        var traces = new CaptureTraces();
        var clock = new DayBeforeReminderTests.ReminderClock { Now = new(2026, 12, 27, 11, 0, 0, TimeSpan.Zero) };
        var settings = BackupStatusTests.Settings(bucket, host);
        settings["BackupStatus:DailyStartUtc"] = "02:00";
        using var app = OwnerPrivacyTests.CreateHost(postgres.NewDatabase(), google, services =>
        {
            services.Configure<HttpClientFactoryOptions>(BackupStatusTests.ClientName, options => options.HttpMessageHandlerBuilderActions.Add(builder =>
            {
                // Keeps the storage's host name in the request, where a trace would find it.
                var transport = Assert.IsType<SocketsHttpHandler>(builder.PrimaryHandler);
                // A proxy from the environment would stand in for the storage's host name in a connection error.
                transport.UseProxy = false;
                transport.ConnectCallback = async (_, token) =>
                {
                    if (unreachable)
                    {
                        throw new SocketException((int)SocketError.HostNotFound);
                    }
                    var connection = new TcpClient();
                    await connection.ConnectAsync(IPAddress.Loopback, storage.Port, token);
                    return connection.GetStream();
                };
                builder.PrimaryHandler = new WithoutTls { InnerHandler = transport };
            }));
            services.AddSingleton<TimeProvider>(clock);
            services.AddSingleton<ILoggerProvider>(logs);
            services.AddOpenTelemetry().WithTracing(tracing => tracing.AddProcessor(traces));
        }, settings);
        using var owner = new AuthTests.Browser(app);
        await OwnerPrivacyTests.SignInAsync(google, owner, OwnerPrivacyTests.OwnerSubject, IntakeHost.AllowedEmail);

        var unreached = await owner.ReadAsync("/");
        Assert.Contains("Nie udało się sprawdzić kopii zapasowej", unreached, StringComparison.Ordinal);
        unreachable = false;
        clock.Now += TimeSpan.FromMinutes(1);
        var current = await owner.ReadAsync("/");
        Assert.DoesNotContain("Kopia zapasowa jest aktualna", current, StringComparison.Ordinal);
        fails = true;
        clock.Now += TimeSpan.FromMinutes(1);
        var unverified = await owner.ReadAsync("/");
        Assert.Contains("Nie udało się sprawdzić kopii zapasowej", unverified, StringComparison.Ordinal);

        await traces.WaitForServerSpansAsync(owner.RequestsSent, SpanTimeLimit);
        await traces.WaitForClientSpansAsync(6, SpanTimeLimit);
        Assert.Contains(traces.Spans, span => span.Contains("error.type=NameResolutionError", StringComparison.Ordinal));
        foreach (var status in new[] { 200, 403, 404 })
        {
            Assert.Contains(traces.Spans, span => span.Contains($"http.response.status_code={status}", StringComparison.Ordinal));
        }
        Assert.Contains(logs.Messages, message => message.Contains("Backup status could not be read", StringComparison.Ordinal));
        var everything = string.Join('\n', logs.Messages.Concat(traces.Spans).Append(unreached).Append(current).Append(unverified));
        foreach (var marker in new[] { bucket, host, archive, providerError, "last-success.json", "last-failure.json", "AccessDenied",
            settings["BackupStatus:AccessKeyId"] ?? "", settings["BackupStatus:SecretAccessKey"] ?? "", "exception.message", "exception.stacktrace" })
        {
            Assert.DoesNotContain(marker, everything, StringComparison.OrdinalIgnoreCase);
        }
        foreach (var term in new[] { "bucket", "cron", "Railway" })
        {
            Assert.DoesNotContain(term, unreached + current + unverified, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task SuccessfulFailedAndExpiredPushSpansAndLogsNeverContainAlertOrRegistrationData()
    {
        const string endpointMarker = "invented-subscription-endpoint-marker";
        const string providerMarker = "invented-push-error-marker";
        const string eventMarker = "invented-event-name-marker";
        await using var push = new LoopbackGoogle((target, _) => target.Split('/')[^1] switch
        {
            "success" => (201, ""),
            "expired" => (410, providerMarker),
            _ => (500, providerMarker),
        });
        var google = new AuthTests.FakeGoogle();
        var logs = new CaptureLogs();
        var traces = new CaptureTraces();
        var settings = SharedEventAlertTests.PushSettings();
        using var app = OwnerPrivacyTests.CreateHost(postgres.NewDatabase(), google, services =>
        {
            services.Configure<HttpClientFactoryOptions>(SharedEventAlertTests.PushClient, options => options.HttpMessageHandlerBuilderActions.Add(builder =>
                builder.PrimaryHandler = new ToLoopback(push.Port) { InnerHandler = builder.PrimaryHandler }));
            services.AddSingleton<ILoggerProvider>(logs);
            services.AddOpenTelemetry().WithTracing(tracing => tracing.AddProcessor(traces));
        }, settings);
        using var owner = new AuthTests.Browser(app);
        using var recipient = new AuthTests.Browser(app);
        await SharedEventAlertTests.SignInBothAsync(google, owner, recipient);
        var markers = new List<string> { endpointMarker, providerMarker, eventMarker, IntakeHost.AllowedEmail, OwnerPrivacyTests.SecondEmail,
            settings["Push:PrivateKey"] ?? "", settings["Push:PublicKey"] ?? "", "exception.message", "exception.stacktrace" };
        foreach (var status in new[] { "success", "error", "expired" })
        {
            var fields = SharedEventAlertTests.SubscriptionFields($"https://fcm.googleapis.com/{endpointMarker}/{status}");
            markers.AddRange(fields.Values);
            fields.Add("operation", "enable");
            using var registered = await OwnerPrivacyTests.PostAsync(recipient, "/push/subscriptions", fields: fields);
            Assert.Equal(HttpStatusCode.OK, registered.StatusCode);
        }
        var item = await OwnerPrivacyTests.SaveAsync(owner, "Aster typed");
        var edit = $"/items/{item:D}/edit";
        using var saved = await owner.SendAsync(HomeClient.CorrectionRequest(edit, await owner.ReadAsync(edit), new() { ["event-1-name"] = eventMarker }));
        Assert.Equal($"/items/{item:D}", saved.Headers.Location?.OriginalString);

        await SharedEventAlertTests.SetSharedAsync(owner, item, true);

        await traces.WaitForServerSpansAsync(owner.RequestsSent + recipient.RequestsSent, SpanTimeLimit);
        await traces.WaitForClientSpansAsync(3, SpanTimeLimit);
        Assert.Equal(3, push.Requests.Count);
        foreach (var status in new[] { 201, 410, 500 })
        {
            Assert.Contains(traces.Spans, span => span.Contains($"http.response.status_code={status}", StringComparison.Ordinal));
        }
        Assert.Contains(logs.Messages, message => message.Contains("Shared event alert delivery did not complete", StringComparison.Ordinal));
        var diagnostics = string.Join('\n', logs.Messages.Concat(traces.Spans));
        Assert.All(markers, marker => Assert.DoesNotContain(marker, diagnostics, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task SuccessfulFailedAndExpiredReminderSpansAndLogsNeverContainEntryOrRegistrationData()
    {
        const string endpointMarker = "invented-subscription-endpoint-marker";
        const string providerMarker = "invented-push-error-marker";
        const string eventMarker = "invented-event-name-marker";
        await using var push = new LoopbackGoogle((target, _) => target.Split('/')[^1] switch
        {
            "success" => (201, ""),
            "expired" => (410, providerMarker),
            _ => (500, providerMarker),
        });
        var google = new AuthTests.FakeGoogle();
        var database = postgres.NewDatabase();
        var logs = new CaptureLogs();
        var traces = new CaptureTraces();
        var clock = new DayBeforeReminderTests.ReminderClock { Now = new(2027, 1, 18, 11, 0, 0, TimeSpan.Zero) };
        var settings = SharedEventAlertTests.PushSettings();
        using var app = OwnerPrivacyTests.CreateHost(database, google, services =>
        {
            services.Configure<HttpClientFactoryOptions>(SharedEventAlertTests.PushClient, options => options.HttpMessageHandlerBuilderActions.Add(builder =>
                builder.PrimaryHandler = new ToLoopback(push.Port) { InnerHandler = builder.PrimaryHandler }));
            services.AddSingleton<TimeProvider>(clock);
            services.AddSingleton<ILoggerProvider>(logs);
            services.AddOpenTelemetry().WithTracing(tracing => tracing.AddProcessor(traces));
        }, settings);
        using var owner = new AuthTests.Browser(app);
        using var recipient = new AuthTests.Browser(app);
        await SharedEventAlertTests.SignInBothAsync(google, owner, recipient);
        var markers = new List<string> { endpointMarker, providerMarker, eventMarker, IntakeHost.AllowedEmail, OwnerPrivacyTests.SecondEmail,
            settings["Push:PrivateKey"] ?? "", settings["Push:PublicKey"] ?? "", "exception.message", "exception.stacktrace" };
        foreach (var status in new[] { "success", "error", "expired" })
        {
            var fields = SharedEventAlertTests.SubscriptionFields($"https://fcm.googleapis.com/{endpointMarker}/{status}");
            markers.AddRange(fields.Values);
            fields.Add("operation", "enable");
            using var registered = await OwnerPrivacyTests.PostAsync(recipient, "/push/subscriptions", fields: fields);
            Assert.Equal(HttpStatusCode.OK, registered.StatusCode);
        }
        await DayBeforeReminderTests.AddAsync(database, $"google:{OwnerPrivacyTests.SecondSubject}", false, [(eventMarker, new DateOnly(2027, 1, 19))]);

        clock.Now = new(2027, 1, 18, 17, 0, 0, TimeSpan.Zero);
        await clock.WaitForPollsAsync();

        await traces.WaitForServerSpansAsync(owner.RequestsSent + recipient.RequestsSent, SpanTimeLimit);
        await traces.WaitForClientSpansAsync(3, SpanTimeLimit);
        Assert.Equal(3, push.Requests.Count);
        foreach (var status in new[] { 201, 410, 500 })
        {
            Assert.Contains(traces.Spans, span => span.Contains($"http.response.status_code={status}", StringComparison.Ordinal));
        }
        Assert.Contains(logs.Messages, message => message.Contains("Day-before reminder delivery did not complete", StringComparison.Ordinal));
        var diagnostics = string.Join('\n', logs.Messages.Concat(traces.Spans));
        Assert.All(markers, marker => Assert.DoesNotContain(marker, diagnostics, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task PublicPageFetchKeepsEveryHopAndFailureOutOfAppDiagnostics()
    {
        const string startHost = "fetch-initial-fixture.example";
        const string initialIp = "127.0.0.2";
        const string finalIp = "127.0.0.3";
        const string failedIp = "127.0.0.4";
        const string initialPath = "fetch-initial-path";
        const string initialQuery = "fetch-initial-query";
        const string initialHeader = "fetch-initial-header";
        const string initialBody = "fetch-initial-body";
        const string finalPath = "fetch-final-path";
        const string finalQuery = "fetch-final-query";
        const string finalHeader = "fetch-final-header";
        const string finalBody = "fetch-final-body";
        const string rejectedHost = "fetch-rejected.localhost";
        const string failedHost = "fetch-failed-fixture.example";
        const string rawError = "fetch-raw-dial-error";
        const string controlUrl = "http://control.example/unrelated-control";
        var startIp = IPAddress.Parse(initialIp);
        var finishIp = IPAddress.Parse(finalIp);
        var errorIp = IPAddress.Parse(failedIp);
        var markerAddresses = new[] { startIp, finishIp, errorIp };
        using var requestBudget = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        requestBudget.CancelAfter(SpanTimeLimit);
        var cancellationToken = requestBudget.Token;
        await using var start = new PageServer((_, _) => Reply(302, Encoding.UTF8.GetBytes(initialBody),
            $"Location: http://{finalIp}/{finalPath}?{finalQuery}=1\r\nX-Fixture: {initialHeader}\r\n"), address: startIp);
        await using var final = new PageServer((_, _) => Reply(200, Encoding.UTF8.GetBytes(finalBody),
            $"Content-Type: text/html; fixture={finalHeader}\r\n"), address: finishIp);
        await using var control = new PageServer((_, _) => Reply(200, []));
        var dials = new ConcurrentQueue<IPAddress>();
        var logs = new CaptureLogs();
        var traces = new CaptureTraces();
        using var app = new IntakeHost(postgres.ConnectionString, services =>
        {
            services.AddSingleton(new PageFetchNetwork((host, _) => host switch
            {
                startHost => Task.FromResult<IPAddress[]>([startIp]),
                failedHost => Task.FromResult<IPAddress[]>([errorIp]),
                _ => throw new InvalidOperationException("Unexpected DNS in fixture"),
            }, (endpoint, token) =>
            {
                dials.Enqueue(endpoint.Address);
                return endpoint.Address.Equals(startIp) ? DialLocal(start, endpoint, token)
                    : endpoint.Address.Equals(finishIp) ? DialLocal(final, endpoint, token)
                    : throw new IOException(rawError);
            }, markerAddresses.Contains));
            services.AddSingleton<ILoggerProvider>(logs);
            services.AddOpenTelemetry().WithTracing(tracing => tracing.AddProcessor(traces));
        });
        var fetcher = app.Services.GetRequiredService<PublicPageFetcher>();

        var completed = await fetcher.FetchAsync($"http://{startHost}/{initialPath}?{initialQuery}=1", cancellationToken);
        var rejected = await fetcher.FetchAsync($"http://{rejectedHost}/rejected-path", cancellationToken);
        var failed = await fetcher.FetchAsync($"http://{failedHost}/failed-path", cancellationToken);
        using var ordinary = new HttpClient(new SocketsHttpHandler
        {
            UseProxy = false,
            ConnectCallback = async (_, token) => new NetworkStream(await DialLocal(control, new(IPAddress.Loopback, 80), token), ownsSocket: true),
        });
        using var controlResponse = await ordinary.GetAsync(controlUrl, cancellationToken);

        var page = Assert.IsType<PublicPage>(completed.Page);
        Assert.Equal(finalBody, Encoding.UTF8.GetString(page.Bytes));
        Assert.Contains(finalHeader, page.ContentType, StringComparison.Ordinal);
        Assert.Equal(PageFetchFailure.RejectedUrl, rejected.Failure);
        Assert.Equal(PageFetchFailure.NetworkError, failed.Failure);
        Assert.Equal(markerAddresses, dials);
        Assert.StartsWith($"GET /{initialPath}?{initialQuery}=1 ", Assert.Single(start.Requests), StringComparison.Ordinal);
        Assert.StartsWith($"GET /{finalPath}?{finalQuery}=1 ", Assert.Single(final.Requests), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, controlResponse.StatusCode);
        Assert.StartsWith("GET /unrelated-control ", Assert.Single(control.Requests), StringComparison.Ordinal);
        await traces.WaitForClientSpansAsync(1, SpanTimeLimit);
        Assert.Contains(traces.Spans, span => span.Contains($"url.full={controlUrl}", StringComparison.Ordinal));
        var diagnostics = string.Join('\n', logs.Messages.Concat(traces.Spans));
        foreach (var marker in new[] { startHost, initialIp, finalIp, failedIp, initialPath, initialQuery, initialHeader, initialBody,
            finalPath, finalQuery, finalHeader, finalBody, rejectedHost, "rejected-path", failedHost, "failed-path", rawError,
            "exception.message", "exception.stacktrace" })
        {
            Assert.DoesNotContain(marker, diagnostics, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task BackgroundLinkReadingKeepsTheAddressNotePageAndErrorOutOfDiagnostics()
    {
        var ct = TestContext.Current.CancellationToken;
        const string rawError = "link-raw-dial-error";
        await using var page = new PageServer((_, _) => Reply(200, "<p>link-page-text</p>"u8.ToArray(), "Content-Type: text/html\r\n"));
        var logs = new CaptureLogs();
        var traces = new CaptureTraces();
        using var app = new IntakeHost(postgres.NewDatabase(), services =>
        {
            services.AddSingleton(LocalNetwork(page, host => host == "link-failed.example" ? [IPAddress.Parse("8.8.8.8")] : [IPAddress.Loopback],
                (endpoint, token) => endpoint.Address.Equals(IPAddress.Loopback) ? DialLocal(page, endpoint, token) : throw new IOException(rawError)));
            services.AddSingleton<ILoggerProvider>(logs);
            services.AddOpenTelemetry().WithTracing(tracing => tracing.AddProcessor(traces));
        }, new Dictionary<string, string?> { ["LinkIntake:Enabled"] = "true" });
        using var client = app.CreateClient();
        foreach (var note in new[] { "link-note-prose http://link-page.example/link-path?link-query=1", "link-note-prose http://link-failed.example/link-path" })
        {
            await HomeClient.SubmitAsync(client, note, null, ct);
        }

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(SpanTimeLimit);
        await using var scope = app.Services.CreateAsyncScope();
        var sources = scope.ServiceProvider.GetRequiredService<HouseholdDbContext>().Sources.IgnoreQueryFilters().AsNoTracking();
        // Without a model key, extraction ends with MissingKey.
        while (await sources.CountAsync(source => source.Status == SourceStatus.MissingKey, limit.Token) < 2)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(20), limit.Token);
        }
        // Each submission reads Home, posts, and follows the redirect.
        await traces.WaitForServerSpansAsync(6, SpanTimeLimit);

        Assert.StartsWith("GET /link-path?link-query=1 ", Assert.Single(page.Requests), StringComparison.Ordinal);
        Assert.Equal(["link-page-text"], await sources.Where(source => source.PageOutcome == PageOutcome.Read).Select(source => source.PageText).ToListAsync(ct));
        Assert.Contains(logs.Messages, message => message.Contains("Reading a linked page failed: NetworkError.", StringComparison.Ordinal));
        var diagnostics = string.Join('\n', logs.Messages.Concat(traces.Spans));
        foreach (var marker in new[] { "link-page.example", "link-failed.example", "link-path", "link-query", "link-note-prose", "link-page-text", rawError,
            "exception.message", "exception.stacktrace" })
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

    /// <summary>Sends the app's Google requests to the loopback server through the app's own HTTP transport.</summary>
    private sealed class ToLoopback(int port, bool bufferBody = false) : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            request.RequestUri = new UriBuilder(request.RequestUri ?? throw new InvalidOperationException()) { Scheme = "http", Host = "127.0.0.1", Port = port }.Uri;
            if (bufferBody && request.Content is { } content)
            {
                // The plain test socket reads Content-Length, not chunk framing.
                await content.LoadIntoBufferAsync(cancellationToken);
            }
            return await base.SendAsync(request, cancellationToken);
        }
    }

    /// <summary>Lets the plain loopback server answer a request for an HTTPS address, which keeps its host name.</summary>
    private sealed class WithoutTls : DelegatingHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            request.RequestUri = new UriBuilder(request.RequestUri ?? throw new InvalidOperationException()) { Scheme = "http", Port = -1 }.Uri;
            return base.SendAsync(request, cancellationToken);
        }
    }

    /// <summary>A plain socket server: an ASP.NET Core one would add its own spans to the process-wide capture.</summary>
    private sealed class LoopbackGoogle : IAsyncDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly Func<string, string, (int Status, string Body)> _answer;
        private readonly Task _serving;

        public LoopbackGoogle(Func<string, string, (int Status, string Body)> answer)
        {
            _answer = answer;
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _serving = ServeAsync();
        }

        public int Port { get; }
        public ConcurrentQueue<string> Requests { get; } = [];

        private async Task ServeAsync()
        {
            try
            {
                while (true)
                {
                    // Side by side: the transport may open a connection that it leaves unused.
                    _ = AnswerAsync(await _listener.AcceptTcpClientAsync());
                }
            }
            catch (Exception exception) when (exception is SocketException or ObjectDisposedException)
            {
                // The test has ended.
            }
        }

        private async Task AnswerAsync(TcpClient connection)
        {
            using var client = connection;
            await using var stream = client.GetStream();
            // The app sends ASCII only, so a character is a byte.
            using var reader = new StreamReader(stream, Encoding.ASCII);
            if (await reader.ReadLineAsync() is not { } requestLine)
            {
                return;
            }
            var length = 0;
            while (await reader.ReadLineAsync() is { Length: > 0 } header)
            {
                if (header.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                {
                    length = int.Parse(header.Split(':')[1], CultureInfo.InvariantCulture);
                }
            }
            var body = new char[length];
            if (length > 0)
            {
                // Waits for the network even when asked for nothing.
                await reader.ReadBlockAsync(body);
            }
            var target = requestLine.Split(' ')[1];
            Requests.Enqueue(target);
            var (status, answer) = _answer(target, new string(body));
            await stream.WriteAsync(Encoding.UTF8.GetBytes($"HTTP/1.1 {status} Invented\r\nContent-Length: {Encoding.UTF8.GetByteCount(answer)}\r\nConnection: close\r\n\r\n{answer}"));
        }

        public async ValueTask DisposeAsync()
        {
            _listener.Stop();
            await _serving;
        }
    }

    private sealed class CaptureTraces : BaseProcessor<Activity>
    {
        private int _serverSpans;
        private int _clientSpans;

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
            else if (data.Kind == ActivityKind.Client)
            {
                Interlocked.Increment(ref _clientSpans);
            }
        }

        public Task WaitForServerSpansAsync(int expected, TimeSpan limit) => WaitAsync("server", () => Volatile.Read(ref _serverSpans), expected, limit);

        public Task WaitForClientSpansAsync(int expected, TimeSpan limit) => WaitAsync("client", () => Volatile.Read(ref _clientSpans), expected, limit);

        private static async Task WaitAsync(string kind, Func<int> count, int expected, TimeSpan limit)
        {
            var waited = Stopwatch.StartNew();
            int finished;
            while ((finished = count()) < expected)
            {
                if (waited.Elapsed >= limit)
                {
                    Assert.Fail(string.Create(CultureInfo.InvariantCulture, $"Expected {expected} finished {kind} spans within {limit.TotalSeconds} s, but {finished} finished."));
                }
                await Task.Delay(TimeSpan.FromMilliseconds(20), TestContext.Current.CancellationToken);
            }
        }
    }
}
