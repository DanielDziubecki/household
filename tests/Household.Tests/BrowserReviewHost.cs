using System.Net;
using Household.Web.Data;
using Household.Web.Extraction;
using Microsoft.AspNetCore.Hosting;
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
        ["--ask-eval"] => AskEvaluation.RunCommandAsync(),
        _ => ConsoleRunner.Run(args),
    };

    internal static IntakeHost Create(string connectionString, SourceStatus outcome, TimeProvider? clock = null, bool untyped = false, IEventExtractor? extractor = null, IStartupFilter? observer = null,
        IReadOnlyDictionary<string, string?>? settings = null)
    {
        var host = new IntakeHost(connectionString, services =>
        {
            services.AddSingleton<IEventExtractor>(extractor ?? new ReviewExtractor(outcome, untyped));
            if (clock is not null)
            {
                services.AddSingleton(clock);
            }
            if (observer is not null)
            {
                services.AddSingleton(observer);
            }
        }, settings);
        host.UseKestrel(options => options.Listen(IPAddress.Loopback, 0));
        return host;
    }

    private static async Task<int> ReviewAsync(string scenario)
    {
        var status = scenario switch
        {
            "success" or "untyped" or "untyped-second" => SourceStatus.Succeeded,
            "missing-key" => SourceStatus.MissingKey,
            "no-route" => SourceStatus.NoEligibleRoute,
            "invalid" => SourceStatus.InvalidOutput,
            "uncertain" => SourceStatus.Uncertain,
            _ => SourceStatus.Pending,
        };
        if (status == SourceStatus.Pending)
        {
            Console.Error.WriteLine("Use success, untyped, untyped-second, missing-key, no-route, invalid, or uncertain.");
            return 2;
        }

        using var stop = new CancellationTokenSource();
        ConsoleCancelEventHandler onCancel = (_, args) => { args.Cancel = true; stop.Cancel(); };
        Console.CancelKeyPress += onCancel;
        try
        {
            await using var database = new PostgresFixture();
            await database.InitializeAsync();
            // In "untyped-second" somebody else owns the household, so the invented account can only pick types.
            await using var host = Create(database.ConnectionString, status, untyped: scenario is "untyped" or "untyped-second",
                settings: scenario != "untyped-second" ? null : new Dictionary<string, string?>
                {
                    ["Authentication:AllowedEmails"] = $"owner@example.test,{IntakeHost.AllowedEmail}",
                    ["Authentication:LegacyOwnerEmail"] = "owner@example.test",
                });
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

    internal sealed class RegionExtractor : IEventExtractor
    {
        public const string FirstNote = "Zaplanuj przegląd komina";
        public const string OutsideNote = "Zaplanuj wiosenną wycieczkę";
        public const string PastNote = "Zapisz zeszłomiesięczne zebranie";
        public const string EarlierPastNote = "Zapisz poranne warsztaty z listopada";
        public const string VisibleEventAndPaymentNote = "Zaplanuj przegląd roweru i zapisz opłatę za serwis";
        public const string PaymentOnlyNote = "Zapisz opłatę za naprawę lampy";
        public const string UncertainNote = "Może w sobotę spotkanie";
        public const string UntypedNote = "Zapisz kurs ceramiki";
        public ReadingGate File { get; } = new();
        public ReadingGate Outside { get; } = new();
        public ReadingGate Uncertain { get; } = new();
        public ReadingGate Untyped { get; } = new();

        public async Task<ExtractionResult> ExtractAsync(byte[] bytes, string mediaType, DateOnly intakeDay, TypeCatalog catalog, CancellationToken cancellationToken)
        {
            if (mediaType != "text/plain")
            {
                await File.HoldAsync(cancellationToken);
                return new(SourceStatus.Succeeded, new ExtractedItem(null, null, "Nowy rachunek", null,
                    [], [], [], [new("Spis licznika", intakeDay.AddDays(1), null, null)],
                    [new("Nowy rachunek", intakeDay.AddDays(5), null, 60, "PLN", null)]));
            }
            switch (System.Text.Encoding.UTF8.GetString(bytes))
            {
                case OutsideNote:
                    await Outside.HoldAsync(cancellationToken);
                    return new(SourceStatus.Succeeded, new ExtractedItem("Podróże", null, "Wiosenna wycieczka", null,
                        [], [], [], [new("Wiosenna wycieczka", intakeDay.AddDays(90), null, null)],
                        [new("Opłata za wycieczkę", intakeDay.AddDays(90), null, 25, "PLN", null)]));
                case EarlierPastNote:
                    return new(SourceStatus.Succeeded, new ExtractedItem("Szkoła", null, "Warsztaty jesienne", null,
                        [], [], [], [.. Enumerable.Range(6, 12).Select(hour => new ExtractedEvent($"Warsztat {hour:00}", new DateOnly(2026, 11, 18), new TimeOnly(hour, 0), null))], []));
                case PastNote:
                    return new(SourceStatus.Succeeded, new ExtractedItem("Szkoła", null, "Zebranie jesienne", null,
                        [], [], [], [new("Zebranie jesienne", new DateOnly(2026, 11, 18), new TimeOnly(20, 0), null)], []));
                case VisibleEventAndPaymentNote:
                    return new(SourceStatus.Succeeded, new ExtractedItem("Dom i naprawy", null, "Przegląd roweru", null,
                        [], [], [], [new("Przegląd roweru", intakeDay.AddDays(1), new TimeOnly(10, 0), null)],
                        [new("Opłata za serwis roweru", intakeDay.AddDays(2), null, 80, "PLN", null)]));
                case PaymentOnlyNote:
                    return new(SourceStatus.Succeeded, new ExtractedItem("Dom i naprawy", null, "Naprawa lampy", null,
                        [], [], [], [], [new("Opłata za naprawę lampy", intakeDay.AddDays(3), null, 40, "PLN", null)]));
                case UncertainNote:
                    await Uncertain.HoldAsync(cancellationToken);
                    return new(SourceStatus.Uncertain, new ExtractedItem("Dom i naprawy", null, "Spotkanie", null,
                        [], [], [], [new("Spotkanie", null, null, "Nie podano daty.")], []));
                case UntypedNote:
                    await Untyped.HoldAsync(cancellationToken);
                    return new(SourceStatus.Succeeded, new ExtractedItem(null, null, "Kurs ceramiki", null, [], [], [], [], []));
            }
            return new(SourceStatus.Succeeded, new ExtractedItem(null, null, "Przegląd komina", null,
                [], [], [], [new("Przegląd komina", intakeDay.AddDays(45), null, null)],
                [new("Zaliczka za komin", intakeDay.AddDays(2), null, 100, "PLN", null)]));
        }
    }

    internal sealed class ReadingGate
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task HoldAsync(CancellationToken cancellationToken)
        {
            Started.TrySetResult();
            await Release.Task.WaitAsync(cancellationToken);
        }
    }

    private sealed class ReviewExtractor(SourceStatus outcome, bool untyped) : IEventExtractor
    {
        public Task<ExtractionResult> ExtractAsync(byte[] bytes, string mediaType, DateOnly intakeDay, TypeCatalog catalog, CancellationToken cancellationToken) =>
            Task.FromResult<ExtractionResult>(outcome switch
            {
                SourceStatus.Succeeded when untyped => new(outcome, new ExtractedItem(null, null, "Kurs posłuszeństwa dla Figi", null, [], [], [],
                    [new("Pierwsze zajęcia z Figą", intakeDay.AddDays(11), new TimeOnly(10, 0), null)],
                    [new("Wpłata za kurs", intakeDay.AddDays(3), null, 240, "PLN", null)],
                    TypeSuggestion: new ItemType("Zwierzęta domowe", "Wizyty u weterynarza, szczepienia, szkolenia i wydatki na domowe zwierzęta."))),
                SourceStatus.Succeeded => new(outcome, new ExtractedItem("Szkoła i przedszkole", null, "Wymyślone zebranie w szkole",
                    "Zebranie i wyjazd klasy. Wpłaty w dwóch ratach.", ["Ola Próbna"], [new("Data zebrania", intakeDay.AddDays(1), null, null)],
                    [new("Cały wyjazd", 1284, "PLN", null)],
                    [new("Wymyślone zebranie w szkole", intakeDay.AddDays(1), new TimeOnly(17, 0), null), new("Wyjazd klasy", intakeDay.AddDays(9), null, null)],
                    [new("Zaliczka", intakeDay.AddDays(-1), null, 642, "PLN", null), new("Dopłata", intakeDay.AddDays(4), null, 642, "PLN", null)])),
                SourceStatus.Uncertain => new(outcome, new ExtractedItem("Szkoła i przedszkole", null,
                    "Wycieczka klasy 4b do Torunia, zgoda rodzica i harmonogram wpłat", null, [], [], [],
                    [new("Wyjazd do Torunia", null, null, "Pieczątka zasłania dzień.")],
                    [new("Dopłata do wycieczki", intakeDay.AddDays(5), null, null, null, "Pierwsza cyfra jest rozmazana.")])),
                _ => new(outcome),
            });
    }
}
