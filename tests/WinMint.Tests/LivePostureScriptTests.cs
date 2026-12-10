using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

using WinMint.Contracts;
using WinMint.Orchestrator;

namespace WinMint.Tests;

public sealed class LivePostureScriptTests
{
    // widgets, taskview, search, and chat are the taskbar policies.
    // Family "taskbar" is the offline layout XML, which this folder does not write.
    private static readonly HashSet<string> LivePolicyFamilies = new(StringComparer.Ordinal)
    {
        "chat",
        "cloudContent",
        "device",
        "developer",
        "edge",
        "filesystem",
        "search",
        "store",
        "sudo",
        "taskview",
        "widgets",
        "wpbt",
    };

    private static readonly Dictionary<string, string> LiveOnlyRows = new(StringComparer.Ordinal)
    {
        ["EnableActivityFeed"] = @"HKLM:\SOFTWARE\Policies\Microsoft\Windows\System",
        ["PublishUserActivities"] = @"HKLM:\SOFTWARE\Policies\Microsoft\Windows\System",
        ["UploadUserActivities"] = @"HKLM:\SOFTWARE\Policies\Microsoft\Windows\System",
        ["DODownloadMode"] = @"HKLM:\SOFTWARE\Policies\Microsoft\Windows\DeliveryOptimization",
    };

    private static readonly string[] RegistryTasks =
    [
        "Disable-ConsumerFeatures.ps1",
        "Set-QuietTaskbar.ps1",
        "Disable-EdgePromotions.ps1",
        "Set-ExplorerView.ps1",
        "Set-SystemPolicy.ps1",
    ];

    private static readonly Lazy<LiveScriptSnapshot> Snapshot = new(CaptureLiveScripts);

    [Fact]
    public void Registry_values_match_product_posture_and_quiet_chrome()
    {
        Dictionary<string, LiveRegWrite> live = DeduplicateWrites(Snapshot.Value.Writes);
        Dictionary<string, (string Type, string Data)> expected = ExpectedOverlap();

        foreach ((string key, (string Type, string Data) row) in expected)
        {
            Assert.True(live.TryGetValue(key, out LiveRegWrite actual), key);
            Assert.Equal(row.Type, actual.Type);
            Assert.Equal(row.Data, actual.Data);
        }

        foreach ((string key, LiveRegWrite row) in live)
        {
            if (LiveOnlyRows.ContainsKey(row.Name))
            {
                Assert.False(expected.ContainsKey(key), row.Name);
                continue;
            }

            Assert.True(expected.ContainsKey(key), row.Path + " " + row.Name);
        }

        Assert.Equal(expected.Count + LiveOnlyRows.Count, live.Count);
        AssertLiveOnly(live);
        AssertNamedOverlaps(expected);
    }

    [Fact]
    public void Inbox_apps_script_matches_product_posture_appx_strip()
    {
        LiveScriptSnapshot snapshot = Snapshot.Value;
        HashSet<string> expectedInbox = ProductPosture.AppxIds
            .Where(id => !ProductPosture.PreserveAppxSet.Contains(id))
            .ToHashSet(StringComparer.Ordinal);

        Assert.Equal(
            expectedInbox.OrderBy(static id => id, StringComparer.Ordinal),
            snapshot.InboxIds.OrderBy(static id => id, StringComparer.Ordinal));
        Assert.DoesNotContain("Microsoft.Windows.PeopleExperienceHost", snapshot.InboxIds);
        Assert.DoesNotContain("Windows.CBSPreview", snapshot.InboxIds);
        Assert.Contains("Microsoft.WindowsCalculator", snapshot.InboxIds);
        Assert.Contains("MicrosoftWindows.Client.WebExperience", snapshot.InboxIds);

        Assert.Equal(
            ProductPosture.PreserveAppx.OrderBy(static id => id, StringComparer.Ordinal),
            snapshot.PreserveIds.OrderBy(static id => id, StringComparer.Ordinal));
    }

    private static void AssertLiveOnly(Dictionary<string, LiveRegWrite> live)
    {
        HashSet<string> productNames = ProductPosture.ComposePolicies(includeBraveDebloat: false)
            .Concat(ProductPosture.ComposeDefaultUserRows())
            .Select(static row => row.Name)
            .ToHashSet(StringComparer.Ordinal);
        foreach ((string name, string path) in LiveOnlyRows)
        {
            Assert.DoesNotContain(name, productNames);
            LiveRegWrite row = live.Values.Single(candidate => candidate.Name == name);
            Assert.Equal(path, row.Path);
            Assert.Equal("REG_DWORD", row.Type);
            Assert.Equal("0", row.Data);
        }
    }

    private static void AssertNamedOverlaps(Dictionary<string, (string Type, string Data)> expected)
    {
        foreach (OfflinePolicyRow row in ProductPosture.ComposePolicies(includeBraveDebloat: false))
        {
            if (row.Family == "edge" || row.Family is "widgets" or "taskview" or "search" or "chat")
            {
                Assert.True(expected.ContainsKey(Canonical(ProductPath(row), row.Name)), row.Name);
            }
        }

        foreach (string name in QuietChromeFacts.ContentDeliveryManagerDwords)
        {
            Assert.True(
                expected.Keys.Any(key => key.EndsWith(@"\ContentDeliveryManager|" + name, StringComparison.Ordinal)),
                name);
        }

        foreach ((string name, int value) in QuietChromeFacts.ExplorerAdvancedDwords)
        {
            string key = expected.Keys.Single(candidate =>
                candidate.EndsWith(@"\Explorer\Advanced|" + name, StringComparison.Ordinal));
            Assert.Equal("REG_DWORD", expected[key].Type);
            Assert.Equal(value.ToString(CultureInfo.InvariantCulture), expected[key].Data);
        }
    }

    private static Dictionary<string, (string Type, string Data)> ExpectedOverlap()
    {
        Dictionary<string, (string Type, string Data)> required = new(StringComparer.Ordinal);
        foreach (OfflinePolicyRow row in ProductPosture.ComposePolicies(includeBraveDebloat: false))
        {
            if (LivePolicyFamilies.Contains(row.Family))
            {
                AddRequired(required, row);
            }
        }

        foreach (OfflinePolicyRow row in ProductPosture.ComposeDefaultUserRows())
        {
            if (row.SubKey.Contains("User Shell Folders", StringComparison.OrdinalIgnoreCase)
                || row.SubKey.StartsWith(@"Control Panel\Desktop", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            AddRequired(required, row);
        }

        OfflinePolicyRow advanced = ProductPosture.ComposeDefaultUserRows()
            .First(static row => row.SubKey.EndsWith(@"\Explorer\Advanced", StringComparison.Ordinal));
        string advancedPath = ProductPath(advanced);
        foreach ((string name, int value) in QuietChromeFacts.ExplorerAdvancedDwords)
        {
            AddRequired(
                required,
                Canonical(advancedPath, name),
                "REG_DWORD",
                value.ToString(CultureInfo.InvariantCulture));
        }

        return required;
    }

    private static void AddRequired(
        Dictionary<string, (string Type, string Data)> required,
        OfflinePolicyRow row)
    {
        AddRequired(required, Canonical(ProductPath(row), row.Name), row.RegType, row.Data);
    }

    private static void AddRequired(
        Dictionary<string, (string Type, string Data)> required,
        string key,
        string type,
        string data)
    {
        if (required.TryGetValue(key, out (string Type, string Data) existing))
        {
            Assert.Equal(existing.Type, type);
            Assert.Equal(existing.Data, data);
            return;
        }

        required.Add(key, (type, data));
    }

    private static Dictionary<string, LiveRegWrite> DeduplicateWrites(IReadOnlyList<LiveRegWrite> writes)
    {
        Assert.NotEmpty(writes);
        Dictionary<string, LiveRegWrite> live = new(StringComparer.Ordinal);
        foreach (LiveRegWrite row in writes)
        {
            string key = Canonical(row.Path, row.Name);
            if (live.TryGetValue(key, out LiveRegWrite prior))
            {
                Assert.Equal(prior.Type, row.Type);
                Assert.Equal(prior.Data, row.Data);
                continue;
            }

            live.Add(key, row);
        }

        return live;
    }

    private static LiveScriptSnapshot CaptureLiveScripts()
    {
        using TempDir temp = new("winmint-live-posture");
        string registrySourceDir = Path.Combine(TestRepo.Root, "post-install", "registry");
        string removeInboxPath = Path.Combine(TestRepo.Root, "post-install", "Remove-InboxApps.ps1");
        string captureJsonl = temp.Combine("writes.jsonl");
        string resultJson = temp.Combine("result.json");

        string stubWriter = $$"""
            param(
                [Parameter(Mandatory)][string] $Path,
                [Parameter(Mandatory)][string] $Name,
                [Parameter(Mandatory)][string] $Type,
                [Parameter(Mandatory)][string] $Data,
                [switch] $DryRun
            )
            if (-not $DryRun) {
                throw "Expected -DryRun when capturing live registry writes: $Path $Name"
            }
            $line = ([pscustomobject]@{
                Path = $Path
                Name = $Name
                Type = $Type
                Data = $Data
            } | ConvertTo-Json -Compress) + "`n"
            [System.IO.File]::AppendAllText('{{EscapeSingleQuoted(captureJsonl)}}', $line, [System.Text.Encoding]::UTF8)
            """;
        File.WriteAllText(temp.Combine("Set-RegExeValue.ps1"), stubWriter);

        List<string> stagedTasks = [];
        foreach (string task in RegistryTasks)
        {
            string source = File.ReadAllText(Path.Combine(registrySourceDir, task));
            string nonElevatedDryRunCopy = StripRequiresAdmin(source);
            string dest = temp.Combine(task);
            File.WriteAllText(dest, nonElevatedDryRunCopy);
            stagedTasks.Add(dest);
        }

        string taskListLiteral = string.Join(
            ", ",
            stagedTasks.Select(static p => $"'{EscapeSingleQuoted(p)}'"));

        string runnerScript = $$"""
            Set-StrictMode -Version Latest
            $ErrorActionPreference = 'Stop'

            foreach ($taskPath in @({{taskListLiteral}})) {
                $before = if (Test-Path -LiteralPath '{{EscapeSingleQuoted(captureJsonl)}}') {
                    (Get-Content -LiteralPath '{{EscapeSingleQuoted(captureJsonl)}}' | Measure-Object).Count
                } else { 0 }
                & $taskPath -DryRun | Out-Null
                $after = if (Test-Path -LiteralPath '{{EscapeSingleQuoted(captureJsonl)}}') {
                    (Get-Content -LiteralPath '{{EscapeSingleQuoted(captureJsonl)}}' | Measure-Object).Count
                } else { 0 }
                if ($after -le $before) {
                    throw "Registry task emitted no writes in -DryRun: $taskPath"
                }
            }

            $tokens = $null
            $parseErrors = $null
            $ast = [System.Management.Automation.Language.Parser]::ParseFile(
                '{{EscapeSingleQuoted(removeInboxPath)}}',
                [ref]$tokens,
                [ref]$parseErrors)
            if ($parseErrors.Count -ne 0) {
                throw "Parse errors in Remove-InboxApps.ps1: $($parseErrors -join '; ')"
            }

            function Get-StringArrayAssignment([string]$variableName) {
                $assignment = $ast.FindAll({
                    param($node)
                    $node -is [System.Management.Automation.Language.AssignmentStatementAst] -and
                    $node.Left -is [System.Management.Automation.Language.VariableExpressionAst] -and
                    $node.Left.VariablePath.UserPath -eq $variableName
                }, $true) | Select-Object -First 1
                if ($null -eq $assignment) {
                    throw "Missing assignment to `$$variableName in Remove-InboxApps.ps1"
                }
                return @($assignment.Right.FindAll({
                    param($node)
                    $node -is [System.Management.Automation.Language.StringConstantExpressionAst]
                }, $true) | ForEach-Object { $_.Value })
            }

            $writes = @()
            foreach ($line in Get-Content -LiteralPath '{{EscapeSingleQuoted(captureJsonl)}}' -Encoding utf8) {
                if (-not [string]::IsNullOrWhiteSpace($line)) {
                    $writes += ($line | ConvertFrom-Json)
                }
            }

            $payload = [pscustomobject]@{
                Writes      = $writes
                InboxIds    = @(Get-StringArrayAssignment 'inboxIds')
                PreserveIds = @(Get-StringArrayAssignment 'preserveIds')
            }
            $payload | ConvertTo-Json -Compress -Depth 5 | Set-Content -LiteralPath '{{EscapeSingleQuoted(resultJson)}}' -Encoding utf8
            """;

        string runnerPath = temp.Combine("runner.ps1");
        File.WriteAllText(runnerPath, runnerScript);

        using Process process = new()
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = "pwsh",
                ArgumentList = { "-NoProfile", "-NonInteractive", "-File", runnerPath },
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            },
        };
        _ = process.Start();
        string stdout = process.StandardOutput.ReadToEnd();
        string stderr = process.StandardError.ReadToEnd();
        Assert.True(process.WaitForExit(30_000), "pwsh timed out capturing live posture scripts");
        Assert.True(process.ExitCode == 0, $"pwsh failed ({process.ExitCode}): {stderr}\n{stdout}");

        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(resultJson));
        JsonElement root = doc.RootElement;

        List<LiveRegWrite> writes = [];
        foreach (JsonElement item in root.GetProperty("Writes").EnumerateArray())
        {
            writes.Add(new LiveRegWrite(
                item.GetProperty("Path").GetString()!,
                item.GetProperty("Name").GetString()!,
                item.GetProperty("Type").GetString()!,
                item.GetProperty("Data").GetString()!));
        }

        HashSet<string> inboxIds = root.GetProperty("InboxIds")
            .EnumerateArray()
            .Select(static e => e.GetString()!)
            .ToHashSet(StringComparer.Ordinal);
        HashSet<string> preserveIds = root.GetProperty("PreserveIds")
            .EnumerateArray()
            .Select(static e => e.GetString()!)
            .ToHashSet(StringComparer.Ordinal);

        return new LiveScriptSnapshot(writes, inboxIds, preserveIds);
    }

    private static string StripRequiresAdmin(string script)
    {
        string[] lines = script.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        return string.Join(
            '\n',
            lines.Where(static line =>
                !string.Equals(line.Trim(), "#requires -RunAsAdministrator", StringComparison.OrdinalIgnoreCase)));
    }

    private static string EscapeSingleQuoted(string value) =>
        value.Replace("'", "''", StringComparison.Ordinal);

    private static string ProductPath(OfflinePolicyRow row)
    {
        string root = row.Hive switch
        {
            "SOFTWARE" => @"HKLM:\SOFTWARE",
            "SYSTEM" => @"HKLM:\SYSTEM",
            "NTUSER" => "HKCU:",
            _ => throw new InvalidOperationException(row.Hive),
        };

        return root + "\\" + row.SubKey.TrimStart('\\');
    }

    private static string Canonical(string path, string name)
    {
        string normalized = path.Replace('/', '\\').Replace(":", "", StringComparison.Ordinal);
        normalized = normalized.Replace(
            @"\CurrentControlSet\",
            @"\ControlSet001\",
            StringComparison.OrdinalIgnoreCase);
        return normalized + "|" + name;
    }

    private readonly record struct LiveRegWrite(string Path, string Name, string Type, string Data);

    private sealed record LiveScriptSnapshot(
        IReadOnlyList<LiveRegWrite> Writes,
        HashSet<string> InboxIds,
        HashSet<string> PreserveIds);
}
