namespace WinMint.Provisioning;

public static partial class ProvisioningSession
{
    private static async Task<SessionResult> FailOpenAsync(
        ProvisioningBundle bundle,
        ShellEnvironment env,
        List<string> phases,
        List<EvidenceSnapshot> emitted,
        SessionStatus status,
        bool dwell,
        long? firstPaintMs)
    {
        env.Splash.SetStatus(status);
        if (!phases.Contains(status.Code))
        {
            phases.Add(status.Code);
        }

        if (dwell && bundle.Policy.FailedDwell > TimeSpan.Zero)
        {
            try
            {
                await Task.Delay(bundle.Policy.FailedDwell, env.Time, CancellationToken.None)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // ponytail: dwell best-effort before fail-open unlock
            }
        }

        env.Guest.Checkpoints.ClearCheckpoint();

        emitted.Add(env.Evidence.Write(
            new ProvisioningEvidenceFile(
                SchemaVersion: EvidenceSchemaVersion,
                Outcome: SessionOutcome.Failed.ToString(),
                StatusCode: status.Code,
                StatusMessage: status.Message,
                Phases: phases,
                FirstPaintMs: firstPaintMs)));

        try
        {
            _ = env.Guest.ApplyShellChrome(
                new ShellChromeRequest(
                    FailOpen: true,
                    SelectedWingetIds: [],
                    RequireSelectedPins: false));
        }
        catch (Exception)
        {
            // ponytail: evidence already durable; fail-open chrome is best-effort (same as oobe.dismiss)
        }

        // Unlock after evidence — custom Shell is medium-IL and may lack HKLM write.
        bool unlocked = ShellTenureEntry.TryApplyLive(
            env.Guest.Winlogon,
            TenureExit.FailOpen,
            dismissOobe: env.Guest.TryDismissOobeOverlay);
        if (unlocked)
        {
            try
            {
                env.Guest.TryStartExplorerIfMissing();
            }
            catch (Exception)
            {
                // ponytail: unlock already durable; fail-open explorer launch is best-effort
            }
        }

        return new SessionResult(SessionOutcome.Failed, status, emitted);
    }
}
