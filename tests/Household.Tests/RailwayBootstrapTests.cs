using System.Diagnostics;
using Xunit;

namespace Household.Tests;

/// <summary>Runs the real bootstrap script against stub commands; nothing reaches Railway, npm or a Git remote.</summary>
public sealed class RailwayBootstrapTests : IDisposable
{
    private const string ApplyError = "Railway could not apply the household infrastructure.";
    private const string ApplyStderr = "stub apply stderr line";
    private const string PlanOutput = "stub plan output";
    private const string ApplySucceeded = """{"applyResult":{"status":"applied-marker","diagnostics":[]},"variables":{"INVENTED_NAME":"invented-variable-value"}}""";

    // Logs every call, and answers from files the test writes next to it.
    private const string RailwayStub = """
        #!/usr/bin/env bash
        here=$(dirname "$0")
        printf '%s\n' "$*" >> "$here/calls.log"
        case "$*" in
            --version) echo 'railway 5.71.0' ;;
            whoami | 'tcp-proxy delete '* | 'redeploy '*) ;;
            'status --json') echo '{"name":"household","environments":[{"name":"production"}],"services":[]}' ;;
            'config plan '*) echo 'stub plan output' ;;
            'config apply '*)
                echo 'stub apply stderr line' >&2
                cat "$here/apply.out"
                exit "$(cat "$here/apply.exit")"
                ;;
            'tcp-proxy list '*) cat "$here/proxies.json" ;;
            'domain list '*) echo '["household-invented.up.railway.app"]' ;;
            'variable list '*)
                if [[ -f "$here/owner.input" ]]; then
                    node -e 'const fs = require("node:fs"); const values = JSON.parse(fs.readFileSync(process.argv[1] + "/variables.json")); values.Authentication__LegacyOwnerEmail = fs.readFileSync(process.argv[1] + "/owner.input", "utf8"); console.log(JSON.stringify(values));' "$here"
                else
                    cat "$here/variables.json"
                fi
                ;;
            'variable set Authentication__LegacyOwnerEmail --stdin --skip-deploys '*) cat > "$here/owner.input" ;;
            *) echo "unexpected railway call: $*" >&2; exit 64 ;;
        esac
        """;

    // The runner's Node may be older than the script accepts: pass only that check, and run everything else for real.
    private const string NodeStub = """
        #!/usr/bin/env bash
        [[ ${2:-} == *process.versions.node* ]] && exit 0
        export PATH=${PATH#*:}
        exec node "$@"
        """;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly string _stubs = Directory.CreateTempSubdirectory("household-bootstrap-").FullName;

    public void Dispose() => Directory.Delete(_stubs, recursive: true);

    [Fact]
    public async Task FailedApplyPrintsEachDiagnosticMessageAndNothingElseFromTheJson()
    {
        const string json = """
            {
              "applyResult": {
                "status": "failed-marker",
                "diagnostics": [
                  { "severity": "severity-marker", "code": "code-marker", "message": "The volume is too large for this plan." },
                  { "severity": "severity-marker", "path": "path-marker", "message": "The region is not available." }
                ]
              },
              "variables": { "INVENTED_NAME": "invented-variable-value" }
            }
            """;

        var result = await RunBootstrapAsync(applyExit: 1, applyOutput: json);

        Assert.NotEqual(0, result.ExitCode);
        Assert.Equal(
            [ApplyStderr, "The volume is too large for this plan.", "The region is not available.", ApplyError],
            Lines(result.Stderr));
        Assert.Equal(["Provisioning PostgreSQL and an app shell without a deploy source.", PlanOutput], Lines(result.Stdout));
        AssertStoppedAtApply();
    }

    [Theory]
    [InlineData("")]
    [InlineData("raw-marker is not JSON")]
    [InlineData("""{"status":"raw-marker"}""")]
    [InlineData("""{"applyResult":{"status":"raw-marker"}}""")]
    [InlineData("""{"applyResult":{"status":"raw-marker","diagnostics":[]}}""")]
    public async Task FailedApplyWithoutDiagnosticsStopsWithOnlyTheFixedError(string applyOutput)
    {
        var result = await RunBootstrapAsync(applyExit: 1, applyOutput: applyOutput);

        Assert.NotEqual(0, result.ExitCode);
        Assert.Equal([ApplyStderr, ApplyError], Lines(result.Stderr));
        Assert.DoesNotContain("raw-marker", result.Stdout, StringComparison.Ordinal);
        AssertStoppedAtApply();
    }

    [Fact]
    public async Task SuccessfulAppliesShowThePlansHideTheJsonAndRedeployTheApp()
    {
        var result = await RunBootstrapAsync(applyExit: 0, applyOutput: ApplySucceeded);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(2, Lines(result.Stdout).Count(line => line == PlanOutput));
        Assert.DoesNotContain("applyResult", result.Stdout + result.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("applied-marker", result.Stdout + result.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("invented-variable-value", result.Stdout + result.Stderr, StringComparison.Ordinal);

        var applies = Calls().Where(call => call.StartsWith("config apply ", StringComparison.Ordinal)).ToArray();
        Assert.Equal(2, applies.Length);
        Assert.All(applies, apply =>
        {
            var arguments = apply.Split(' ');
            Assert.Contains("--json", arguments);
            Assert.Contains("--yes", arguments);
            Assert.DoesNotContain("--confirm-destructive", arguments);
        });
        // The proxy check lists the proxies before and after it removes any.
        Assert.Equal(
            ["config plan", "config apply", "tcp-proxy list", "tcp-proxy list", "config plan", "config apply", "tcp-proxy list", "tcp-proxy list", "redeploy --service"],
            Calls().Select(call => string.Join(' ', call.Split(' ').Take(2)))
                .Where(call => call.StartsWith("config ", StringComparison.Ordinal)
                    || call.StartsWith("tcp-proxy ", StringComparison.Ordinal)
                    || call.StartsWith("redeploy ", StringComparison.Ordinal)));
        Assert.All(
            Calls().Where(call => call.StartsWith("tcp-proxy ", StringComparison.Ordinal)),
            call => Assert.Contains("--service postgres", call, StringComparison.Ordinal));
    }

    [Fact]
    public async Task PublicProxyThatSurvivesRemovalStopsTheScriptBeforeAnyDeployment()
    {
        var result = await RunBootstrapAsync(applyExit: 0, applyOutput: ApplySucceeded, proxies: """{"proxies":[{"id":"proxy-1"}]}""");

        Assert.NotEqual(0, result.ExitCode);
        Assert.Equal("PostgreSQL still has a public proxy; remove it in Railway and run bootstrap again.", Lines(result.Stderr)[^1]);
        Assert.Contains(Calls(), call => call.StartsWith("tcp-proxy delete proxy-1 ", StringComparison.Ordinal));
        Assert.DoesNotContain(Calls(), call => call.StartsWith("redeploy", StringComparison.Ordinal));
    }

    [Fact]
    public async Task OwnerOnlyAllowlistCanDeployAfterHiddenLegacyOwnerInput()
    {
        const string ownerAddress = "one@example.com";
        var result = await RunBootstrapAsync(applyExit: 0, applyOutput: ApplySucceeded,
            variables: """{"Authentication__Google__ClientId":"set","Authentication__Google__ClientSecret":null,"Authentication__AllowedEmails":"one@example.com","OpenRouter__ApiKey":null}""",
            input: $"{ownerAddress}\ny");

        Assert.Equal(0, result.ExitCode);
        var calls = Calls();
        Assert.Contains(calls, call => call.StartsWith("variable set Authentication__LegacyOwnerEmail --stdin --skip-deploys ", StringComparison.Ordinal));
        Assert.Equal(ownerAddress, await File.ReadAllTextAsync(Path.Combine(_stubs, "owner.input"), Ct));
        Assert.DoesNotContain(ownerAddress, result.Stdout + result.Stderr + string.Join('\n', calls), StringComparison.Ordinal);
        Assert.StartsWith("redeploy ", calls[^1], StringComparison.Ordinal);
    }

    private void AssertStoppedAtApply() => Assert.StartsWith("config apply ", Calls()[^1], StringComparison.Ordinal);

    private string[] Calls() => File.ReadAllLines(Path.Combine(_stubs, "calls.log"));

    private static string[] Lines(string output) => output.Split('\n', StringSplitOptions.RemoveEmptyEntries);

    private async Task<(int ExitCode, string Stdout, string Stderr)> RunBootstrapAsync(int applyExit, string applyOutput, string proxies = """{"proxies":[]}""",
        string? variables = null, string input = "y")
    {
        AddCommand("railway", RailwayStub);
        AddCommand("node", NodeStub);
        AddCommand("npm", "#!/usr/bin/env bash\n");
        AddCommand("git", "#!/usr/bin/env bash\necho invented-commit\n");
        await File.WriteAllTextAsync(Path.Combine(_stubs, "apply.exit"), $"{applyExit}", Ct);
        await File.WriteAllTextAsync(Path.Combine(_stubs, "apply.out"), applyOutput, Ct);
        await File.WriteAllTextAsync(Path.Combine(_stubs, "proxies.json"), proxies, Ct);
        await File.WriteAllTextAsync(
            Path.Combine(_stubs, "variables.json"),
            variables ?? """{"Authentication__Google__ClientId":"set","Authentication__Google__ClientSecret":null,"Authentication__AllowedEmails":"one@example.com,two@example.com","Authentication__LegacyOwnerEmail":"one@example.com","OpenRouter__ApiKey":null}""",
            Ct);

        var start = new ProcessStartInfo("bash", [Path.Combine(RepositoryRoot(), "scripts", "railway-bootstrap.sh")])
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.Environment["PATH"] = $"{_stubs}:{Environment.GetEnvironmentVariable("PATH")}";
        using var process = Process.Start(start) ?? throw new InvalidOperationException("The bootstrap script did not start.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        try
        {
            var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
            try
            {
                await process.StandardInput.WriteLineAsync(input.AsMemory(), timeout.Token);
                process.StandardInput.Close();
            }
            catch (IOException)
            {
                // The script stopped before its prompt; its exit code and output say why.
            }
            await process.WaitForExitAsync(timeout.Token);
            return (process.ExitCode, await stdout, await stderr);
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(CancellationToken.None);
            }
        }
    }

    private void AddCommand(string name, string script)
    {
        if (OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("The bootstrap script needs bash on Linux or macOS.");
        }
        var path = Path.Combine(_stubs, name);
        File.WriteAllText(path, script);
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    private static string RepositoryRoot()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Household.slnx")))
        {
            root = root.Parent;
        }
        return root?.FullName ?? throw new DirectoryNotFoundException("Run the bootstrap tests from a Household checkout.");
    }
}
