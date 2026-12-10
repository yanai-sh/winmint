using System.Text.Json;
using System.Text.Json.Serialization;

namespace WinMint.Watch;

/// <summary>Smoke watch verdict rules (parity with <c>tools/vm/SmokeWatchStatus.ps1</c>) and status JSON readers.</summary>
internal static class SmokeWatchVerdict
{
    internal static string GetSmokeWatchVerdict(
        string phase,
        string vmState,
        int vhdFileSizeMb,
        int statusAgeSeconds,
        int emptyVhdRunningSeconds,
        string statusRunId,
        string priorRunId)
    {
        if (!string.IsNullOrEmpty(priorRunId) && string.Equals(statusRunId, priorRunId, StringComparison.Ordinal))
        {
            return "awaiting-run";
        }

        if (phase is "green" or "failed" or "assert")
        {
            return "done";
        }

        if (string.Equals(phase, "apply", StringComparison.Ordinal))
        {
            return "continue";
        }

        if (string.Equals(vmState, "Running", StringComparison.Ordinal)
            && vhdFileSizeMb < 1024
            && emptyVhdRunningSeconds >= 480)
        {
            return "empty-vhd";
        }

        if (statusAgeSeconds > 120)
        {
            return "harness-stale";
        }

        return "continue";
    }

    internal static SmokeStatusSnap? ReadSmokeStatus(string path)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return JsonSerializer.Deserialize(stream, WatchStatusJsonContext.Default.SmokeStatusSnap);
        }
        catch (JsonException)
        {
            return null;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    internal static CheckStatusSnap? ReadCheckStatus(string path)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return JsonSerializer.Deserialize(stream, WatchStatusJsonContext.Default.CheckStatusSnap);
        }
        catch (JsonException)
        {
            return null;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }
}

internal sealed record SmokeStatusSnap(
    [property: JsonPropertyName("runId")] string RunId = "",
    [property: JsonPropertyName("phase")] string Phase = "",
    [property: JsonPropertyName("updatedAt")] string UpdatedAt = "",
    [property: JsonPropertyName("vmState")] string VmState = "",
    [property: JsonPropertyName("vhdFileSizeMB")] int VhdFileSizeMB = 0,
    [property: JsonPropertyName("stallMinutesLeft")] int StallMinutesLeft = 0,
    [property: JsonPropertyName("wallMinutesLeft")] int WallMinutesLeft = 0,
    [property: JsonPropertyName("lastHostLine")] string? LastHostLine = null);

internal sealed record CheckStatusSnap(
    [property: JsonPropertyName("schemaVersion")] string SchemaVersion = "",
    [property: JsonPropertyName("updatedAt")] string UpdatedAt = "",
    [property: JsonPropertyName("runId")] string RunId = "",
    [property: JsonPropertyName("phase")] string Phase = "",
    [property: JsonPropertyName("leaf")] string? Leaf = null,
    [property: JsonPropertyName("lastHostLine")] string? LastHostLine = null,
    [property: JsonPropertyName("index")] int Index = 0,
    [property: JsonPropertyName("count")] int Count = 0);

[JsonSerializable(typeof(SmokeStatusSnap))]
[JsonSerializable(typeof(CheckStatusSnap))]
internal sealed partial class WatchStatusJsonContext : JsonSerializerContext;
