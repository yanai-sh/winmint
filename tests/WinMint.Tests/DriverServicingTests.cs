using System.Diagnostics;
using System.Text;

using WinMint.Orchestrator;

using static WinMint.Tests.ImageServicingTestFakes;

namespace WinMint.Tests;

/// <summary>Issue 63 — Surface Catalog driver injection at S2 (ImageServicing Materialize / Apply).</summary>
[Collection(ElevatedServicingPlanDefinition.Name)]
public sealed class DriverServicingTests
{
    [Fact]
    public async Task Apply_injects_mountDir_mediaDir_for_InjectDrivers_and_keeps_deviceId()
    {
        BuildArtifacts plan = PlanWithDrivers("surface-laptop-7");
        using TempDir work = new("winmint-s2-drv");
        RecordingElevatedPlanRunner runner = new();
        ServicingRun run = new(
            SourceIsoPath: work.Combine("source.iso"),
            WorkDirectory: work.FullPath,
            OutputIsoPath: work.Combine("out.iso"));
        File.WriteAllText(run.SourceIsoPath, "iso-stub");

        Result<ImageEvidence, Failure> result = await ImageServicing.ApplyAsync(
            plan,
            run,
            runner,
            TestContext.Current.CancellationToken);

        Assert.True(result.IsOk, result.IsOk ? null : $"{result.Error.Code}: {result.Error.Message}");
        ServicingStage inject = Assert.Single(
            runner.Stages,
            s => s.Opcode == ServicingOpcode.InjectDrivers);
        Assert.Equal("surface-laptop-7", inject.Parameters[StageParams.DeviceId]);
        Assert.Equal("Test", inject.Parameters[StageParams.Lane]);
        Assert.Equal("Boot", inject.Parameters[StageParams.InstallDriverSet]);
        Assert.Equal(ImageServicing.HostMountDir, inject.Parameters[StageParams.MountDir]);
        Assert.Equal(work.FullPath, inject.Parameters[StageParams.WorkDirectory]);
        Assert.True(inject.Parameters.ContainsKey(StageParams.MediaDir));
        Assert.DoesNotContain(
            ".ps1",
            string.Join('\0', inject.Parameters.Values),
            StringComparison.OrdinalIgnoreCase);

        IReadOnlyList<ServicingOpcode> opcodes = [.. runner.Opcodes];
        int injectAt = opcodes.ToList().IndexOf(ServicingOpcode.InjectDrivers);
        int policiesAt = opcodes.ToList().IndexOf(ServicingOpcode.StampOfflinePolicies);
        int payloadAt = opcodes.ToList().IndexOf(ServicingOpcode.StagePayload);
        Assert.True(policiesAt >= 0 && policiesAt < injectAt && injectAt < payloadAt);
    }

    [Fact]
    public void InvokeServicingPlan_merges_driver_side_digests_into_evidence()
    {
        using TempDir work = new("winmint-s2-drv-digests");
        string logs = work.Combine("logs");
        Directory.CreateDirectory(logs);
        string runPlan = PrepareSuccessfulServicingFinalizer(work.FullPath);
        File.WriteAllText(
            Path.Combine(logs, "digests.json"),
            """{"drivers.deviceId":"surface-laptop-7","drivers.includedCount":"12","drivers.excludedCount":"8"}""");

        ProcessStartInfo psi = new()
        {
            FileName = "pwsh",
            ArgumentList = { "-NoProfile", "-File", runPlan, "-WorkDirectory", work.FullPath },
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        psi.Environment["ProgramData"] = work.Combine("programdata");
        using Process p = Process.Start(psi) ?? throw new InvalidOperationException("pwsh failed to start");
        string stdout = p.StandardOutput.ReadToEnd();
        string stderr = p.StandardError.ReadToEnd();
        Assert.True(p.WaitForExit(60_000), "Invoke-ServicingPlan timed out");
        Assert.True(p.ExitCode == 0, $"exit={p.ExitCode}\nstdout={stdout}\nstderr={stderr}");

        string digestPath = work.Combine("logs", "digests.json");
        Assert.True(File.Exists(digestPath), "expected digests.json");
        string json = File.ReadAllText(digestPath);
        Assert.Contains("drivers.deviceId", json, StringComparison.Ordinal);
        Assert.Contains("surface-laptop-7", json, StringComparison.Ordinal);
        Assert.Contains("drivers.includedCount", json, StringComparison.Ordinal);
    }

    private static BuildArtifacts PlanWithDrivers(string deviceId)
    {
        Result<Profile, IReadOnlyList<DocumentError>> parsed = BuildPlan.TryParseProfile(Encoding.UTF8.GetBytes($$"""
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
              "drivers": {
                "source": "surfaceCatalog",
                "deviceId": "{{deviceId}}"
              }
            }
            """));
        Assert.True(parsed.IsOk, string.Join("; ", parsed.IsOk ? [] : parsed.Error.Select(i => i.Message)));
        Result<HostPlan, HostComposeError> host = HostCompile.PlanDocument(parsed.Value);
        Assert.True(host.IsOk, host.IsOk ? null : $"{host.Error.Code}: {host.Error.Message}");
        return host.Value.Artifacts;
    }
}
