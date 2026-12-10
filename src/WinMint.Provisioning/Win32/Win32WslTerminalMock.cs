using System.Buffers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace WinMint.Provisioning;

/// <summary>Best-effort Windows Terminal profiles so a mocked WSL job still paints a distro tab.</summary>
public static class Win32WslTerminalMock
{
    private static readonly JsonNodeOptions NodeOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private static readonly JsonDocumentOptions DocumentOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static void TryStage(IEnumerable<string> distroNames)
    {
        try
        {
            Stage(distroNames);
        }
        catch
        {
            // Best-effort — hypervisor mock must not fail-close on Terminal JSON.
        }
    }

    internal static string? TryMergeProfilesJson(string json, IEnumerable<string> distroNames)
    {
        JsonNode? rootNode = JsonNode.Parse(json, NodeOptions, DocumentOptions);
        if (rootNode is not JsonObject root)
        {
            return null;
        }

        JsonArray? list = root["profiles"] switch
        {
            JsonObject profilesObj => profilesObj["list"] as JsonArray,
            JsonArray profilesArr => profilesArr,
            _ => root["list"] as JsonArray,
        };
        if (list is null)
        {
            return null;
        }

        bool changed = false;
        foreach (string distro in distroNames)
        {
            if (string.IsNullOrWhiteSpace(distro) || HasProfileNamed(list, distro))
            {
                continue;
            }

            JsonNode profile = new JsonObject(NodeOptions)
            {
                ["name"] = JsonValue.Create(distro),
                ["commandline"] = JsonValue.Create("cmd.exe /c echo WSL mocked"),
            };
            list.Add(profile);
            changed = true;
        }

        if (!changed)
        {
            return null;
        }

        ArrayBufferWriter<byte> buffer = new();
        using (Utf8JsonWriter writer = new(buffer, new JsonWriterOptions { Indented = true }))
        {
            root.WriteTo(writer);
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static void Stage(IEnumerable<string> distroNames)
    {
        string? path = ResolveSettingsPath();
        if (path is null || !File.Exists(path))
        {
            return;
        }

        string json = File.ReadAllText(path);
        string? updated = TryMergeProfilesJson(json, distroNames);
        if (updated is not null)
        {
            File.WriteAllText(path, updated);
        }
    }

    private static bool HasProfileNamed(JsonArray list, string name)
    {
        foreach (JsonNode? entry in list)
        {
            if (entry is JsonObject obj
                && obj["name"] is JsonValue value
                && value.TryGetValue(out string? existing)
                && string.Equals(existing, name, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static string? ResolveSettingsPath()
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string unpackaged = Path.Combine(local, "Microsoft", "Windows Terminal", "settings.json");
        string packages = Path.Combine(local, "Packages");
        if (Directory.Exists(packages))
        {
            foreach (string dir in Directory.EnumerateDirectories(packages, "Microsoft.WindowsTerminal*"))
            {
                return Path.Combine(dir, "LocalState", "settings.json");
            }
        }

        return unpackaged;
    }
}
