using System.Collections.Frozen;

using WinMint.Contracts;

namespace WinMint.Orchestrator;

/// <summary>
/// Always-on WinMint posture: AppX strip, winget/scoop shell-core constants, offline HKLM rows, DoH catalog.
/// Plan and Wizard consume effective lists from here — one locality for product locks.
/// </summary>
public static partial class ProductPosture
{
    public const string BraveWingetId = PackageIds.Brave;
    public const string GitWingetId = "Git.Git";
    public const string PowerShellWingetId = "Microsoft.PowerShell";
    public const string WindowsTerminalWingetId = "Microsoft.WindowsTerminal";
    public const string CoreutilsWingetId = "Microsoft.Coreutils";
    public const string NilesoftShellWingetId = PackageIds.NilesoftShell;
    public const string YasbWingetId = PackageIds.Yasb;
    public const string KomorebiWingetId = PackageIds.Komorebi;
    public const string WhkdWingetId = "LGUG2Z.whkd";

    /// <summary>Install order: Git for Windows, pwsh, Terminal, Coreutils, Nilesoft Shell.</summary>
    public static IReadOnlyList<string> WingetIds { get; } =
    [
        GitWingetId,
        PowerShellWingetId,
        WindowsTerminalWingetId,
        CoreutilsWingetId,
        NilesoftShellWingetId,
    ];

    public static IReadOnlySet<string> WingetIdSet { get; } =
        WingetIds.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>Opinionated scoop CLI toolbox (Starship + Comfort-like tools + chezmoi).</summary>
    public static IReadOnlyList<string> ScoopIds { get; } =
    [
        "starship",
        "fzf",
        "fd",
        "ripgrep",
        "bat",
        "zoxide",
        "jq",
        "chezmoi",
    ];

    public static IReadOnlySet<string> ScoopIdSet { get; } =
        ScoopIds.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>Quiet summary labels for always-on offline/FirstLogon posture (not AppX).</summary>
    public static IReadOnlyList<string> QuietLabels { get; } =
    [
        "Edge policies",
        "OneDrive",
        "device metadata",
        "WPBT",
        "long paths",
        "Widgets off",
        "consumer features off",
        "Store suggested apps off",
        "Developer Mode",
        "dark theme / DND",
        "Reserved Storage",
        "Git for Windows",
        "PowerShell 7",
        "Windows Terminal",
        "Nilesoft Shell",
        "Starship + scoop CLI",
        "shell skel stamp",
        "XDG basedir only",
    ];

    public static IReadOnlyList<string> AlwaysOnDigestKeys =>
        [.. ComposePolicies(includeBraveDebloat: false, includeDriverHygiene: false)
            .Select(static row => row.Digest)
            .Distinct(StringComparer.Ordinal)];

    /// <summary>Product-constant FirstLogon jobs (ADR-005) — PlanDiff "always" vs authored packages.</summary>
    internal static bool IsAlwaysOnJob(ProvisionJobKind kind) =>
        kind is ProvisionJobKind.OneDriveUninstall
            or ProvisionJobKind.ReservedStorageDisable
            or ProvisionJobKind.WorkstationQuiet
            or ProvisionJobKind.AppxSafetyNet
            or ProvisionJobKind.ShellStamp
            or ProvisionJobKind.ShellChrome;

    /// <summary>Constants first, then Profile winget ids; case-insensitive dedupe.</summary>
    public static IReadOnlyList<string> MergeWinget(IReadOnlyList<string> profileWinget) =>
        IdList.UnionOrdered(WingetIds, profileWinget);

    /// <summary>Constants first, then Profile scoop ids; case-insensitive dedupe.</summary>
    public static IReadOnlyList<string> MergeScoop(IReadOnlyList<string> profileScoop) =>
        IdList.UnionOrdered(ScoopIds, profileScoop);

    /// <summary>Drop product-constant winget ids from authored Profile text.</summary>
    public static string StripWingetFromAuthored(string? wingetMultiline) =>
        string.Join(
            Environment.NewLine,
            IdList.FromMultiline(wingetMultiline).Where(static id => !WingetIdSet.Contains(id)));

    /// <summary>Drop product-constant scoop ids from authored Profile text.</summary>
    public static string StripScoopFromAuthored(string? scoopMultiline) =>
        string.Join(
            Environment.NewLine,
            IdList.FromMultiline(scoopMultiline).Where(static id => !ScoopIdSet.Contains(id)));

    public static bool TryNormalizeDohProvider(string? raw, out string? provider, out string? error)
    {
        provider = null;
        error = null;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return true;
        }

        string key = raw.Trim().ToLowerInvariant();
        if (DohProviders.ContainsKey(key))
        {
            provider = key;
            return true;
        }

        error =
            $"policies.dohProvider '{raw}' is unsupported (use cloudflare, google, or quad9).";
        return false;
    }

    public static DohProviderSpec? ResolveDoh(string providerId) =>
        DohProviders.TryGetValue(providerId, out DohProviderSpec? spec) ? spec : null;

    private static readonly Dictionary<string, DohProviderSpec> DohProviders =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["cloudflare"] = new(
                "1.1.1.1",
                "1.0.0.1",
                "https://cloudflare-dns.com/dns-query"),
            ["google"] = new(
                "8.8.8.8",
                "8.8.4.4",
                "https://dns.google/dns-query"),
            ["quad9"] = new(
                "9.9.9.9",
                "149.112.112.112",
                "https://dns.quad9.net/dns-query"),
        };
}

/// <summary>One offline <c>reg add</c> row under SOFTWARE, SYSTEM, or NTUSER. <see cref="Family"/> is declared, never inferred.</summary>
public sealed record OfflinePolicyRow(
    string Hive,
    string SubKey,
    string Name,
    string RegType,
    string Data,
    string Family)
{
    public string Digest => $"policy.{Family}.{Name}";
}

public sealed record DohProviderSpec(string Primary, string Secondary, string DohTemplate);
