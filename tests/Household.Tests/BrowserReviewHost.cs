using System.Net;
using Household.Web.Data;
using Household.Web.Extraction;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Runner.InProc.SystemConsole;

namespace Household.Tests;

internal static class BrowserReviewHost
{
    public static Task<int> Main(string[] args) => args switch
    {
        ["--browser-review"] => ReviewAsync("success"),
        ["--browser-review", var scenario] => ReviewAsync(scenario),
        ["--browser-check"] => HomeBrowserCheck.RunAsync(null),
        ["--browser-check", var browserEndpoint] => HomeBrowserCheck.RunAsync(browserEndpoint),
        _ => ConsoleRunner.Run(args),
    };

    internal static IntakeHost Create(string connectionString, SourceStatus outcome, TimeProvider? clock = null)
    {
        var host = new IntakeHost(connectionString, services =>
        {
            services.AddSingleton<IEventExtractor>(new ReviewExtractor(outcome));
            if (clock is not null)
            {
                services.AddSingleton(clock);
            }
        });
        host.UseKestrel(options => options.Listen(IPAddress.Loopback, 0));
        return host;
    }

    private static async Task<int> ReviewAsync(string scenario)
    {
        var status = scenario switch
        {
            "success" => SourceStatus.Succeeded,
            "missing-key" => SourceStatus.MissingKey,
            "no-route" => SourceStatus.NoEligibleRoute,
            "invalid" => SourceStatus.InvalidOutput,
            "uncertain" => SourceStatus.Uncertain,
            _ => SourceStatus.Pending,
        };
        if (status == SourceStatus.Pending)
        {
            Console.Error.WriteLine("Use success, missing-key, no-route, invalid, or uncertain.");
            return 2;
        }

        using var stop = new CancellationTokenSource();
        ConsoleCancelEventHandler onCancel = (_, args) => { args.Cancel = true; stop.Cancel(); };
        Console.CancelKeyPress += onCancel;
        try
        {
            await using var database = new PostgresFixture();
            await database.InitializeAsync();
            await using var host = Create(database.ConnectionString, status);
            using var client = host.CreateClient();
            Console.WriteLine($"Open {client.BaseAddress} for the '{scenario}' browser review. Press Ctrl+C to stop.");
            await Task.Delay(Timeout.InfiniteTimeSpan, stop.Token);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            return 0;
        }
        finally
        {
            Console.CancelKeyPress -= onCancel;
        }
        return 0;
    }

    private sealed class ReviewExtractor(SourceStatus outcome) : IEventExtractor
    {
        public Task<ExtractionResult> ExtractAsync(byte[] bytes, string mediaType, DateOnly intakeDay, CancellationToken cancellationToken) =>
            Task.FromResult(outcome == SourceStatus.Succeeded
                ? new ExtractionResult(outcome, new ExtractedEvent("Wymyślone zebranie w szkole", intakeDay.AddDays(1), new TimeOnly(17, 0)))
                : new ExtractionResult(outcome));
    }
}
