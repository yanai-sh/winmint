using System.Security.Principal;
using System.Text;
using System.Text.Json;

using WinMint.Contracts;

namespace WinMint.Provisioning;

internal static partial class ProvisioningJobRunner
{
    private static async Task<(JobsRunResult? EarlyReturn, string? FileName, IReadOnlyList<string>? Arguments)>
        PrepareWingetJobAsync(JobContext context, CancellationToken ct)
    {
        JobRunnerEnv env = context.Env;
        ProvisionJob job = context.Job;

        if (job.Kind is ProvisionJobKind.Winget && string.IsNullOrWhiteSpace(job.PackageId))
        {
            return (FailJob(env, "jobs.failed", $"Job '{job.Id}' kind winget requires packageId."), null, null);
        }

        if (env.Guest.Appx is null)
        {
            return (FailJob(env, "jobs.failed", $"Job '{job.Id}' requires IAppxPackageManager."), null, null);
        }

        try
        {
            await env.Guest.Appx.RegisterPackageFamilyForCurrentUserAsync(
                    ProvisioningSession.DesktopAppInstallerFamilyName,
                    ct)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            JobsRunResult? regFail = context.RecordPackageFailure(
                "jobs.winget.registerFailed",
                $"{job.Id}: register {ProvisioningSession.DesktopAppInstallerFamilyName}: {ex.Message}");
            return (regFail, null, null);
        }

        foreach (string frameworkFamily in ProvisioningSession.WingetFrameworkFamilyNames)
        {
            try
            {
                await env.Guest.Appx.RegisterPackageFamilyForCurrentUserAsync(frameworkFamily, ct)
                    .ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Best-effort: older images may not stage every framework; winget installs it if absent.
                _ = ex;
            }
        }

        string? resolvedWinget = env.Guest.Appx.TryResolveWingetExecutablePath();
        if (string.IsNullOrWhiteSpace(resolvedWinget))
        {
            JobsRunResult? pathFail = context.RecordPackageFailure(
                "jobs.winget.pathMissing",
                $"{job.Id}: winget.exe not found after registering {ProvisioningSession.DesktopAppInstallerFamilyName}.");
            return (pathFail, null, null);
        }

        if (job.Kind is ProvisionJobKind.WingetImport)
        {
            string importPath = env.GuestWingetImportPath ?? BundleLoader.DefaultGuestWingetImportPath;
            if (!File.Exists(importPath))
            {
                JobsRunResult? importFail = context.RecordPackageFailure(
                    "jobs.winget.importMissing",
                    $"{job.Id}: winget-import.json missing at {importPath}.");
                return (importFail, null, null);
            }

            JobsRunResult? imported = await RunWingetImportPackagesAsync(
                env,
                context,
                resolvedWinget,
                ct).ConfigureAwait(false);
            return (imported, null, null);
        }

        IReadOnlyList<string> arguments =
        [
            "install",
            "--id",
            job.PackageId!,
            "--exact",
            "--silent",
            "--accept-package-agreements",
            "--accept-source-agreements",
            "--disable-interactivity",
        ];
        if (!string.IsNullOrWhiteSpace(job.WingetArchitecture))
        {
            arguments = [.. arguments, "--architecture", job.WingetArchitecture];
        }

        return (null, resolvedWinget, arguments);
    }

    private static JobsRunResult? RunNativePackageAuditJob(
        JobRunnerEnv env,
        ProvisionJob job,
        CancellationToken ct)
    {
        _ = ct;
        if (string.IsNullOrWhiteSpace(job.PackageId))
        {
            return FailJob(env, "jobs.failed", $"{job.Id}: audit requires packageId list.");
        }

        List<NativePackageAuditEntryFile> entries = [];
        bool anyNonNative = false;
        foreach (string installId in job.PackageId.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            bool found = false;
            foreach (string path in PeArm64Inspector.GuiBinaryPaths(installId))
            {
                if (!File.Exists(path))
                {
                    continue;
                }

                found = true;
                bool native = PeArm64Inspector.IsArm64NativeBinary(path);
                entries.Add(new NativePackageAuditEntryFile(installId, path, native));
                if (!native)
                {
                    anyNonNative = true;
                }

                break;
            }

            if (!found)
            {
                entries.Add(new NativePackageAuditEntryFile(installId, null, null));
            }
        }

        string evidenceDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "WinMint",
            "evidence");
        Directory.CreateDirectory(evidenceDir);
        string evidencePath = Path.Combine(evidenceDir, "native-packages.json");
        NativePackageAuditFile doc = new("winmint.native-packages/v1", entries);
        File.WriteAllText(
            evidencePath,
            JsonSerializer.Serialize(doc, NativePackageAuditJsonContext.Default.NativePackageAuditFile));

        if (job.AuditStrict && anyNonNative)
        {
            return FailJob(
                env,
                "jobs.package.auditNonNative",
                $"{job.Id}: one or more winget GUI binaries are not native ARM64 (see {evidencePath}).");
        }

        return null;
    }

    internal static IEnumerable<string> GuiBinaryPaths(string wingetId) =>
        PeArm64Inspector.GuiBinaryPaths(wingetId);

    internal static Task<bool> TryInstallZenUserAsync(
        IProcessHost processes,
        string wingetExe,
        bool elevated,
        Action<SessionStatus> report,
        CancellationToken ct,
        string? installDirectory = null) =>
        WingetSpecialCases.TryInstallZenUserAsync(processes, wingetExe, elevated, report, ct, installDirectory);

    internal static Task EnsureExplorerForNilesoftMsiAsync(IGuestMachine guest, CancellationToken ct) =>
        WingetSpecialCases.EnsureExplorerForNilesoftMsiAsync(guest, ct);

    internal readonly record struct WingetListedPackage(string Id, string? OverrideArguments);

    // WinGet returns UPDATE_NOT_APPLICABLE when a requested package is already current.
    private static bool IsWingetInstallSuccess(int exitCode) =>
        exitCode is 0 or unchecked((int)0x8A15002B);

    internal static bool IsCurrentProcessElevated()
    {
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    internal static IReadOnlyList<WingetListedPackage> ReadWingetImportPackages(string json)
    {
        List<WingetListedPackage> packages = [];
        using JsonDocument doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("Sources", out JsonElement sources))
        {
            return packages;
        }

        foreach (JsonElement source in sources.EnumerateArray())
        {
            if (!source.TryGetProperty("Packages", out JsonElement list))
            {
                continue;
            }

            foreach (JsonElement package in list.EnumerateArray())
            {
                if (!package.TryGetProperty("PackageIdentifier", out JsonElement idEl))
                {
                    continue;
                }

                string? id = idEl.GetString();
                if (string.IsNullOrWhiteSpace(id))
                {
                    continue;
                }

                string? arguments = null;
                if (package.TryGetProperty("InitialOverrideArguments", out JsonElement overrides)
                    && overrides.ValueKind == JsonValueKind.String)
                {
                    arguments = overrides.GetString();
                }

                packages.Add(new WingetListedPackage(id, arguments));
            }
        }

        return packages;
    }

    internal static string[] BuildWingetInstallArguments(string packageId, string? overrideArguments, string logPath)
    {
        List<string> args =
        [
            "install",
            "--id",
            packageId,
            "--exact",
            "--silent",
            "--accept-package-agreements",
            "--accept-source-agreements",
            "--disable-interactivity",
            "--log",
            logPath,
        ];
        if (!string.IsNullOrWhiteSpace(overrideArguments))
        {
            foreach (string part in overrideArguments.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                args.Add(part);
            }
        }

        return [.. args];
    }

    private static async Task<JobsRunResult?> RunWingetImportPackagesAsync(
        JobRunnerEnv env,
        JobContext context,
        string wingetExe,
        CancellationToken ct)
    {
        string importPath = env.GuestWingetImportPath ?? BundleLoader.DefaultGuestWingetImportPath;
        IReadOnlyList<WingetListedPackage> packages;
        try
        {
            packages = ReadWingetImportPackages(File.ReadAllText(importPath));
        }
        catch (JsonException ex)
        {
            return context.RecordPackageFailure(
                "jobs.failed",
                $"{context.Job.Id}: winget-import.json unreadable: {ex.Message}");
        }

        bool elevated = IsCurrentProcessElevated();
        bool anyFailed = false;
        foreach (WingetListedPackage package in packages)
        {
            ct.ThrowIfCancellationRequested();
            if (package.Id.Equals(PackageIds.ZenBrowser, StringComparison.OrdinalIgnoreCase)
                && await WingetSpecialCases.TryInstallZenUserAsync(
                        env.Guest.Processes,
                        wingetExe,
                        elevated,
                        env.ReportStatus,
                        ct)
                    .ConfigureAwait(false))
            {
                continue;
            }

            if (WingetSpecialCases.IsNilesoftShell(package.Id))
            {
                env.ReportStatus(new SessionStatus(
                    $"jobs.winget.{package.Id}.explorerNudge",
                    "Starting explorer so Nilesoft MSI -restart can finish."));
                await WingetSpecialCases.EnsureExplorerForNilesoftMsiAsync(env.Guest, ct).ConfigureAwait(false);
            }

            string logPath = WingetLogPath(package.Id);
            env.ReportStatus(new SessionStatus(
                $"jobs.winget.{package.Id}.running",
                $"{package.Id} in progress…"));
            ProcessStartResult started;
            try
            {
                started = await ProcessWaitHelper.RunPackageProcessAsync(
                        env,
                        ProvisionJobKind.WingetImport,
                        wingetExe,
                        BuildWingetInstallArguments(package.Id, package.OverrideArguments, logPath),
                        ct)
                    .ConfigureAwait(false);
            }
            catch (TimeoutException ex)
            {
                anyFailed = true;
                JobsRunResult? timedOut = context.RecordNamedPackageFailure(
                    package.Id,
                    exitCode: -1,
                    $"{package.Id}: {ex.Message}");
                if (timedOut is not null)
                {
                    return timedOut.Value;
                }

                continue;
            }

            if (IsWingetInstallSuccess(started.ExitCode))
            {
                continue;
            }

            anyFailed = true;
            string? tail = TryReadLogTail(logPath);
            string message = string.IsNullOrWhiteSpace(tail)
                ? $"{package.Id} exited {started.ExitCode}."
                : $"{package.Id} exited {started.ExitCode}. {tail}";
            JobsRunResult? failed = context.RecordNamedPackageFailure(package.Id, started.ExitCode, message);
            if (failed is not null)
            {
                return failed;
            }
        }

        if (!anyFailed && context.Job.NeedsReboot)
        {
            return context.RequestReboot();
        }

        return null;
    }

    private static string WingetLogPath(string packageId)
    {
        string dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "WinMint",
            "evidence");
        Directory.CreateDirectory(dir);
        string safe = string.Concat(packageId.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch));
        return Path.Combine(dir, $"winget-{safe}.log");
    }

    internal static string? TryReadLogTail(string path, int maxChars = 1200)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        using StreamReader reader = new(path, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        string text = reader.ReadToEnd().Trim();
        if (text.Length == 0)
        {
            return null;
        }

        return text.Length <= maxChars ? text : text[^maxChars..];
    }
}
