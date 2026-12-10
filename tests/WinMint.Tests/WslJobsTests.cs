using System.Text;

using WinMint.Contracts;
using WinMint.Orchestrator;
using WinMint.Provisioning;

using static WinMint.Tests.ProvisioningSessionTestFakes;

namespace WinMint.Tests;

/// <summary>WSL jobs — Microsoft Dev Config platform → reboot → distro semantics.</summary>
public sealed class WslJobsTests
{
    [Fact]
    public void Plan_emits_wsl_platform_before_distro_jobs()
    {
        Profile profile = Parse(MinimalJson(wsl: ["Ubuntu"]));

        Result<BuildArtifacts, Failure> result = BuildPlan.Plan(profile);

        Assert.True(result.IsOk);
        ProvisionJob[] wslJobs = [.. result.Value.Jobs.Jobs.Where(j => j.Kind is ProvisionJobKind.Wsl or ProvisionJobKind.WslPlatform)];
        Assert.Equal(2, wslJobs.Length);
        Assert.Equal(ProvisionJobKind.WslPlatform, wslJobs[0].Kind);
        Assert.Equal("wsl.platform", wslJobs[0].Id);
        Assert.Equal(ProvisionJobKind.Wsl, wslJobs[1].Kind);
        Assert.Equal("wsl.Ubuntu", wslJobs[1].Id);
        Assert.Equal("Ubuntu", wslJobs[1].PackageId);
        Assert.Equal(WslInstallKind.Store, wslJobs[1].WslInstallKind);
        Assert.False(wslJobs[1].NeedsReboot);
    }

    [Fact]
    public void Plan_fedora_wsl_emits_store_install_id()
    {
        Profile profile = Parse(MinimalJson(wsl: ["FedoraLinux"]));

        Result<BuildArtifacts, Failure> result = BuildPlan.Plan(profile);

        Assert.True(result.IsOk);
        ProvisionJob fedora = Assert.Single(result.Value.Jobs.Jobs, j => j.Kind == ProvisionJobKind.Wsl);
        Assert.Equal("wsl.FedoraLinux-44", fedora.Id);
        Assert.Equal("FedoraLinux-44", fedora.PackageId);
        Assert.Equal(WslInstallKind.Store, fedora.WslInstallKind);
    }

    [Fact]
    public void Plan_nixos_wsl_emits_fromFile_metadata()
    {
        Profile profile = Parse(MinimalJson(wsl: ["NixOS-WSL"]));

        Result<BuildArtifacts, Failure> result = BuildPlan.Plan(profile);

        Assert.True(result.IsOk);
        Assert.Contains(result.Value.Jobs.Jobs, j => j.Kind == ProvisionJobKind.WslPlatform);
        ProvisionJob nix = Assert.Single(result.Value.Jobs.Jobs, j => j.Kind == ProvisionJobKind.Wsl);
        Assert.Equal("NixOS", nix.PackageId);
        Assert.Equal(WslInstallKind.FromFile, nix.WslInstallKind);
        Assert.Equal("nix-community/NixOS-WSL", nix.WslFromFileRepo);
        Assert.Contains("nixos.aarch64.wsl", nix.WslFromFileAssetNames!);
    }

    [Fact]
    public void Plan_wslNeedsReboot_subset_emits_needsReboot()
    {
        Profile profile = Parse(MinimalJson(wsl: ["Ubuntu"], wslNeedsReboot: ["Ubuntu"]));

        Result<BuildArtifacts, Failure> result = BuildPlan.Plan(profile);

        Assert.True(result.IsOk);
        Assert.True(Assert.Single(result.Value.Jobs.Jobs, j => j.Kind == ProvisionJobKind.Wsl).NeedsReboot);
    }

    [Fact]
    public void Plan_wslNeedsReboot_id_not_in_wsl_fails_closed()
    {
        Profile profile = Parse(MinimalJson(wsl: ["Ubuntu"], wslNeedsReboot: ["Debian"]));

        Result<BuildArtifacts, Failure> result = BuildPlan.Plan(profile);

        Assert.False(result.IsOk);
        Assert.Equal("packages.wslNeedsReboot.unknown", result.Error.Code);
    }

    [Fact]
    public void Plan_archlinuxarm_wsl_emits_fromFile_metadata_on_arm64()
    {
        Profile profile = Parse(MinimalJson(wsl: ["archlinuxarm-wsl"]));

        Result<BuildArtifacts, Failure> result = BuildPlan.Plan(
            profile,
            new RunOptions { ImageArchitecture = "arm64" });

        Assert.True(result.IsOk);
        ProvisionJob arch = Assert.Single(result.Value.Jobs.Jobs, j => j.Kind == ProvisionJobKind.Wsl);
        Assert.Equal("archlinuxarm", arch.PackageId);
        Assert.Equal(WslInstallKind.FromFile, arch.WslInstallKind);
        Assert.Equal("artiga033/archlinuxarm-wsl", arch.WslFromFileRepo);
        Assert.Contains("archlinuxarm-aarch64", arch.WslFromFileAssetNames!);
    }

    [Fact]
    public void Plan_archlinuxarm_wsl_rejects_amd64_image()
    {
        Profile profile = Parse(MinimalJson(wsl: ["archlinuxarm-wsl"]));

        Result<BuildArtifacts, Failure> result = BuildPlan.Plan(
            profile,
            new RunOptions { ImageArchitecture = "amd64" });

        Assert.False(result.IsOk);
        Assert.Equal("packages.catalog.unsupportedArch", result.Error.Code);
    }

    [Fact]
    public void Curated_wsl_chips_are_fedora_ubuntu_arch_nixos()
    {
        string[] keys = [.. CuratedPackageChips.Wsl.Select(c => c.Key)];
        Assert.Equal(["FedoraLinux", "Ubuntu", "archlinuxarm-wsl", "NixOS-WSL"], keys);
    }

    [Fact]
    public async Task Shell_wsl_platform_ready_skips_install()
    {
        RecordingProcessHost processes = new();
        RecordingEvidenceSink evidence = new();

        SessionResult result = await ProvisioningSession.RunShellAsync(
            Bundle(jobs: [new ProvisionJob("wsl.platform", ProvisionJobKind.WslPlatform)]),
            Env(processes, evidence, isWslPlatformReady: static () => true),
            TestContext.Current.CancellationToken);

        Assert.Equal(SessionOutcome.Complete, result.Outcome);
        Assert.DoesNotContain(
            processes.Starts,
            s => s.FileName.Equals("wsl.exe", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("jobs.wsl.platform.ready", evidence.Documents[^1].Phases);
    }

    [Fact]
    public async Task Shell_wsl_platform_missing_installs_and_reboots_on_3010()
    {
        RecordingProcessHost processes = new()
        {
            OnRun = static (file, args) =>
            {
                if (file.Equals("wsl.exe", StringComparison.OrdinalIgnoreCase)
                    && args is ["--install", "--no-distribution"])
                {
                    return new ProcessStartResult(3010);
                }

                return new ProcessStartResult(0);
            },
        };
        RecordingEvidenceSink evidence = new();
        RecordingCheckpoints checkpoints = new();

        SessionResult result = await ProvisioningSession.RunShellAsync(
            BundleFastSettle(jobs: [new ProvisionJob("wsl.platform", ProvisionJobKind.WslPlatform)]),
            Env(
                processes,
                evidence,
                checkpoints: checkpoints,
                isWslPlatformReady: static () => false,
                isHypervisorGuest: static () => false),
            TestContext.Current.CancellationToken);

        Assert.Equal(SessionOutcome.Reboot, result.Outcome);
        Assert.Equal("jobs.reboot", result.FinalStatus.Code);
        Assert.Equal("jobs:1", checkpoints.LastWritten!.Phase);
        Assert.Contains(
            processes.Starts,
            s => s.FileName.Equals("wsl.exe", StringComparison.OrdinalIgnoreCase)
                && s.Arguments is ["--install", "--no-distribution"]);
    }

    [Fact]
    public async Task Shell_wsl_platform_mocks_on_hypervisor_guest_and_skips_distro()
    {
        RecordingProcessHost processes = new();
        RecordingEvidenceSink evidence = new();
        FakeGuestMachine guest = new()
        {
            Processes = processes,
            IsWslPlatformReadyCallback = static () => false,
            IsHypervisorGuestCallback = static () => true,
        };

        SessionResult result = await ProvisioningSession.RunShellAsync(
            Bundle(jobs:
            [
                new ProvisionJob("wsl.platform", ProvisionJobKind.WslPlatform),
                new ProvisionJob("wsl.FedoraLinux-44", ProvisionJobKind.Wsl, PackageId: "FedoraLinux-44"),
            ]),
            Env(guest, evidence),
            TestContext.Current.CancellationToken);

        Assert.Equal(SessionOutcome.Complete, result.Outcome);
        Assert.DoesNotContain(processes.Starts, s => s.FileName.Equals("wsl.exe", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("jobs.wsl.platform.mocked", evidence.Documents[^1].Phases);
        Assert.Contains("jobs.wsl.FedoraLinux-44.mocked", evidence.Documents[^1].Phases);
        Assert.Equal(["FedoraLinux-44"], Assert.Single(guest.WslTerminalMockStages));
    }

    [Fact]
    public async Task Shell_wsl_store_install_exit_0_without_registration_fails_package_strict()
    {
        RecordingProcessHost processes = new() { ExitCode = 0 };
        RecordingEvidenceSink evidence = new();

        SessionResult result = await ProvisioningSession.RunShellAsync(
            Bundle(jobs:
            [
                new ProvisionJob(
                    "wsl.FedoraLinux-44",
                    ProvisionJobKind.Wsl,
                    PackageId: "FedoraLinux-44",
                    WslInstallKind: WslInstallKind.Store),
            ]) with
            { PackageStrict = true },
            Env(
                processes,
                evidence,
                suppressWslOobe: static () => { },
                isWslDistroRegistered: static _ => false),
            TestContext.Current.CancellationToken);

        Assert.Equal(SessionOutcome.Failed, result.Outcome);
        Assert.Equal("jobs.failed", result.FinalStatus.Code);
        Assert.Contains("not registered", result.FinalStatus.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Shell_wsl_store_install_omitted_kind_exit_0_without_registration_fails()
    {
        RecordingProcessHost processes = new() { ExitCode = 0 };
        RecordingEvidenceSink evidence = new();

        SessionResult result = await ProvisioningSession.RunShellAsync(
            Bundle(jobs:
            [
                new ProvisionJob(
                    "wsl.FedoraLinux-44",
                    ProvisionJobKind.Wsl,
                    PackageId: "FedoraLinux-44"),
            ]),
            Env(
                processes,
                evidence,
                suppressWslOobe: static () => { },
                isWslDistroRegistered: static _ => false),
            TestContext.Current.CancellationToken);

        Assert.Equal(SessionOutcome.Failed, result.Outcome);
        Assert.Equal("jobs.failed", result.FinalStatus.Code);
        Assert.Contains("not registered", result.FinalStatus.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("Ubuntu\r\n* FedoraLinux-44\r\n", "FedoraLinux-44", true)]
    [InlineData("Ubuntu\r\n", "FedoraLinux-44", false)]
    [InlineData("* FedoraLinux-44\r\n", "fedoralinux-44", true)]
    public void DistroListContainsInstallId_parses_wsl_list_q_output(
        string listOutput,
        string installId,
        bool expected)
    {
        Assert.Equal(expected, Win32WslPlatform.DistroListContainsInstallId(listOutput, installId));
    }

    [Fact]
    public async Task Shell_wsl_runs_install_distro_argv_and_suppresses_oobe()
    {
        RecordingProcessHost processes = new();
        RecordingEvidenceSink evidence = new();
        bool oobeSuppressed = false;

        SessionResult result = await ProvisioningSession.RunShellAsync(
            Bundle(jobs: [new ProvisionJob("wsl.Ubuntu", ProvisionJobKind.Wsl, PackageId: "Ubuntu")]),
            Env(
                processes,
                evidence,
                suppressWslOobe: () => oobeSuppressed = true),
            TestContext.Current.CancellationToken);

        Assert.Equal(SessionOutcome.Complete, result.Outcome);
        Assert.Equal("jobs.ok", result.FinalStatus.Code);
        Assert.True(oobeSuppressed);
        Assert.Contains(
            processes.Starts,
            s => s.FileName.Equals("wsl.exe", StringComparison.OrdinalIgnoreCase)
                && s.Arguments is ["--install", "-d", "Ubuntu", "--no-launch"]);
    }

    [Fact]
    public async Task Shell_wsl_fromFile_downloads_asset_and_installs_it()
    {
        RecordingProcessHost processes = new();
        RecordingEvidenceSink evidence = new();
        FakeAssetDownload download = new() { ResultPath = @"C:\Temp\nixos.wsl" };

        SessionResult result = await ProvisioningSession.RunShellAsync(
            Bundle(
                jobs:
                [
                    new ProvisionJob(
                        "wsl.NixOS",
                        ProvisionJobKind.Wsl,
                        PackageId: "NixOS",
                        WslInstallKind: WslInstallKind.FromFile,
                        WslFromFileRepo: "nix-community/NixOS-WSL",
                        WslFromFileAssetNames: ["nixos.aarch64.wsl"]),
                ]),
            Env(processes, evidence, assetDownload: download),
            TestContext.Current.CancellationToken);

        Assert.Equal(SessionOutcome.Complete, result.Outcome);
        (string repo, IReadOnlyList<string> names) = Assert.Single(download.Requests);
        Assert.Equal("nix-community/NixOS-WSL", repo);
        Assert.Equal(["nixos.aarch64.wsl"], names);
        Assert.Contains(
            processes.Starts,
            s => s.FileName.Equals("wsl.exe", StringComparison.OrdinalIgnoreCase)
                && s.Arguments is ["--install", "--from-file", @"C:\Temp\nixos.wsl", "--no-launch"]);
    }

    [Fact]
    public async Task Shell_wsl_fromFile_download_failure_fails_open()
    {
        RecordingProcessHost processes = new();
        FakeAssetDownload download = new()
        {
            Exception = new HttpRequestException("simulated download failure"),
        };

        SessionResult result = await ProvisioningSession.RunShellAsync(
            Bundle(
                jobs:
                [
                    new ProvisionJob(
                        "wsl.NixOS",
                        ProvisionJobKind.Wsl,
                        PackageId: "NixOS",
                        WslInstallKind: WslInstallKind.FromFile,
                        WslFromFileRepo: "nix-community/NixOS-WSL",
                        WslFromFileAssetNames: ["nixos.aarch64.wsl"]),
                ]),
            Env(processes, new NoopEvidence(), assetDownload: download),
            TestContext.Current.CancellationToken);

        Assert.Equal(SessionOutcome.Failed, result.Outcome);
        Assert.Equal("jobs.wsl.fromFileDownloadFailed", result.FinalStatus.Code);
        Assert.Empty(processes.Starts);
    }

    [Fact]
    public async Task Shell_wsl_distro_exit_3010_requests_reboot()
    {
        RecordingProcessHost processes = new()
        {
            OnRun = static (_, _) => new ProcessStartResult(3010),
        };
        RecordingEvidenceSink evidence = new();
        RecordingCheckpoints checkpoints = new();

        SessionResult result = await ProvisioningSession.RunShellAsync(
            BundleFastSettle(
                jobs: [new ProvisionJob("wsl.Ubuntu", ProvisionJobKind.Wsl, PackageId: "Ubuntu")]),
            Env(processes, evidence, checkpoints: checkpoints, suppressWslOobe: static () => { }),
            TestContext.Current.CancellationToken);

        Assert.Equal(SessionOutcome.Reboot, result.Outcome);
        Assert.Equal("jobs:1", checkpoints.LastWritten!.Phase);
    }

    private static Profile Parse(string json)
    {
        Result<Profile, IReadOnlyList<DocumentError>> parsed = BuildPlan.TryParseProfile(Encoding.UTF8.GetBytes(json));
        if (!parsed.IsOk)
        {
            Assert.Fail(string.Join("; ", parsed.Error.Select(i => $"{i.Code}: {i.Message}")));
        }

        return parsed.Value;
    }

    private static string MinimalJson(
        IReadOnlyList<string>? wsl = null,
        IReadOnlyList<string>? wslNeedsReboot = null)
    {
        List<string> fields = [];
        if (wsl is not null)
        {
            fields.Add($"\"wsl\": [{string.Join(",", wsl.Select(id => $"\"{id}\""))}]");
        }

        if (wslNeedsReboot is not null)
        {
            fields.Add(
                $"\"wslNeedsReboot\": [{string.Join(",", wslNeedsReboot.Select(id => $"\"{id}\""))}]");
        }

        string packagesBody = string.Join(",\n                ", fields);
        return $$"""
            {
              "schemaVersion": "winmint.profile/v1",
              "account": {
                "mode": "{{AccountProfile.LocalAutoLogonMode}}",
                "username": "winmint",
                "password": "lab-only"
              },
              "dma": {
                "enabled": true,
                "settle": {
                  "locale": "en-GB",
                  "geoId": 242,
                  "timeZoneId": "GMT Standard Time",
                  "locationServicesEnabled": true
                }
              },
              "packages": {
                {{packagesBody}}
              }
            }
            """;
    }
}
