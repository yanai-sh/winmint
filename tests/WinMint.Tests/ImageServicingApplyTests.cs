using System.Text;
using System.Text.Json;

using WinMint.Contracts;
using WinMint.Orchestrator;

using static WinMint.Tests.ImageServicingTestFakes;

namespace WinMint.Tests;

public sealed class ImageServicingApplyTests
{
    [Fact]
    public async Task Apply_requires_output_iso_path()
    {
        BuildArtifacts plan = MinimalPlan();
        using TempDir work = new("winmint-s2");
        RecordingElevatedPlanRunner runner = new();
        ServicingRun run = new(
            SourceIsoPath: work.Combine("source.iso"),
            WorkDirectory: work.FullPath,
            OutputIsoPath: "");
        File.WriteAllText(run.SourceIsoPath, "iso-stub");

        Result<ImageEvidence, Failure> result = await ImageServicing.ApplyAsync(
            plan,
            run,
            runner,
            TestContext.Current.CancellationToken);

        Assert.False(result.IsOk);
        Assert.Equal("servicing.outputIso.missing", result.Error.Code);
    }

    [Fact]
    public async Task Apply_runs_stages_in_plan_order_with_shell_stamp_param()
    {
        BuildArtifacts plan = MinimalPlan();
        using TempDir work = new("winmint-s2");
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
        string planManifestPath = work.Combine(ServicingWorkspace.PlanManifestFileName);
        Assert.True(File.Exists(planManifestPath), "Materialize must write Work/manifest.json (requiresNetwork honesty)");
        using (JsonDocument planManifest = JsonDocument.Parse(File.ReadAllText(planManifestPath)))
        {
            Assert.True(planManifest.RootElement.TryGetProperty("requiresNetwork", out JsonElement reqNet));
            Assert.Equal(plan.Manifest.RequiresNetwork, reqNet.GetBoolean());
        }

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
            runner.Opcodes.ToArray());
        Assert.Contains(
            runner.Stages,
            s => s.Opcode == ServicingOpcode.StampOfflinePolicies
                && s.Parameters.TryGetValue(StageParams.PoliciesPath, out string? policiesPath)
                && policiesPath == work.Combine(ServicingWorkspace.PayloadDirectoryName, ServicingWorkspace.PoliciesFileName)
                && s.Parameters.TryGetValue(StageParams.MountDir, out string? polMount)
                && polMount == ImageServicing.HostMountDir
                && s.Parameters.TryGetValue(StageParams.WorkDirectory, out string? polWork)
                && polWork == work.FullPath);
        Assert.Contains(
            runner.Stages,
            s => s.Opcode == ServicingOpcode.EraseOfflineOneDrive
                && s.Parameters.TryGetValue(StageParams.MountDir, out string? odMount)
                && odMount == ImageServicing.HostMountDir);
        Assert.Contains(
            runner.Stages,
            s => s.Opcode == ServicingOpcode.StampOfflineDefaultUser
                && s.Parameters.TryGetValue(StageParams.DefaultUserPath, out string? defaultUserPath)
                && defaultUserPath == work.Combine(ServicingWorkspace.PayloadDirectoryName, ServicingWorkspace.DefaultUserFileName)
                && s.Parameters.TryGetValue(StageParams.MountDir, out string? duMount)
                && duMount == ImageServicing.HostMountDir);
        string defaultUserJson = File.ReadAllText(
            work.Combine(ServicingWorkspace.PayloadDirectoryName, ServicingWorkspace.DefaultUserFileName));
        Assert.Contains("AppsUseLightTheme", defaultUserJson, StringComparison.Ordinal);
        Assert.DoesNotContain("Policies", defaultUserJson, StringComparison.Ordinal);
        string policiesJson = File.ReadAllText(
            work.Combine(ServicingWorkspace.PayloadDirectoryName, ServicingWorkspace.PoliciesFileName));
        Assert.Contains("HideFirstRunExperience", policiesJson, StringComparison.Ordinal);
        Assert.Contains(
            runner.Stages,
            s => s.Opcode == ServicingOpcode.StampOfflineShell
                && s.Parameters.TryGetValue(StageParams.ShellTarget, out string? target)
                && !string.IsNullOrWhiteSpace(target));
        Assert.Contains(
            runner.Stages,
            s => s.Opcode == ServicingOpcode.ExportWim
                && s.Parameters.TryGetValue(StageParams.Lane, out string? lane)
                && lane == "Test"
                && s.Parameters.TryGetValue(StageParams.Compression, out string? compression)
                && compression == "fast"
                && s.Parameters.TryGetValue(StageParams.Cleanup, out string? cleanup)
                && cleanup == "skip");
        Assert.Contains(
            runner.Stages,
            s => s.Opcode == ServicingOpcode.MountInstallWim
                && !s.Parameters.ContainsKey("reuseMedia")
                && s.Parameters.TryGetValue(StageParams.WorkDirectory, out string? mountWork)
                && mountWork == work.FullPath);
        Assert.Contains(
            runner.Stages,
            s => s.Opcode == ServicingOpcode.ExportWim
                && s.Parameters.TryGetValue(StageParams.WorkDirectory, out string? exportWork)
                && exportWork == work.FullPath);
        Assert.False(string.IsNullOrWhiteSpace(result.Value.ShellStampTargetPath));
        Assert.Equal(ImageQualityLane.Test, result.Value.Lane);
        Assert.Equal(ImageServicing.ShellStampGuestPath, result.Value.ShellStampTargetPath);
        Assert.Equal(new string('a', 64), result.Value.Digests["outputIso.sha256"]);
        Assert.True(File.Exists(work.Combine("payload", "SetupComplete.cmd")));
        string stagedSetup = File.ReadAllText(work.Combine("payload", "SetupComplete.cmd"));
        string repoSetup = File.ReadAllText(
            Path.Combine(TestRepo.Root, "payload", "scripts", "SetupComplete.cmd"));
        Assert.Equal(repoSetup, stagedSetup);
        Assert.DoesNotContain("dism.exe", stagedSetup, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("wscript", stagedSetup, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("powershell", stagedSetup, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("start /min", stagedSetup, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Supervisor.exe", stagedSetup, StringComparison.Ordinal);
        Assert.Contains("--machine-setup", stagedSetup, StringComparison.Ordinal);
        Assert.True(File.Exists(work.Combine("payload", "bundle.json")));
        Assert.True(File.Exists(work.Combine("payload", "Supervisor.exe")));
        Assert.True(File.Exists(work.Combine("payload", "WinMintApply.exe")));
        Assert.True(File.Exists(work.Combine("payload", "fonts", "CascadiaMonoNF.ttf")));
        Assert.Equal(
            GuestChrome.TaskbarLayoutBaselineXml,
            File.ReadAllText(work.Combine("payload", ServicingWorkspace.LayoutModificationFileName)));
        string bundle = File.ReadAllText(work.Combine("payload", "bundle.json"));
        Assert.Contains(ImageServicing.BundleSchemaVersion, bundle, StringComparison.Ordinal);
        Assert.Contains("username", bundle, StringComparison.Ordinal);
        Assert.Contains("winmint", bundle, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Apply_policy_payload_json_round_trips_semicolon_pipe_and_tilde_in_data()
    {
        const string data = "semi;pipe|tilde~~~~end";
        BuildArtifacts plan = MinimalPlan() with
        {
            OfflinePolicies =
            [
                new OfflinePolicyRow(
                    "SOFTWARE",
                    @"Policies\WinMint\Punctuation",
                    "Example",
                    "REG_SZ",
                    data,
                    "edge"),
            ],
        };
        using TempDir work = new("winmint-s2");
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
        string policiesPath = work.Combine(
            ServicingWorkspace.PayloadDirectoryName,
            ServicingWorkspace.PoliciesFileName);
        Assert.True(File.Exists(policiesPath), "Materialize must write payload/policies.json");
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllBytes(policiesPath));
        JsonElement row = Assert.Single(doc.RootElement.EnumerateArray());
        Assert.Equal(data, row.GetProperty("data").GetString());
        Assert.Equal("policy.edge.Example", row.GetProperty("digest").GetString());
        Assert.Equal("edge", row.GetProperty("family").GetString());
        ServicingStage stage = Assert.Single(
            runner.Stages,
            s => s.Opcode == ServicingOpcode.StampOfflinePolicies);
        Assert.Equal(policiesPath, stage.Parameters[StageParams.PoliciesPath]);
        Assert.False(stage.Parameters.ContainsKey("policySpecs"));
    }

    [Fact]
    public async Task Apply_omits_reuseMedia_from_MountInstallWim()
    {
        BuildArtifacts plan = MinimalPlan();
        using TempDir work = new("winmint-s2");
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
        ServicingStage mount = Assert.Single(
            runner.Stages,
            s => s.Opcode == ServicingOpcode.MountInstallWim);
        Assert.False(mount.Parameters.ContainsKey("reuseMedia"));
        Assert.False(typeof(ServicingRun).GetProperty("ReuseMedia") is not null);
        Assert.False(typeof(StageParams).GetField("ReuseMedia") is not null);
        Assert.True(mount.Parameters.ContainsKey(StageParams.SourceIsoSha256));
        Assert.True(mount.Parameters.ContainsKey(StageParams.SourceIsoLength));
        Assert.Equal(
            PreparedMediaIdentity.CurrentSchema.ToString(System.Globalization.CultureInfo.InvariantCulture),
            mount.Parameters[StageParams.CacheSchema]);
        Assert.Equal(PreparedMediaIdentity.Root, mount.Parameters[StageParams.CacheRoot]);
    }

    [Fact]
    public async Task Apply_keeps_prepared_media_fields_off_typed_evidence()
    {
        BuildArtifacts plan = MinimalPlan();
        using TempDir work = new("winmint-s2");
        string outputIso = work.Combine("out.iso");
        File.WriteAllText(
            work.Combine("prepared-media.json"),
            JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["schemaVersion"] = ImageServicing.PreparedMediaAuditSchemaVersion,
                ["source.isoSha256"] = new string('b', 64),
                ["mediaCache.outcome"] = "hit",
                ["timings.mountMs"] = 4,
                ["mediaCache.previousMedia"] = work.Combine("media.previous-x"),
            }));
        RecordingElevatedPlanRunner runner = new();
        ServicingRun run = new(
            SourceIsoPath: work.Combine("source.iso"),
            WorkDirectory: work.FullPath,
            OutputIsoPath: outputIso);
        File.WriteAllText(run.SourceIsoPath, "iso-stub");

        Result<ImageEvidence, Failure> result = await ImageServicing.ApplyAsync(
            plan,
            run,
            runner,
            TestContext.Current.CancellationToken);

        Assert.True(result.IsOk, result.IsOk ? null : $"{result.Error.Code}: {result.Error.Message}");
        Assert.Equal(ImageQualityLane.Test, result.Value.Lane);
        Assert.False(result.Value.Digests.ContainsKey("source.isoSha256"));
        Assert.False(result.Value.Digests.ContainsKey("mediaCache.outcome"));
        Assert.Equal("hit", result.Value.PreparedMediaFields["mediaCache.outcome"]);
        Assert.False(result.Value.PreparedMediaFields.ContainsKey("mediaCache.previousMedia"));
        Assert.Equal(new string('a', 64), result.Value.Digests["outputIso.sha256"]);
    }

    [Fact]
    public async Task Apply_recreates_payload_before_writing_current_bundle()
    {
        BuildArtifacts plan = MinimalPlan();
        using TempDir work = new("winmint-s2");
        string leftover = work.Combine("payload", "from-run-a.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(leftover)!);
        File.WriteAllText(leftover, "run-a-only");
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
        Assert.False(File.Exists(leftover));
        Assert.True(File.Exists(work.Combine("payload", "bundle.json")));
        Assert.True(File.Exists(work.Combine("payload", "jobs.json")));
    }

    [Theory]
    [InlineData(ImageQualityLane.Test, "Test", "fast", "skip")]
    [InlineData(ImageQualityLane.Release, "Release", "max", "full")]
    public async Task Apply_accepts_materialized_export_contract(
        ImageQualityLane quality,
        string lane,
        string compression,
        string cleanup)
    {
        BuildArtifacts plan = MinimalPlan(quality);
        using TempDir work = new("winmint-s2");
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
        ServicingStage export = Assert.Single(
            runner.Stages,
            stage => stage.Opcode == ServicingOpcode.ExportWim);
        Assert.Equal(lane, export.Parameters[StageParams.Lane]);
        Assert.Equal(compression, export.Parameters[StageParams.Compression]);
        Assert.Equal(cleanup, export.Parameters[StageParams.Cleanup]);
        Assert.Equal(quality, result.Value.Lane);
    }

    [Fact]
    public async Task Apply_preserves_workdir_on_runner_failure()
    {
        BuildArtifacts plan = MinimalPlan();
        using TempDir work = new("winmint-s2");
        FailingElevatedPlanRunner runner = new();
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

        Assert.False(result.IsOk);
        Assert.True(Directory.Exists(work.FullPath));
        Assert.True(File.Exists(work.Combine("failure.json")));
        Assert.True(Directory.Exists(work.Combine("logs")));
    }

    [Fact]
    public async Task Apply_rejects_successful_runner_without_output_iso()
    {
        BuildArtifacts plan = MinimalPlan();
        using TempDir work = new("winmint-s2");
        ServicingRun run = new(
            SourceIsoPath: work.Combine("source.iso"),
            WorkDirectory: work.FullPath,
            OutputIsoPath: work.Combine("out.iso"));
        File.WriteAllText(run.SourceIsoPath, "iso-stub");

        Result<ImageEvidence, Failure> result = await ImageServicing.ApplyAsync(
            plan,
            run,
            new SuccessfulElevatedPlanRunner(),
            TestContext.Current.CancellationToken);

        Assert.False(result.IsOk);
        Assert.Equal("servicing.evidence.outputIso.missing", result.Error.Code);
    }

    [Fact]
    public async Task Apply_rejects_successful_runner_without_digest_sidecar()
    {
        BuildArtifacts plan = MinimalPlan();
        using TempDir work = new("winmint-s2");
        string outputIso = work.Combine("out.iso");
        ServicingRun run = new(
            SourceIsoPath: work.Combine("source.iso"),
            WorkDirectory: work.FullPath,
            OutputIsoPath: outputIso);
        File.WriteAllText(run.SourceIsoPath, "iso-stub");
        File.WriteAllText(outputIso, "fake-iso");

        Result<ImageEvidence, Failure> result = await ImageServicing.ApplyAsync(
            plan,
            run,
            new SuccessfulElevatedPlanRunner(),
            TestContext.Current.CancellationToken);

        Assert.False(result.IsOk);
        Assert.Equal("servicing.evidence.digests.missing", result.Error.Code);
    }

    [Fact]
    public async Task Apply_rejects_usb_receipt_changed_after_digest()
    {
        BuildArtifacts plan = MinimalPlan(includeUsbMedia: true);
        using TempDir work = new("winmint-s2");
        ServicingRun run = new(
            SourceIsoPath: work.Combine("source.iso"),
            WorkDirectory: work.FullPath,
            OutputIsoPath: work.Combine("out.iso"));
        File.WriteAllText(run.SourceIsoPath, "iso-stub");

        Result<ImageEvidence, Failure> result = await ImageServicing.ApplyAsync(
            plan,
            run,
            new RecordingElevatedPlanRunner { CorruptUsbReceiptAfterDigest = true },
            TestContext.Current.CancellationToken);

        Assert.False(result.IsOk);
        Assert.Equal("servicing.evidence.digests.usbMedia", result.Error.Code);
    }

    private static BuildArtifacts MinimalPlan(
        ImageQualityLane quality = ImageQualityLane.Test,
        bool includeUsbMedia = false)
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
              }
            }
            """));
        Assert.True(parsed.IsOk);
        Result<HostPlan, HostComposeError> host = HostCompile.PlanDocument(
            parsed.Value,
            new HostComposeOptions(ImageQuality: quality, IncludeUsbMedia: includeUsbMedia));
        Assert.True(host.IsOk, host.IsOk ? null : $"{host.Error.Code}: {host.Error.Message}");
        return host.Value.Artifacts;
    }
}
