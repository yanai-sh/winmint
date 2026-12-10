using WinMint.Contracts;

namespace WinMint.Provisioning;

internal static class WingetSpecialCases
{
    /// <summary>
    /// Zen's winget manifest is <c>Scope: machine</c>. FirstLogon is medium IL, so
    /// <c>winget install</c> elevates. Download the installer and run it into
    /// <see cref="ShellChromeLayout.ZenUserInstallDirectory"/>. Returns true only when <c>zen.exe</c> is there.
    /// ponytail: only Zen-Team.Zen-Browser. Machine-wide installs belong in machine-setup via Microsoft.WinGet.Client.
    /// </summary>
    internal static async Task<bool> TryInstallZenUserAsync(
        IProcessHost processes,
        string wingetExe,
        bool elevated,
        Action<SessionStatus> report,
        CancellationToken ct,
        string? installDirectory = null)
    {
        if (elevated)
        {
            return false;
        }

        string installDir = installDirectory ?? ShellChromeLayout.ZenUserInstallDirectory();
        string installedExe = Path.Combine(installDir, "zen.exe");
        if (File.Exists(installedExe))
        {
            return true;
        }

        try
        {
            report(new SessionStatus(
                "jobs.winget.zen.userInstall",
                "Installing Zen Browser into the user profile."));

            string downloadDir = Path.Combine(Path.GetTempPath(), "winmint-pkg-" + Guid.NewGuid().ToString("n"));
            Directory.CreateDirectory(downloadDir);
            ProcessStartResult download = await processes.RunAsync(
                wingetExe,
                [
                    "download",
                    "--id",
                    PackageIds.ZenBrowser,
                    "--exact",
                    "--architecture",
                    "arm64",
                    "--download-directory",
                    downloadDir,
                    "--accept-package-agreements",
                    "--accept-source-agreements",
                    "--disable-interactivity",
                ],
                ct).ConfigureAwait(false);
            if (download.ExitCode != 0)
            {
                return false;
            }

            string? installer = Directory.EnumerateFiles(downloadDir, "*.exe", SearchOption.AllDirectories)
                .FirstOrDefault(path => Path.GetFileName(path).Contains("zen", StringComparison.OrdinalIgnoreCase));
            if (installer is null)
            {
                return false;
            }

            ProcessStartResult installed = await processes.RunAsync(
                installer,
                [
                    "/S",
                    "/PreventRebootRequired=true",
                    $"/InstallDirectoryPath=\"{installDir}\"",
                ],
                ct).ConfigureAwait(false);
            _ = installed;
            return File.Exists(installedExe);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _ = ex;
            return File.Exists(installedExe);
        }
    }

    /// <summary>
    /// Nilesoft MSI OnInstall runs <c>shell.exe -r -s -t -restart</c> and waits forever when no
    /// explorer.exe process exists (Supervisor is Winlogon Shell during FirstLogon jobs).
    /// </summary>
    // ponytail: starts explorer while Supervisor is still Shell — ceiling = splash/Shell exclusivity race; upgrade = defer MSI until after handoff or JobObject-scoped install.
    internal static async Task EnsureExplorerForNilesoftMsiAsync(IGuestMachine guest, CancellationToken ct)
    {
        if (guest.IsExplorerProcessRunning())
        {
            return;
        }

        guest.TryStartExplorerIfMissing();
        for (int i = 0; i < 50 && !guest.IsExplorerProcessRunning(); i++)
        {
            await Task.Delay(100, ct).ConfigureAwait(false);
        }
    }

    internal static bool IsNilesoftShell(string? packageId) =>
        !string.IsNullOrWhiteSpace(packageId)
        && packageId.Equals(PackageIds.NilesoftShell, StringComparison.OrdinalIgnoreCase);
}
