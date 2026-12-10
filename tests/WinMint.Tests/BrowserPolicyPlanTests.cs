using System.Text.Json;

using WinMint.Contracts;
using WinMint.Orchestrator;

namespace WinMint.Tests;

public sealed class BrowserPolicyPlanTests
{
    [Fact]
    public void Plan_always_emits_edge_policy_stage_and_product_jobs()
    {
        Profile profile = Lab();

        Result<BuildArtifacts, Failure> result = BuildPlan.Plan(profile);
        Assert.True(result.IsOk, result.IsOk ? null : $"{result.Error.Code}: {result.Error.Message}");

        Assert.Contains(ServicingOpcode.StampOfflinePolicies, result.Value.Stages);
        string names = string.Join(' ', result.Value.OfflinePolicies.Select(static r => r.Name));
        Assert.Contains("HideFirstRunExperience", names, StringComparison.Ordinal);
        Assert.Contains("NewTabPageLocation", names, StringComparison.Ordinal);
        Assert.Contains("LongPathsEnabled", names, StringComparison.Ordinal);
        Assert.Contains("AllowNewsAndInterests", names, StringComparison.Ordinal);
        Assert.Contains("ConfigureStartPins", names, StringComparison.Ordinal);
        Assert.Contains("HideTaskViewButton", names, StringComparison.Ordinal);
        Assert.Contains("SearchOnTaskbarMode", names, StringComparison.Ordinal);
        Assert.Contains("ChatIcon", names, StringComparison.Ordinal);
        Assert.Contains("DisableSearchBoxSuggestions", names, StringComparison.Ordinal);
        Assert.Contains("DisableWindowsConsumerFeatures", names, StringComparison.Ordinal);
        Assert.Contains("DisableSoftLanding", names, StringComparison.Ordinal);
        Assert.Contains("AutoDownload", names, StringComparison.Ordinal);
        Assert.Contains("AllowDevelopmentWithoutDevLicense", names, StringComparison.Ordinal);
        Assert.Contains("DisableFileSyncNGSC", names, StringComparison.Ordinal);
        Assert.Contains("PreventNetworkTrafficPreUserSignIn", names, StringComparison.Ordinal);
        Assert.Contains("LayoutXMLPath", names, StringComparison.Ordinal);
        Assert.Contains("PreventDeviceMetadataFromNetwork", names, StringComparison.Ordinal);
        Assert.Contains("DisableWpbtExecution", names, StringComparison.Ordinal);
        Assert.DoesNotContain("HubsSidebarEnabled", names, StringComparison.Ordinal);
        Assert.DoesNotContain("TurnOffWindowsCopilot", names, StringComparison.Ordinal);
        Assert.DoesNotContain("BraveRewardsDisabled", names, StringComparison.Ordinal);
        Assert.DoesNotContain("fDenyTSConnections", names, StringComparison.Ordinal);

        Assert.Contains(result.Value.Jobs.Jobs, j => j.Kind == ProvisionJobKind.OneDriveUninstall);
        Assert.Contains(result.Value.Jobs.Jobs, j => j.Kind == ProvisionJobKind.ReservedStorageDisable);
        Assert.Contains(result.Value.Jobs.Jobs, j => j.Kind == ProvisionJobKind.WorkstationQuiet);
        Assert.DoesNotContain(result.Value.Jobs.Jobs, j => j.Kind == ProvisionJobKind.DohSet);

        Assert.Equal(
            [
                ServicingOpcode.MountInstallWim,
                ServicingOpcode.StampOfflinePolicies,
                ServicingOpcode.EraseOfflineOneDrive,
                ServicingOpcode.RemoveProvisionedAppx,
                ServicingOpcode.StagePayload,
                ServicingOpcode.StampOfflineDefaultUser,
                ServicingOpcode.StageOobeUnattend,
                ServicingOpcode.StampOfflineShell,
                ServicingOpcode.AddQualityUpdates,
                ServicingOpcode.PatchBootWimApply,
                ServicingOpcode.ExportWim,
                ServicingOpcode.BuildIso,
            ],
            result.Value.Stages);
    }

    [Fact]
    public void Plan_brave_winget_adds_brave_debloat_rows()
    {
        Result<BuildArtifacts, Failure> result = BuildPlan.Plan(Lab(winget: ["Brave.Brave"]));
        Assert.True(result.IsOk);
        Assert.True(result.IsOk);
        Assert.Contains(ServicingOpcode.StampOfflinePolicies, result.Value.Stages);
        string names = string.Join(' ', result.Value.OfflinePolicies.Select(static r => r.Name));
        Assert.Contains("BraveRewardsDisabled", names, StringComparison.Ordinal);
        Assert.Contains("BraveAIChatEnabled", names, StringComparison.Ordinal);
    }

    [Fact]
    public void Plan_doh_provider_emits_doh_job_with_resolved_params()
    {
        Result<BuildArtifacts, Failure> result =
            BuildPlan.Plan(Lab(policies: new PoliciesProfile(DohProvider: "cloudflare")));
        Assert.True(result.IsOk);
        ProvisionJob job = Assert.Single(result.Value.Jobs.Jobs, j => j.Kind == ProvisionJobKind.DohSet);
        Assert.Equal("cloudflare", job.PackageId);
        Assert.Equal("1.1.1.1", job.DohPrimary);
        Assert.Equal("1.0.0.1", job.DohSecondary);
        Assert.Equal("https://cloudflare-dns.com/dns-query", job.DohTemplate);

        using JsonDocument doc = JsonDocument.Parse(JobsWire.Write(result.Value.Jobs.Jobs));
        JsonElement dumped = Assert.Single(
            doc.RootElement.GetProperty("jobs").EnumerateArray(),
            e => e.GetProperty("kind").GetString() == "doh.set");
        Assert.Equal("1.1.1.1", dumped.GetProperty("dohPrimary").GetString());
        Assert.Equal("1.0.0.1", dumped.GetProperty("dohSecondary").GetString());
        Assert.Equal("https://cloudflare-dns.com/dns-query", dumped.GetProperty("dohTemplate").GetString());
    }

    [Fact]
    public void Serialize_doh_round_trips_without_keep_copilot()
    {
        Profile profile = Lab(policies: new PoliciesProfile(DohProvider: "quad9"));
        byte[] utf8 = BuildPlan.SerializeProfile(profile);
        using JsonDocument doc = JsonDocument.Parse(utf8);
        Assert.Equal("quad9", doc.RootElement.GetProperty("policies").GetProperty("dohProvider").GetString());
        Assert.False(doc.RootElement.GetProperty("policies").TryGetProperty("keepCopilot", out _));

        Result<Profile, IReadOnlyList<DocumentError>> parsed = BuildPlan.TryParseProfile(utf8);
        Assert.True(parsed.IsOk);
        Assert.Equal("quad9", parsed.Value.EffectivePolicies.DohProvider);
    }

    [Fact]
    public void Parse_ignores_legacy_keep_copilot_json()
    {
        byte[] utf8 = """
            {
              "schemaVersion": "winmint.profile/v1",
              "account": {
                "mode": "localAutoLogon",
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
              "policies": {
                "keepCopilot": true,
                "dohProvider": "google"
              }
            }
            """u8.ToArray();

        Result<Profile, IReadOnlyList<DocumentError>> parsed = BuildPlan.TryParseProfile(utf8);
        Assert.True(parsed.IsOk, parsed.IsOk ? null : parsed.Error[0].Message);
        Assert.Equal("google", parsed.Value.EffectivePolicies.DohProvider);
    }

    [Fact]
    public void Catalog_accepts_copilot_id()
    {
        Assert.Contains("Microsoft.Copilot", ProvisionedAppxCatalog.Ids);
    }

    private static Profile Lab(
        IReadOnlyList<string>? winget = null,
        PoliciesProfile? policies = null) =>
        new(
            new AccountProfile("winmint", "lab-only", RequireWifiDuringOobe: false),
            new DmaProfile(true, new DmaSettleTarget("en-GB", 242, "GMT Standard Time", true)),
            DebloatMode.Online,
            [],
            winget ?? [],
            [],
            [],
            [],
            [],
            [],
            [],
            [],
            policies);
}
