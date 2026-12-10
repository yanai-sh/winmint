using WinMint.Contracts;
using WinMint.Orchestrator;
using WinMint.Provisioning;

using static WinMint.Tests.ProvisioningSessionTestFakes;

namespace WinMint.Tests;

public sealed class ShellTenureTests
{
    [Fact]
    public async Task Shell_Show_is_recorded_before_settle_begins()
    {
        RecordingSplashPresenter splash = new();
        RecordingEvidenceSink evidence = new();
        ProvisioningBundle bundle = MinimalBundle();

        SessionResult result = await ProvisioningSession.RunShellAsync(
            bundle,
            Env(splash, evidence),
            TestContext.Current.CancellationToken);

        Assert.Equal(SessionOutcome.Complete, result.Outcome);
        int showAt = splash.Events.IndexOf("Show");
        int settleAt = splash.Events.IndexOf("Status:settle.begin");
        Assert.True(showAt >= 0, "expected Splash.Show");
        Assert.True(settleAt >= 0, "expected settle.begin status");
        Assert.True(showAt < settleAt, "paint-before-settle order");
        Assert.Single(evidence.Documents);
        Assert.Equal(ProvisioningSession.EvidenceSchemaVersion, evidence.Documents[0].SchemaVersion);
    }

    [Fact]
    public async Task Shell_emits_write_only_evidence_projection_shape()
    {
        string dir = Path.Combine(Path.GetTempPath(), "winmint-evidence-" + Guid.NewGuid().ToString("N"));
        try
        {
            FileEvidenceSink sink = new(dir);
            RecordingSplashPresenter splash = new();

            SessionResult result = await ProvisioningSession.RunShellAsync(
                MinimalBundle(),
                Env(splash, sink),
                TestContext.Current.CancellationToken);

            Assert.Equal(SessionOutcome.Complete, result.Outcome);
            Assert.Single(result.EvidenceEmitted);
            EvidenceSnapshot snap = result.EvidenceEmitted[0];
            Assert.Equal(ProvisioningSession.EvidenceSchemaVersion, snap.SchemaVersion);
            Assert.True(File.Exists(snap.Path));

            string json = File.ReadAllText(snap.Path);
            Assert.Contains($"\"schemaVersion\": \"{ProvisioningSession.EvidenceSchemaVersion}\"", json, StringComparison.Ordinal);
            Assert.Contains("\"outcome\": \"Complete\"", json, StringComparison.Ordinal);
            Assert.Contains("\"shell.firstPaint\"", json, StringComparison.Ordinal);
            Assert.Contains("\"settle.begin\"", json, StringComparison.Ordinal);
            Assert.DoesNotContain("setup-shell-control", json, StringComparison.Ordinal);
            Assert.DoesNotContain("setup-shell-status", json, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }

    [Fact]
    public void FileEvidenceSink_stamps_smokeRunId_from_sibling_file()
    {
        string root = Path.Combine(Path.GetTempPath(), "winmint-smoke-run-" + Guid.NewGuid().ToString("N"));
        string evidenceDir = Path.Combine(root, "evidence");
        try
        {
            Directory.CreateDirectory(root);
            File.WriteAllText(Path.Combine(root, FileEvidenceSink.SmokeRunIdFileName), "run-abc");
            FileEvidenceSink sink = new(evidenceDir);
            EvidenceSnapshot snap = sink.Write(
                new ProvisioningEvidenceFile(
                    SchemaVersion: ProvisioningSession.EvidenceSchemaVersion,
                    Outcome: "Complete",
                    StatusCode: "jobs.ok",
                    StatusMessage: "ok",
                    Phases: ["jobs.ok"]));
            string json = File.ReadAllText(snap.Path);
            Assert.Contains("\"smokeRunId\":\"run-abc\"", json.Replace(" ", ""), StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public void FileEvidenceSink_omits_smokeRunId_when_stamp_missing()
    {
        string evidenceDir = Path.Combine(Path.GetTempPath(), "winmint-evidence-nostamp-" + Guid.NewGuid().ToString("N"));
        try
        {
            FileEvidenceSink sink = new(evidenceDir);
            EvidenceSnapshot snap = sink.Write(
                new ProvisioningEvidenceFile(
                    SchemaVersion: ProvisioningSession.EvidenceSchemaVersion,
                    Outcome: "Complete",
                    StatusCode: "jobs.ok",
                    StatusMessage: "ok",
                    Phases: ["jobs.ok"]));
            string json = File.ReadAllText(snap.Path);
            Assert.DoesNotContain("\"smokeRunId\": \"run-", json, StringComparison.Ordinal);
            Assert.Contains("\"smokeRunId\": null", json, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(evidenceDir))
            {
                Directory.Delete(evidenceDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task Shell_pushes_in_memory_status_updates_to_presenter()
    {
        RecordingSplashPresenter splash = new();

        SessionResult result = await ProvisioningSession.RunShellAsync(
            MinimalBundle(),
            Env(splash, new RecordingEvidenceSink()),
            TestContext.Current.CancellationToken);

        Assert.Equal(SessionOutcome.Complete, result.Outcome);
        Assert.Contains("Status:shell.firstPaint", splash.Events);
        Assert.Contains("Status:settle.begin", splash.Events);
        Assert.Contains("Status:settle.ok", splash.Events);
        Assert.Contains("Status:jobs.ok", splash.Events);
        Assert.Equal("Show", splash.Events[0]);
    }

    private static ProvisioningBundle MinimalBundle() =>
        new(
            Account: new AccountStamp("winmint", ""),
            Dma: new DmaSettleTarget("en-GB", 242, "GMT Standard Time", true),
            Jobs: [],
            Policy: SessionPolicy.SmokeDefaults,
            SupervisorShellPath: SupervisorPath);

    /// <summary>
    /// Winlogon launches the Supervisor as Shell. A tenure exit that skips unlock leaves a machine that
    /// logs on, exits, and logs on again — no desktop. Reboot must withhold so Supervisor resumes.
    /// </summary>
    [Theory]
    [InlineData(TenureExit.FailOpen, "explorer.exe", 1)] // MissingBundle / LoadFail / crash
    [InlineData(TenureExit.Reboot, ImageServicing.ShellStampGuestPath, 1)]
    [InlineData(TenureExit.Complete, "explorer.exe", 0)]
    public void Shell_stamp_follows_tenure_exit(TenureExit exit, string expectedShell, int expectedCode)
    {
        FakeWinlogonRegistry winlogon = new() { Shell = SupervisorPath };

        int code = ShellTenureEntry.Apply(winlogon, exit);

        Assert.Equal(expectedCode, code);
        Assert.Equal(expectedShell, winlogon.Shell);
    }

    [Fact]
    public void TryApplyLive_Complete_unlocks_dismisses_and_notes_phase()
    {
        FakeWinlogonRegistry winlogon = new() { Shell = SupervisorPath };
        int dismiss = 0;
        List<string> phases = [];

        bool ok = ShellTenureEntry.TryApplyLive(
            winlogon,
            TenureExit.Complete,
            dismissOobe: () => dismiss++,
            notePhase: s => phases.Add(s.Code));

        Assert.True(ok);
        Assert.Equal(ProvisioningSession.ExplorerShell, winlogon.Shell);
        Assert.Equal(1, dismiss);
        Assert.Equal(["oobe.dismiss"], phases);
    }

    [Fact]
    public void TryApplyLive_Reboot_withholds_shell_and_dismiss()
    {
        FakeWinlogonRegistry winlogon = new() { Shell = SupervisorPath };
        int dismiss = 0;

        Assert.True(
            ShellTenureEntry.TryApplyLive(
                winlogon,
                TenureExit.Reboot,
                dismissOobe: () => dismiss++));

        Assert.Equal(SupervisorPath, winlogon.Shell);
        Assert.Equal(0, dismiss);
    }

    [Fact]
    public void TryAcquireSingleInstance_returns_null_when_already_held()
    {
        string mutexName = $@"Local\WinMint.Test.{Guid.NewGuid():N}";
        using IDisposable? first = ShellTenureEntry.TryAcquireSingleInstance(mutexName);
        Assert.NotNull(first);

        IDisposable? second = null;
        Thread contender = new(() => second = ShellTenureEntry.TryAcquireSingleInstance(mutexName));
        contender.Start();
        Assert.True(contender.Join(TimeSpan.FromSeconds(5)));

        try
        {
            Assert.Null(second);
        }
        finally
        {
            second?.Dispose();
        }
    }

    [Fact]
    public void TryAcquireSingleInstance_succeeds_after_prior_lease_is_disposed()
    {
        string mutexName = $@"Local\WinMint.Test.{Guid.NewGuid():N}";
        IDisposable? first = ShellTenureEntry.TryAcquireSingleInstance(mutexName);
        Assert.NotNull(first);
        first.Dispose();
        first.Dispose();

        bool acquired = false;
        Thread next = new(() =>
        {
            using IDisposable? second = ShellTenureEntry.TryAcquireSingleInstance(mutexName);
            acquired = second is not null;
        });
        next.Start();
        Assert.True(next.Join(TimeSpan.FromSeconds(5)));
        Assert.True(acquired);
    }

    [Fact]
    public void TryAcquireSingleInstance_recovers_abandoned_mutex()
    {
        string mutexName = $@"Local\WinMint.Test.{Guid.NewGuid():N}";
        using Mutex keeper = new(initiallyOwned: false, mutexName);

        bool ownedByAbandoner = false;
        Thread abandoner = new(() =>
        {
            using Mutex raw = new(initiallyOwned: false, mutexName);
            ownedByAbandoner = raw.WaitOne(0);
            // Intentionally exit without releasing to simulate an abrupt Supervisor crash.
        });
        abandoner.Start();
        Assert.True(abandoner.Join(TimeSpan.FromSeconds(5)));
        Assert.True(ownedByAbandoner);

        // Thread.Join can return before the OS thread teardown marks the kernel mutex abandoned.
        IDisposable? recovered = null;
        long deadline = Environment.TickCount64 + 5_000;
        while (recovered is null && Environment.TickCount64 < deadline)
        {
            recovered = ShellTenureEntry.TryAcquireSingleInstance(mutexName);
            if (recovered is null)
            {
                Thread.Yield();
            }
        }

        using IDisposable? recoveredLease = recovered;
        Assert.NotNull(recoveredLease);

        IDisposable? contenderLease = null;
        Thread contender = new(() => contenderLease = ShellTenureEntry.TryAcquireSingleInstance(mutexName));
        contender.Start();
        Assert.True(contender.Join(TimeSpan.FromSeconds(5)));

        try
        {
            Assert.Null(contenderLease);
        }
        finally
        {
            contenderLease?.Dispose();
        }
    }

    [Fact]
    public async Task FailOpen_unlocks_and_starts_explorer_so_user_is_not_stranded()
    {
        FakeWinlogonRegistry winlogon = new() { Shell = SupervisorPath };
        int explorerStarts = 0;
        FakeGuestMachine guest = new()
        {
            Winlogon = winlogon,
            Region = new ThrowingRegionSnapshot(),
            TryStartExplorerIfMissingCallback = () => explorerStarts++,
        };
        ProvisioningBundle bundle = BundleFastSettle([]) with
        {
            DmaEnabled = true,
            RequiresNetwork = false,
            PackageStrict = false,
        };
        ShellEnvironment env = ProvisioningSessionTestFakes.Env(
            guest,
            new RecordingEvidenceSink(),
            splash: new RecordingSplashPresenter());

        SessionResult result = await ProvisioningSession.RunShellAsync(
            bundle,
            env,
            TestContext.Current.CancellationToken);

        Assert.Equal(SessionOutcome.Failed, result.Outcome);
        Assert.Equal("settle.applyFailed", result.FinalStatus.Code);
        Assert.Equal(ProvisioningSession.ExplorerShell, winlogon.Shell);
        Assert.Equal(1, explorerStarts);
    }

    private sealed class ThrowingRegionSnapshot : IRegionSnapshot
    {
        public void Apply(DmaSettleTarget target) =>
            throw new InvalidOperationException("simulated locale failure");

        public RegionState Read() => new("en-IE", 68, "Israel Standard Time", true);
    }

    private static ShellEnvironment Env(
        ISplashPresenter splash,
        IEvidenceSink evidence,
        IWinlogonRegistry? winlogon = null) =>
        ProvisioningSessionTestFakes.Env(
            new FakeGuestMachine
            {
                Winlogon = winlogon ?? new NoopWinlogon(),
            },
            evidence,
            splash: splash);
}
