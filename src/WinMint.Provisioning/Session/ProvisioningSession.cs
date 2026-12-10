namespace WinMint.Provisioning;

public static partial class ProvisioningSession
{
    public const string ForbiddenAutologonUser = "defaultuser0";
    public const string EvidenceSchemaVersion = "winmint.provisioning.evidence/v1";
    public const string PackagesEvidenceSchemaVersion = "winmint.packages.evidence/v1";
    public const string ExplorerShell = "explorer.exe";

    /// <summary>App Installer / winget package family (Microsoft-documented FirstLogon register target).</summary>
    public const string DesktopAppInstallerFamilyName = "Microsoft.DesktopAppInstaller_8wekyb3d8bbwe";

    /// <summary>
    /// Inbox framework package families registered best-effort alongside App Installer so WinGet sees
    /// pre-staged newer versions instead of staging older community manifests that fail RegisterByPackageFullName.
    /// </summary>
    public static readonly IReadOnlyList<string> WingetFrameworkFamilyNames =
    [
        "Microsoft.UI.Xaml.2.8_8wekyb3d8bbwe",
        "Microsoft.VCLibs.140.00_8wekyb3d8bbwe",
    ];

    /// <summary>
    /// Same boot, same checkpoint phase. The write that saved the phase counts as one.
    /// Two further starts still resume. The next opens the desktop.
    /// </summary>
    public const int MaxSameBootResumes = 3;

    /// <summary>Run the FirstLogon Shell tenure for a provisioning bundle against the live guest.</summary>
    public static async Task<SessionResult> RunShellAsync(
        ProvisioningBundle bundle,
        ShellEnvironment env,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(bundle);
        ArgumentNullException.ThrowIfNull(env);

        List<string> phases = [];
        List<EvidenceSnapshot> emitted = [];
        // Tenure deadlines are monotonic (survive Hyper-V IC/NTP UTC jumps); wall clock for evidence only.
        long tenureStartTs = env.Time.GetTimestamp();
        DateTimeOffset shellStartUtc = env.Time.GetUtcNow();
        long? firstPaintMs = null;

        if (ct.IsCancellationRequested)
        {
            return await FailOpenAsync(
                bundle,
                env,
                phases,
                emitted,
                new SessionStatus("shell.cancelled", "Shell tenure cancelled."),
                dwell: false,
                firstPaintMs).ConfigureAwait(false);
        }

        // Bootstrap: in-progress checkpoint + missing/stale heartbeat ⇒ fail-open.
        TenureState tenure = env.Guest.Checkpoints.ReadTenure();
        CheckpointState? storedCheckpoint = env.Guest.Checkpoints.TryReadCheckpoint();
        if (tenure.CheckpointInProgress && IsStaleHeartbeat(env, tenure, storedCheckpoint?.Phase))
        {
            env.Guest.Checkpoints.ClearCheckpoint();
            return await FailOpenAsync(
                bundle,
                env,
                phases,
                emitted,
                new SessionStatus(
                    "shell.stale",
                    "In-progress checkpoint with missing or stale heartbeat; fail-open unlock."),
                dwell: false,
                firstPaintMs).ConfigureAwait(false);
        }

        if (tenure.CheckpointInProgress && storedCheckpoint is null)
        {
            env.Guest.Checkpoints.ClearCheckpoint();
            return await FailOpenAsync(
                bundle,
                env,
                phases,
                emitted,
                new SessionStatus(
                    "shell.checkpoint.invalid",
                    "In-progress checkpoint empty; desktop opened."),
                dwell: false,
                firstPaintMs).ConfigureAwait(false);
        }

        CheckpointState? resume = storedCheckpoint ?? bundle.Resume;
        int jobStartIndex = 0;
        if (resume is not null
            && TryParseJobsPhase(resume.Phase, out int resumeJobIndex))
        {
            jobStartIndex = resumeJobIndex;
        }

        WriteBootHeartbeat(env, resume?.Phase);

        // FirstPaint — opaque frame before any settle work (S3 order; S4 measures latency).
        env.Splash.Show();
        firstPaintMs = (long)(env.Time.GetUtcNow() - shellStartUtc).TotalMilliseconds;
        SessionStatus paintStatus = new("shell.firstPaint", "First opaque splash frame.");
        Note(env, phases, paintStatus);

        if (jobStartIndex > 0 && resume is not null)
        {
            SessionStatus resumed = new("checkpoint.resume", $"Resuming from {resume.Phase}.");
            Note(env, phases, resumed);

            // Settle already ran before NeedsReboot, but reboot can still drift locale/Geo/TZ.
            // Re-read hard fields once (no poll/apply churn) before jobs; DeviceRegion latch stays.
            DmaSettle.Outcome resumeSettle = await RunDmaSettleAsync(
                    DmaSettle.Mode.Resume,
                    bundle,
                    env,
                    phases,
                    tenureStartTs,
                    ct)
                .ConfigureAwait(false);
            if (resumeSettle.HardFailed)
            {
                return await FailOpenAsync(
                        bundle,
                        env,
                        phases,
                        emitted,
                        resumeSettle.Status,
                        dwell: true,
                        firstPaintMs)
                    .ConfigureAwait(false);
            }
        }
        else
        {
            if (IsTimedOut(env, tenureStartTs, bundle.Policy.WallClockTimeout))
            {
                return await FailOpenAsync(bundle, env, phases, emitted, TimeoutStatus(), dwell: true, firstPaintMs)
                    .ConfigureAwait(false);
            }

            DmaSettle.Outcome settle = await RunDmaSettleAsync(
                    DmaSettle.Mode.Full,
                    bundle,
                    env,
                    phases,
                    tenureStartTs,
                    ct)
                .ConfigureAwait(false);
            if (settle.TimedOut)
            {
                return await FailOpenAsync(bundle, env, phases, emitted, TimeoutStatus(), dwell: true, firstPaintMs)
                    .ConfigureAwait(false);
            }

            if (settle.HardFailed)
            {
                return await FailOpenAsync(bundle, env, phases, emitted, settle.Status, dwell: true, firstPaintMs)
                    .ConfigureAwait(false);
            }
        }

        if (IsTimedOut(env, tenureStartTs, bundle.Policy.WallClockTimeout))
        {
            return await FailOpenAsync(bundle, env, phases, emitted, TimeoutStatus(), dwell: true, firstPaintMs)
                .ConfigureAwait(false);
        }

        if (bundle.RequiresNetwork)
        {
            SessionStatus? network = await EnsureNetworkAvailableAsync(
                    env,
                    phases,
                    bundle.Policy,
                    tenureStartTs,
                    ct)
                .ConfigureAwait(false);
            if (network is not null)
            {
                return await FailOpenAsync(
                        bundle,
                        env,
                        phases,
                        emitted,
                        network.Value,
                        dwell: true,
                        firstPaintMs)
                    .ConfigureAwait(false);
            }
        }

        JobsRunResult jobs;
        try
        {
            JobRunnerEnv runnerEnv = new(
                Guest: env.Guest,
                RemoveProvisionedAppx: bundle.RemoveProvisionedAppx ?? [],
                Time: env.Time,
                ReportStatus: status => Note(env, phases, status),
                Evidence: env.Evidence,
                PackageStrict: bundle.PackageStrict,
                WallClockTimeout: bundle.Policy.WallClockTimeout,
                TenureStartTimestamp: tenureStartTs,
                StartIndex: jobStartIndex,
                WslMock: new WslMockState(),
                RecordPhaseQuiet: code => phases.Add(code),
                PackageJobTimeout: bundle.Policy.PackageJobTimeout,
                GuestWingetImportPath: env.GuestWingetImportPath);
            jobs = await ProvisioningJobRunner.Run(bundle.Jobs, runnerEnv, ct)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is OperationCanceledException
            || (ex is AggregateException agg
                && agg.Flatten().InnerExceptions.All(static e => e is OperationCanceledException)))
        {
            // AggregateException(TaskCanceledException) from AOT Process.RunAsync cancel must not
            // escape to Program as shell.crash — package CancelAfter already maps to TimeoutException;
            // this is the tenure-cancel / residual path.
            return await FailOpenAsync(
                bundle,
                env,
                phases,
                emitted,
                new SessionStatus("shell.cancelled", "Shell tenure cancelled."),
                dwell: false,
                firstPaintMs).ConfigureAwait(false);
        }

        if (jobs.Kind == JobsRunKind.TimedOut)
        {
            return await FailOpenAsync(bundle, env, phases, emitted, TimeoutStatus(), dwell: true, firstPaintMs)
                .ConfigureAwait(false);
        }

        if (jobs.Kind == JobsRunKind.Failed)
        {
            return await FailOpenAsync(bundle, env, phases, emitted, jobs.Status, dwell: true, firstPaintMs)
                .ConfigureAwait(false);
        }

        if (jobs.Kind == JobsRunKind.NeedsReboot)
        {
            if (jobs.NextJobIndex is not int nextJobIndex)
            {
                return await FailOpenAsync(
                        bundle,
                        env,
                        phases,
                        emitted,
                        new SessionStatus("jobs.checkpoint.invalid", "Job runner omitted the reboot checkpoint index."),
                        dwell: true,
                        firstPaintMs)
                    .ConfigureAwait(false);
            }

            // Keep Supervisor as Shell — do not unlock.
            string rebootPhase = $"jobs:{nextJobIndex}";
            env.Guest.Checkpoints.WriteCheckpoint(new CheckpointState(rebootPhase));
            WriteBootHeartbeat(env, rebootPhase);
            // Unattend LogonCount=5 is a hard autologon budget; re-arm so NeedsReboot
            // jobs cannot land on a password prompt before the next Shell tenure.
            env.Guest.Winlogon.ReArmAutoLogonCount();
            Note(env, phases, jobs.Status);
            EvidenceSnapshot rebootSnap = env.Evidence.Write(
                new ProvisioningEvidenceFile(
                    SchemaVersion: EvidenceSchemaVersion,
                    Outcome: SessionOutcome.Reboot.ToString(),
                    StatusCode: jobs.Status.Code,
                    StatusMessage: jobs.Status.Message,
                    Phases: phases,
                    FirstPaintMs: firstPaintMs));
            emitted.Add(rebootSnap);
            env.Guest.Reboot?.RequestReboot();
            return new SessionResult(SessionOutcome.Reboot, jobs.Status, emitted);
        }

        // Finishing: handoff → Complete. (No AppearanceOnce until Profile appearance grilled.)
        env.Guest.Checkpoints.ClearCheckpoint();

        // Unlock before Complete evidence so S4 never claims green while Shell is still Supervisor.
        if (!ShellTenureEntry.TryApplyLive(
                env.Guest.Winlogon,
                TenureExit.Complete,
                dismissOobe: env.Guest.TryDismissOobeOverlay,
                notePhase: status => Note(env, phases, status)))
        {
            return await FailOpenAsync(
                bundle,
                env,
                phases,
                emitted,
                new SessionStatus(
                    "shell.unlockFailed",
                    "Winlogon Shell was not restored to explorer.exe after jobs."),
                dwell: true,
                firstPaintMs).ConfigureAwait(false);
        }

        // Arm RunOnce before explorer wait/settle: if tenure dies after chrome, next
        // Autologon still re-stamps bloom/search then clears Autologon. Residue erase
        // re-arms the same value (idempotent).
        TryScheduleDeferredAutoLogonClear(env);

        // Keep Autologon across Supervisor exit: HKCU RunOnce clear so Winlogon
        // shell-exit logoff can re-autologon into explorer (not LogonUI forever).
        SessionStatus? explorerWait = await WaitForExplorerReadyAsync(
                bundle,
                env,
                phases,
                tenureStartTs,
                ct)
            .ConfigureAwait(false);
        if (explorerWait is { } explorerMissing)
        {
            return await FailOpenAsync(
                    bundle,
                    env,
                    phases,
                    emitted,
                    explorerMissing,
                    dwell: true,
                    firstPaintMs)
                .ConfigureAwait(false);
        }

        SessionStatus? liveChrome = await SettleLiveShellChromeAsync(
                bundle,
                env,
                phases,
                tenureStartTs,
                ct)
            .ConfigureAwait(false);
        if (liveChrome is { } chromeFailed)
        {
            return await FailOpenAsync(
                    bundle,
                    env,
                    phases,
                    emitted,
                    chromeFailed,
                    dwell: true,
                    firstPaintMs)
                .ConfigureAwait(false);
        }

        EvidenceSnapshot snap = env.Evidence.Write(
            new ProvisioningEvidenceFile(
                SchemaVersion: EvidenceSchemaVersion,
                Outcome: SessionOutcome.Complete.ToString(),
                StatusCode: jobs.Status.Code,
                StatusMessage: jobs.Status.Message,
                Phases: phases,
                FirstPaintMs: firstPaintMs));
        emitted.Add(snap);

        TryEraseResidue(env);

        return new SessionResult(SessionOutcome.Complete, jobs.Status, emitted);
    }

    /// <summary>
    /// Paint a status and append it to the ordered phase log. Every phase the session emits crosses
    /// here, so the log the evidence document carries is the log the splash showed.
    /// </summary>
    private static void Note(ShellEnvironment env, List<string> phases, SessionStatus status)
    {
        env.Splash.SetStatus(status);
        phases.Add(status.Code);
        env.Guest.Checkpoints.WriteTenurePhase(status.Code);
    }

    private static void WriteBootHeartbeat(ShellEnvironment env, string? phase)
    {
        BootTick? boot = env.Guest.ReadBootTick();
        TenureState prior = env.Guest.Checkpoints.ReadTenure();
        int? count = boot is null ? null : NextResumeCount(prior, boot.Value, phase);
        env.Guest.Checkpoints.WriteHeartbeat(env.Time.GetUtcNow(), boot?.BootId, phase, count);
    }

    private static int NextResumeCount(TenureState prior, BootTick boot, string? phase)
    {
        if (prior.BootId == boot.BootId
            && prior.ResumeCount is int saved
            && string.Equals(prior.Phase, phase, StringComparison.Ordinal))
        {
            return saved + 1;
        }

        return 1;
    }

    /// <summary>
    /// A different boot resumes. The same boot and phase opens the desktop after
    /// <see cref="MaxSameBootResumes"/> starts. Wall-clock subtraction is not used.
    /// A missing boot id, phase, or count is stale.
    /// </summary>
    private static bool IsStaleHeartbeat(ShellEnvironment env, TenureState tenure, string? checkpointPhase)
    {
        if (tenure.BootId is null || tenure.Phase is null || tenure.ResumeCount is null)
        {
            return true;
        }

        BootTick? current = env.Guest.ReadBootTick();
        if (current is null)
        {
            return true;
        }

        if (current.Value.BootId != tenure.BootId.Value
            || !string.Equals(tenure.Phase, checkpointPhase, StringComparison.Ordinal))
        {
            return false;
        }

        return tenure.ResumeCount.Value >= MaxSameBootResumes;
    }

    private static bool IsTimedOut(ShellEnvironment env, long startTimestamp, TimeSpan timeout) =>
        env.Time.GetElapsedTime(startTimestamp) >= timeout;

    private static SessionStatus TimeoutStatus() =>
        new("shell.timeout", "Shell tenure timeout.");

    private static async Task<SessionStatus?> EnsureNetworkAvailableAsync(
        ShellEnvironment env,
        List<string> phases,
        SessionPolicy policy,
        long tenureStartTs,
        CancellationToken ct)
    {
        // Offline OOBE / Hyper-V: host may attach NAT only after guest-up or Supervisor sighting.
        // Wait NetworkWaitDeadline so a deferred NIC can come up before failing closed.
        TimeSpan networkWait = policy.NetworkWaitDeadline <= TimeSpan.Zero
            ? TimeSpan.Zero
            : policy.NetworkWaitDeadline;
        long waitStartTs = env.Time.GetTimestamp();
        bool waitingNoted = false;
        while (true)
        {
            if (env.Guest.Connectivity is not null
                && await env.Guest.Connectivity.HasOutboundNetworkAsync(ct).ConfigureAwait(false))
            {
                SessionStatus ok = new("network.ok", "Outbound connectivity available.");
                Note(env, phases, ok);
                return null;
            }

            if (IsTimedOut(env, tenureStartTs, policy.WallClockTimeout)
                || env.Time.GetElapsedTime(waitStartTs) >= networkWait)
            {
                break;
            }

            if (!waitingNoted)
            {
                Note(env, phases, new SessionStatus(
                    "network.wait",
                    "Waiting for outbound connectivity (plan requires network)."));
                waitingNoted = true;
            }

            await Task.Delay(policy.SettlePollInterval, env.Time, ct).ConfigureAwait(false);
        }

        SessionStatus offline = new(
            "network.required.offline",
            "Plan requires network but outbound connectivity probe failed.");
        Note(env, phases, offline);
        return offline;
    }

    private static bool TryParseJobsPhase(string phase, out int jobIndex)
    {
        jobIndex = 0;
        const string prefix = "jobs:";
        if (!phase.StartsWith(prefix, StringComparison.Ordinal)
            || !int.TryParse(phase.AsSpan(prefix.Length), out jobIndex)
            || jobIndex < 0)
        {
            return false;
        }

        return true;
    }

    private static Task<DmaSettle.Outcome> RunDmaSettleAsync(
        DmaSettle.Mode mode,
        ProvisioningBundle bundle,
        ShellEnvironment env,
        List<string> phases,
        long tenureStartTs,
        CancellationToken ct) =>
        DmaSettle.RunAsync(
            mode,
            bundle.DmaEnabled,
            bundle.Dma,
            env.Guest.Region,
            env.Guest.DmaSetup,
            env.Time,
            bundle.Policy.SettleDeadline,
            bundle.Policy.SettlePollInterval,
            bundle.Policy.WallClockTimeout,
            tenureStartTs,
            status => Note(env, phases, status),
            ct);
}
