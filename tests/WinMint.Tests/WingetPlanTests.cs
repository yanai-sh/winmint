using System.Text;

using WinMint.Contracts;
using WinMint.Orchestrator;
using WinMint.Provisioning;

namespace WinMint.Tests;

/// <summary>Ticket 16 — winget job at S1 (Plan), policy defaults, and install argument construction.</summary>
public sealed class WingetPlanTests
{
    [Fact]
    public void Plan_emits_winget_jobs_from_packages_winget()
    {
        Profile profile = Parse($$"""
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
                "winget": ["Anysphere.Cursor", "Microsoft.VisualStudioCode"]
              }
            }
            """);

        Result<BuildArtifacts, Failure> result = BuildPlan.Plan(
            profile,
            new RunOptions
            {
                ImageArchitecture = "amd64",
                IncludeSmokeStubs = true,
                PackageCatalog = TestCatalogs.WithAmd64(),
            });

        Assert.True(result.IsOk, result.IsOk ? null : result.Error.Code);
        IReadOnlyList<ProvisionJob> jobs = result.Value.Jobs.Jobs;
        Assert.Contains(jobs, j => j is { Kind: ProvisionJobKind.Stub, Id: "smoke.stub.ready" });
        Assert.Contains(jobs, j => j is { Kind: ProvisionJobKind.Stub, Id: "smoke.stub.complete" });
        ProvisionJob cursor = Assert.Single(jobs, j => j.Kind == ProvisionJobKind.Winget && j.PackageId == "Anysphere.Cursor");
        Assert.Equal("winget.Anysphere.Cursor", cursor.Id);
        ProvisionJob vscode = Assert.Single(jobs, j => j.Kind == ProvisionJobKind.Winget && j.PackageId == "Microsoft.VisualStudioCode");
        Assert.Equal("winget.Microsoft.VisualStudioCode", vscode.Id);
        Assert.Contains(jobs, j => j is { Kind: ProvisionJobKind.Winget, PackageId: "Git.Git" });
        Assert.Contains(jobs, j => j is { Kind: ProvisionJobKind.Winget, PackageId: "Microsoft.PowerShell" });
        Assert.Contains(jobs, j => j is { Kind: ProvisionJobKind.Winget, PackageId: "Microsoft.WindowsTerminal" });
        Assert.Contains(jobs, j => j is { Kind: ProvisionJobKind.Winget, PackageId: "Microsoft.Coreutils" });
        Assert.Contains(jobs, j => j is { Kind: ProvisionJobKind.Winget, PackageId: "Nilesoft.Shell" });
        Assert.Equal(7, jobs.Count(j => j.Kind == ProvisionJobKind.Winget));
    }

    [Fact]
    public void Plan_without_packages_still_emits_product_constant_winget()
    {
        Profile profile = Parse($$"""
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
              }
            }
            """);

        Result<BuildArtifacts, Failure> result = BuildPlan.Plan(profile);

        Assert.True(result.IsOk, result.IsOk ? null : result.Error.Code);
        Assert.Contains(result.Value.Jobs.Jobs, j => j.Kind == ProvisionJobKind.WingetImport);
        Assert.DoesNotContain(result.Value.Jobs.Jobs, j => j.Kind == ProvisionJobKind.Stub);
        Assert.Contains(result.Value.Jobs.Jobs, j => j.Kind == ProvisionJobKind.OneDriveUninstall);
        Assert.Contains(result.Value.Jobs.Jobs, j => j.Kind == ProvisionJobKind.ReservedStorageDisable);
        Assert.True(result.Value.Manifest.RequiresNetwork);
    }

    [Fact]
    public void Plan_wingetNeedsReboot_subset_sets_import_job_needsReboot()
    {
        Profile profile = Parse($$"""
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
                "winget": ["Anysphere.Cursor", "Microsoft.VisualStudioCode"],
                "wingetNeedsReboot": ["Anysphere.Cursor"]
              }
            }
            """);

        Result<BuildArtifacts, Failure> result = BuildPlan.Plan(profile);

        Assert.True(result.IsOk, result.IsOk ? null : result.Error.Code);
        ProvisionJob importJob = Assert.Single(result.Value.Jobs.Jobs, j => j.Kind == ProvisionJobKind.WingetImport);
        Assert.True(importJob.NeedsReboot);
    }

    [Fact]
    public void Plan_wingetNeedsReboot_subset_emits_needsReboot_on_matching_jobs()
    {
        Profile profile = Parse($$"""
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
                "winget": ["Anysphere.Cursor", "Microsoft.VisualStudioCode"],
                "wingetNeedsReboot": ["Anysphere.Cursor"]
              }
            }
            """);

        Result<BuildArtifacts, Failure> result = BuildPlan.Plan(
            profile,
            new RunOptions { ImageArchitecture = "amd64", PackageCatalog = TestCatalogs.WithAmd64() });

        Assert.True(result.IsOk, result.IsOk ? null : result.Error.Code);
        ProvisionJob cursor = Assert.Single(result.Value.Jobs.Jobs, j => j.PackageId == "Anysphere.Cursor");
        Assert.True(cursor.NeedsReboot);
        ProvisionJob vscode = Assert.Single(result.Value.Jobs.Jobs, j => j.PackageId == "Microsoft.VisualStudioCode");
        Assert.False(vscode.NeedsReboot);
    }

    [Fact]
    public void Plan_wingetNeedsReboot_id_not_in_winget_fails_closed()
    {
        Profile profile = Parse($$"""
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
                "winget": ["Anysphere.Cursor"],
                "wingetNeedsReboot": ["Microsoft.VisualStudioCode"]
              }
            }
            """);

        Result<BuildArtifacts, Failure> result = BuildPlan.Plan(profile);

        Assert.False(result.IsOk);
        Assert.Equal("packages.wingetNeedsReboot.unknown", result.Error.Code);
    }

    [Fact]
    public void SmokeDefaults_package_job_timeout_caps_winget_hangs()
    {
        // Official winget path for Nilesoft.Shell; timeout keeps one hung MSI from burning tenure.
        Assert.Equal(TimeSpan.FromMinutes(20), SessionPolicy.SmokeDefaults.PackageJobTimeout);
        Assert.Equal(TimeSpan.FromMinutes(150), SessionPolicy.SmokeDefaults.WallClockTimeout);
    }

    [Fact]
    public void Winget_install_arguments_are_silent_and_noninteractive()
    {
        string[] args = ProvisioningJobRunner.BuildWingetInstallArguments(
            "Nilesoft.Shell",
            "--architecture arm64",
            @"C:\evidence\winget-Nilesoft.Shell.log");

        Assert.Equal("install", args[0]);
        Assert.Contains("--id", args);
        Assert.Contains("Nilesoft.Shell", args);
        Assert.Contains("--silent", args);
        Assert.Contains("--disable-interactivity", args);
        Assert.Contains("--accept-package-agreements", args);
        Assert.Contains("--accept-source-agreements", args);
        Assert.Contains("--architecture", args);
        Assert.Contains("arm64", args);
    }

    [Fact]
    public void Winget_install_arguments_name_the_package_and_keep_a_log()
    {
        string[] args = ProvisioningJobRunner.BuildWingetInstallArguments(
            "Zen-Team.Zen-Browser",
            "--architecture arm64",
            @"C:\evidence\winget-Zen-Team.Zen-Browser.log");

        Assert.Contains("--id", args);
        Assert.Contains("Zen-Team.Zen-Browser", args);
        Assert.Contains("--log", args);
        Assert.Contains(@"C:\evidence\winget-Zen-Team.Zen-Browser.log", args);
        Assert.Contains("--architecture", args);
        Assert.Contains("arm64", args);
        Assert.DoesNotContain("import", args);
    }

    [Fact]
    public void Zen_audit_paths_include_the_user_programs_install()
    {
        string expected = Path.Combine(ShellChromeLayout.ZenUserInstallDirectory(), "zen.exe");
        Assert.Contains(expected, ProvisioningJobRunner.GuiBinaryPaths(PackageIds.ZenBrowser));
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
}
