using System.Globalization;

using WinMint.Contracts;

namespace WinMint.Orchestrator;

public static partial class ProductPosture
{
    /// <summary>HKCU quiet defaults for Default User NTUSER.DAT. Never includes Policies keys.</summary>
    public static IReadOnlyList<OfflinePolicyRow> ComposeDefaultUserRows()
    {
        List<OfflinePolicyRow> rows =
        [
            User(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", "0"),
            User(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Themes\Personalize", "SystemUsesLightTheme", "0"),
            User(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Notifications\Settings", "NOC_GLOBAL_SETTING_TOASTS_ENABLED", "0"),
        ];
        foreach ((string name, int value) in QuietChromeFacts.ExplorerAdvancedDwords)
        {
            if (QuietChromeFacts.LiveOnlyTaskbarExplorerAdvanced.Contains(name))
            {
                continue;
            }

            rows.Add(User(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\Advanced", name, value.ToString(CultureInfo.InvariantCulture)));
        }

        rows.Add(User(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer", "ShowRecent", "0"));
        rows.Add(User(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer", "ShowCloudFilesInQuickAccess", "0"));
        // Keep Known Folders under the profile — never OneDrive\Documents / Pictures / …
        const string usf = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders";
        rows.Add(UserExpand(usf, "Desktop", @"%USERPROFILE%\Desktop"));
        rows.Add(UserExpand(usf, "Personal", @"%USERPROFILE%\Documents"));
        rows.Add(UserExpand(usf, "My Pictures", @"%USERPROFILE%\Pictures"));
        rows.Add(UserExpand(usf, "My Music", @"%USERPROFILE%\Music"));
        rows.Add(UserExpand(usf, "My Video", @"%USERPROFILE%\Videos"));
        rows.Add(UserExpand(usf, "Favorites", @"%USERPROFILE%\Favorites"));
        rows.Add(UserExpand(usf, "{374DE290-123F-4565-9164-39C4925E467B}", @"%USERPROFILE%\Downloads"));
        rows.Add(UserExpand(usf, "{F42EE2D3-909F-4907-8871-4C22FC0BF756}", @"%USERPROFILE%\Documents"));
        rows.Add(UserExpand(usf, "{0DDD015D-B06C-45D5-8C4C-F59713854639}", @"%USERPROFILE%\Pictures"));
        rows.Add(UserExpand(usf, "{A0C69A99-21C8-4671-8703-7934162FCF1D}", @"%USERPROFILE%\Music"));
        rows.Add(UserExpand(usf, "{35286A68-3C57-41A1-BBB1-0EAE73D76C95}", @"%USERPROFILE%\Videos"));
        rows.Add(UserExpand(usf, "{754AC886-DF64-4CBA-86B5-F7FBF4FBCEF5}", @"%USERPROFILE%\Desktop"));
        // XDG basedir only (no KOMOREBI_CONFIG_HOME) — expand from USERPROFILE only.
        const string env = "Environment";
        rows.Add(UserExpand(env, "XDG_CONFIG_HOME", @"%USERPROFILE%\.config"));
        rows.Add(UserExpand(env, "XDG_DATA_HOME", @"%USERPROFILE%\.local\share"));
        rows.Add(UserExpand(env, "XDG_STATE_HOME", @"%USERPROFILE%\.local\state"));
        rows.Add(UserExpand(env, "XDG_CACHE_HOME", @"%USERPROFILE%\.cache"));

        rows.Add(User(
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\Search",
            "SearchboxTaskbarMode",
            QuietChromeFacts.SearchboxTaskbarMode.ToString(CultureInfo.InvariantCulture)));
        foreach (string view in QuietChromeFacts.HideDesktopIconViews)
        {
            rows.Add(User(
                $@"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\HideDesktopIcons\{view}",
                QuietChromeFacts.RecycleBinClsid,
                QuietChromeFacts.HideRecycleBin.ToString(CultureInfo.InvariantCulture)));
        }

        foreach (string name in QuietChromeFacts.ContentDeliveryManagerDwords)
        {
            rows.Add(User(@"SOFTWARE\Microsoft\Windows\CurrentVersion\ContentDeliveryManager", name, "0"));
        }

        rows.Add(User(@"SOFTWARE\Microsoft\Windows\CurrentVersion\SearchSettings", "IsDynamicSearchBoxEnabled", "0"));
        // Desktop Spotlight steals bloom after FirstLogon if EnabledState stays 1.
        rows.Add(User(
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\DesktopSpotlight\Settings",
            "EnabledState",
            QuietChromeFacts.SpotlightEnabledState.ToString(CultureInfo.InvariantCulture)));
        rows.Add(User(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\Wallpapers", "BackgroundType", "0"));
        rows.Add(UserString(@"Control Panel\Desktop", "Wallpaper", GuestChrome.BloomWallpaperPath));
        rows.Add(UserString(@"Control Panel\Desktop", "WallpaperStyle", "10"));
        rows.Add(UserString(@"Control Panel\Desktop", "TileWallpaper", "0"));
        return rows;
    }

    public static IReadOnlyList<OfflinePolicyRow> ComposePolicies(
        bool includeBraveDebloat,
        bool includeDriverHygiene = false)
    {
        List<OfflinePolicyRow> rows =
        [
            // Widgets first in the JSON only for readability. Unauthorized Dsh writes were the
            // load-key name WinMintPol_SOFTWARE, not row order.
            // Supported taskbar posture (Learn CSP/GPO) — HKCU Explorer\Advanced toggles are best-effort only.
            Soft("Policies\\Microsoft\\Dsh", "AllowNewsAndInterests", "0", "widgets"),
            SoftString(
                "Policies\\Microsoft\\Windows\\Explorer",
                "ConfigureStartPins",
                GuestChrome.StartPinsBaselineJson,
                "start"),
            Soft("Policies\\Microsoft\\Windows\\Explorer", "HideTaskViewButton", "1", "taskview"),
            Soft("Policies\\Microsoft\\Windows\\Explorer", "DisableSearchBoxSuggestions", "1", "search"),
            Soft("Policies\\Microsoft\\Windows\\Windows Search", "SearchOnTaskbarMode", "0", "search"),
            Soft("Policies\\Microsoft\\Windows\\Windows Chat", "ChatIcon", "3", "chat"),
            SoftString(
                @"Microsoft\Windows\CurrentVersion\Explorer",
                "LayoutXMLPath",
                GuestChrome.TaskbarLayoutOemGuestPath,
                "taskbar"),
            SoftString(@"Microsoft\Windows NT\CurrentVersion\Fonts", "Cascadia Mono NF (TrueType)", "CascadiaMonoNF.ttf", "fonts"),
            .. WorkstationMachine,
            .. EdgeDebloat,
            .. OneDriveDisable,
            .. DeviceMetadata,
            .. WpbtDisable,
        ];
        if (includeBraveDebloat)
        {
            rows.AddRange(BraveDebloat);
        }

        if (includeDriverHygiene)
        {
            rows.AddRange(DriverHygiene);
        }

        return [.. rows];
    }

    private static readonly OfflinePolicyRow[] EdgeDebloat =
    [
        Soft("Policies\\Microsoft\\EdgeUpdate", "CreateDesktopShortcutDefault", "0", "edge"),
        Soft("Policies\\Microsoft\\Edge", "PersonalizationReportingEnabled", "0", "edge"),
        SoftString("Policies\\Microsoft\\Edge\\ExtensionInstallBlocklist", "1", "ofefcgjbeghpigppfmkologfjadafddi", "edge"),
        Soft("Policies\\Microsoft\\Edge", "ShowRecommendationsEnabled", "0", "edge"),
        Soft("Policies\\Microsoft\\Edge", "HideFirstRunExperience", "1", "edge"),
        SoftString("Policies\\Microsoft\\Edge", "NewTabPageLocation", "about:blank", "edge"),
        Soft("Policies\\Microsoft\\Edge", "UserFeedbackAllowed", "0", "edge"),
        Soft("Policies\\Microsoft\\Edge", "ConfigureDoNotTrack", "1", "edge"),
        Soft("Policies\\Microsoft\\Edge", "AlternateErrorPagesEnabled", "0", "edge"),
        Soft("Policies\\Microsoft\\Edge", "EdgeCollectionsEnabled", "0", "edge"),
        Soft("Policies\\Microsoft\\Edge", "EdgeShoppingAssistantEnabled", "0", "edge"),
        Soft("Policies\\Microsoft\\Edge", "MicrosoftEdgeInsiderPromotionEnabled", "0", "edge"),
        Soft("Policies\\Microsoft\\Edge", "ShowMicrosoftRewards", "0", "edge"),
        Soft("Policies\\Microsoft\\Edge", "WebWidgetAllowed", "0", "edge"),
        Soft("Policies\\Microsoft\\Edge", "DiagnosticData", "0", "edge"),
        Soft("Policies\\Microsoft\\Edge", "EdgeAssetDeliveryServiceEnabled", "0", "edge"),
        Soft("Policies\\Microsoft\\Edge", "WalletDonationEnabled", "0", "edge"),
        Soft("Policies\\Microsoft\\Edge", "DefaultBrowserSettingsCampaignEnabled", "0", "edge"),
    ];

    /// <summary>
    /// Machine posture aligned with Microsoft Windows Developer Config (HKLM only).
    /// Skip RDP enable — widens attack surface on wipe-ready workstations.
    /// </summary>
    private static readonly OfflinePolicyRow[] WorkstationMachine =
    [
        Soft("Policies\\Microsoft\\Windows\\CloudContent", "DisableWindowsConsumerFeatures", "1", "cloudContent"),
        Soft("Policies\\Microsoft\\Windows\\CloudContent", "DisableSoftLanding", "1", "cloudContent"),
        Soft("Policies\\Microsoft\\WindowsStore", "AutoDownload", "2", "store"),
        Soft(
            @"Microsoft\Windows\CurrentVersion\AppModelUnlock",
            "AllowDevelopmentWithoutDevLicense",
            QuietChromeFacts.ExpectedDevMode.ToString(CultureInfo.InvariantCulture),
            "developer"),
        Soft(
            @"Microsoft\Windows\CurrentVersion\Sudo",
            "Enabled",
            QuietChromeFacts.ExpectedSudo.ToString(CultureInfo.InvariantCulture),
            "sudo"),
        Sys(
            "ControlSet001\\Control\\FileSystem",
            "LongPathsEnabled",
            QuietChromeFacts.ExpectedLongPaths.ToString(CultureInfo.InvariantCulture),
            "filesystem"),
        // Earliest seam: StampOfflinePolicies (ISO Apply), before any guest FirstLogon.
        // Medium-IL Shell → winget/MSI needs elevation; default ConsentPromptBehaviorAdmin=5
        // shows Consent UI and blocks Smoke/Primary. Keep EnableLUA; Administrators
        // auto-elevate with no prompt (ConsentPromptBehaviorAdmin=0, PromptOnSecureDesktop=0).
        // Bar: no UAC consent click anywhere in product tenure — never instruct operators to approve.
        Soft(
            @"Microsoft\Windows\CurrentVersion\Policies\System",
            "ConsentPromptBehaviorAdmin",
            "0",
            "uac"),
        Soft(
            @"Microsoft\Windows\CurrentVersion\Policies\System",
            "PromptOnSecureDesktop",
            "0",
            "uac"),
    ];

    private static readonly OfflinePolicyRow[] OneDriveDisable =
    [
        Soft("Policies\\Microsoft\\Windows\\OneDrive", "DisableFileSyncNGSC", "1", "onedrive"),
        Soft("Policies\\Microsoft\\Windows\\OneDrive", "DisableFileSync", "1", "onedrive"),
        Soft("Policies\\Microsoft\\Windows\\OneDrive", "DisableMeteredNetworkFileSync", "1", "onedrive"),
        Soft("Policies\\Microsoft\\Windows\\OneDrive", "PreventNetworkTrafficPreUserSignIn", "1", "onedrive"),
        Soft(@"Microsoft\OneDrive", "PreventNetworkTrafficPreUserSignIn", "1", "onedrive"),
    ];

    private static readonly OfflinePolicyRow[] DeviceMetadata =
    [
        Soft("Policies\\Microsoft\\Windows\\Device Metadata", "PreventDeviceMetadataFromNetwork", "1", "device"),
    ];

    private static readonly OfflinePolicyRow[] WpbtDisable =
    [
        Sys("ControlSet001\\Control\\Session Manager", "DisableWpbtExecution", "1", "wpbt"),
    ];

    private static readonly OfflinePolicyRow[] DriverHygiene =
    [
        Soft(@"Microsoft\Windows\CurrentVersion\Device Installer", "DisableCoInstallers", "1", "deviceInstaller"),
    ];

    private static readonly OfflinePolicyRow[] BraveDebloat =
    [
        Soft("Policies\\BraveSoftware\\Brave", "BraveRewardsDisabled", "1", "brave"),
        Soft("Policies\\BraveSoftware\\Brave", "BraveWalletDisabled", "1", "brave"),
        Soft("Policies\\BraveSoftware\\Brave", "BraveVPNDisabled", "1", "brave"),
        Soft("Policies\\BraveSoftware\\Brave", "BraveAIChatEnabled", "0", "brave"),
        Soft("Policies\\BraveSoftware\\Brave", "BraveStatsPingEnabled", "0", "brave"),
        Soft("Policies\\BraveSoftware\\Brave", "BraveNewsDisabled", "1", "brave"),
        Soft("Policies\\BraveSoftware\\Brave", "BraveTalkDisabled", "1", "brave"),
        Soft("Policies\\BraveSoftware\\Brave", "TorDisabled", "1", "brave"),
        Soft("Policies\\BraveSoftware\\Brave", "BraveP3AEnabled", "0", "brave"),
        Soft("Policies\\BraveSoftware\\Brave", "UrlKeyedAnonymizedDataCollectionEnabled", "0", "brave"),
        Soft("Policies\\BraveSoftware\\Brave", "SafeBrowsingExtendedReportingEnabled", "0", "brave"),
        Soft("Policies\\BraveSoftware\\Brave", "MetricsReportingEnabled", "0", "brave"),
    ];

    private static OfflinePolicyRow Soft(string subKey, string name, string data, string family) =>
        new("SOFTWARE", subKey, name, "REG_DWORD", data, family);

    private static OfflinePolicyRow SoftString(string subKey, string name, string data, string family) =>
        new("SOFTWARE", subKey, name, "REG_SZ", data, family);

    private static OfflinePolicyRow Sys(string subKey, string name, string data, string family) =>
        new("SYSTEM", subKey, name, "REG_DWORD", data, family);

    private static OfflinePolicyRow User(string subKey, string name, string data) =>
        new("NTUSER", subKey, name, "REG_DWORD", data, "quiet");

    private static OfflinePolicyRow UserString(string subKey, string name, string data) =>
        new("NTUSER", subKey, name, "REG_SZ", data, "quiet");

    private static OfflinePolicyRow UserExpand(string subKey, string name, string data) =>
        new("NTUSER", subKey, name, "REG_EXPAND_SZ", data, "quiet");
}
