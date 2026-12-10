using System.Text.Json.Serialization;

namespace WinMint.Orchestrator;

internal sealed class PackageCatalogFile
{
    [JsonPropertyName("tools")]
    public Dictionary<string, PackageToolFile>? Tools { get; set; }

    [JsonPropertyName("wslDistros")]
    public Dictionary<string, WslDistroFile>? WslDistros { get; set; }
}

internal sealed class PackageToolFile
{
    [JsonPropertyName("displayName")]
    public string? DisplayName { get; set; }

    [JsonPropertyName("source")]
    public string Source { get; set; } = "";

    [JsonPropertyName("id")]
    public string? Id { get; set; }

    [JsonPropertyName("architectures")]
    public string[]? Architectures { get; set; }

    [JsonPropertyName("scoopBucket")]
    public string? ScoopBucket { get; set; }

    [JsonPropertyName("stub")]
    public bool Stub { get; set; }
}

internal sealed class WslDistroFile
{
    [JsonPropertyName("displayName")]
    public string? DisplayName { get; set; }

    [JsonPropertyName("installKind")]
    public string? InstallKind { get; set; }

    [JsonPropertyName("installId")]
    public string? InstallId { get; set; }

    [JsonPropertyName("repo")]
    public string? Repo { get; set; }

    [JsonPropertyName("assets")]
    public WslAssetsFile? Assets { get; set; }

    [JsonPropertyName("architectures")]
    public string[]? Architectures { get; set; }
}

internal sealed class WslAssetsFile
{
    [JsonPropertyName("arm64")]
    public string[]? Arm64 { get; set; }

    [JsonPropertyName("amd64")]
    public string[]? Amd64 { get; set; }
}

[JsonSerializable(typeof(PackageCatalogFile))]
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
internal sealed partial class PackageCatalogJsonContext : JsonSerializerContext;
