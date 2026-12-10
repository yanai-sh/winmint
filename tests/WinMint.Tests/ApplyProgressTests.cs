using WinMint.Orchestrator;
using WinMint.Wizard.ViewModels;

namespace WinMint.Tests;

public sealed class ApplyProgressTests
{
    [Fact]
    public void TryReadProgress_missing_file_returns_null()
    {
        using TempDir root = new("winmint-no-status");
        Assert.Null(new ServicingWorkspace(root.FullPath).TryReadProgress(TestContext.Current.CancellationToken));
    }

    [Fact]
    public void TryReadProgress_parses_stage_and_log()
    {
        using TempDir root = new("winmint-status");
        ServicingWorkspace workspace = new(root.FullPath);
        File.WriteAllText(
            workspace.ApplyStatus,
            """
            seq=1
            stage=MountInstallWim
            log=C:\ProgramData\WinMint\work\apply-events.jsonl
            """);

        ApplyProgress? snap = workspace.TryReadProgress(TestContext.Current.CancellationToken);
        Assert.NotNull(snap);
        Assert.Equal(1, snap.Value.Seq);
        Assert.Equal("MountInstallWim", snap.Value.Stage);
        Assert.Equal(@"C:\ProgramData\WinMint\work\apply-events.jsonl", snap.Value.LogPath);
        ApplyBuildPresentation? presentation = ApplyBuildPresentationFormat.FromApplyProgress(
            snap,
            readEventsTail: (_, _) => []);
        Assert.NotNull(presentation);
        Assert.Equal("Building: MountInstallWim", presentation.Value.StageLine);
    }

    [Fact]
    public void TryReadProgress_latest_write_wins()
    {
        using TempDir root = new("winmint-status");
        ServicingWorkspace workspace = new(root.FullPath);
        File.WriteAllText(workspace.ApplyStatus, "seq=1\nstage=idle\nlog=\n");
        ApplyProgress first = workspace.TryReadProgress(TestContext.Current.CancellationToken)!.Value;
        Assert.Equal("idle", first.Stage);
        Assert.Equal(1, first.Seq);

        File.WriteAllText(workspace.ApplyStatus, "seq=2\nstage=ExportWim\nlog=D:\\work\\apply-events.jsonl\n");
        ApplyProgress snap = workspace.TryReadProgress(TestContext.Current.CancellationToken)!.Value;
        Assert.Equal(2, snap.Seq);
        Assert.Equal("ExportWim", snap.Stage);
        Assert.Equal(@"D:\work\apply-events.jsonl", snap.LogPath);
    }

    [Fact]
    public void TryReadProgress_handles_missing_or_invalid_seq()
    {
        using TempDir root = new("winmint-status-seq");
        ServicingWorkspace workspace = new(root.FullPath);
        File.WriteAllText(workspace.ApplyStatus, "stage=BuildIso\nlog=\n");
        ApplyProgress? withoutSeq = workspace.TryReadProgress(TestContext.Current.CancellationToken);
        Assert.NotNull(withoutSeq);
        Assert.Equal("BuildIso", withoutSeq.Value.Stage);
        Assert.Null(withoutSeq.Value.Seq);

        File.WriteAllText(workspace.ApplyStatus, "seq=not-a-number\nstage=BuildIso\nlog=\n");
        ApplyProgress? badSeq = workspace.TryReadProgress(TestContext.Current.CancellationToken);
        Assert.NotNull(badSeq);
        Assert.Equal("BuildIso", badSeq.Value.Stage);
        Assert.Null(badSeq.Value.Seq);
    }

    [Fact]
    public void TryReadFailure_parses_failure_json_and_handles_missing_or_malformed()
    {
        Assert.Null(ServicingWorkspace.TryReadFailure(""));
        Assert.Null(ServicingWorkspace.TryReadFailure("   "));

        using TempDir root = new("winmint-failure-read");
        ServicingWorkspace workspace = new(root.FullPath);
        Assert.Null(workspace.TryReadFailure());

        File.WriteAllText(
            workspace.Failure,
            """{"schemaVersion":"winmint.image.evidence/v1","opcode":"  ExportWim  ","message":"  disk full  "}""");
        ServicingFailure? parsed = ServicingWorkspace.TryReadFailure(root.FullPath);
        Assert.NotNull(parsed);
        Assert.Equal("ExportWim", parsed.Value.Opcode);
        Assert.Equal("disk full", parsed.Value.Message);

        File.WriteAllText(workspace.Failure, """{"opcode":"  ","message":"  "}""");
        Assert.Null(workspace.TryReadFailure());

        File.WriteAllText(workspace.Failure, "{ not valid json");
        Assert.Null(workspace.TryReadFailure());
    }

    [Fact]
    public void FromApplyProgress_idle_done_and_empty_stay_null()
    {
        Assert.Null(ApplyBuildPresentationFormat.FromApplyProgress(
            new ApplyProgress("idle", ""),
            readEventsTail: (_, _) => []));
        Assert.Null(ApplyBuildPresentationFormat.FromApplyProgress(
            new ApplyProgress("done", null),
            readEventsTail: (_, _) => []));
        Assert.Null(ApplyBuildPresentationFormat.FromApplyProgress(
            new ApplyProgress("", null),
            readEventsTail: (_, _) => []));
        ApplyBuildPresentation? failed = ApplyBuildPresentationFormat.FromApplyProgress(
            new ApplyProgress("failed:ExportWim", "x.log"),
            readEventsTail: (_, _) => []);
        Assert.NotNull(failed);
        Assert.Equal("Failed: ExportWim", failed.Value.StageLine);
    }

    [Fact]
    public void ApplyStatus_is_workdir_apply_status()
    {
        Assert.Equal(
            Path.Combine(@"C:\ProgramData\WinMint\work", "apply-status.txt"),
            new ServicingWorkspace(@"C:\ProgramData\WinMint\work").ApplyStatus);
    }

    [Fact]
    public void FromApplyProgress_includes_stage_and_event_rows()
    {
        using TempDir root = new("winmint-events");
        string jsonl = root.Combine("events.jsonl");
        IEnumerable<string> lines = Enumerable.Range(1, 25).Select(i =>
            $$"""{"ts":"2026-08-06T12:00:00Z","kind":"opcode.end","opcode":"Stage{{i}}","outcome":"ok","summary":"done {{i}}"}""");
        File.WriteAllText(jsonl, string.Join('\n', lines));
        string? text = ApplyBuildPresentationFormat.FromApplyProgress(
            new ApplyProgress("MountInstallWim", jsonl),
            readEventsTail: null,
            maxEvents: 20)?.ToString();
        Assert.NotNull(text);
        Assert.Contains("MountInstallWim", text, StringComparison.Ordinal);
        Assert.Contains("done 25", text, StringComparison.Ordinal);
        Assert.DoesNotContain("done 5", text, StringComparison.Ordinal);
    }

    [Fact]
    public void FromApplyProgress_failed_stage_is_obvious()
    {
        string? text = ApplyBuildPresentationFormat.FromApplyProgress(
            new ApplyProgress("failed:ExportWim", null))?.ToString();
        Assert.NotNull(text);
        Assert.StartsWith("Failed", text, StringComparison.Ordinal);
    }

    [Fact]
    public void FromApplyProgress_renders_formatted_event_rows()
    {
        ApplyEvent[] events =
        [
            new(Ts: "2026-08-06T12:00:00Z", Kind: "opcode.end", Opcode: "CatalogBits", Outcome: "ok", Summary: "Catalog BITS start KB5129195"),
            new(Ts: "2026-08-06T12:01:00Z", Kind: "opcode.end", Opcode: "AddQualityUpdates", Outcome: "ok", Summary: "AddQualityUpdates ok 12.3s"),
        ];
        string? text = ApplyBuildPresentationFormat.FromApplyProgress(
            new ApplyProgress("AddQualityUpdates", "ignored.jsonl"),
            (_, _) => events)?.ToString();
        Assert.NotNull(text);
        Assert.Contains("CatalogBits", text, StringComparison.Ordinal);
        Assert.Contains("AddQualityUpdates", text, StringComparison.Ordinal);
        Assert.Contains("Catalog BITS start", text, StringComparison.Ordinal);
    }

    [Fact]
    public void ApplyBuildPresentation_parses_latest_proof_percent()
    {
        ApplyEvent[] events =
        [
            new(Kind: "proof", Opcode: "AddQualityUpdates", Percent: 25, Summary: "quality hash 25%"),
            new(Kind: "proof", Opcode: "AddQualityUpdates", Percent: 50, Summary: "quality hash 50%"),
        ];
        ApplyBuildPresentation? presentation = ApplyBuildPresentationFormat.FromApplyProgress(
            new ApplyProgress("AddQualityUpdates", "ignored.jsonl"),
            (_, _) => events);
        Assert.NotNull(presentation);
        Assert.Equal(50, presentation.Value.ProgressPercent);
        Assert.False(presentation.Value.IsProgressIndeterminate);
    }

    [Fact]
    public void ApplyBuildPresentation_busy_without_proof_stays_indeterminate()
    {
        ApplyBuildPresentation? presentation = ApplyBuildPresentationFormat.FromApplyProgress(
            new ApplyProgress("MountInstallWim", "ignored.jsonl"),
            (_, _) => [new(Kind: "run.start", Summary: "Apply start")]);
        Assert.NotNull(presentation);
        Assert.Null(presentation.Value.ProgressPercent);
        Assert.True(presentation.Value.IsProgressIndeterminate);
    }

    [Fact]
    public void ApplyBuildPresentation_parses_step_cue_from_opcode_end()
    {
        ApplyEvent[] events =
        [
            new(Kind: "opcode.end", Opcode: "MountInstallWim", Index: 10, Count: 14, Outcome: "ok", Summary: "mounted"),
            new(Kind: "opcode.end", Opcode: "AddQualityUpdates", Index: 11, Count: 14, Outcome: "ok", Summary: "updates"),
        ];
        ApplyBuildPresentation? presentation = ApplyBuildPresentationFormat.FromApplyProgress(
            new ApplyProgress("AddQualityUpdates", "ignored.jsonl"),
            (_, _) => events);
        Assert.NotNull(presentation);
        Assert.Equal("Step 11 of 14", presentation.Value.StepCue);
        Assert.True(presentation.Value.IsProgressIndeterminate);
        Assert.Null(presentation.Value.ProgressPercent);
    }

    [Fact]
    public void ApplyBuildPresentation_alive_line_is_working()
    {
        ApplyBuildPresentation? presentation = ApplyBuildPresentationFormat.FromApplyProgress(
            new ApplyProgress("MountInstallWim", "ignored.jsonl"),
            (_, _) => [new(Kind: "run.start", Summary: "Apply start")]);
        Assert.NotNull(presentation);
        Assert.Equal("working…", presentation.Value.AliveLine);
    }

    [Fact]
    public void ApplyBuildPresentation_failed_reads_failure_and_transcript_hint()
    {
        using TempDir root = new("winmint-fail-ui");
        File.WriteAllText(
            root.Combine(ServicingWorkspace.FailureFileName),
            """{"schemaVersion":"1","opcode":"StampOfflinePolicies","message":"Cannot bind argument to parameter 'Line'"}""");
        File.WriteAllText(root.Combine("dism-transcript.log"), "=== stage ===\n");
        ApplyBuildPresentation? presentation = ApplyBuildPresentationFormat.FromApplyProgress(
            new ApplyProgress("failed:StampOfflinePolicies", null),
            workDirectory: root.FullPath);
        Assert.NotNull(presentation);
        Assert.Equal("Failed: StampOfflinePolicies", presentation.Value.StageLine);
        Assert.Equal("Cannot bind argument to parameter 'Line'", presentation.Value.FailureDetail);
        Assert.Contains("dism-transcript.log", presentation.Value.TranscriptHint, StringComparison.Ordinal);
    }

    [Fact]
    public void ApplyBuildPresentation_reads_events_from_work_directory_when_log_empty()
    {
        using TempDir root = new("winmint-events-wd");
        File.WriteAllText(
            ApplyEvents.PathFor(root.FullPath),
            """{"ts":"2026-08-06T12:00:00Z","kind":"opcode.end","opcode":"ExportWim","outcome":"ok","summary":"exported"}""");
        ApplyBuildPresentation? presentation = ApplyBuildPresentationFormat.FromApplyProgress(
            new ApplyProgress("ExportWim", null),
            workDirectory: root.FullPath);
        Assert.NotNull(presentation);
        Assert.Contains("ExportWim", presentation.Value.StatusTail, StringComparison.Ordinal);
    }
}
