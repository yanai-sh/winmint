using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;

using WinMint.Orchestrator;

namespace WinMint.Tests;

/// <summary>
/// Issue 108 — Invoke-ServicingPlan must fail closed. Elevated runs cannot redirect stdout
/// (UAC needs UseShellExecute), so failure.json is the only channel back to C#, and
/// apply-status.txt is what the Wizard polls and <c>just watch-apply</c> tails. A throw
/// outside the kernel call used to skip both and report stage=done.
/// </summary>
[Collection(ElevatedServicingPlanDefinition.Name)]
public sealed class ServicingPlanFailClosedTests
{
    [Fact]
    public void Unknown_opcode_writes_failure_json_and_never_reports_done()
    {
        using TempDir work = NewWork("failclosed");
        Directory.CreateDirectory(work.Combine("logs"));
        Directory.CreateDirectory(work.Combine("media"));
        File.WriteAllText(work.Combine("evidence.json"), """{"stale":true}""");
        File.WriteAllText(work.Combine("failure.json"), """{"message":"stale failure"}""");
        File.WriteAllText(work.Combine("logs", "diagnostic.log"), "keep");
        File.WriteAllText(work.Combine("media", "diagnostic.bin"), "keep");
        File.WriteAllText(
            work.Combine("stages.json"),
            """{"schemaVersion":"winmint.servicing.stages/v1","stages":[{"opcode":"Nope","parameters":{}}]}""");

        (int exitCode, string output) = RunPlan(work.FullPath);

        Assert.True(exitCode == 1, $"expected exit 1, got {exitCode}\n{output}");

        string failurePath = work.Combine("failure.json");
        Assert.True(File.Exists(failurePath), $"expected failure.json\n{output}");
        string failure = File.ReadAllText(failurePath);
        Assert.Contains("Nope", failure, StringComparison.Ordinal);
        Assert.DoesNotContain("stale failure", failure, StringComparison.Ordinal);
        Assert.False(File.Exists(work.Combine("evidence.json")), "stale evidence must be removed");
        Assert.True(File.Exists(work.Combine("logs", "diagnostic.log")));
        Assert.True(File.Exists(work.Combine("media", "diagnostic.bin")));

        string status = File.ReadAllText(work.Combine("apply-status.txt"));
        Assert.DoesNotContain("stage=done", status, StringComparison.Ordinal);
        Assert.Contains("stage=failed:Nope", status, StringComparison.Ordinal);
    }

    [Fact]
    public void Kernel_throw_writes_opcode_log_named_in_apply_status()
    {
        using TempDir work = NewWork("kernel-log");
        string runner = PrepareFakeServicingRoot(work.FullPath);
        File.WriteAllText(
            Path.Combine(Path.GetDirectoryName(runner)!, "Stamp-OfflineShell.ps1"),
            """
            param([string] $ShellTarget, [string] $MountDir)
            throw 'kernel boom'
            """);
        File.WriteAllText(
            work.Combine("stages.json"),
            """{"schemaVersion":"winmint.servicing.stages/v1","stages":[{"opcode":"StampOfflineShell","parameters":{"shellTarget":"C:\\Windows\\WinMint\\Supervisor.exe"}}]}""");

        (int exitCode, string output) = RunPlan(work.FullPath, runner);

        Assert.True(exitCode == 1, $"expected exit 1, got {exitCode}\n{output}");
        string log = work.Combine("logs", "01-StampOfflineShell.log");
        Assert.True(File.Exists(log), $"expected kernel log\n{output}");
        Assert.Contains("kernel boom", File.ReadAllText(log), StringComparison.Ordinal);
        Assert.Contains(
            "stage=failed:StampOfflineShell",
            File.ReadAllText(work.Combine("apply-status.txt")),
            StringComparison.Ordinal);
        Assert.Contains(
            ApplyEvents.FileName,
            File.ReadAllText(work.Combine("apply-status.txt")),
            StringComparison.Ordinal);
        string eventsPath = work.Combine(ApplyEvents.FileName);
        Assert.True(File.Exists(eventsPath), $"expected {ApplyEvents.FileName}\n{output}");
        Assert.Contains("opcode.end", File.ReadAllText(eventsPath), StringComparison.Ordinal);
        Assert.Contains("\"outcome\":\"fail\"", File.ReadAllText(eventsPath), StringComparison.Ordinal);
    }

    [Fact]
    public void Evidence_cleanup_failure_still_writes_current_failure_and_status()
    {
        using TempDir work = NewWork("cleanup-failure");
        string evidencePath = work.Combine("evidence.json");
        Directory.CreateDirectory(evidencePath);
        File.WriteAllText(Path.Combine(evidencePath, "stale-green.json"), """{"stale":true}""");
        File.WriteAllText(work.Combine("failure.json"), """{"message":"stale failure"}""");
        File.WriteAllText(
            work.Combine("stages.json"),
            """{"schemaVersion":"winmint.servicing.stages/v1","stages":[]}""");

        (int exitCode, string output) = RunPlan(work.FullPath);

        Assert.True(exitCode == 1, $"expected exit 1, got {exitCode}\n{output}");
        Assert.True(Directory.Exists(evidencePath), "fixture forces evidence cleanup failure");
        string failure = File.ReadAllText(work.Combine("failure.json"));
        Assert.Contains("evidence cleanup failed", failure, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("stale failure", failure, StringComparison.Ordinal);
        Assert.Contains(
            "stage=failed:plan",
            File.ReadAllText(work.Combine("apply-status.txt")),
            StringComparison.Ordinal);
    }

    /// <summary>
    /// The evidence tail throws too. A half-written logs/digests.json (a kernel that died mid-write)
    /// fails ConvertFrom-Json after the stage loop has already completed.
    /// </summary>
    [Fact]
    public void Throw_after_the_last_stage_still_fails_closed()
    {
        using TempDir work = NewWork("tail");
        Directory.CreateDirectory(work.Combine("logs"));
        File.WriteAllText(
            work.Combine("stages.json"),
            """{"schemaVersion":"winmint.servicing.stages/v1","stages":[]}""");
        File.WriteAllText(work.Combine("logs", "digests.json"), "{ this is not json");

        (int exitCode, string output) = RunPlan(work.FullPath);

        Assert.True(exitCode == 1, $"expected exit 1, got {exitCode}\n{output}");
        Assert.True(File.Exists(work.Combine("failure.json")), $"expected failure.json\n{output}");
        Assert.False(File.Exists(work.Combine("evidence.json")), "no evidence on a failed plan");

        string status = File.ReadAllText(work.Combine("apply-status.txt"));
        Assert.DoesNotContain("stage=done", status, StringComparison.Ordinal);
        Assert.Contains("stage=failed:digests", status, StringComparison.Ordinal);
    }

    [Fact]
    public void Malformed_stages_remove_stale_evidence_and_report_stages_failure()
    {
        using TempDir work = NewWork("malformed");
        File.WriteAllText(work.Combine("stages.json"), "{");
        File.WriteAllText(work.Combine("evidence.json"), """{"stale":true}""");

        (int exitCode, string output) = RunPlan(work.FullPath);

        Assert.True(exitCode == 1, $"expected exit 1, got {exitCode}\n{output}");
        Assert.False(File.Exists(work.Combine("evidence.json")));
        Assert.Contains(
            """"opcode": "stages"""",
            File.ReadAllText(work.Combine("failure.json")),
            StringComparison.Ordinal);
        Assert.Contains(
            "stage=failed:stages",
            File.ReadAllText(work.Combine("apply-status.txt")),
            StringComparison.Ordinal);
    }

    [Fact]
    public void Evidence_uses_fresh_external_iso_hash_after_sidecar_merge()
    {
        using TempDir work = NewWork("success");
        using TempDir external = NewWork("external");
        string runner = PrepareFakeServicingRoot(work.FullPath);
        string outputIso = external.Combine("output.iso");
        Directory.CreateDirectory(work.Combine("logs"));
        File.WriteAllText(work.Combine("install.wim"), "install-wim");
        File.WriteAllText(work.Combine("failure.json"), """{"stale":true}""");
        File.WriteAllText(
            work.Combine("logs", "digests.json"),
            JsonSerializer.Serialize(new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["outputIso.sha256"] = new string('0', 64),
                ["policy.hideFirstRunExperience.sha256"] = new string('b', 64),
            }));
        File.WriteAllText(
            work.Combine("stages.json"),
            JsonSerializer.Serialize(new
            {
                schemaVersion = "winmint.servicing.stages/v1",
                stages = new object[]
                {
                    new
                    {
                        opcode = "StampOfflineShell",
                        parameters = new Dictionary<string, string>
                        {
                            ["shellTarget"] = @"C:\Windows\WinMint\Supervisor.exe",
                        },
                    },
                    new
                    {
                        opcode = "ExportWim",
                        parameters = new Dictionary<string, string> { ["lane"] = "Test" },
                    },
                    new
                    {
                        opcode = "BuildIso",
                        parameters = new Dictionary<string, string>
                        {
                            ["outputIso"] = outputIso,
                            ["failurePath"] = work.Combine("failure.json"),
                        },
                    },
                },
            }));

        (int exitCode, string output) = RunPlan(work.FullPath, runner);

        Assert.True(exitCode == 0, $"expected exit 0, got {exitCode}\n{output}");
        string digestPath = work.Combine("logs", "digests.json");
        Assert.True(File.Exists(digestPath), $"expected digests under workdir\n{output}");
        Assert.False(File.Exists(work.Combine("evidence.json")), "C# owns evidence.json");
        Assert.True(File.Exists(outputIso), $"expected external ISO\n{output}");
        Assert.True(
            File.Exists(work.Combine("failure-observed.txt")),
            "fake BuildIso must observe prior failure before producing the ISO");
        Assert.False(File.Exists(work.Combine("failure.json")), "success clears stale failure last");

        using JsonDocument digestsDoc = JsonDocument.Parse(File.ReadAllBytes(digestPath));
        JsonElement digests = digestsDoc.RootElement;
        string expectedIsoHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(outputIso)))
            .ToLowerInvariant();
        string expectedWimHash = Convert.ToHexString(
            SHA256.HashData(File.ReadAllBytes(work.Combine("install.wim"))))
            .ToLowerInvariant();
        Assert.Equal(expectedIsoHash, digests.GetProperty("outputIso.sha256").GetString());
        Assert.Equal(expectedWimHash, digests.GetProperty("installWim.sha256").GetString());
        Assert.Equal(
            new string('b', 64),
            digests.GetProperty("policy.hideFirstRunExperience.sha256").GetString());
    }

    private static TempDir NewWork(string tag)
    {
        TempDir work = new($"winmint-plan-{tag}");
        new ServicingWorkspace(work.FullPath).WriteManifest();
        return work;
    }

    private static string PrepareFakeServicingRoot(string work)
    {
        string servicing = Path.Combine(work, "fake-servicing");
        Directory.CreateDirectory(servicing);
        string runner = Path.Combine(servicing, "Invoke-ServicingPlan.ps1");
        File.Copy(
            Path.Combine(TestRepo.Root, "servicing", "Invoke-ServicingPlan.ps1"),
            runner);
        File.Copy(
            Path.Combine(TestRepo.Root, "servicing", "Resolve-WinMintMount.ps1"),
            Path.Combine(servicing, "Resolve-WinMintMount.ps1"));
        ImageServicingTestFakes.StubFakeMountQuery(servicing);
        File.Copy(
            Path.Combine(TestRepo.Root, "servicing", "Enable-WinMintStayAwake.ps1"),
            Path.Combine(servicing, "Enable-WinMintStayAwake.ps1"));
        File.Copy(
            Path.Combine(TestRepo.Root, "servicing", "Invoke-WinMintDism.ps1"),
            Path.Combine(servicing, "Invoke-WinMintDism.ps1"));
        File.Copy(
            Path.Combine(TestRepo.Root, "servicing", "Get-WinMintServicingWorkspace.ps1"),
            Path.Combine(servicing, "Get-WinMintServicingWorkspace.ps1"));
        File.Copy(
            Path.Combine(TestRepo.Root, "servicing", "Write-WinMintApplyEvent.ps1"),
            Path.Combine(servicing, "Write-WinMintApplyEvent.ps1"));
        File.Copy(
            Path.Combine(TestRepo.Root, "servicing", "Write-ServicingProgress.ps1"),
            Path.Combine(servicing, "Write-ServicingProgress.ps1"));
        const string noOp = """
            param(
                [string] $ShellTarget,
                [string] $MountDir,
                [string] $Lane,
                [string] $MediaDir,
                [string] $WimOut,
                [string] $WorkDirectory,
                [string] $Compression,
                [string] $Cleanup
            )
            exit 0
            """;
        File.WriteAllText(Path.Combine(servicing, "Stamp-OfflineShell.ps1"), noOp);
        File.WriteAllText(Path.Combine(servicing, "Export-Wim.ps1"), noOp);
        File.WriteAllText(
            Path.Combine(servicing, "Build-Iso.ps1"),
            """
            param(
                [Parameter(Mandatory)] [string] $OutputIso,
                [string] $FailurePath,
                [string] $MediaDir
            )
            if (-not (Test-Path -LiteralPath $FailurePath -PathType Leaf)) {
                throw "prior failure missing before BuildIso: $FailurePath"
            }
            Set-Content -LiteralPath (Join-Path (Split-Path -Parent $FailurePath) 'failure-observed.txt') -Value 'observed'
            Set-Content -LiteralPath $OutputIso -Value 'fresh-iso' -Encoding utf8
            exit 0
            """);
        return runner;
    }

    private static (int ExitCode, string Output) RunPlan(string work, string? runner = null)
    {
        // Repo plan hits real DISM before the opcode. The fake root copies that plan and
        // stubs the mount query so an unelevated gate still sees the failure under test.
        runner ??= PrepareFakeServicingRoot(work);
        ProcessStartInfo psi = new()
        {
            FileName = "pwsh",
            ArgumentList =
            {
                "-NoProfile",
                "-File",
                runner,
                "-WorkDirectory",
                work,
            },
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };

        // These runs fail on purpose, so the plan's Clear-LeftoverMount fires. Point ProgramData at
        // scratch: an elevated `just check` must not discard a real Apply's live DISM mount.
        psi.Environment["ProgramData"] = Path.Combine(work, "programdata");

        using Process p = Process.Start(psi) ?? throw new InvalidOperationException("pwsh failed to start");
        string stdout = p.StandardOutput.ReadToEnd();
        string stderr = p.StandardError.ReadToEnd();
        Assert.True(p.WaitForExit(60_000), "Invoke-ServicingPlan timed out");
        return (p.ExitCode, $"stdout={stdout}\nstderr={stderr}");
    }
}
