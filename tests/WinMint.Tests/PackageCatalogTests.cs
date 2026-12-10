using WinMint.Contracts;
using WinMint.Orchestrator;

namespace WinMint.Tests;

public sealed class PackageCatalogTests
{
    [Fact]
    public void Default_catalog_resolves_zen_browser_chip_to_winget_id()
    {
        PackageCatalog catalog = PackageCatalog.Default;
        Result<PackageSelection, Failure> selection = catalog.ResolveToolKeys(["zen-browser"]);
        Assert.True(selection.IsOk);
        Assert.Equal("Zen-Team.Zen-Browser", Assert.Single(selection.Value.WingetInstallIds));
    }

    [Fact]
    public void Stub_tool_entry_loads_and_is_excluded_from_prove_set()
    {
        byte[] json = System.Text.Encoding.UTF8.GetBytes("""
            {
              "tools": {
                "example-stub": {
                  "displayName": "Example Stub",
                  "source": "winget",
                  "id": "Contoso.ExampleStub",
                  "stub": true,
                  "architectures": ["arm64"]
                }
              }
            }
            """);
        Result<PackageCatalog, Failure> loaded = PackageCatalog.TryLoadFromJson(json);
        Assert.True(loaded.IsOk, loaded.IsOk ? null : loaded.Error.Message);
        Assert.True(loaded.Value.TryGetToolByKey("example-stub", out PackageToolEntry? tool));
        Assert.Equal(PackageToolSource.Winget, tool!.Source);
        Assert.True(tool.IsStub);
        Assert.False(string.IsNullOrWhiteSpace(tool.InstallId));
        Assert.Empty(PackagesProof.BuildProveSet(loaded.Value, "arm64"));
    }

    [Fact]
    public void Default_catalog_resolves_desktop_tools_to_official_winget_ids()
    {
        Result<PackageSelection, Failure> selection = PackageCatalog.Default.ResolveToolKeys(["yasb", "komorebi", "whkd"]);
        Assert.True(selection.IsOk);
        Assert.Contains("AmN.yasb", selection.Value.WingetInstallIds);
        Assert.Contains("LGUG2Z.komorebi", selection.Value.WingetInstallIds);
        Assert.Contains("LGUG2Z.whkd", selection.Value.WingetInstallIds);
        Assert.Empty(selection.Value.ScoopInstallIds);
    }

    [Fact]
    public void ResolveToolKeys_unknown_key_returns_failure()
    {
        Result<PackageSelection, Failure> result = PackageCatalog.Default.ResolveToolKeys(["not-a-real-chip"]);
        Assert.False(result.IsOk);
        Assert.Equal("packages.catalog.unknown", result.Error.Code);
    }

    [Fact]
    public void ResolveWslTokens_unknown_token_returns_failure()
    {
        Result<IReadOnlyList<string>, Failure> result = PackageCatalog.Default.ResolveWslTokens(["NotADistro"]);
        Assert.False(result.IsOk);
        Assert.Equal("packages.catalog.unknown", result.Error.Code);
    }

    [Fact]
    public void Plan_fails_closed_on_unknown_winget_id()
    {
        Profile profile = LabProfile(winget: ["Not.In.Catalog"]);
        Result<BuildArtifacts, Failure> result = BuildPlan.Plan(profile);
        Assert.False(result.IsOk);
        Assert.Equal("packages.catalog.unknown", result.Error.Code);
    }

    [Fact]
    public void Plan_fails_closed_when_tool_does_not_support_amd64()
    {
        PackageCatalog catalog = CatalogWithArchitectures(
            "\"id\": \"Anysphere.Cursor\"",
            "[\"arm64\"]");
        Profile profile = LabProfile(winget: ["Anysphere.Cursor"]);

        Result<BuildArtifacts, Failure> result = BuildPlan.Plan(
            profile,
            new RunOptions { ImageArchitecture = "amd64", PackageCatalog = catalog });

        Assert.False(result.IsOk);
        Assert.Equal("packages.catalog.unsupportedArch", result.Error.Code);
        Assert.Equal(
            "Cursor (Anysphere.Cursor) does not support amd64 in the package catalog.",
            result.Error.Message);
    }

    [Fact]
    public void Plan_fails_closed_when_wsl_distro_does_not_support_amd64()
    {
        PackageCatalog catalog = CatalogWithArchitectures(
            "\"installId\": \"Ubuntu\"",
            "[\"arm64\"]");
        Profile profile = LabProfile() with { WslDistros = ["Ubuntu"] };

        Result<BuildArtifacts, Failure> result = BuildPlan.Plan(
            profile,
            new RunOptions { ImageArchitecture = "amd64", PackageCatalog = catalog });

        Assert.False(result.IsOk);
        Assert.Equal("packages.catalog.unsupportedArch", result.Error.Code);
        Assert.Equal(
            "Ubuntu (Ubuntu) does not support amd64 in the WSL catalog.",
            result.Error.Message);
    }

    [Fact]
    public void Plan_emits_winget_arch_arm64_on_arm64_image()
    {
        Profile profile = LabProfile(winget: ["Anysphere.Cursor"]);
        Result<BuildArtifacts, Failure> result = BuildPlan.Plan(
            profile,
            new RunOptions { ImageArchitecture = "arm64" });
        Assert.True(result.IsOk);
        Assert.NotNull(result.Value.WingetImportJson);
        Assert.Contains(result.Value.Jobs.Jobs, j => j.Kind == ProvisionJobKind.WingetImport);
        Assert.DoesNotContain(result.Value.Jobs.Jobs, j => j.Kind == ProvisionJobKind.Winget);
        Assert.DoesNotContain(result.Value.Jobs.Jobs, j => j.Kind == ProvisionJobKind.PackageAuditNative);
        using System.Text.Json.JsonDocument doc = System.Text.Json.JsonDocument.Parse(result.Value.WingetImportJson);
        System.Text.Json.JsonElement pkg = doc.RootElement.GetProperty("Sources")[0].GetProperty("Packages")[0];
        Assert.Equal("--architecture arm64", pkg.GetProperty("InitialOverrideArguments").GetString());
    }

    [Fact]
    public void Catalog_maps_curated_cursor_and_fedora_keys()
    {
        Result<PackageSelection, Failure> tools = PackageCatalog.Default.ResolveToolKeys(["cursor"]);
        Result<IReadOnlyList<string>, Failure> wsl =
            PackageCatalog.Default.ResolveWslTokens(["FedoraLinux"]);
        Assert.True(tools.IsOk);
        Assert.True(wsl.IsOk);
        Assert.Equal("Anysphere.Cursor", Assert.Single(tools.Value.WingetInstallIds));
        Assert.Equal("FedoraLinux", Assert.Single(wsl.Value));
        Assert.True(PackageCatalog.Default.TryGetWslByProfileToken("FedoraLinux", out WslDistroEntry? fedora));
        Assert.Equal("FedoraLinux-44", fedora.InstallId);
    }

    [Fact]
    public void Repo_packages_json_loads_and_matches_embedded_catalog()
    {
        string path = Path.Combine(TestRepo.Root, "config", "packages.json");
        Assert.True(File.Exists(path), $"Missing repo manifest: {path}");

        Result<PackageCatalog, Failure> diskLoad = PackageCatalog.TryLoadFromFile(path);
        Assert.True(diskLoad.IsOk);
        PackageCatalog fromDisk = diskLoad.Value;
        Result<PackageSelection, Failure> diskZen = fromDisk.ResolveToolKeys(["zen-browser"]);
        Result<PackageSelection, Failure> embeddedZen = PackageCatalog.Default.ResolveToolKeys(["zen-browser"]);
        Assert.True(diskZen.IsOk);
        Assert.True(embeddedZen.IsOk);
        Assert.Equal(embeddedZen.Value.WingetInstallIds, diskZen.Value.WingetInstallIds);
    }

    [Fact]
    public void Sl7_style_profile_plans_with_strict_native_audit_job()
    {
        Profile profile = LabProfile(winget: ["Anysphere.Cursor", "Zen-Team.Zen-Browser"]);

        Result<BuildArtifacts, Failure> result = BuildPlan.Plan(
            profile,
            new RunOptions { ImageArchitecture = "arm64", PackageAuditStrict = true });
        Assert.True(result.IsOk);
        ProvisionJob audit = Assert.Single(result.Value.Jobs.Jobs, j => j.Kind == ProvisionJobKind.PackageAuditNative);
        Assert.True(audit.AuditStrict);
        Assert.Contains(result.Value.Jobs.Jobs, j => j.Kind == ProvisionJobKind.WingetImport);
    }

    private static Profile LabProfile(IReadOnlyList<string>? winget = null) =>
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
            []);

    private static PackageCatalog CatalogWithArchitectures(string entryMarker, string architectures)
    {
        string path = Path.Combine(TestRepo.Root, "config", "packages.json");
        string json = File.ReadAllText(path)
            .Replace("[\"arm64\"]", "[\"arm64\", \"amd64\"]", StringComparison.Ordinal);
        int marker = json.IndexOf(entryMarker, StringComparison.Ordinal);
        int property = json.IndexOf("\"architectures\"", marker, StringComparison.Ordinal);
        int start = json.IndexOf('[', property);
        int end = json.IndexOf(']', start);
        Assert.True(marker >= 0 && property >= 0 && start >= 0 && end >= 0);
        string changed = string.Concat(json.AsSpan(0, start), architectures, json.AsSpan(end + 1));
        Result<PackageCatalog, Failure> loaded =
            PackageCatalog.TryLoadFromJson(System.Text.Encoding.UTF8.GetBytes(changed));
        Assert.True(loaded.IsOk, loaded.IsOk ? null : loaded.Error.Message);
        return loaded.Value;
    }

}
