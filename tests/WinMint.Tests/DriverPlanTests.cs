using System.Text;

using WinMint.Orchestrator;

namespace WinMint.Tests;

/// <summary>Issue 63 — Surface Catalog driver injection at S1 (BuildPlan).</summary>
public sealed class DriverPlanTests
{
    [Fact]
    public void Plan_absent_drivers_emits_no_InjectDrivers_stage()
    {
        Profile profile = Parse(MinimalJson());

        Result<BuildArtifacts, Failure> result = BuildPlan.Plan(profile);

        Assert.True(result.IsOk);
        Assert.DoesNotContain(ServicingOpcode.InjectDrivers, result.Value.Stages);
        Assert.Null(result.Value.Drivers);
    }

    [Fact]
    public void Plan_unknown_deviceId_fails()
    {
        Profile profile = Parse(MinimalJson(deviceId: "not-a-real-device"));

        Result<BuildArtifacts, Failure> result = BuildPlan.Plan(profile);

        Assert.False(result.IsOk);
        Assert.Equal("drivers.deviceId.unknown", result.Error.Code);
    }

    [Fact]
    public void Plan_unknown_deviceId_outside_catalog_fails()
    {
        Profile profile = Parse(MinimalJson(deviceId: "surface-pro-11-snapdragon"));

        Result<BuildArtifacts, Failure> result = BuildPlan.Plan(profile);

        Assert.False(result.IsOk);
        Assert.Equal("drivers.deviceId.unknown", result.Error.Code);
    }

    [Fact]
    public void Plan_unknown_source_fails()
    {
        Profile profile = Parse(MinimalJson(source: "customMsi", deviceId: "surface-laptop-7"));

        Result<BuildArtifacts, Failure> result = BuildPlan.Plan(profile);

        Assert.False(result.IsOk);
        Assert.Equal("drivers.source.unsupported", result.Error.Code);
    }

    [Fact]
    public void Plan_surface_laptop_7_emits_StampOfflinePolicies_before_InjectDrivers()
    {
        Profile profile = Parse(MinimalJson(deviceId: "surface-laptop-7"));

        Result<BuildArtifacts, Failure> result = BuildPlan.Plan(profile);

        Assert.True(result.IsOk, result.IsOk ? null : $"{result.Error.Code}: {result.Error.Message}");
        Assert.Contains(ServicingOpcode.InjectDrivers, result.Value.Stages);
        Assert.NotNull(result.Value.Drivers);
        DriverInject inject = result.Value.Drivers!;
        Assert.Equal("surface-laptop-7", inject.DeviceId);
        Assert.Equal(
            "https://www.microsoft.com/en-us/download/details.aspx?id=106120",
            inject.DetailsUrl);
        Assert.DoesNotContain(".ps1", inject.ExpectedFileNameRegex, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("Boot", inject.InstallDriverSet);
        Assert.Equal(ImageQualityLane.Test, result.Value.Manifest.ImageQuality);

        IReadOnlyList<ServicingOpcode> opcodes = result.Value.Stages;
        int mountAt = opcodes.ToList().IndexOf(ServicingOpcode.MountInstallWim);
        int injectAt = opcodes.ToList().IndexOf(ServicingOpcode.InjectDrivers);
        int policiesAt = opcodes.ToList().IndexOf(ServicingOpcode.StampOfflinePolicies);
        int payloadAt = opcodes.ToList().IndexOf(ServicingOpcode.StagePayload);
        Assert.True(mountAt >= 0 && policiesAt > mountAt && policiesAt < injectAt && injectAt < payloadAt);
    }

    [Fact]
    public void Plan_usb_surface_laptop_7_uses_classified_drivers_on_the_test_lane()
    {
        Profile profile = Parse(MinimalJson(deviceId: "surface-laptop-7"));

        Result<BuildArtifacts, Failure> result = BuildPlan.Plan(
            profile,
            new RunOptions { IncludeUsbMedia = true });

        Assert.True(result.IsOk, result.IsOk ? null : $"{result.Error.Code}: {result.Error.Message}");
        Assert.Equal(ImageQualityLane.Test, result.Value.Manifest.ImageQuality);
        Assert.False(result.Value.PackageStrict);
        Assert.Equal("Classified", result.Value.Drivers!.InstallDriverSet);
        Assert.Contains(ServicingOpcode.PublishUsbMedia, result.Value.Stages);
    }

    [Fact]
    public void Plan_architecture_mismatch_fails_when_run_context_set()
    {
        Profile profile = Parse(MinimalJson(deviceId: "surface-laptop-7"));

        Result<BuildArtifacts, Failure> result = BuildPlan.Plan(
            profile,
            new RunOptions { ImageArchitecture = "amd64", PackageCatalog = TestCatalogs.WithAmd64() });

        Assert.False(result.IsOk);
        Assert.Equal("drivers.architecture.mismatch", result.Error.Code);
    }

    [Fact]
    public void Plan_windows_build_too_low_fails_when_run_context_set()
    {
        Profile profile = Parse(MinimalJson(deviceId: "surface-laptop-7"));

        Result<BuildArtifacts, Failure> result = BuildPlan.Plan(
            profile,
            new RunOptions { WindowsBuild = 22631 });

        Assert.False(result.IsOk);
        Assert.Equal("drivers.windowsBuild.tooLow", result.Error.Code);
    }

    [Fact]
    public void Plan_with_drivers_includes_DisableCoInstallers_in_policy_specs()
    {
        Profile profile = Parse(MinimalJson(deviceId: "surface-laptop-7"));

        Result<BuildArtifacts, Failure> result = BuildPlan.Plan(profile);

        Assert.True(result.IsOk);
        Assert.Contains(ServicingOpcode.StampOfflinePolicies, result.Value.Stages);
        Assert.Contains(
            result.Value.OfflinePolicies,
            static row => row.Name == "DisableCoInstallers");
    }

    [Fact]
    public void Plan_without_drivers_omits_DisableCoInstallers()
    {
        Profile profile = Parse(MinimalJson());

        Result<BuildArtifacts, Failure> result = BuildPlan.Plan(profile);

        Assert.True(result.IsOk);
        Assert.Contains(ServicingOpcode.StampOfflinePolicies, result.Value.Stages);
        Assert.DoesNotContain(
            result.Value.OfflinePolicies,
            static row => row.Name == "DisableCoInstallers");
    }

    private static string MinimalJson(string? source = null, string? deviceId = null)
    {
        string drivers = "";
        if (deviceId is not null)
        {
            string src = source ?? "surfaceCatalog";
            drivers = $$"""
                  ,
                  "drivers": {
                    "source": "{{src}}",
                    "deviceId": "{{deviceId}}"
                  }
                """;
        }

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
              }{{drivers}}
            }
            """;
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
