using WinMint.Contracts;

namespace WinMint.Orchestrator;

public sealed record HostComposeOptions(
    string SourceIsoPath = "",
    ImageQualityLane ImageQuality = ImageQualityLane.Test,
    string? WorkDirectory = null,
    string? OutputIsoPath = null,
    int? WimIndex = null,
    PackageStrictOverride PackageStrict = PackageStrictOverride.FromLane,
    bool PackageAuditStrict = false,
    bool IncludeSmokeStubs = false,
    bool SmokePlumbing = false,
    bool IncludeWslPlatform = false,
    string? ImageArchitecture = null,
    int? WindowsBuild = null,
    string? ProfileName = null,
    PackageCatalog? PackageCatalog = null,
    IReadOnlyList<string>? AuthoredSelectionLabels = null,
    bool IncludeUsbMedia = false)
{
    public HostComposeOptions Snapshot() =>
        this with
        {
            AuthoredSelectionLabels = AuthoredSelectionLabels is null
                ? null
                : Array.AsReadOnly(AuthoredSelectionLabels.ToArray()),
        };

    public bool Equals(HostComposeOptions? other)
    {
        if (ReferenceEquals(this, other))
        {
            return true;
        }

        if (other is null)
        {
            return false;
        }

        return string.Equals(SourceIsoPath, other.SourceIsoPath, StringComparison.Ordinal)
            && ImageQuality == other.ImageQuality
            && string.Equals(WorkDirectory, other.WorkDirectory, StringComparison.Ordinal)
            && string.Equals(OutputIsoPath, other.OutputIsoPath, StringComparison.Ordinal)
            && WimIndex == other.WimIndex
            && PackageStrict == other.PackageStrict
            && PackageAuditStrict == other.PackageAuditStrict
            && IncludeSmokeStubs == other.IncludeSmokeStubs
            && SmokePlumbing == other.SmokePlumbing
            && IncludeWslPlatform == other.IncludeWslPlatform
            && IncludeUsbMedia == other.IncludeUsbMedia
            && string.Equals(ImageArchitecture, other.ImageArchitecture, StringComparison.Ordinal)
            && WindowsBuild == other.WindowsBuild
            && string.Equals(ProfileName, other.ProfileName, StringComparison.Ordinal)
            && ReferenceEquals(PackageCatalog, other.PackageCatalog)
            && (AuthoredSelectionLabels ?? []).SequenceEqual(
                other.AuthoredSelectionLabels ?? [],
                StringComparer.Ordinal);
    }

    public override int GetHashCode()
    {
        HashCode hash = new();
        hash.Add(SourceIsoPath, StringComparer.Ordinal);
        hash.Add(ImageQuality);
        hash.Add(WorkDirectory, StringComparer.Ordinal);
        hash.Add(OutputIsoPath, StringComparer.Ordinal);
        hash.Add(WimIndex);
        hash.Add(PackageStrict);
        hash.Add(PackageAuditStrict);
        hash.Add(IncludeSmokeStubs);
        hash.Add(SmokePlumbing);
        hash.Add(IncludeWslPlatform);
        hash.Add(IncludeUsbMedia);
        hash.Add(ImageArchitecture, StringComparer.Ordinal);
        hash.Add(WindowsBuild);
        hash.Add(ProfileName, StringComparer.Ordinal);
        hash.Add(PackageCatalog);
        if (AuthoredSelectionLabels is not null)
        {
            foreach (string label in AuthoredSelectionLabels)
            {
                hash.Add(label, StringComparer.Ordinal);
            }
        }

        return hash.ToHashCode();
    }
}

public sealed record HostComposeError(
    string Code,
    string Message,
    IReadOnlyList<DocumentError>? Documents = null);

public sealed record HostReview(
    Profile AuthoredProfile,
    string AuthoredProfileJson,
    SourceMediaReview? SourceMedia,
    string? WorkDirectory,
    string? OutputIsoPath,
    string ProfileStem,
    ImageQualityLane ImageQuality,
    bool PackageStrict,
    bool RequiresNetwork,
    IReadOnlyList<string> RemoveProvisionedAppx,
    IReadOnlyList<EffectivePackageFact> EffectivePackages,
    IReadOnlyList<ProvisionJob> Jobs,
    IReadOnlyList<ServicingOpcode> Stages,
    bool BraveSelected,
    IReadOnlyList<string> EffectiveWinget,
    IReadOnlyList<string> EffectiveScoop,
    IReadOnlyList<string> EffectiveWsl,
    IReadOnlyList<string> AuthoredSelectionLabels,
    bool PackageWireHonest)
{
    /// <summary>
    /// Wipe-ready claim: Release ∧ package-strict ∧ package wire honest (WSL installIds attested).
    /// </summary>
    public bool IsGateB =>
        ImageQuality == ImageQualityLane.Release && PackageStrict && PackageWireHonest;

    public string Honesty
    {
        get
        {
            string wifi = AuthoredProfile.Account.RequireWifiDuringOobe
                ? "requireWifiDuringOobe=true (OOBE may show Network page)"
                : "requireWifiDuringOobe=false (OOBE Network page hidden)";
            string head = $"requiresNetwork={(RequiresNetwork ? "true" : "false")}; {wifi}";
            List<string> lines = [head];
            if (RequiresNetwork)
            {
                lines.Add(
                    "Warning: FirstLogon needs outbound network (packages and/or online AppX removes).");
            }

            if (ImageQuality == ImageQualityLane.Release && PackageStrict && !PackageWireHonest)
            {
                lines.Add(
                    "Warning: package wire not Gate B (WSL installIds unattested or missing from review facts).");
            }

            return string.Join(Environment.NewLine, lines);
        }
    }

    public string Diff => PlanDiff.Format(this);

    public string QuietSummary =>
        RemoveProvisionedAppx.Count > 0
            ? $"This build strips {RemoveProvisionedAppx.Count} apps."
            : "This build applies product defaults.";

    public string PickStrip
    {
        get
        {
            string[] labels = [.. AuthoredSelectionLabels
                .Where(static label => !string.IsNullOrWhiteSpace(label))
                .Select(static label => label.Trim())];
            return labels.Length == 0 ? string.Empty : string.Join(" · ", labels);
        }
    }

    public string QuietBlock
    {
        get
        {
            List<string> parts = [.. ProductPosture.QuietLabels];
            if (BraveSelected)
            {
                parts.Add("Brave policies");
            }

            return "Also applied quietly: " + string.Join(" · ", parts);
        }
    }

    public string WhatsIncluded => string.Join(" · ", PlanDiff.FriendlyRemoveNames(RemoveProvisionedAppx));

    public string PlanMeta =>
        $"Account {AuthoredProfile.Account.Username.Trim()} · region {AuthoredProfile.Dma.Settle.Locale} / {AuthoredProfile.Dma.Settle.TimeZoneId} · network {(RequiresNetwork ? "needed" : "not needed")} · DMA {(AuthoredProfile.Dma.Enabled ? "on" : "off")} · {ImageQuality} lane";
}

public sealed class HostComposition
{
    private readonly BuildArtifacts _artifacts;
    private readonly byte[] _profileUtf8;

    internal HostComposition(
        BuildArtifacts artifacts,
        HostReview review,
        byte[] profileUtf8,
        string? sourceProfileDirectory,
        string sourceIsoPath,
        string workDirectory,
        string outputIsoPath)
    {
        _artifacts = artifacts;
        Review = review;
        _profileUtf8 = [.. profileUtf8];
        SourceProfileDirectory = sourceProfileDirectory;
        SourceIsoPath = sourceIsoPath;
        WorkDirectory = workDirectory;
        OutputIsoPath = outputIsoPath;
    }

    public HostReview Review { get; }
    public string SourceIsoPath { get; }
    public string WorkDirectory { get; }
    public string OutputIsoPath { get; }
    public byte[] GetProfileUtf8() => [.. _profileUtf8];
    internal BuildArtifacts Artifacts => _artifacts;
    public string? SourceProfileDirectory { get; }
}

public sealed class HostPlan
{
    internal HostPlan(BuildArtifacts artifacts, HostReview review)
    {
        Artifacts = artifacts;
        Review = review;
    }

    public HostReview Review { get; }
    internal BuildArtifacts Artifacts { get; }
}

/// <summary>Station pack directory: Profile path is the Apply input; siblings are ExportPlan dump only.</summary>
public sealed record StationPackResult(string Directory, string ProfilePath);

public readonly record struct Unit;
