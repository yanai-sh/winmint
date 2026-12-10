using System.Diagnostics;
using System.Reflection;
using System.Text.Json;

using Spectre.Console;
using Spectre.Console.Rendering;

using WinMint.Orchestrator;
using WinMint.Watch;

using WatchProgram = WinMint.Watch.Program;

namespace WinMint.Tests;

public sealed class WatchProgramTests
{
    private static readonly MethodInfo NoteApplySeqMethod =
        typeof(WatchProgram).GetMethod("NoteApplySeq", BindingFlags.NonPublic | BindingFlags.Static)
        ?? throw new MissingMethodException(typeof(WatchProgram).FullName, "NoteApplySeq");

    private static readonly MethodInfo ReadSmokeStatusMethod =
        typeof(WatchProgram).GetMethod("ReadSmokeStatus", BindingFlags.NonPublic | BindingFlags.Static)
        ?? throw new MissingMethodException(typeof(WatchProgram).FullName, "ReadSmokeStatus");

    private static readonly MethodInfo GetSmokeWatchVerdictMethod =
        typeof(WatchProgram).GetMethod("GetSmokeWatchVerdict", BindingFlags.NonPublic | BindingFlags.Static)
        ?? throw new MissingMethodException(typeof(WatchProgram).FullName, "GetSmokeWatchVerdict");

    private static readonly MethodInfo BuildFrameMethod =
        typeof(WatchProgram).GetMethod("BuildFrame", BindingFlags.NonPublic | BindingFlags.Static)
        ?? throw new MissingMethodException(typeof(WatchProgram).FullName, "BuildFrame");

    [Fact]
    public void TryParseArgs_parses_apply_defaults_and_smoke_options()
    {
        bool okApply = WatchProgram.TryParseArgs(
            ["--work", @"C:\work\a"],
            out string work,
            out string path,
            out string kind,
            out string priorRunId,
            out string markerPath);
        Assert.True(okApply);
        Assert.Equal(@"C:\work\a", work);
        Assert.Equal(string.Empty, path);
        Assert.Equal("apply", kind);
        Assert.Equal(string.Empty, priorRunId);
        Assert.Equal(string.Empty, markerPath);

        bool okSmoke = WatchProgram.TryParseArgs(
            ["--work", @"C:\work\s", "--kind", "smoke", "--prior-run-id", "run-42", "--marker-path", @"C:\tmp\watch.pid"],
            out work,
            out path,
            out kind,
            out priorRunId,
            out markerPath);
        Assert.True(okSmoke);
        Assert.Equal(@"C:\work\s", work);
        Assert.Equal("smoke", kind);
        Assert.Equal("run-42", priorRunId);
        Assert.Equal(@"C:\tmp\watch.pid", markerPath);
    }

    [Fact]
    public void TryParseArgs_accepts_check_with_path_or_work_and_rejects_invalid_combinations()
    {
        Assert.True(WatchProgram.TryParseArgs(
            ["--kind", "check", "--path", @"C:\tmp\check-status.json"],
            out string work,
            out string path,
            out string kind,
            out _,
            out _));
        Assert.Equal(string.Empty, work);
        Assert.Equal(@"C:\tmp\check-status.json", path);
        Assert.Equal("check", kind);

        Assert.True(WatchProgram.TryParseArgs(
            ["--kind", "check", "--work", @"C:\tmp\work"],
            out work,
            out path,
            out kind,
            out _,
            out _));
        Assert.Equal(@"C:\tmp\work", work);
        Assert.Equal(string.Empty, path);

        // Missing required work/path
        Assert.False(WatchProgram.TryParseArgs(["--kind", "check"], out _, out _, out _, out _, out _));
        Assert.False(WatchProgram.TryParseArgs(["--kind", "apply"], out _, out _, out _, out _, out _));
        Assert.False(WatchProgram.TryParseArgs(["--kind", "smoke"], out _, out _, out _, out _, out _));
        Assert.False(WatchProgram.TryParseArgs(["--work", @"C:\w", "--kind", "bogus"], out _, out _, out _, out _, out _));

        // Trailing flag without value must not throw
        Assert.False(WatchProgram.TryParseArgs(["--work"], out _, out _, out _, out _, out _));
        Assert.True(WatchProgram.TryParseArgs(["--work", @"C:\w", "--marker-path"], out _, out _, out _, out _, out string marker));
        Assert.Equal(string.Empty, marker);
    }

    [Fact]
    public void NoteApplySeq_tracks_advancement_staleness_and_reset()
    {
        long? lastSeq = null;
        int unchanged = 0;

        Assert.Equal("alive -", InvokeNoteApplySeq(null, ref lastSeq, ref unchanged));
        Assert.Null(lastSeq);
        Assert.Equal(0, unchanged);

        Assert.Equal("alive", InvokeNoteApplySeq(10, ref lastSeq, ref unchanged));
        Assert.Equal(10, lastSeq);
        Assert.Equal(0, unchanged);

        for (int i = 1; i <= WatchProgram.StaleAfterUnchangedReads; i++)
        {
            Assert.Equal("alive", InvokeNoteApplySeq(10, ref lastSeq, ref unchanged));
            Assert.Equal(i, unchanged);
        }

        Assert.Equal("status stale", InvokeNoteApplySeq(10, ref lastSeq, ref unchanged));
        Assert.Equal(WatchProgram.StaleAfterUnchangedReads + 1, unchanged);

        // New seq resets unchanged count back to alive
        Assert.Equal("alive", InvokeNoteApplySeq(11, ref lastSeq, ref unchanged));
        Assert.Equal(11, lastSeq);
        Assert.Equal(0, unchanged);
    }

    [Fact]
    public void ReadSmokeStatus_and_ReadCheckStatus_handle_missing_malformed_and_valid_json()
    {
        using TempDir dir = new("winmint-watch-status");
        string missingSmoke = dir.Combine("missing-smoke.json");
        string missingCheck = dir.Combine("missing-check.json");

        Assert.Null(InvokeReadSmokeStatus(missingSmoke));
        Assert.Null(WatchProgram.ReadCheckStatus(missingCheck));

        string badJson = dir.Combine("bad.json");
        File.WriteAllText(badJson, "{ not valid json");
        Assert.Null(InvokeReadSmokeStatus(badJson));
        Assert.Null(WatchProgram.ReadCheckStatus(badJson));

        string smokePath = dir.Combine("smoke-status.json");
        File.WriteAllText(smokePath, """
            {
              "runId": "run-123",
              "phase": "guest-up",
              "updatedAt": "2026-10-08T10:00:00Z",
              "vmState": "Running",
              "vhdFileSizeMB": 4096,
              "stallMinutesLeft": 25,
              "wallMinutesLeft": 140,
              "lastHostLine": "waiting for evidence"
            }
            """);
        SmokeStatusSnap? smoke = InvokeReadSmokeStatus(smokePath);
        Assert.NotNull(smoke);
        Assert.Equal("run-123", smoke.RunId);
        Assert.Equal("guest-up", smoke.Phase);
        Assert.Equal("Running", smoke.VmState);
        Assert.Equal(4096, smoke.VhdFileSizeMB);
        Assert.Equal(25, smoke.StallMinutesLeft);
        Assert.Equal(140, smoke.WallMinutesLeft);
        Assert.Equal("waiting for evidence", smoke.LastHostLine);

        string checkPath = dir.Combine("check-status.json");
        File.WriteAllText(checkPath, """
            {
              "schemaVersion": "winmint.check.status/v1",
              "updatedAt": "2026-10-08T10:05:00Z",
              "runId": "chk-1",
              "phase": "running",
              "leaf": "dotnet test",
              "lastHostLine": "running 685 tests",
              "index": 3,
              "count": 7
            }
            """);
        CheckStatusSnap? check = WatchProgram.ReadCheckStatus(checkPath);
        Assert.NotNull(check);
        Assert.Equal("chk-1", check.RunId);
        Assert.Equal("running", check.Phase);
        Assert.Equal("dotnet test", check.Leaf);
        Assert.Equal("running 685 tests", check.LastHostLine);
        Assert.Equal(3, check.Index);
        Assert.Equal(7, check.Count);
    }

    [Fact]
    public void BuildFrame_renders_apply_smoke_alarm_and_failure_footers()
    {
        using TempDir dir = new("winmint-watch-frame");
        ServicingWorkspace workspace = new(dir.FullPath);

        ApplyEvent okEvent = new(
            Ts: "2026-10-08T10:01:00Z",
            Kind: "opcode.end",
            Opcode: "MountImage",
            Outcome: "ok",
            Summary: "MountImage ok (4.1s)");

        Rows applyFrame = InvokeBuildFrame(
            title: "WinMint apply watch",
            applyStage: "MountImage",
            alive: "alive",
            proofPct: 42.5,
            isSmoke: false,
            verdict: string.Empty,
            phase: string.Empty,
            stallLeft: 0,
            wallLeft: 0,
            smokeStatusAgeSeconds: 0,
            lastHostLine: string.Empty,
            displayEvents: [okEvent],
            summaryWidth: 50,
            workspace: workspace,
            events: [okEvent]);
        string renderedApply = RenderToText(applyFrame);
        Assert.Contains("WinMint apply watch", renderedApply, StringComparison.Ordinal);
        Assert.Contains("MountImage", renderedApply, StringComparison.Ordinal);
        Assert.Contains("42.5%", renderedApply, StringComparison.Ordinal);
        Assert.Contains("Ctrl+C to quit", renderedApply, StringComparison.Ordinal);

        // Smoke alarm verdict renders clipped lastHostLine and failed opcode hint
        ApplyEvent failEvent = new(
            Ts: "2026-10-08T10:02:00Z",
            Kind: "opcode.end",
            Opcode: "RemoveAppx",
            Outcome: "fail",
            Summary: "RemoveAppx fail",
            Error: new ApplyEventError("dism failed", "see dism.log"));

        Rows smokeAlarm = InvokeBuildFrame(
            title: "WinMint host watch",
            applyStage: "RemoveAppx",
            alive: "status stale",
            proofPct: null,
            isSmoke: true,
            verdict: "harness-stale",
            phase: "guest-up",
            stallLeft: 12,
            wallLeft: 90,
            smokeStatusAgeSeconds: 185,
            lastHostLine: "guest waiting on heartbeat",
            displayEvents: [failEvent],
            summaryWidth: 50,
            workspace: workspace,
            events: [failEvent]);
        string renderedAlarm = RenderToText(smokeAlarm);
        Assert.Contains("harness-stale", renderedAlarm, StringComparison.Ordinal);
        Assert.Contains("guest waiting on heartbeat", renderedAlarm, StringComparison.Ordinal);
        Assert.Contains("see dism.log", renderedAlarm, StringComparison.Ordinal);

        // Failed stage without failed event checks workspace.Failure existence
        Rows failedNoFile = InvokeBuildFrame(
            title: "WinMint apply watch",
            applyStage: "failed",
            alive: "alive",
            proofPct: null,
            isSmoke: false,
            verdict: string.Empty,
            phase: string.Empty,
            stallLeft: 0,
            wallLeft: 0,
            smokeStatusAgeSeconds: 0,
            lastHostLine: string.Empty,
            displayEvents: [],
            summaryWidth: 50,
            workspace: workspace,
            events: []);
        Assert.Contains("Apply failed", RenderToText(failedNoFile), StringComparison.Ordinal);

        File.WriteAllText(workspace.Failure, """{"code":"apply.failed"}""");
        Rows failedWithFile = InvokeBuildFrame(
            title: "WinMint apply watch",
            applyStage: "failed",
            alive: "alive",
            proofPct: null,
            isSmoke: false,
            verdict: string.Empty,
            phase: string.Empty,
            stallLeft: 0,
            wallLeft: 0,
            smokeStatusAgeSeconds: 0,
            lastHostLine: string.Empty,
            displayEvents: [],
            summaryWidth: 50,
            workspace: workspace,
            events: []);
        Assert.Contains("failure.json", RenderToText(failedWithFile), StringComparison.Ordinal);
    }

    [Fact]
    public void CheckWatch_resolves_path_and_renders_check_frame()
    {
        using TempDir dir = new("winmint-watch-check");
        string explicitPath = dir.Combine("custom.json");
        Assert.Equal(Path.GetFullPath(explicitPath), WatchProgram.ResolveCheckStatusPath(dir.FullPath, explicitPath));
        Assert.Equal(
            Path.Combine(Path.GetFullPath(dir.FullPath), "check-status.json"),
            WatchProgram.ResolveCheckStatusPath(dir.FullPath, string.Empty));

        Assert.Equal("done", CheckWatchDisplay.GetVerdict("passed"));
        Assert.Equal("done", CheckWatchDisplay.GetVerdict("FAILED"));
        Assert.Equal("continue", CheckWatchDisplay.GetVerdict("running"));
        Assert.Equal("continue", CheckWatchDisplay.GetVerdict(null));

        Assert.Equal("green", CheckWatchDisplay.VerdictSpectreColor("done"));
        Assert.Equal("green", CheckWatchDisplay.VerdictSpectreColor("green"));
        Assert.Equal("red", CheckWatchDisplay.VerdictSpectreColor("failed"));
        Assert.Equal("red", CheckWatchDisplay.VerdictSpectreColor("fail"));
        Assert.Equal("cyan", CheckWatchDisplay.VerdictSpectreColor("continue"));
        Assert.Equal("white", CheckWatchDisplay.VerdictSpectreColor("other"));

        Assert.Equal("green", CheckWatchDisplay.PhaseSpectreColor("passed"));
        Assert.Equal("red", CheckWatchDisplay.PhaseSpectreColor("failed"));
        Assert.Equal("white", CheckWatchDisplay.PhaseSpectreColor("running"));
        Assert.Equal("white", CheckWatchDisplay.PhaseSpectreColor(null));

        Rows frame = CheckWatchDisplay.BuildCheckFrame(
            title: "WinMint check watch",
            verdict: "continue",
            phase: "running",
            leaf: "dotnet test",
            lastHostLine: "all green so far",
            index: 2,
            count: 5,
            consoleWidth: 100);
        string text = RenderToText(frame);
        Assert.Contains("WinMint check watch", text, StringComparison.Ordinal);
        Assert.Contains("continue", text, StringComparison.Ordinal);
        Assert.Contains("(2/5)", text, StringComparison.Ordinal);
        Assert.Contains("dotnet test", text, StringComparison.Ordinal);
        Assert.Contains("all green so far", text, StringComparison.Ordinal);

        Rows minimal = CheckWatchDisplay.BuildCheckFrame(
            title: "WinMint check watch",
            verdict: string.Empty,
            phase: null,
            leaf: null,
            lastHostLine: null,
            index: 0,
            count: 0,
            consoleWidth: 80);
        string minimalText = RenderToText(minimal);
        Assert.Contains("continue", minimalText, StringComparison.Ordinal);
        Assert.DoesNotContain("(0/0)", minimalText, StringComparison.Ordinal);
        Assert.DoesNotContain("leaf", minimalText, StringComparison.Ordinal);
    }

    [Fact]
    public void GetSmokeWatchVerdict_matches_SmokeWatchStatus_ps1_across_all_branches()
    {
        SmokeVerdictCase[] cases =
        [
            new("green", "Off", 2048, 0, 0, "run-1", "run-1", "awaiting-run"),
            new("green", "Off", 2048, 0, 0, "run-2", "run-1", "done"),
            new("failed", "Off", 2048, 0, 0, "run-2", "", "done"),
            new("assert", "Running", 2048, 500, 500, "run-2", "", "done"),
            new("apply", "Running", 100, 999, 999, "run-2", "", "continue"),
            new("guest-up", "Running", 1023, 50, 480, "run-2", "", "empty-vhd"),
            new("guest-up", "Running", 1023, 50, 479, "run-2", "", "continue"),
            new("guest-up", "Running", 1024, 50, 500, "run-2", "", "continue"),
            new("guest-up", "Off", 512, 50, 500, "run-2", "", "continue"),
            new("guest-up", "Running", 2048, 121, 0, "run-2", "", "harness-stale"),
            new("guest-up", "Running", 2048, 120, 0, "run-2", "", "continue"),
        ];

        string[] csharpResults = new string[cases.Length];
        for (int i = 0; i < cases.Length; i++)
        {
            SmokeVerdictCase c = cases[i];
            string actual = InvokeGetSmokeWatchVerdict(
                c.Phase,
                c.VmState,
                c.VhdFileSizeMb,
                c.StatusAgeSeconds,
                c.EmptyVhdRunningSeconds,
                c.StatusRunId,
                c.PriorRunId);
            Assert.Equal(c.Expected, actual);
            csharpResults[i] = actual;
        }

        // Verify 100% parity with tools/vm/SmokeWatchStatus.ps1 in one batched pwsh invocation.
        string psScript = Path.Combine(TestRepo.Root, "tools", "vm", "SmokeWatchStatus.ps1");
        Assert.True(File.Exists(psScript), psScript);

        using TempDir dir = new("winmint-watch-parity");
        string casesJsonPath = dir.Combine("cases.json");
        File.WriteAllText(casesJsonPath, JsonSerializer.Serialize(cases));

        string runnerPath = dir.Combine("parity.ps1");
        string escapedStatus = psScript.Replace("'", "''", StringComparison.Ordinal);
        string escapedCases = casesJsonPath.Replace("'", "''", StringComparison.Ordinal);
        File.WriteAllText(runnerPath, $$"""
            Set-StrictMode -Version Latest
            $ErrorActionPreference = 'Stop'
            . '{{escapedStatus}}'
            $cases = Get-Content -LiteralPath '{{escapedCases}}' -Raw -Encoding utf8 | ConvertFrom-Json
            $results = @()
            foreach ($c in $cases) {
                $params = @{
                    Phase                  = $c.Phase
                    VmState                = $c.VmState
                    VhdFileSizeMB          = [int]$c.VhdFileSizeMb
                    StatusAgeSeconds       = [int]$c.StatusAgeSeconds
                    EmptyVhdRunningSeconds = [int]$c.EmptyVhdRunningSeconds
                    StatusRunId            = $c.StatusRunId
                }
                if (-not [string]::IsNullOrEmpty($c.PriorRunId)) {
                    $params['PriorRunId'] = $c.PriorRunId
                }
                $results += (Get-SmokeWatchVerdict @params)
            }
            $results | ConvertTo-Json -Compress
            """);

        using Process process = new()
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = "pwsh",
                ArgumentList = { "-NoProfile", "-NonInteractive", "-File", runnerPath },
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            },
        };
        _ = process.Start();
        string stdout = process.StandardOutput.ReadToEnd();
        string stderr = process.StandardError.ReadToEnd();
        Assert.True(process.WaitForExit(30_000), "pwsh timed out");
        Assert.True(process.ExitCode == 0, $"pwsh failed ({process.ExitCode}): {stderr}\n{stdout}");

        using JsonDocument doc = JsonDocument.Parse(stdout.Trim());
        string[] psResults = [.. doc.RootElement.EnumerateArray().Select(static e => e.GetString()!)];
        Assert.Equal(csharpResults, psResults);
    }

    private static string InvokeNoteApplySeq(long? seq, ref long? lastSeq, ref int unchangedReads)
    {
        object?[] args = [seq, lastSeq, unchangedReads];
        string result = (string)NoteApplySeqMethod.Invoke(null, args)!;
        lastSeq = (long?)args[1];
        unchangedReads = (int)args[2]!;
        return result;
    }

    private static SmokeStatusSnap? InvokeReadSmokeStatus(string path) =>
        (SmokeStatusSnap?)ReadSmokeStatusMethod.Invoke(null, [path]);

    private static string InvokeGetSmokeWatchVerdict(
        string phase,
        string vmState,
        int vhdFileSizeMb,
        int statusAgeSeconds,
        int emptyVhdRunningSeconds,
        string statusRunId,
        string priorRunId) =>
        (string)GetSmokeWatchVerdictMethod.Invoke(
            null,
            [phase, vmState, vhdFileSizeMb, statusAgeSeconds, emptyVhdRunningSeconds, statusRunId, priorRunId])!;

    private static Rows InvokeBuildFrame(
        string title,
        string applyStage,
        string alive,
        double? proofPct,
        bool isSmoke,
        string verdict,
        string phase,
        int stallLeft,
        int wallLeft,
        int smokeStatusAgeSeconds,
        string lastHostLine,
        IReadOnlyList<ApplyEvent> displayEvents,
        int summaryWidth,
        ServicingWorkspace workspace,
        IReadOnlyList<ApplyEvent> events) =>
        (Rows)BuildFrameMethod.Invoke(
            null,
            [
                title,
                applyStage,
                alive,
                proofPct,
                isSmoke,
                verdict,
                phase,
                stallLeft,
                wallLeft,
                smokeStatusAgeSeconds,
                lastHostLine,
                displayEvents,
                summaryWidth,
                workspace,
                events,
            ])!;

    private static string RenderToText(IRenderable renderable)
    {
        using StringWriter writer = new();
        IAnsiConsole console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = AnsiSupport.No,
            ColorSystem = ColorSystemSupport.NoColors,
            Interactive = InteractionSupport.No,
            Out = new AnsiConsoleOutput(writer),
        });
        console.Profile.Width = 120;
        console.Write(renderable);
        return writer.ToString();
    }

    private sealed record SmokeVerdictCase(
        string Phase,
        string VmState,
        int VhdFileSizeMb,
        int StatusAgeSeconds,
        int EmptyVhdRunningSeconds,
        string StatusRunId,
        string PriorRunId,
        string Expected);
}
