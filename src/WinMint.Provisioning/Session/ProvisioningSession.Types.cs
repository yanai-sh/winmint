using System.Text.Json.Serialization;

using WinMint.Contracts;

namespace WinMint.Provisioning;

public enum SessionOutcome
{
    Complete,
    Failed,
    Reboot,
}

public sealed record SessionResult(
    SessionOutcome Outcome,
    SessionStatus FinalStatus,
    IReadOnlyList<EvidenceSnapshot> EvidenceEmitted);

public readonly record struct SessionStatus(string Code, string Message);

public sealed record EvidenceSnapshot(string SchemaVersion, string Path);

public sealed record ProvisioningBundle(
    AccountStamp Account,
    DmaSettleTarget Dma,
    IReadOnlyList<ProvisionJob> Jobs,
    SessionPolicy Policy,
    string SupervisorShellPath,
    CheckpointState? Resume = null,
    IReadOnlyList<string>? RemoveProvisionedAppx = null,
    bool RequiresNetwork = false,
    bool PackageStrict = false,
    bool DmaEnabled = true);

public sealed record ShellChromeRequest(
    bool FailOpen,
    IReadOnlyList<string> SelectedWingetIds,
    bool RequireSelectedPins = true);

public sealed record AccountStamp(string Username, string Password);

public sealed record CheckpointState(string Phase);

public sealed record SessionPolicy(
    // Name is historical: tenure/settle budgets use monotonic TimeProvider timestamps (not DateTime UTC).
    TimeSpan WallClockTimeout,
    TimeSpan SettleDeadline,
    TimeSpan SettlePollInterval,
    TimeSpan FailedDwell,
    // Outbound wait when RequiresNetwork (Hyper-V Offline OOBE may attach NAT after first paint).
    TimeSpan NetworkWaitDeadline = default,
    // Per winget/scoop package spawn — kills hung installer trees via Process.RunAsync cancel.
    TimeSpan PackageJobTimeout = default)
{
    public static SessionPolicy SmokeDefaults { get; } = new(
        // Host smoke wall is 180m (Apply + guest). Tenure starts at FirstLogon — needs room
        // for ProductPosture AppX safety-net + winget/scoop after network.ok (SL7 OnlineOobe).
        WallClockTimeout: TimeSpan.FromMinutes(150),
        SettleDeadline: TimeSpan.FromSeconds(120),
        SettlePollInterval: TimeSpan.FromSeconds(2),
        FailedDwell: TimeSpan.FromSeconds(5),
        NetworkWaitDeadline: TimeSpan.FromSeconds(120),
        // Safety net: Nilesoft.Shell winget→WiX MSI OnInstall waits on `shell.exe -restart`.
        // Job runner nudges explorer.exe first; this caps any remaining hang so tenure continues.
        PackageJobTimeout: TimeSpan.FromMinutes(20));
}

public interface IConnectivityProbe
{
    Task<bool> HasOutboundNetworkAsync(CancellationToken ct = default);
}

/// <summary>
/// Ports the SetupComplete/SYSTEM pass reaches for. Autologon, secret wipe, OOBE ImageState stamp,
/// and the two best-effort repairs — nothing else, so a caller cannot be asked for a splash or a clock
/// this pass never reads.
/// </summary>
public sealed record MachineSetupEnvironment(
    IWinlogonRegistry Winlogon,
    Action<ProvisioningBundle>? WipeSecrets = null,
    IAppxPackageManager? Appx = null,
    ILocalAccounts? LocalAccounts = null,
    IDmaSetupRegion? DmaSetup = null,
    Action? StampOobeComplete = null);

/// <summary>
/// Live guest capabilities used during Shell tenure. Production groups the Win32/WinRT adapters;
/// tests provide one fake guest instead of assembling each capability independently.
/// </summary>
public interface IGuestMachine
{
    IWinlogonRegistry Winlogon { get; }

    IRegionSnapshot Region { get; }

    IProcessHost Processes { get; }

    ICheckpointStore Checkpoints { get; }

    IAppxPackageManager? Appx { get; }

    ISystemReboot? Reboot { get; }

    IResidueCleaner? ResidueCleaner { get; }

    IConnectivityProbe? Connectivity { get; }

    IDmaSetupRegion? DmaSetup { get; }

    IAssetDownload? AssetDownload { get; }

    Func<string?>? ResolveScoopCmd { get; }

    bool IsWslPlatformReady();

    bool IsWslDistroRegistered(string installId);

    bool IsHypervisorGuest();

    void ApplyWorkstationQuiet();

    bool ApplyShellChrome(ShellChromeRequest request);

    /// <summary>True when an <c>explorer</c> process is running (handoff / live chrome gate).</summary>
    bool IsExplorerProcessRunning();

    /// <summary>Best-effort: start explorer.exe when none is running.</summary>
    void TryStartExplorerIfMissing();

    /// <summary>True when bloom wallpaper + search hide still match live chrome.</summary>
    bool IsLiveShellChromeSticky();

    void TryStageWslTerminalMock(IReadOnlyList<string> distroNames);

    void SuppressWslOobe();

    /// <summary>Best-effort: tear down stuck CloudExperienceHost OOBE overlay after Shell unlock.</summary>
    void TryDismissOobeOverlay();

    /// <summary>Boot generation. Null when the guest cannot read it.</summary>
    BootTick? ReadBootTick();
}

/// <summary>
/// Shell tenure inputs. <see cref="Evidence"/> is required because no honest outcome exists without
/// a durable record.
/// </summary>
public sealed record ShellEnvironment(
    TimeProvider Time,
    IGuestMachine Guest,
    ISplashPresenter Splash,
    IEvidenceSink Evidence,
    string? GuestWingetImportPath = null);

/// <summary>OS reboot after NeedsReboot checkpoint (ticket 16). Nullable in tests; production wires Win32.</summary>
public interface ISystemReboot
{
    void RequestReboot();
}

/// <summary>
/// SetupComplete/SYSTEM: remove leftover OOBE temp accounts (defaultuser0). Best-effort; must not throw.
/// </summary>
public interface ILocalAccounts
{
    void TryDeleteLocalUserAndProfile(string username, string? deferUntilUserLogon = null);
}

public sealed record AppxPackageInfo(
    string PackageFullName,
    string PackageFamilyName,
    string? DisplayName);

/// <summary>FirstLogon AppX safety net (ticket 13) — fake in S3; WinRT adapter in production.</summary>
public interface IAppxPackageManager
{
    IReadOnlyList<AppxPackageInfo> FindRegisteredByCatalogId(string catalogId);

    IReadOnlyList<AppxPackageInfo> FindProvisionedByCatalogId(string catalogId);

    Task RemovePackageAsync(string packageFullName, CancellationToken ct = default);

    Task DeprovisionPackageFamilyAsync(string packageFamilyName, CancellationToken ct = default);

    /// <summary>
    /// Ensure <c>HKLM\...\AppxAllUserStore\Deprovisioned\&lt;PFN&gt;</c> exists (FU rehydrate survival).
    /// Idempotent. Returns false when the mark could not be created (e.g. medium-IL).
    /// </summary>
    bool EnsureDeprovisionedMark(string packageFamilyName);

    /// <summary>
    /// Register a provisioned package family for the current user (winget / App Installer FirstLogon).
    /// </summary>
    Task RegisterPackageFamilyForCurrentUserAsync(string packageFamilyName, CancellationToken ct = default);

    /// <summary>
    /// SetupComplete/SYSTEM: grant LocalSystem FullControl on staged App Installer framework
    /// packages. Inbox ACLs often leave SYSTEM RX-only; AppXDeploymentServer then fails Trust Label
    /// registration (error surfaces as logo.png access denied for S-1-5-18).
    /// </summary>
    void EnsureSystemFullControlOnWingetFrameworkPackages();

    /// <summary>
    /// Resolve <c>winget.exe</c> under the current user's registered DesktopAppInstaller package.
    /// </summary>
    string? TryResolveWingetExecutablePath();
}

public interface IWinlogonRegistry
{
    void SetAutoLogon(string username, string password);

    string? GetDefaultUserName();

    bool GetAutoAdminLogon();

    string? GetShell();

    void SetShell(string path);

    void GrantShellUnlockAccess(string username);

    /// <summary>
    /// Reset Winlogon <c>AutoLogonCount</c> (and keep <c>AutoAdminLogon=1</c>) so a
    /// mid-tenure reboot does not consume the unattend LogonCount budget.
    /// Does not touch the stored password.
    /// </summary>
    void ReArmAutoLogonCount(int logonCount = 5);
}

/// <summary>
/// Best-effort erase of branded WinMint payload after Shell Complete (ADR-004).
/// </summary>
public interface IResidueCleaner
{
    /// <summary>
    /// Arm HKCU RunOnce Autologon clear + chrome re-stamp (idempotent SetValue).
    /// Call at Complete unlock — before explorer wait/settle — so a mid-settle death
    /// still re-stamps on next Autologon.
    /// </summary>
    void TryScheduleDeferredAutoLogonClear();

    void TryEraseAfterComplete();
}

public sealed record RegionState(
    string? Locale,
    int? GeoId,
    string? TimeZoneId,
    bool? LocationServicesEnabled);

/// <summary>Sticky DMA setup region (<c>DeviceRegion</c>), distinct from visible user Geo.</summary>
public enum DmaSetupRegionEnsureResult
{
    AlreadyOk,
    Repaired,
}

/// <summary>Access policy for <see cref="ProvisioningSession.EnsureDmaSetupRegion"/>.</summary>
internal enum DmaSetupRegionPolicy
{
    /// <summary>SetupComplete: UnauthorizedAccess fail-open (OOBE may still hold the key).</summary>
    MachineSetup,

    /// <summary>FirstLogon settle: repair/verify fail-closed.</summary>
    Settle,
}

internal enum DmaSetupRegionLatchKind
{
    Ok,
    MissingPort,
    AccessDeniedSoft,
    Failed,
}

internal readonly record struct DmaSetupRegionLatch(
    DmaSetupRegionLatchKind Kind,
    DmaSetupRegionEnsureResult? EnsureResult,
    string? Message);

/// <summary>Setup region port. DMA = EU Digital Markets Act (<see cref="WinMint.Contracts.DmaInterop"/>).</summary>
public interface IDmaSetupRegion
{
    /// <summary>
    /// Ensure sticky setup region is Ireland. Returns AlreadyOk or Repaired.
    /// Throws when post-write verify still fails.
    /// </summary>
    DmaSetupRegionEnsureResult EnsureIreland();
}

public interface IRegionSnapshot
{
    void Apply(DmaSettleTarget target);

    RegionState Read();
}

public readonly record struct ProcessStartResult(int ExitCode);

public interface IProcessHost
{
    Task<ProcessStartResult> RunAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        CancellationToken ct = default);
}

/// <summary>External HTTP boundary for downloading a selected GitHub release asset.</summary>
public interface IAssetDownload
{
    Task<string?> TryDownloadGitHubReleaseAssetAsync(
        string repo,
        IReadOnlyList<string> assetNameCandidates,
        CancellationToken ct = default);

    Task<string?> TryDownloadVerifiedAsync(
        string url,
        string sha256Hex,
        string destinationDirectory,
        string fileName,
        CancellationToken ct = default);
}

public interface ISplashPresenter
{
    void Show();

    void SetStatus(SessionStatus status);
}

/// <summary>Boot generation from the prefetch BootId. Not a clock.</summary>
public readonly record struct BootTick(long BootId);

public sealed record TenureState(
    bool CheckpointInProgress,
    DateTimeOffset? HeartbeatUtc,
    long? BootId = null,
    string? Phase = null,
    int? ResumeCount = null);

public interface ICheckpointStore
{
    TenureState ReadTenure();

    /// <summary>
    /// Line 1 is UTC for diagnosis. Then boot id, checkpoint phase, and how many times
    /// this boot has started that phase. A missing boot id, phase, or count is stale.
    /// The stale check does not read the UTC line.
    /// </summary>
    void WriteHeartbeat(DateTimeOffset utcNow, long? bootId, string? phase, int? resumeCount);

    /// <summary>Last splash/session phase code under ProgramData (survives mid-settle death).</summary>
    void WriteTenurePhase(string code);

    void WriteCheckpoint(CheckpointState state);

    CheckpointState? TryReadCheckpoint();

    void ClearCheckpoint();
}

public interface IEvidenceSink
{
    EvidenceSnapshot Write(ProvisioningEvidenceFile document);

    EvidenceSnapshot Write(PackagesEvidenceFile document);
}

/// <summary>Write-only projection for S4 harness — never read by the session phase machine.</summary>
public sealed record ProvisioningEvidenceFile(
    [property: JsonPropertyName("schemaVersion")] string SchemaVersion,
    [property: JsonPropertyName("outcome")] string Outcome,
    [property: JsonPropertyName("statusCode")] string StatusCode,
    [property: JsonPropertyName("statusMessage")] string StatusMessage,
    [property: JsonPropertyName("phases")] IReadOnlyList<string> Phases,
    [property: JsonPropertyName("firstPaintMs")] long? FirstPaintMs = null,
    [property: JsonPropertyName("smokeRunId")] string? SmokeRunId = null);

public sealed record PackageFailureEntry(
    [property: JsonPropertyName("jobId")] string JobId,
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("exitCode")] int ExitCode,
    [property: JsonPropertyName("message")] string? Message = null);

public sealed record PackagesEvidenceFile(
    [property: JsonPropertyName("schemaVersion")] string SchemaVersion,
    [property: JsonPropertyName("failures")] IReadOnlyList<PackageFailureEntry> Failures);
