using System.Diagnostics;
using System.Security.Cryptography;
using Microsoft.AspNetCore.WebUtilities;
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
            'status --json') cat "$here/status.json" ;;
            'config plan '*) echo 'stub plan output'; echo 'invented plan diagnostic' >&2 ;;
            'config apply '*)
                echo 'stub apply stderr line' >&2
                cat "$here/apply.out"
                exit "$(cat "$here/apply.exit")"
                ;;
            'tcp-proxy list '*) cat "$here/proxies.json" ;;
            'domain list '*) echo '["household-invented.up.railway.app"]' ;;
            'variable list '*) cat "$here/variables.json" ;;
            'variable set '*)
                cat > "$here/$3.stdin"
                node -e '
                    const { readFileSync, writeFileSync } = require("node:fs");
                    const [, file, key, value] = process.argv;
                    writeFileSync(file, JSON.stringify({ ...JSON.parse(readFileSync(file)), [key]: readFileSync(value, "utf8") }));
                ' "$here/variables.json" "$3" "$here/$3.stdin"
                ;;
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
    public async Task FailedApplyHidesDiagnosticMessagesAndSubprocessOutput()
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
        Assert.Equal([ApplyError], Lines(result.Stderr));
        AssertNotShown([ApplyStderr, PlanOutput, "invented plan diagnostic", "The volume is too large for this plan.", "The region is not available.", "invented-variable-value"], result);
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
        Assert.Equal([ApplyError], Lines(result.Stderr));
        Assert.DoesNotContain("raw-marker", result.Stdout, StringComparison.Ordinal);
        AssertStoppedAtApply();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SetupAndLinkedRerunGivePrivateBackupGuidanceWithoutReplacingVariables(bool linked)
    {
        var result = await RunBootstrapAsync(applyExit: 0, applyOutput: ApplySucceeded, linked: linked);

        Assert.Equal(0, result.ExitCode);
        AssertNotShown([PlanOutput, "invented plan diagnostic", ApplyStderr, "invented-variable-value"], result);
        Assert.Contains("private bucket", result.Stdout, StringComparison.Ordinal);
        Assert.Contains("postgres-backup", result.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain(Calls(), call => call.StartsWith("variable set ", StringComparison.Ordinal));
        Assert.DoesNotContain("applyResult", result.Stdout + result.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("applied-marker", result.Stdout + result.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("invented-variable-value", result.Stdout + result.Stderr, StringComparison.Ordinal);

        var applies = Calls().Where(call => call.StartsWith("config apply ", StringComparison.Ordinal)).ToArray();
        Assert.Equal(linked ? 1 : 2, applies.Length);
        Assert.All(applies, apply =>
        {
            var arguments = apply.Split(' ');
            Assert.Contains("--json", arguments);
            Assert.Contains("--yes", arguments);
            Assert.DoesNotContain("--confirm-destructive", arguments);
        });
        // The proxy check lists the proxies before and after it removes any.
        Assert.Equal(
            linked ? ["config plan", "config apply", "tcp-proxy list", "tcp-proxy list", "redeploy --service"]
                : ["config plan", "config apply", "tcp-proxy list", "tcp-proxy list", "config plan", "config apply", "tcp-proxy list", "tcp-proxy list", "redeploy --service"],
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
            input: [ownerAddress, "y"]);

        Assert.Equal(0, result.ExitCode);
        var calls = Calls();
        Assert.Contains(calls, call => call.StartsWith("variable set Authentication__LegacyOwnerEmail --stdin --skip-deploys ", StringComparison.Ordinal));
        Assert.Equal(ownerAddress, Sent("Authentication__LegacyOwnerEmail"));
        Assert.DoesNotContain(ownerAddress, result.Stdout + result.Stderr + string.Join('\n', calls), StringComparison.Ordinal);
        Assert.StartsWith("redeploy ", calls[^1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task OrdinarySetupNeitherAsksForNorWritesTheGmailProof()
    {
        var result = await RunBootstrapAsync(applyExit: 0, applyOutput: ApplySucceeded);

        Assert.Equal(0, result.ExitCode);
        Assert.DoesNotContain("Gmail", result.Stdout + result.Stderr, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Calls(), call => call.StartsWith("variable set", StringComparison.Ordinal));
        Assert.StartsWith("redeploy ", Calls()[^1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task GmailProofSetupSendsValuesOnlyOverStdinAndARerunKeepsThem()
    {
        string[] values = ["invented-proof@example.test", "invented-proof-client", "invented-proof-value"];

        var first = await RunBootstrapAsync(applyExit: 0, applyOutput: ApplySucceeded, input: [.. values, "y"], arguments: "--gmail-proof");

        Assert.Equal(0, first.ExitCode);
        Assert.Equal(values, new[] { Sent("GmailProof__MailboxEmail"), Sent("GmailProof__ClientId"), Sent("GmailProof__ClientSecret") });
        var key = Sent("GmailProof__EncryptionKey");
        Assert.Equal(32, Convert.FromBase64String(key).Length);
        Assert.Contains("https://household-invented.up.railway.app/gmail-proof/callback", first.Stdout, StringComparison.Ordinal);
        var writes = Calls().Where(call => call.StartsWith("variable set", StringComparison.Ordinal)).ToArray();
        Assert.Equal(4, writes.Length);
        Assert.All(writes, call => Assert.EndsWith(" --stdin --skip-deploys --service app --environment production", call, StringComparison.Ordinal));
        AssertNotShown([.. values, key], first);

        var second = await RunBootstrapAsync(applyExit: 0, applyOutput: ApplySucceeded, arguments: "--gmail-proof", keepVariables: true);

        Assert.Equal(0, second.ExitCode);
        Assert.Equal(4, Calls().Count(call => call.StartsWith("variable set", StringComparison.Ordinal)));
        AssertNotShown([.. values, key], second);
    }

    [Fact]
    public async Task GmailProofRerunKeepsSealedValues()
    {
        var result = await RunBootstrapAsync(applyExit: 0, applyOutput: ApplySucceeded, arguments: "--gmail-proof",
            proofVariables: ""","GmailProof__MailboxEmail":null,"GmailProof__ClientId":null,"GmailProof__ClientSecret":null,"GmailProof__EncryptionKey":null""");

        Assert.Equal(0, result.ExitCode);
        Assert.DoesNotContain(Calls(), call => call.StartsWith("variable set", StringComparison.Ordinal));
    }

    [Fact]
    public async Task MissingPushPairIsGeneratedAndSentOnlyOverStdinBeforeDeploymentApproval()
    {
        var result = await RunBootstrapAsync(applyExit: 0, applyOutput: ApplySucceeded, input: ["n"], pushVariables: "");

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("No deployment requested.", result.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain(Calls(), call => call.StartsWith("redeploy", StringComparison.Ordinal));
        var publicValue = Sent("Push__PublicKey");
        var privateValue = Sent("Push__PrivateKey");
        Assert.Matches("^[A-Za-z0-9_-]+$", publicValue);
        Assert.Matches("^[A-Za-z0-9_-]+$", privateValue);
        var point = WebEncoders.Base64UrlDecode(publicValue);
        var scalar = WebEncoders.Base64UrlDecode(privateValue);
        Assert.Equal(65, point.Length);
        Assert.Equal(4, point[0]);
        Assert.Equal(32, scalar.Length);
        using var signer = ECDsa.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, D = scalar });
        using var verifier = ECDsa.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = new() { X = point[1..33], Y = point[33..] } });
        Assert.True(verifier.VerifyData("Household"u8, signer.SignData("Household"u8, HashAlgorithmName.SHA256), HashAlgorithmName.SHA256));
        Assert.Equal(["Push__PublicKey", "Push__PrivateKey"], Calls()
            .Where(call => call.StartsWith("variable set Push__", StringComparison.Ordinal))
            .Select(call =>
            {
                Assert.EndsWith(" --stdin --skip-deploys --service app --environment production", call, StringComparison.Ordinal);
                return call.Split(' ')[2];
            }));
        AssertNotShown([publicValue, privateValue], result);

        var rerun = await RunBootstrapAsync(applyExit: 0, applyOutput: ApplySucceeded, keepVariables: true);

        Assert.Equal(0, rerun.ExitCode);
        Assert.Equal(2, Calls().Count(call => call.StartsWith("variable set Push__", StringComparison.Ordinal)));
        AssertNotShown([publicValue, privateValue], rerun);
    }

    [Theory]
    [InlineData("Push__PublicKey", "Push__PrivateKey")]
    [InlineData("Push__PrivateKey", "Push__PublicKey")]
    public async Task HalfSetPushPairStopsBeforeDeploymentAndNamesOnlyTheMissingSetting(string present, string missing)
    {
        var value = string.Join('-', "invented", "present");
        var result = await RunBootstrapAsync(applyExit: 0, applyOutput: ApplySucceeded, pushVariables: $",\"{present}\":\"{value}\"");

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains($"Missing {missing}", result.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain(Calls(), call => call.StartsWith("redeploy", StringComparison.Ordinal) || call.StartsWith("variable set Push__", StringComparison.Ordinal));
        AssertNotShown([value], result);
    }

    private string Sent(string key) => File.ReadAllText(Path.Combine(_stubs, $"{key}.stdin"));

    private void AssertNotShown(string[] secrets, (int ExitCode, string Stdout, string Stderr) result) =>
        Assert.All(secrets, secret => Assert.DoesNotContain(secret, result.Stdout + result.Stderr + string.Join('\n', Calls()), StringComparison.Ordinal));

    private void AssertStoppedAtApply() => Assert.StartsWith("config apply ", Calls()[^1], StringComparison.Ordinal);

    private string[] Calls() => File.ReadAllLines(Path.Combine(_stubs, "calls.log"));

    private static string[] Lines(string output) => output.Split('\n', StringSplitOptions.RemoveEmptyEntries);

    private async Task<(int ExitCode, string Stdout, string Stderr)> RunBootstrapAsync(int applyExit, string applyOutput, string proxies = """{"proxies":[]}""",
        string? variables = null, string[]? input = null, string? arguments = null, bool keepVariables = false, string proofVariables = "",
        string pushVariables = "\"Push__PublicKey\":null,\"Push__PrivateKey\":null", bool linked = false)
    {
        AddCommand("railway", RailwayStub);
        AddCommand("node", NodeStub);
        AddCommand("npm", "#!/usr/bin/env bash\n");
        AddCommand("git", "#!/usr/bin/env bash\necho invented-commit\n");
        await File.WriteAllTextAsync(Path.Combine(_stubs, "apply.exit"), $"{applyExit}", Ct);
        await File.WriteAllTextAsync(Path.Combine(_stubs, "apply.out"), applyOutput, Ct);
        await File.WriteAllTextAsync(Path.Combine(_stubs, "proxies.json"), proxies, Ct);
        var services = linked ? """[{"name":"app"},{"name":"postgres"},{"name":"postgres-backup"}]""" : "[]";
        await File.WriteAllTextAsync(Path.Combine(_stubs, "status.json"),
            $$"""{"name":"household","environments":[{"name":"production"}],"services":{{services}}}""", Ct);
        if (!keepVariables)
        {
            await File.WriteAllTextAsync(
                Path.Combine(_stubs, "variables.json"),
                variables ?? """{"Authentication__Google__ClientId":"set","Authentication__Google__ClientSecret":null,"Authentication__AllowedEmails":"one@example.com,two@example.com","Authentication__LegacyOwnerEmail":"one@example.com","OpenRouter__ApiKey":null"""
                    + proofVariables + (pushVariables.Length == 0 ? "" : "," + pushVariables.TrimStart(',')) + "}",
                Ct);
        }

        var start = new ProcessStartInfo("bash", [Path.Combine(RepositoryRoot(), "scripts", "railway-bootstrap.sh"), .. arguments?.Split(' ') ?? []])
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
                await process.StandardInput.WriteLineAsync(string.Join('\n', input ?? ["y"]).AsMemory(), timeout.Token);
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
