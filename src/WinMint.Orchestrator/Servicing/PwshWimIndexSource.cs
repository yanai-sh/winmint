using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WinMint.Orchestrator;

internal static class PwshWimIndexSource
{
    public static async Task<Result<IReadOnlyList<WimIndexInfo>, Failure>> ListFromIsoAsync(
        string isoPath,
        CancellationToken cancellationToken = default)
    {
        string? script = ToolkitRoot.TryFind("servicing", "Get-WimMetadata.ps1");
        if (script is null)
        {
            return Result.Fail<IReadOnlyList<WimIndexInfo>, Failure>(
                new Failure("wim.probe.unreadable", "servicing/Get-WimMetadata.ps1 not found."));
        }

        ProcessStartInfo psi = new()
        {
            FileName = "pwsh",
            ArgumentList = { "-NoProfile", "-File", script, "-ListFromIso", isoPath },
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(script)!,
        };

        try
        {
            using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(120));
            ProcessTextOutput captured = await Process.RunAndCaptureTextAsync(psi, timeout.Token).ConfigureAwait(false);
            if (captured.ExitStatus.Canceled || timeout.IsCancellationRequested)
            {
                string message = cancellationToken.IsCancellationRequested
                    ? "WIM probe cancelled."
                    : "WIM probe timed out.";
                return Result.Fail<IReadOnlyList<WimIndexInfo>, Failure>(
                    new Failure("wim.probe.unreadable", message));
            }

            if (captured.ExitStatus.ExitCode != 0)
            {
                string combined = (captured.StandardOutput + "\n" + captured.StandardError).Trim();
                return Result.Fail<IReadOnlyList<WimIndexInfo>, Failure>(
                    new Failure(
                        ExtractProbeCode(combined) ?? "wim.probe.unreadable",
                        string.IsNullOrWhiteSpace(combined)
                            ? $"WIM probe exited {captured.ExitStatus.ExitCode}."
                            : combined));
            }

            return ParseListJson(captured.StandardOutput.Trim());
        }
        catch (OperationCanceledException)
        {
            return Result.Fail<IReadOnlyList<WimIndexInfo>, Failure>(
                new Failure("wim.probe.unreadable", "WIM probe cancelled."));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return Result.Fail<IReadOnlyList<WimIndexInfo>, Failure>(
                new Failure("wim.probe.unreadable", ex.Message));
        }
    }

    private static string? ExtractProbeCode(string text)
    {
        const string prefix = "wim.probe.";
        int at = text.IndexOf(prefix, StringComparison.OrdinalIgnoreCase);
        if (at < 0) return null;
        int end = at;
        while (end < text.Length
            && (char.IsLetterOrDigit(text[end]) || text[end] is '.' or '_'))
        {
            end++;
        }
        return text[at..end];
    }

    internal static Result<IReadOnlyList<WimIndexInfo>, Failure> ParseListJson(string json)
    {
        try
        {
            WimIndexListFile? file = JsonSerializer.Deserialize(json, SourceMediaJsonContext.Default.WimIndexListFile);
            if (file?.Indexes is null || file.Indexes.Count == 0)
            {
                return Result.Fail<IReadOnlyList<WimIndexInfo>, Failure>(
                    new Failure("wim.probe.empty", "Get-WimInfo returned no indexes."));
            }

            List<WimIndexInfo> rows = [];
            foreach (WimIndexFile row in file.Indexes)
            {
                if (row.Index <= 0 || IsUndefinedName(row.Name))
                {
                    return Result.Fail<IReadOnlyList<WimIndexInfo>, Failure>(
                        new Failure("wim.probe.incompleteName", $"Index {row.Index} Name is missing or undefined."));
                }

                rows.Add(new(
                    row.Index,
                    row.Name!.Trim(),
                    NullIfEmpty(row.Architecture),
                    NullIfEmpty(row.Edition),
                    NullIfEmpty(row.Version),
                    NullIfEmpty(row.Build),
                    NullIfEmpty(row.Languages)));
            }

            return Result.Ok<IReadOnlyList<WimIndexInfo>, Failure>(Array.AsReadOnly(rows.ToArray()));
        }
        catch (JsonException ex)
        {
            return Result.Fail<IReadOnlyList<WimIndexInfo>, Failure>(
                new Failure("wim.probe.unreadable", ex.Message));
        }
    }

    internal static bool IsUndefinedName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return true;
        }

        string trimmed = value.Trim();
        return trimmed.Equals("undefined", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("<undefined>", StringComparison.OrdinalIgnoreCase);
    }

    private static string? NullIfEmpty(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

internal sealed class WimIndexListFile
{
    public List<WimIndexFile>? Indexes { get; set; }
}

internal sealed class WimIndexFile
{
    public int Index { get; set; }
    public string? Name { get; set; }
    public string? Architecture { get; set; }
    public string? Edition { get; set; }
    public string? Version { get; set; }
    public string? Build { get; set; }
    public string? Languages { get; set; }
}

[JsonSerializable(typeof(WimIndexListFile))]
[JsonSerializable(typeof(WimIndexFile))]
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true)]
internal sealed partial class SourceMediaJsonContext : JsonSerializerContext;
