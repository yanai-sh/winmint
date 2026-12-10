namespace WinMint.Provisioning;

public static partial class ProvisioningSession
{
    private static SessionResult? EnsureDmaSetupRegionForMachineSetup(MachineSetupEnvironment env)
    {
        DmaSetupRegionLatch latch = EnsureDmaSetupRegion(
            env.DmaSetup,
            DmaSetupRegionPolicy.MachineSetup);
        return latch.Kind switch
        {
            DmaSetupRegionLatchKind.Ok or DmaSetupRegionLatchKind.AccessDeniedSoft => null,
            DmaSetupRegionLatchKind.MissingPort => Fail(
                "machineSetup.dmaSetupRegionFailed",
                "DmaSetup port required when DMA enabled."),
            _ => Fail("machineSetup.dmaSetupRegionFailed", latch.Message ?? "DeviceRegion latch failed."),
        };
    }

    internal static DmaSetupRegionLatch EnsureDmaSetupRegion(
        IDmaSetupRegion? port,
        DmaSetupRegionPolicy policy) =>
        DmaSettleConfidence.EnsureDmaSetupRegion(port, policy);

    /// <summary>Run the SetupComplete/SYSTEM pass: stamp autologon, verify Shell, wipe secrets.</summary>
    public static Task<SessionResult> RunMachineSetupAsync(
        ProvisioningBundle bundle,
        MachineSetupEnvironment env,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(bundle);
        ArgumentNullException.ThrowIfNull(env);

        if (ct.IsCancellationRequested)
        {
            return Task.FromResult(Fail("machineSetup.cancelled", "Machine setup cancelled."));
        }

        string username = bundle.Account.Username.Trim();
        string password = bundle.Account.Password;

        if (string.IsNullOrWhiteSpace(username) || string.IsNullOrEmpty(password))
        {
            return Task.FromResult(Fail(
                "machineSetup.account.empty",
                "Account username and password are required."));
        }

        if (string.Equals(username, ForbiddenAutologonUser, StringComparison.OrdinalIgnoreCase))
        {
            return Task.FromResult(Fail(
                "machineSetup.account.forbidden",
                $"Refusing AutoAdminLogon for forbidden user '{ForbiddenAutologonUser}'."));
        }

        SessionResult? shellFailure = null;
        try
        {
            env.Winlogon.SetAutoLogon(username, password);
            env.Winlogon.GrantShellUnlockAccess(username);
            if (env.Winlogon.GetAutoAdminLogon()
                && string.Equals(
                    env.Winlogon.GetDefaultUserName()?.Trim(),
                    ForbiddenAutologonUser,
                    StringComparison.OrdinalIgnoreCase))
            {
                return Task.FromResult(Fail(
                    "machineSetup.account.forbidden",
                    $"Refusing to leave '{ForbiddenAutologonUser}' with AutoAdminLogon enabled."));
            }
        }
        catch (Exception ex)
        {
            return Task.FromResult(Fail("machineSetup.autologon.stampFailed", ex.Message));
        }

        string expectedShell = bundle.SupervisorShellPath;
        try
        {
            string? shell = env.Winlogon.GetShell();
            if (!ShellEquals(shell, expectedShell))
            {
                env.Winlogon.SetShell(expectedShell);
                shell = env.Winlogon.GetShell();
            }

            if (!ShellEquals(shell, expectedShell))
            {
                shellFailure = Fail(
                    "machineSetup.shell.verifyFailed",
                    $"Winlogon Shell is '{shell ?? "<null>"}' after restamp; expected '{expectedShell}'.");
            }
        }
        catch (Exception ex)
        {
            shellFailure = Fail("machineSetup.shell.verifyFailed", ex.Message);
        }

        // No further use of stamp password in this phase (disk wipe next; string GC lifetime remains).
        password = "";
        ProvisioningBundle scrubbedView = bundle with
        {
            Account = new AccountStamp(username, ""),
        };

        if (env.WipeSecrets is not null)
        {
            try
            {
                env.WipeSecrets(scrubbedView);
            }
            catch (Exception ex)
            {
                return Task.FromResult(Fail("machineSetup.secretWipeFailed", ex.Message));
            }
        }

        if (shellFailure is not null)
        {
            return Task.FromResult(shellFailure);
        }

        if (bundle.DmaEnabled)
        {
            SessionResult? dmaSetupFail = EnsureDmaSetupRegionForMachineSetup(env);
            if (dmaSetupFail is not null)
            {
                return Task.FromResult(dmaSetupFail);
            }

            // SYSTEM can write HKLM ConsentStore; FirstLogon medium-IL cannot.
            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041)
                && bundle.Dma.LocationServicesEnabled is bool locationEnabled)
            {
                _ = Win32RegionSnapshot.TrySetLocationServices(locationEnabled);
            }
        }

        // SetupComplete runs as SYSTEM before FirstLogon medium-IL Shell (console hidden).
        // ponytail: best-effort; winget register still fails closed if ACLs stay wrong.
        if (env.Appx is not null)
        {
            try
            {
                env.Appx.EnsureSystemFullControlOnWingetFrameworkPackages();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // ponytail: MachineSetup fail-open on winget ACL prep — Shell register still fail-closed
                _ = ex;
            }
        }

        // OOBE often leaves defaultuser0 Enabled on the lock-screen picker; Unattend cannot prevent it.
        // ponytail: best-effort delete (+ Win32 adapter schedules user-scoped ONLOGON retry if SetupComplete raced OOBE).
        if (env.LocalAccounts is not null)
        {
            try
            {
                env.LocalAccounts.TryDeleteLocalUserAndProfile(
                    ForbiddenAutologonUser,
                    deferUntilUserLogon: username);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // swallow — leftover temp user must not fail MachineSetup
            }
        }

        if (env.StampOobeComplete is not null)
        {
            try
            {
                env.StampOobeComplete();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // ponytail: SYSTEM ImageState stamp is best-effort; Shell TryDismiss still runs
                _ = ex;
            }
        }

        return Task.FromResult(new SessionResult(
            SessionOutcome.Complete,
            new SessionStatus("machineSetup.ok", "Autologon stamped; Shell verified; secrets wiped."),
            []));
    }

    private static bool ShellEquals(string? actual, string expected) =>
        !string.IsNullOrWhiteSpace(actual)
        && string.Equals(actual.Trim(), expected.Trim(), StringComparison.OrdinalIgnoreCase);

    private static SessionResult Fail(string code, string message) =>
        new(SessionOutcome.Failed, new SessionStatus(code, message), []);
}
