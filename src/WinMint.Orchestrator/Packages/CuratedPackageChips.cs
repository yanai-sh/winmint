namespace WinMint.Orchestrator;

/// <summary>Catalog chip keys injected by desktop axes (not surface tokens).</summary>
public static class PackageChips
{
    public const string Yasb = "yasb";
    public const string Komorebi = "komorebi";
    public const string Whkd = "whkd";
}

/// <summary>Wizard-curated chip vocabulary kept beside the catalog that resolves its keys.</summary>
public static class CuratedPackageChips
{
    private static readonly HashSet<string> NonPackageToolKeys =
        new(["edge"], StringComparer.OrdinalIgnoreCase);

    public static IReadOnlyList<CuratedChipDefinition> Browsers { get; } =
    [
        new("zen-browser", "Zen"),
        new("firefox-developer-edition", "Firefox Dev"),
        new("brave", "Brave"),
        new("edge", "Edge"),
    ];

    public static IReadOnlyList<CuratedChipDefinition> Editors { get; } =
    [
        new("cursor", "Cursor"),
        new("vscode", "VS Code"),
        new("zed", "Zed"),
        new("neovim", "Neovim"),
    ];

    public static IReadOnlyList<CuratedChipDefinition> Wsl { get; } =
    [
        new("FedoraLinux", "Fedora 44"),
        new("Ubuntu", "Ubuntu"),
        new("archlinuxarm-wsl", "Arch"),
        new("NixOS-WSL", "NixOS"),
    ];

    public static bool IsPackageTool(string key) => !NonPackageToolKeys.Contains(key);
}

public sealed record CuratedChipDefinition(
    string Key,
    string Label,
    bool IsEnabled = true,
    string? ToolTip = null);
