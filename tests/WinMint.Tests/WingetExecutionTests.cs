using WinMint.Contracts;
using WinMint.Provisioning;

using static WinMint.Tests.ProvisioningSessionTestFakes;

namespace WinMint.Tests;

/// <summary>Ticket 16 — winget job execution at S3 (FirstLogon / ProvisioningSession).</summary>
public sealed class WingetExecutionTests
{
    [Theory]
    [InlineData(ProvisionJobKind.WingetImport, -1978335189, true)]
    [InlineData(ProvisionJobKind.Winget, -1978335189, true)]
    [InlineData(ProvisionJobKind.WingetImport, 1603, false)]
    [InlineData(ProvisionJobKind.Winget, 1603, false)]
    public async Task Strict_winget_resume_continues_only_for_no_applicable_upgrade(
        ProvisionJobKind kind, int installedPackageExitCode, bool shouldContinue)
    {
        // Real retry returned APPINSTALLER_CLI_ERROR_UPDATE_NOT_APPLICABLE for installed MinGit.
        using TempDir dir = new("winmint-winget-resume");
        string importPath = dir.Combine("winget-import.json");
        File.WriteAllText(importPath,
            """{"Sources":[{"Packages":[{"PackageIdentifier":"Git.MinGit"},{"PackageIdentifier":"Microsoft.PowerShell"}]}]}""");
        RecordingProcessHost processes = new()
        {
            OnRun = (_, args) => new ProcessStartResult(args[2] == "Git.MinGit" ? installedPackageExitCode : 0),
        };
        RecordingEvidenceSink evidence = new();
        RecordingAppx appx = new() { WingetPath = @"C:\Tools\winget.exe" };
        ProvisionJob[] jobs = kind == ProvisionJobKind.WingetImport
            ? [new("winget.import", kind)]
            : [new("winget.Git.MinGit", kind, PackageId: "Git.MinGit"),
               new("winget.Microsoft.PowerShell", kind, PackageId: "Microsoft.PowerShell")];

        SessionResult result = await ProvisioningSession.RunShellAsync(
            BundleFastSettle(jobs) with { PackageStrict = true },
            Env(processes, evidence, appx: appx) with { GuestWingetImportPath = importPath },
            TestContext.Current.CancellationToken);

        Assert.Equal(shouldContinue ? SessionOutcome.Complete : SessionOutcome.Failed, result.Outcome);
        string[] expectedIds = shouldContinue ? ["Git.MinGit", "Microsoft.PowerShell"] : ["Git.MinGit"];
        Assert.Equal(expectedIds, processes.Starts.Select(start => start.Arguments[2]));
        Assert.Equal(result.Outcome.ToString(), evidence.Documents[^1].Outcome);
    }

    [Fact]
    public async Task Shell_winget_job_invokes_expected_argv()
    {
        RecordingProcessHost processes = new();
        RecordingEvidenceSink evidence = new();
        RecordingAppx appx = new() { WingetPath = @"C:\Tools\winget.exe" };

        SessionResult result = await ProvisioningSession.RunShellAsync(
            Bundle(jobs: [new ProvisionJob("winget.jqlang.jq", ProvisionJobKind.Winget, PackageId: "jqlang.jq", WingetArchitecture: "arm64")]),
            Env(processes, evidence, appx: appx),
            TestContext.Current.CancellationToken);

        Assert.Equal(SessionOutcome.Complete, result.Outcome);
        Assert.Equal("jobs.ok", result.FinalStatus.Code);
        Assert.Single(processes.Starts);
        Assert.Equal(appx.WingetPath, processes.Starts[0].FileName);
        Assert.Equal(
            [
                "install",
                "--id",
                "jqlang.jq",
                "--exact",
                "--silent",
                "--accept-package-agreements",
                "--accept-source-agreements",
                "--disable-interactivity",
                "--architecture",
                "arm64",
            ],
            processes.Starts[0].Arguments);
        Assert.Contains("jobs.ok", evidence.Documents[0].Phases);
    }

    [Fact]
    public async Task Shell_winget_job_fails_closed_when_Appx_missing()
    {
        RecordingProcessHost processes = new();
        RecordingEvidenceSink evidence = new();

        SessionResult result = await ProvisioningSession.RunShellAsync(
            Bundle(jobs: [new ProvisionJob("winget.jqlang.jq", ProvisionJobKind.Winget, PackageId: "jqlang.jq")]),
            Env(processes, evidence),
            TestContext.Current.CancellationToken);

        Assert.Equal(SessionOutcome.Failed, result.Outcome);
        Assert.Equal("jobs.failed", result.FinalStatus.Code);
        Assert.Contains("IAppxPackageManager", result.FinalStatus.Message);
        Assert.Empty(processes.Starts);
    }

    [Fact]
    public async Task Shell_winget_job_fails_closed_when_resolve_returns_null_and_strict()
    {
        RecordingProcessHost processes = new();
        RecordingEvidenceSink evidence = new();
        RecordingAppx appx = new() { WingetPath = null };

        SessionResult result = await ProvisioningSession.RunShellAsync(
            Bundle(jobs: [new ProvisionJob("winget.jqlang.jq", ProvisionJobKind.Winget, PackageId: "jqlang.jq")]) with { PackageStrict = true },
            Env(processes, evidence, appx: appx),
            TestContext.Current.CancellationToken);

        Assert.Equal(SessionOutcome.Failed, result.Outcome);
        Assert.Equal("jobs.winget.pathMissing", result.FinalStatus.Code);
        Assert.Empty(processes.Starts);
        Assert.Contains(ProvisioningSession.DesktopAppInstallerFamilyName, appx.RegisteredFamilyNames);
    }

    [Fact]
    public async Task Shell_winget_job_best_effort_when_resolve_returns_null()
    {
        RecordingProcessHost processes = new();
        RecordingEvidenceSink evidence = new();
        RecordingAppx appx = new() { WingetPath = null };

        SessionResult result = await ProvisioningSession.RunShellAsync(
            Bundle(jobs: [new ProvisionJob("winget.jqlang.jq", ProvisionJobKind.Winget, PackageId: "jqlang.jq")]),
            Env(processes, evidence, appx: appx),
            TestContext.Current.CancellationToken);

        Assert.Equal(SessionOutcome.Complete, result.Outcome);
        Assert.Empty(processes.Starts);
    }

    [Fact]
    public async Task Shell_nilesoft_winget_nudges_explorer_before_install()
    {
        // Official winget install → WiX MSI OnInstall: shell.exe -restart needs an explorer process.
        RecordingProcessHost processes = new();
        RecordingEvidenceSink evidence = new();
        RecordingAppx appx = new() { WingetPath = @"C:\Tools\winget.exe" };
        int explorerStarts = 0;
        bool explorerRunning = false;
        FakeGuestMachine guest = new()
        {
            Processes = processes,
            Appx = appx,
            IsExplorerProcessRunningCallback = () => explorerRunning,
            TryStartExplorerIfMissingCallback = () =>
            {
                explorerStarts++;
                explorerRunning = true;
            },
        };

        SessionResult result = await ProvisioningSession.RunShellAsync(
            Bundle(jobs: [new ProvisionJob(
                "winget.Nilesoft.Shell",
                ProvisionJobKind.Winget,
                PackageId: PackageIds.NilesoftShell)]),
            Env(guest, evidence),
            TestContext.Current.CancellationToken);

        Assert.Equal(SessionOutcome.Complete, result.Outcome);
        // Handoff also calls TryStartExplorerIfMissing after jobs.
        Assert.True(explorerStarts >= 1);
        Assert.Single(processes.Starts);
        Assert.Contains("--silent", processes.Starts[0].Arguments);
        Assert.Equal(PackageIds.NilesoftShell, processes.Starts[0].Arguments[2]);
        Assert.Contains("jobs.winget.Nilesoft.Shell.explorerNudge", evidence.Documents[0].Phases);
    }

    [Fact]
    public async Task Shell_nilesoft_winget_import_nudges_explorer_before_install()
    {
        // Same MSI OnInstall hang via WingetImport package list (not a discrete Winget job).
        using TempDir dir = new("winmint-winget-import");
        string importPath = dir.Combine("winget-import.json");
        File.WriteAllText(
            importPath,
            $$"""
            {
              "Sources": [
                {
                  "Packages": [
                    { "PackageIdentifier": "{{PackageIds.NilesoftShell}}" }
                  ]
                }
              ]
            }
            """);

        RecordingProcessHost processes = new();
        RecordingEvidenceSink evidence = new();
        RecordingAppx appx = new() { WingetPath = @"C:\Tools\winget.exe" };
        int explorerStarts = 0;
        bool explorerRunning = false;
        FakeGuestMachine guest = new()
        {
            Processes = processes,
            Appx = appx,
            IsExplorerProcessRunningCallback = () => explorerRunning,
            TryStartExplorerIfMissingCallback = () =>
            {
                explorerStarts++;
                explorerRunning = true;
            },
        };

        SessionResult result = await ProvisioningSession.RunShellAsync(
            Bundle(jobs: [new ProvisionJob("winget.import", ProvisionJobKind.WingetImport)]),
            Env(guest, evidence) with { GuestWingetImportPath = importPath },
            TestContext.Current.CancellationToken);

        Assert.Equal(SessionOutcome.Complete, result.Outcome);
        Assert.True(explorerStarts >= 1);
        Assert.Single(processes.Starts);
        Assert.Equal(PackageIds.NilesoftShell, processes.Starts[0].Arguments[2]);
        Assert.Contains($"jobs.winget.{PackageIds.NilesoftShell}.explorerNudge", evidence.Documents[0].Phases);
    }

    [Fact]
    public async Task EnsureExplorer_for_nilesoft_is_noop_when_explorer_already_runs()
    {
        int starts = 0;
        FakeGuestMachine guest = new()
        {
            IsExplorerProcessRunningCallback = static () => true,
            TryStartExplorerIfMissingCallback = () => starts++,
        };

        await ProvisioningJobRunner.EnsureExplorerForNilesoftMsiAsync(
            guest,
            TestContext.Current.CancellationToken);

        Assert.Equal(0, starts);
    }

    [Fact]
    public async Task Shell_winget_job_timeout_fail_opens_and_continues()
    {
        // Official winget install → WiX MSI OnInstall CA hang (Nilesoft): CancelAfter; !PackageStrict continues.
        RecordingProcessHost processes = new() { BlockUntilCancel = TimeSpan.FromSeconds(30) };
        RecordingEvidenceSink evidence = new();
        RecordingAppx appx = new() { WingetPath = @"C:\Tools\winget.exe" };
        ProvisioningBundle bundle = Bundle(
            jobs: [new ProvisionJob("winget.Nilesoft.Shell", ProvisionJobKind.Winget, PackageId: "Nilesoft.Shell")]) with
        {
            Policy = SessionPolicy.SmokeDefaults with { PackageJobTimeout = TimeSpan.FromMilliseconds(80) },
        };

        SessionResult result = await ProvisioningSession.RunShellAsync(
            bundle,
            Env(processes, evidence, appx: appx),
            TestContext.Current.CancellationToken);

        Assert.Equal(SessionOutcome.Complete, result.Outcome);
        Assert.Equal("jobs.ok", result.FinalStatus.Code);
        Assert.Single(processes.Starts);
        Assert.Contains(
            evidence.PackageDocuments,
            d => d.Failures.Any(f => f.JobId == "winget.Nilesoft.Shell"
                && (f.Message?.Contains("timed out", StringComparison.OrdinalIgnoreCase) ?? false)));
    }

    [Fact]
    public async Task Shell_winget_job_aggregate_cancel_fail_opens_not_shell_crash()
    {
        // AOT Process.RunAsync cancel can surface AggregateException(TaskCanceledException).
        RecordingProcessHost processes = new()
        {
            OnRun = static (_, _) => throw new AggregateException(
                new TaskCanceledException("Process.RunAsync canceled.")),
        };
        RecordingEvidenceSink evidence = new();
        RecordingAppx appx = new() { WingetPath = @"C:\Tools\winget.exe" };
        ProvisioningBundle bundle = Bundle(
            jobs:
            [
                new ProvisionJob("winget.Nilesoft.Shell", ProvisionJobKind.Winget, PackageId: "Nilesoft.Shell"),
                new ProvisionJob("winget.jqlang.jq", ProvisionJobKind.Winget, PackageId: "jqlang.jq"),
            ]) with
        {
            Policy = SessionPolicy.SmokeDefaults with { PackageJobTimeout = TimeSpan.FromMinutes(20) },
        };

        SessionResult result = await ProvisioningSession.RunShellAsync(
            bundle,
            Env(processes, evidence, appx: appx),
            TestContext.Current.CancellationToken);

        Assert.Equal(SessionOutcome.Complete, result.Outcome);
        Assert.Equal("jobs.ok", result.FinalStatus.Code);
        Assert.Equal(2, processes.Starts.Count);
        Assert.Contains(
            evidence.PackageDocuments,
            d => d.Failures.Any(f => f.JobId == "winget.Nilesoft.Shell"
                && (f.Message?.Contains("timed out", StringComparison.OrdinalIgnoreCase) ?? false)));
    }

    [Fact]
    public async Task Shell_winget_job_timeout_fails_closed_when_strict()
    {
        RecordingProcessHost processes = new() { BlockUntilCancel = TimeSpan.FromSeconds(30) };
        RecordingEvidenceSink evidence = new();
        RecordingAppx appx = new() { WingetPath = @"C:\Tools\winget.exe" };
        ProvisioningBundle bundle = Bundle(
            jobs: [new ProvisionJob("winget.Nilesoft.Shell", ProvisionJobKind.Winget, PackageId: "Nilesoft.Shell")]) with
        {
            PackageStrict = true,
            Policy = SessionPolicy.SmokeDefaults with { PackageJobTimeout = TimeSpan.FromMilliseconds(80) },
        };

        SessionResult result = await ProvisioningSession.RunShellAsync(
            bundle,
            Env(processes, evidence, appx: appx),
            TestContext.Current.CancellationToken);

        Assert.Equal(SessionOutcome.Failed, result.Outcome);
        Assert.Equal("jobs.package.timeout", result.FinalStatus.Code);
        Assert.Single(processes.Starts);
    }

    [Theory]
    [InlineData(ProvisionJobKind.WingetImport)]
    [InlineData(ProvisionJobKind.Winget)]
    public async Task Shell_winget_registers_inbox_frameworks_best_effort_before_spawn(ProvisionJobKind kind)
    {
        // Real Win11 26300 ARM64 FirstLogon failed Microsoft.WindowsTerminal (0x8A150110 / 0x80070002):
        // Microsoft.UI.Xaml.2.8 was staged at a higher version than winget's manifest but unregistered for the user.
        using TempDir dir = new("winmint-winget-frameworks");
        string importPath = dir.Combine("winget-import.json");
        File.WriteAllText(importPath,
            """{"Sources":[{"Packages":[{"PackageIdentifier":"Microsoft.WindowsTerminal"}]}]}""");
        RecordingProcessHost processes = new();
        RecordingEvidenceSink evidence = new();
        RecordingAppx appx = new()
        {
            WingetPath = @"C:\Tools\winget.exe",
            OnRegisterFamily = family =>
                string.Equals(family, "Microsoft.VCLibs.140.00_8wekyb3d8bbwe", StringComparison.OrdinalIgnoreCase)
                    ? new InvalidOperationException("Not staged on this image.")
                    : null,
        };
        ProvisionJob[] jobs = kind == ProvisionJobKind.WingetImport
            ? [new("winget.import", kind)]
            : [new("winget.Microsoft.WindowsTerminal", kind, PackageId: "Microsoft.WindowsTerminal")];

        SessionResult result = await ProvisioningSession.RunShellAsync(
            BundleFastSettle(jobs) with { PackageStrict = true },
            Env(processes, evidence, appx: appx) with { GuestWingetImportPath = importPath },
            TestContext.Current.CancellationToken);

        Assert.Equal(SessionOutcome.Complete, result.Outcome);
        Assert.Contains(ProvisioningSession.DesktopAppInstallerFamilyName, appx.RegisteredFamilyNames);
        Assert.Contains("Microsoft.UI.Xaml.2.8_8wekyb3d8bbwe", appx.RegisteredFamilyNames);
        Assert.Contains("Microsoft.VCLibs.140.00_8wekyb3d8bbwe", appx.RegisteredFamilyNames);
        Assert.Single(processes.Starts);
    }

    [Fact]
    public async Task Shell_winget_still_fails_closed_when_app_installer_register_fails()
    {
        RecordingProcessHost processes = new();
        RecordingEvidenceSink evidence = new();
        RecordingAppx appx = new()
        {
            WingetPath = @"C:\Tools\winget.exe",
            OnRegisterFamily = family =>
                string.Equals(family, ProvisioningSession.DesktopAppInstallerFamilyName, StringComparison.OrdinalIgnoreCase)
                    ? new InvalidOperationException("App Installer registration failed.")
                    : null,
        };

        SessionResult result = await ProvisioningSession.RunShellAsync(
            BundleFastSettle([new("winget.Microsoft.WindowsTerminal", ProvisionJobKind.Winget, PackageId: "Microsoft.WindowsTerminal")]) with
            {
                PackageStrict = true,
            },
            Env(processes, evidence, appx: appx),
            TestContext.Current.CancellationToken);

        Assert.Equal(SessionOutcome.Failed, result.Outcome);
        Assert.Equal("jobs.winget.registerFailed", result.FinalStatus.Code);
        Assert.Empty(processes.Starts);
    }

    [Fact]
    public async Task Shell_winget_job_registers_app_installer_before_spawn()
    {
        RecordingProcessHost processes = new();
        RecordingEvidenceSink evidence = new();
        RecordingAppx appx = new()
        {
            WingetPath = @"C:\Program Files\WindowsApps\Microsoft.DesktopAppInstaller_1.0_arm64__8wekyb3d8bbwe\winget.exe",
        };

        SessionResult result = await ProvisioningSession.RunShellAsync(
            Bundle(jobs: [new ProvisionJob("winget.jqlang.jq", ProvisionJobKind.Winget, PackageId: "jqlang.jq")]),
            Env(processes, evidence, appx: appx),
            TestContext.Current.CancellationToken);

        Assert.Equal(SessionOutcome.Complete, result.Outcome);
        Assert.Contains(
            ProvisioningSession.DesktopAppInstallerFamilyName,
            appx.RegisteredFamilyNames);
        Assert.Single(processes.Starts);
        Assert.Equal(appx.WingetPath, processes.Starts[0].FileName);
    }

    [Fact]
    public async Task Shell_needsReboot_requests_os_reboot_after_checkpoint()
    {
        RecordingProcessHost processes = new();
        RecordingCheckpoints checkpoints = new();
        RecordingSystemReboot reboot = new();
        RecordingEvidenceSink evidence = new();

        SessionResult result = await ProvisioningSession.RunShellAsync(
            Bundle(jobs: [new ProvisionJob("smoke.stub.reboot", ProvisionJobKind.Stub, NeedsReboot: true)]),
            Env(processes, evidence, checkpoints, reboot),
            TestContext.Current.CancellationToken);

        Assert.Equal(SessionOutcome.Reboot, result.Outcome);
        Assert.Equal("jobs:1", checkpoints.LastWritten!.Phase);
        Assert.True(reboot.Requested);
        Assert.Equal("Reboot", evidence.Documents[0].Outcome);
    }

    [Fact]
    public async Task Medium_il_accepts_zen_only_when_the_exe_exists()
    {
        using TempDir dir = new("winmint-zen-test");
        string? downloadDir = null;
        try
        {
            RecordingProcessHost host = new()
            {
                OnRun = (_, args) =>
                {
                    int directory = args.ToList().FindIndex(a => a == "--download-directory");
                    if (directory >= 0 && directory + 1 < args.Count)
                    {
                        downloadDir = args[directory + 1];
                        File.WriteAllBytes(Path.Combine(downloadDir, "helper.exe"), [0x4D, 0x5A]);
                        File.WriteAllBytes(Path.Combine(downloadDir, "zen.installer-arm64.exe"), [0x4D, 0x5A]);
                    }

                    string? installArg = args.FirstOrDefault(a => a.StartsWith("/InstallDirectoryPath=", StringComparison.Ordinal));
                    if (installArg is not null)
                    {
                        string installDir = installArg["/InstallDirectoryPath=".Length..].Trim('"');
                        Directory.CreateDirectory(installDir);
                        File.WriteAllBytes(Path.Combine(installDir, "zen.exe"), [0x4D, 0x5A]);
                    }

                    return new ProcessStartResult(0);
                },
            };

            bool installed = await ProvisioningJobRunner.TryInstallZenUserAsync(
                host,
                "winget.exe",
                elevated: false,
                report: static _ => { },
                TestContext.Current.CancellationToken,
                dir.FullPath);

            Assert.True(installed);
            Assert.Contains(host.Starts, start => start.FileName.EndsWith("zen.installer-arm64.exe", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(host.Starts, start => start.FileName.EndsWith("helper.exe", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            if (downloadDir is not null && Directory.Exists(downloadDir))
            {
                Directory.Delete(downloadDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task Zen_exit_zero_without_the_exe_is_not_installed()
    {
        using TempDir dir = new("winmint-zen-test");
        string? downloadDir = null;
        try
        {
            RecordingProcessHost host = new()
            {
                OnRun = (_, args) =>
                {
                    int directory = args.ToList().FindIndex(a => a == "--download-directory");
                    if (directory >= 0 && directory + 1 < args.Count)
                    {
                        downloadDir = args[directory + 1];
                        File.WriteAllBytes(Path.Combine(downloadDir, "zen.installer-arm64.exe"), [0x4D, 0x5A]);
                    }

                    return new ProcessStartResult(0);
                },
            };

            bool installed = await ProvisioningJobRunner.TryInstallZenUserAsync(
                host,
                "winget.exe",
                elevated: false,
                report: static _ => { },
                TestContext.Current.CancellationToken,
                dir.FullPath);

            Assert.False(installed);
        }
        finally
        {
            if (downloadDir is not null && Directory.Exists(downloadDir))
            {
                Directory.Delete(downloadDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task Elevated_zen_stays_on_winget_install()
    {
        RecordingProcessHost host = new();
        bool installed = await ProvisioningJobRunner.TryInstallZenUserAsync(
            host,
            "winget.exe",
            elevated: true,
            report: static _ => { },
            TestContext.Current.CancellationToken,
            Path.GetTempPath());

        Assert.False(installed);
        Assert.Empty(host.Starts);
    }
}
