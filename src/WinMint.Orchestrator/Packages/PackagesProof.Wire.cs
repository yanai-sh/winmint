using System.Text.Json.Serialization;

namespace WinMint.Orchestrator;

internal sealed class PackagesProofFile
{
    [JsonPropertyName("schemaVersion")]
    public string? SchemaVersion { get; set; }

    [JsonPropertyName("architecture")]
    public string? Architecture { get; set; }

    [JsonPropertyName("catalogSha256")]
    public string? CatalogSha256 { get; set; }

    [JsonPropertyName("proveSetSha256")]
    public string? ProveSetSha256 { get; set; }

    [JsonPropertyName("provenAtUtc")]
    public DateTimeOffset? ProvenAtUtc { get; set; }

    [JsonPropertyName("host")]
    public PackagesProofHostFile? Host { get; set; }

    [JsonPropertyName("entries")]
    public List<PackagesProofEntryFile?>? Entries { get; set; }
}

internal sealed class PackagesProofEntryFile
{
    [JsonPropertyName("source")]
    public string? Source { get; set; }

    [JsonPropertyName("id")]
    public string? Id { get; set; }

    [JsonPropertyName("method")]
    public string? Method { get; set; }

    [JsonPropertyName("resolution")]
    public string? Resolution { get; set; }

    [JsonPropertyName("bucket")]
    public string? Bucket { get; set; }
}

internal sealed class PackagesProofHostFile
{
    private string? _processorArchitectureW6432;

    [JsonPropertyName("osArchitecture")]
    public string? OsArchitecture { get; set; }

    [JsonPropertyName("processArchitecture")]
    public string? ProcessArchitecture { get; set; }

    [JsonPropertyName("processorArchitecture")]
    public string? ProcessorArchitecture { get; set; }

    [JsonPropertyName("processorArchitectureW6432")]
    public string? ProcessorArchitectureW6432
    {
        get => _processorArchitectureW6432;
        set
        {
            _processorArchitectureW6432 = value;
            ProcessorArchitectureW6432Present = true;
        }
    }

    [JsonIgnore]
    public bool ProcessorArchitectureW6432Present { get; private set; }

    [JsonPropertyName("wingetVersion")]
    public string? WingetVersion { get; set; }
}

internal sealed class PackagesCheckRequestFile
{
    [JsonPropertyName("schemaVersion")]
    public string? SchemaVersion { get; set; }

    [JsonPropertyName("architecture")]
    public string? Architecture { get; set; }

    [JsonPropertyName("catalogSha256")]
    public string? CatalogSha256 { get; set; }

    [JsonPropertyName("entries")]
    public List<PackagesCheckEntryFile> Entries { get; set; } = [];
}

internal class PackagesCheckEntryFile
{
    [JsonPropertyName("source")]
    public string? Source { get; set; }

    [JsonPropertyName("id")]
    public string? Id { get; set; }

    [JsonPropertyName("bucket")]
    public string? Bucket { get; set; }
}

internal sealed class PackagesCheckOutcomeFile
{
    [JsonPropertyName("schemaVersion")]
    public string? SchemaVersion { get; set; }

    [JsonPropertyName("architecture")]
    public string? Architecture { get; set; }

    [JsonPropertyName("catalogSha256")]
    public string? CatalogSha256 { get; set; }

    [JsonPropertyName("host")]
    public PackagesCheckHostFile? Host { get; set; }

    [JsonPropertyName("completedAtUtc")]
    public DateTimeOffset? CompletedAtUtc { get; set; }

    [JsonPropertyName("fatalError")]
    public string? FatalError { get; set; }

    [JsonPropertyName("results")]
    public List<PackagesCheckResultFile?>? Results { get; set; }
}

internal sealed class PackagesCheckHostFile
{
    private string? _processorArchitectureW6432;

    [JsonPropertyName("osArchitecture")]
    public string? OsArchitecture { get; set; }

    [JsonPropertyName("processArchitecture")]
    public string? ProcessArchitecture { get; set; }

    [JsonPropertyName("processorArchitecture")]
    public string? ProcessorArchitecture { get; set; }

    [JsonPropertyName("processorArchitectureW6432")]
    public string? ProcessorArchitectureW6432
    {
        get => _processorArchitectureW6432;
        set
        {
            _processorArchitectureW6432 = value;
            ProcessorArchitectureW6432Present = true;
        }
    }

    [JsonIgnore]
    public bool ProcessorArchitectureW6432Present { get; private set; }

    [JsonPropertyName("wingetVersion")]
    public string? WingetVersion { get; set; }
}

internal sealed class PackagesCheckResultFile : PackagesCheckEntryFile
{
    [JsonPropertyName("succeeded")]
    public bool Succeeded { get; set; }

    [JsonPropertyName("method")]
    public string? Method { get; set; }

    [JsonPropertyName("resolution")]
    public string? Resolution { get; set; }

    [JsonPropertyName("error")]
    public string? Error { get; set; }
}

[JsonSerializable(typeof(PackagesProofFile))]
[JsonSerializable(typeof(PackagesCheckRequestFile))]
[JsonSerializable(typeof(PackagesCheckOutcomeFile))]
[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
internal sealed partial class PackagesProofJsonContext : JsonSerializerContext;
