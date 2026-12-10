using System.Text;

using WinMint.Orchestrator;

namespace WinMint.Tests;

/// <summary>Synthetic catalogs for tests exercising non-default architecture planning.</summary>
internal static class TestCatalogs
{
    private static readonly Lazy<PackageCatalog> s_withAmd64 = new(BuildWithAmd64);

    internal static PackageCatalog WithAmd64() => s_withAmd64.Value;

    private static PackageCatalog BuildWithAmd64()
    {
        string path = Path.Combine(TestRepo.Root, "config", "packages.json");
        string json = File.ReadAllText(path)
            .Replace("[\"arm64\"]", "[\"arm64\", \"amd64\"]", StringComparison.Ordinal);
        Result<PackageCatalog, Failure> loaded = PackageCatalog.TryLoadFromJson(Encoding.UTF8.GetBytes(json));
        Assert.True(loaded.IsOk, loaded.IsOk ? null : loaded.Error.Message);
        return loaded.Value;
    }
}
