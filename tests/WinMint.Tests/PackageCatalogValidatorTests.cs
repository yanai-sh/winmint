using System.Text;

using WinMint.Orchestrator;

namespace WinMint.Tests;

public sealed class PackageCatalogValidatorTests
{
    [Fact]
    public void Default_embedded_catalog_passes_validator()
    {
        IReadOnlyList<string> errors = PackageCatalog.Default.Validate();
        Assert.Empty(errors);
    }

    [Fact]
    public void Repo_packages_json_passes_validator()
    {
        string path = Path.Combine(TestRepo.Root, "config", "packages.json");
        Result<PackageCatalog, Failure> loaded = PackageCatalog.TryLoadFromFile(path);
        Assert.True(loaded.IsOk);
        IReadOnlyList<string> errors = loaded.Value.Validate();
        Assert.Empty(errors);
    }

    [Fact]
    public void Komorebi_and_whkd_are_official_winget_entries()
    {
        Assert.True(PackageCatalog.Default.TryGetToolByKey("komorebi", out PackageToolEntry? komorebi));
        Assert.Equal(PackageToolSource.Winget, komorebi!.Source);
        Assert.Equal("LGUG2Z.komorebi", komorebi.InstallId);
        Assert.True(PackageCatalog.Default.TryGetToolByKey("whkd", out PackageToolEntry? whkd));
        Assert.Equal(PackageToolSource.Winget, whkd!.Source);
        Assert.Equal("LGUG2Z.whkd", whkd.InstallId);
    }

    [Fact]
    public void Stub_tool_entry_parses_and_passes_validator()
    {
        byte[] json = Encoding.UTF8.GetBytes("""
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
        Assert.Empty(loaded.Value.Validate());
        Assert.True(loaded.Value.TryGetToolByKey("example-stub", out PackageToolEntry? stub));
        Assert.True(stub!.IsStub);
        Assert.Equal(PackageToolSource.Winget, stub.Source);
        Assert.Equal("Contoso.ExampleStub", stub.InstallId);
    }
}
