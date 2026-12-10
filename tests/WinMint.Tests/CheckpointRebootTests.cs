using WinMint.Contracts;
using WinMint.Provisioning;

using static WinMint.Tests.ProvisioningSessionTestFakes;

namespace WinMint.Tests;

public sealed class CheckpointRebootTests
{
    [Fact]
    public async Task Shell_needsReboot_writes_checkpoint_and_keeps_Shell()
    {
        RecordingWinlogon winlogon = new() { Shell = SupervisorPath };
        RecordingCheckpoints checkpoints = new();
        RecordingSplashPresenter splash = new();
        RecordingEvidenceSink evidence = new();

        SessionResult result = await ProvisioningSession.RunShellAsync(
            BundleFastSettle(
            [
                new ProvisionJob("smoke.stub.reboot", ProvisionJobKind.Stub, NeedsReboot: true),
                new ProvisionJob("smoke.stub.complete", ProvisionJobKind.Stub),
            ]),
            Env(winlogon, checkpoints, splash, evidence),
            TestContext.Current.CancellationToken);

        Assert.Equal(SessionOutcome.Reboot, result.Outcome);
        Assert.Equal("jobs.reboot", result.FinalStatus.Code);
        Assert.Equal(SupervisorPath, winlogon.Shell);
        Assert.Empty(winlogon.ShellWrites);
        Assert.NotNull(checkpoints.LastWritten);
        Assert.Equal("jobs:1", checkpoints.LastWritten.Phase);
        Assert.Equal("Reboot", evidence.Documents[0].Outcome);
        Assert.Contains("jobs.reboot", evidence.Documents[0].Phases);
        Assert.Equal(1, winlogon.ReArmCalls);
        Assert.Equal(5, winlogon.AutoLogonCount);
        Assert.True(winlogon.AutoAdminLogon);
        Assert.DoesNotContain(splash.Events, e => e == "Status:appearance.applied");
        Assert.DoesNotContain(splash.Events, e => e == "Status:jobs.ok");
    }

    [Fact]
    public async Task Shell_complete_does_not_rearm_autologon()
    {
        RecordingWinlogon winlogon = new() { Shell = SupervisorPath };
        RecordingCheckpoints checkpoints = new();
        RecordingSplashPresenter splash = new();
        RecordingEvidenceSink evidence = new();

        SessionResult result = await ProvisioningSession.RunShellAsync(
            BundleFastSettle([new ProvisionJob("smoke.stub.complete", ProvisionJobKind.Stub)]),
            Env(winlogon, checkpoints, splash, evidence),
            TestContext.Current.CancellationToken);

        Assert.Equal(SessionOutcome.Complete, result.Outcome);
        Assert.Equal(0, winlogon.ReArmCalls);
    }

    [Fact]
    public async Task Shell_resume_after_reboot_continues_jobs_then_unlocks()
    {
        RecordingWinlogon winlogon = new() { Shell = SupervisorPath };
        RecordingCheckpoints checkpoints = new();
        RecordingProcessHost processes = new();
        RecordingSplashPresenter splash = new();
        RecordingEvidenceSink evidence = new();

        ShellEnvironment env = Env(winlogon, checkpoints, splash, evidence, processes);

        SessionResult first = await ProvisioningSession.RunShellAsync(
            BundleFastSettle(
            [
                new ProvisionJob("smoke.stub.reboot", ProvisionJobKind.Stub, NeedsReboot: true),
                new ProvisionJob("smoke.stub.complete", ProvisionJobKind.Stub),
            ]),
            env,
            TestContext.Current.CancellationToken);

        Assert.Equal(SessionOutcome.Reboot, first.Outcome);
        Assert.Equal("jobs:1", checkpoints.LastWritten!.Phase);
        Assert.Equal(SupervisorPath, winlogon.Shell);
        Assert.Single(processes.Starts);

        SessionResult second = await ProvisioningSession.RunShellAsync(
            BundleFastSettle(
            [
                new ProvisionJob("smoke.stub.reboot", ProvisionJobKind.Stub, NeedsReboot: true),
                new ProvisionJob("smoke.stub.complete", ProvisionJobKind.Stub),
            ]),
            env,
            TestContext.Current.CancellationToken);

        Assert.Equal(SessionOutcome.Complete, second.Outcome);
        Assert.Equal(ProvisioningSession.ExplorerShell, winlogon.Shell);
        Assert.Null(checkpoints.LastWritten);
        Assert.Equal(2, processes.Starts.Count);
        Assert.Contains("Status:checkpoint.resume", splash.Events);
        Assert.Contains("Status:settle.resumeOk", splash.Events);
        int resumeAt = splash.Events.IndexOf("Status:checkpoint.resume");
        int resumeOkAt = splash.Events.IndexOf("Status:settle.resumeOk");
        int settleBeginAt = splash.Events.FindLastIndex(e => e == "Status:settle.begin");
        Assert.True(settleBeginAt >= 0 && settleBeginAt < resumeAt, "full settle runs before reboot only");
        Assert.True(resumeOkAt > resumeAt, "hard-field re-verify runs after checkpoint.resume before jobs");
        Assert.DoesNotContain("Status:settle.resumeSkip", splash.Events);
        Assert.Contains("checkpoint.resume", evidence.Documents[^1].Phases);
        Assert.Contains("settle.resumeOk", evidence.Documents[^1].Phases);
        Assert.Equal("Complete", evidence.Documents[^1].Outcome);
        Assert.Equal(1, winlogon.ReArmCalls);
    }

    [Fact]
    public async Task Shell_new_boot_resumes_after_forward_wall_clock_jump()
    {
        ManualTimeProvider time = new();
        RecordingWinlogon winlogon = new() { Shell = SupervisorPath };
        RecordingCheckpoints checkpoints = new();
        RecordingProcessHost processes = new();
        RecordingSplashPresenter splash = new();
        RecordingEvidenceSink evidence = new();
        FakeGuestMachine guest = new()
        {
            Winlogon = winlogon,
            Checkpoints = checkpoints,
            Processes = processes,
            BootId = 1,
        };

        ProvisionJob[] jobs =
        [
            new ProvisionJob("smoke.stub.reboot", ProvisionJobKind.Stub, NeedsReboot: true),
            new ProvisionJob("smoke.stub.complete", ProvisionJobKind.Stub),
        ];
        ShellEnvironment env = Env(guest, evidence, time, splash);

        SessionResult first = await ProvisioningSession.RunShellAsync(
            BundleFastSettle(jobs),
            env,
            TestContext.Current.CancellationToken);
        Assert.Equal(SessionOutcome.Reboot, first.Outcome);

        guest.BootId = 2;
        time.JumpWallClock(TimeSpan.FromHours(3));

        SessionResult second = await ProvisioningSession.RunShellAsync(
            BundleFastSettle(jobs),
            env,
            TestContext.Current.CancellationToken);

        Assert.Equal(SessionOutcome.Complete, second.Outcome);
        Assert.NotEqual("shell.stale", second.FinalStatus.Code);
        Assert.Contains("checkpoint.resume", evidence.Documents[^1].Phases);
        Assert.Equal(ProvisioningSession.ExplorerShell, winlogon.Shell);
        Assert.Null(checkpoints.LastWritten);
    }

    [Fact]
    public async Task Shell_resume_hard_mismatch_fails_before_remaining_jobs()
    {
        RecordingWinlogon winlogon = new() { Shell = SupervisorPath };
        RecordingCheckpoints checkpoints = new();
        RecordingProcessHost processes = new();
        RecordingSplashPresenter splash = new();
        RecordingEvidenceSink evidence = new();
        ResumeDriftRegion region = new(
            new RegionState("en-GB", 242, "GMT Standard Time", true),
            new RegionState("en-GB", 68, "GMT Standard Time", true));

        ShellEnvironment env = Env(
            new FakeGuestMachine
            {
                Winlogon = winlogon,
                Checkpoints = checkpoints,
                Processes = processes,
                Region = region,
            },
            evidence,
            splash: splash);

        ProvisionJob[] jobs =
        [
            new ProvisionJob("smoke.stub.reboot", ProvisionJobKind.Stub, NeedsReboot: true),
            new ProvisionJob("smoke.stub.complete", ProvisionJobKind.Stub),
        ];

        SessionResult first = await ProvisioningSession.RunShellAsync(
            BundleFastSettle(jobs),
            env,
            TestContext.Current.CancellationToken);

        Assert.Equal(SessionOutcome.Reboot, first.Outcome);

        SessionResult second = await ProvisioningSession.RunShellAsync(
            BundleFastSettle(jobs),
            env,
            TestContext.Current.CancellationToken);

        Assert.Equal(SessionOutcome.Failed, second.Outcome);
        Assert.Equal("settle.hardMismatch", second.FinalStatus.Code);
        Assert.Equal(ProvisioningSession.ExplorerShell, winlogon.Shell);
        Assert.Single(processes.Starts);
        Assert.Contains("settle.resumeReverify", evidence.Documents[^1].Phases);
        Assert.Contains("settle.hardMismatch", evidence.Documents[^1].Phases);
        Assert.DoesNotContain("jobs.begin", evidence.Documents[^1].Phases);
    }

    [Fact]
    public void FileCheckpointStore_round_trips_phase_under_programdata()
    {
        string root = Path.Combine(Path.GetTempPath(), "winmint-cp-" + Guid.NewGuid().ToString("N"));
        try
        {
            FileCheckpointStore store = new(root);
            store.WriteCheckpoint(new CheckpointState("jobs:2"));
            store.WriteHeartbeat(DateTimeOffset.UnixEpoch, 7, "jobs:2", 1);

            Assert.Equal("jobs:2", store.TryReadCheckpoint()!.Phase);
            TenureState tenure = store.ReadTenure();
            Assert.True(tenure.CheckpointInProgress);
            Assert.Equal(DateTimeOffset.UnixEpoch, tenure.HeartbeatUtc);
            Assert.Equal(7, tenure.BootId);
            Assert.Equal("jobs:2", tenure.Phase);
            Assert.Equal(1, tenure.ResumeCount);
            Assert.Equal("jobs:2", File.ReadAllText(Path.Combine(root, "checkpoint.json")).Trim());
            Assert.Equal(
                DateTimeOffset.UnixEpoch.ToString("o") + "\n7\njobs:2\n1",
                File.ReadAllText(Path.Combine(root, "heartbeat")));

            store.ClearCheckpoint();
            Assert.Null(store.TryReadCheckpoint());
            Assert.False(store.ReadTenure().CheckpointInProgress);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    /// <summary>
    /// Three good reads for initial settle (poll + final + post-DeviceRegion latch);
    /// further reads model post-reboot drift.
    /// </summary>
    private sealed class ResumeDriftRegion(RegionState initialSettle, RegionState resumeSnapshot) : IRegionSnapshot
    {
        private int _reads;

        public void Apply(DmaSettleTarget target)
        {
        }

        public RegionState Read() =>
            ++_reads <= 3 ? initialSettle : resumeSnapshot;
    }
}
