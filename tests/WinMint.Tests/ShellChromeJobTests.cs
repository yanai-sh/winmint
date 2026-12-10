using WinMint.Contracts;
using WinMint.Orchestrator;
using WinMint.Provisioning;

using static WinMint.Tests.ProvisioningSessionTestFakes;

namespace WinMint.Tests;

public sealed class ShellChromeJobTests
{
    [Fact]
    public void Plan_emits_shell_chrome_after_wsl()
    {
        Profile profile = new(
            new AccountProfile("winmint", "lab-only", RequireWifiDuringOobe: false),
            new DmaProfile(true, new DmaSettleTarget("en-GB", 242, "GMT Standard Time", true)),
            DebloatMode.Online,
            [],
            ["Anysphere.Cursor"],
            [],
            [],
            [],
            ["FedoraLinux"],
            [],
            [],
            []);

        Result<BuildArtifacts, Failure> result = BuildPlan.Plan(
            profile,
            new RunOptions { ImageArchitecture = "arm64" });

        Assert.True(result.IsOk, result.IsOk ? null : result.Error.Message);
        IReadOnlyList<ProvisionJob> jobs = result.Value.Jobs.Jobs;
        int lastWsl = jobs.ToList().FindLastIndex(j => j.Kind is ProvisionJobKind.Wsl or ProvisionJobKind.WslPlatform);
        int chrome = jobs.ToList().FindIndex(j => j.Id == "shell.chrome" && j.Kind == ProvisionJobKind.ShellChrome);
        Assert.True(lastWsl >= 0);
        Assert.True(chrome > lastWsl);
    }

    [Fact]
    public async Task Shell_chrome_records_request_and_emits_phase()
    {
        FakeGuestMachine guest = new();
        RecordingEvidenceSink evidence = new();
        ManualTimeProvider time = new();

        SessionResult result = await ProvisioningSession.RunShellAsync(
            Bundle(jobs: [new ProvisionJob("shell.chrome", ProvisionJobKind.ShellChrome)]),
            Env(guest, evidence, time: time),
            TestContext.Current.CancellationToken);

        Assert.Equal(SessionOutcome.Complete, result.Outcome);
        Assert.Equal(2, guest.ShellChromeRequests.Count);
        Assert.All(guest.ShellChromeRequests, r =>
        {
            Assert.False(r.FailOpen);
            Assert.False(r.RequireSelectedPins);
        });
        Assert.Contains("shell.chrome", evidence.Documents[^1].Phases);
        Assert.Contains("shell.chrome.live", evidence.Documents[^1].Phases);
    }

    [Fact]
    public async Task Shell_chrome_requires_selected_pins_when_package_strict()
    {
        FakeGuestMachine guest = new();
        RecordingEvidenceSink evidence = new();
        ManualTimeProvider time = new();

        SessionResult result = await ProvisioningSession.RunShellAsync(
            Bundle(jobs: [new ProvisionJob("shell.chrome", ProvisionJobKind.ShellChrome)]) with
            {
                PackageStrict = true,
            },
            Env(guest, evidence, time: time),
            TestContext.Current.CancellationToken);

        Assert.Equal(SessionOutcome.Complete, result.Outcome);
        Assert.Equal(2, guest.ShellChromeRequests.Count);
        Assert.All(guest.ShellChromeRequests, r =>
        {
            Assert.False(r.FailOpen);
            Assert.True(r.RequireSelectedPins);
        });
    }

    [Fact]
    public async Task Shell_chrome_fails_closed_when_apply_returns_false()
    {
        FakeGuestMachine guest = new()
        {
            ApplyShellChromeCallback = request => !request.FailOpen ? false : true,
        };
        RecordingEvidenceSink evidence = new();

        SessionResult result = await ProvisioningSession.RunShellAsync(
            BundleFastSettle(jobs: [new ProvisionJob("shell.chrome", ProvisionJobKind.ShellChrome)]),
            Env(guest, evidence),
            TestContext.Current.CancellationToken);

        Assert.Equal(SessionOutcome.Failed, result.Outcome);
        Assert.DoesNotContain("shell.chrome", evidence.Documents[^1].Phases);
    }

    [Fact]
    public async Task Fail_open_applies_baseline_chrome_and_stays_failed()
    {
        RecordingProcessHost processes = new()
        {
            OnRun = static (file, args) =>
            {
                if (file.Equals("wsl.exe", StringComparison.OrdinalIgnoreCase)
                    && args is ["--install", "--no-distribution"])
                {
                    return new ProcessStartResult(1);
                }

                return new ProcessStartResult(0);
            },
        };
        RecordingEvidenceSink evidence = new();
        FakeGuestMachine guest = new()
        {
            Processes = processes,
            IsWslPlatformReadyCallback = static () => false,
            IsHypervisorGuestCallback = static () => false,
            ApplyShellChromeCallback = static _ =>
                throw new InvalidOperationException("simulated chrome failure"),
        };

        SessionResult result = await ProvisioningSession.RunShellAsync(
            BundleFastSettle(jobs: [new ProvisionJob("wsl.platform", ProvisionJobKind.WslPlatform)]),
            Env(guest, evidence),
            TestContext.Current.CancellationToken);

        Assert.Equal(SessionOutcome.Failed, result.Outcome);
        ShellChromeRequest request = Assert.Single(guest.ShellChromeRequests);
        Assert.True(request.FailOpen);
        Assert.Empty(request.SelectedWingetIds);
        Assert.DoesNotContain("shell.chrome", evidence.Documents[^1].Phases);
    }

    [Fact]
    public void Import_file_cursor_and_zen_reach_selected_winget_ids()
    {
        string dir = Path.Combine(Path.GetTempPath(), "winmint-chrome-import-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string importPath = Path.Combine(dir, "winget-import.json");
        try
        {
            File.WriteAllText(
                importPath,
                """
                {
                  "Sources": [
                    {
                      "Packages": [
                        { "PackageIdentifier": "Git.Git" },
                        { "PackageIdentifier": "Anysphere.Cursor" },
                        { "PackageIdentifier": "Zen-Team.Zen-Browser" }
                      ]
                    }
                  ]
                }
                """);

            IReadOnlyList<string> ids = ProvisioningJobRunner.CollectSelectedWingetIds(
                [new ProvisionJob("winget.import", ProvisionJobKind.WingetImport)],
                importPath);

            Assert.Contains(PackageIds.Cursor, ids);
            Assert.Contains(PackageIds.ZenBrowser, ids);
            Assert.DoesNotContain("Git.Git", ids);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void ApplyPins_source_does_not_write_policies()
    {
        string chrome = File.ReadAllText(
            Path.Combine(TestRepo.Root, "src", "WinMint.Provisioning", "Win32", "Win32ShellChrome.cs"));
        string quiet = File.ReadAllText(
            Path.Combine(TestRepo.Root, "src", "WinMint.Provisioning", "Win32", "Win32WorkstationQuiet.cs"));
        Assert.DoesNotContain(@"Software\Policies\Microsoft\Windows\Explorer", chrome, StringComparison.Ordinal);
        Assert.DoesNotContain("ConfigureStartPins", chrome, StringComparison.Ordinal);
        Assert.DoesNotContain("DisableSearchBoxSuggestions", quiet, StringComparison.Ordinal);
        Assert.Contains("LayoutModification.xml", chrome, StringComparison.Ordinal);
        Assert.Contains("DisableDesktopSpotlight", chrome, StringComparison.Ordinal);
        Assert.Contains("ApplyTaskbarChrome", chrome, StringComparison.Ordinal);
        Assert.Contains("Taskband", chrome, StringComparison.Ordinal);
        Assert.Contains("VerifyFinalChrome", chrome, StringComparison.Ordinal);
        Assert.Contains("taskbar.LiveOnly", chrome, StringComparison.Ordinal);
        Assert.Contains("InvalidOperationException", chrome, StringComparison.Ordinal);
        Assert.Contains("UnauthorizedAccessException", quiet, StringComparison.Ordinal);
        Assert.Contains("LiveOnlyTaskbarExplorerAdvanced", quiet, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Shell_chrome_surfaces_step_prefixed_unauthorized()
    {
        FakeGuestMachine guest = new()
        {
            ApplyShellChromeCallback = static _ =>
                throw new InvalidOperationException(
                    "taskbar.LiveOnly: Attempted to perform an unauthorized operation."),
        };
        RecordingEvidenceSink evidence = new();

        SessionResult result = await ProvisioningSession.RunShellAsync(
            BundleFastSettle(jobs: [new ProvisionJob("shell.chrome", ProvisionJobKind.ShellChrome)]),
            Env(guest, evidence),
            TestContext.Current.CancellationToken);

        Assert.Equal(SessionOutcome.Failed, result.Outcome);
        Assert.Contains("taskbar.LiveOnly", result.FinalStatus.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Import_file_absent_does_not_select_cursor_or_zen()
    {
        IReadOnlyList<string> ids = ProvisioningJobRunner.CollectSelectedWingetIds(
            [new ProvisionJob("winget.import", ProvisionJobKind.WingetImport)],
            Path.Combine(Path.GetTempPath(), "winmint-missing-import-" + Guid.NewGuid().ToString("N") + ".json"));

        Assert.DoesNotContain(PackageIds.Cursor, ids);
        Assert.DoesNotContain(PackageIds.ZenBrowser, ids);
    }

    [Fact]
    public void Corrupt_import_file_throws_and_is_not_swallowed()
    {
        string dir = Path.Combine(Path.GetTempPath(), "winmint-chrome-badimport-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string importPath = Path.Combine(dir, "winget-import.json");
        try
        {
            File.WriteAllText(importPath, "{ not-json");

            Assert.ThrowsAny<System.Text.Json.JsonException>(() =>
                ProvisioningJobRunner.CollectSelectedWingetIds(
                    [new ProvisionJob("winget.import", ProvisionJobKind.WingetImport)],
                    importPath));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
