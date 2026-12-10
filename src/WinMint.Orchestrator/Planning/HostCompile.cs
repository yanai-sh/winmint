using System.Collections.ObjectModel;

using WinMint.Contracts;

namespace WinMint.Orchestrator;

/// <summary>Orchestrator Profile → immutable approval → ImageServicing entry.</summary>
public static class HostCompile
{
    public const string StationPackProfileFileName = "winmint.profile.json";
    public const string StationPackPasswordFileName = "account.password";

    public static Result<HostPlan, HostComposeError> PlanDocument(
        Profile profile,
        HostComposeOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(profile);
        Profile owned = SnapshotProfile(profile);
        HostComposeOptions compose = options ?? new HostComposeOptions();
        RunOptions run = ToRunOptions(compose);
        Result<BuildArtifacts, Failure> planned = BuildPlan.Plan(owned, run);
        if (!planned.IsOk)
        {
            return ComposeFail<HostPlan>(planned.Error);
        }

        BuildArtifacts snapshot = SnapshotArtifacts(planned.Value);
        return Result.Ok<HostPlan, HostComposeError>(
            new HostPlan(snapshot, CreateReview(owned, snapshot, null, null, null, "profile", compose.AuthoredSelectionLabels)));
    }

    /// <summary>
    /// Station pack (#141) from an approved composition. Profile bytes are the Apply intent;
    /// ExportPlan siblings are inspection/interop only. Copies relative passwordPath from
    /// <see cref="HostComposition.SourceProfileDirectory"/> when the secret is not inline.
    /// </summary>
    public static Result<StationPackResult, Failure> ExportStationPack(
        HostComposition composition,
        string destinationDirectory) =>
        StationPackExporter.ExportStationPack(composition, destinationDirectory);

    /// <summary>
    /// Station pack (#141): Profile is the sole Apply intent; ExportPlan siblings are inspection/interop only.
    /// Writes Profile (+ password sidecar) before plan siblings so a failed pack never leaves plan-only debris.
    /// Password: materialised secret → sidecar (emit-defaults); passwordPath-only → copy from
    /// <paramref name="passwordSourceDirectory"/> or absolute path.
    /// </summary>
    public static Result<StationPackResult, Failure> ExportStationPack(
        HostPlan plan,
        Profile applyProfile,
        string destinationDirectory,
        string? passwordSourceDirectory = null) =>
        StationPackExporter.ExportStationPack(plan, applyProfile, destinationDirectory, passwordSourceDirectory);

    public static Result<Unit, Failure> ExportPlan(HostPlan plan, string destinationDirectory) =>
        StationPackExporter.ExportPlan(plan, destinationDirectory);

    public static Task<Result<HostComposition, HostComposeError>> ComposeAsync(
        Profile profile,
        HostComposeOptions options,
        ISourceMediaProbe? sourceMedia = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            string? sourceDirectory = !string.IsNullOrWhiteSpace(options.ProfileName)
                && Path.IsPathFullyQualified(options.ProfileName)
                    ? Path.GetDirectoryName(Path.GetFullPath(options.ProfileName))
                    : null;
            return ComposeCoreAsync(profile, options, sourceDirectory, sourceMedia, cancellationToken);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return Task.FromResult(Result.Fail<HostComposition, HostComposeError>(
                new HostComposeError("hostCompose.path.invalid", ex.Message)));
        }
    }

    public static async Task<Result<HostComposition, HostComposeError>> ComposeFileAsync(
        string profilePath,
        HostComposeOptions options,
        ISourceMediaProbe? sourceMedia = null,
        CancellationToken cancellationToken = default)
    {
        Result<Profile, IReadOnlyList<DocumentError>> loaded = ProfileFile.TryLoad(profilePath);
        if (!loaded.IsOk)
        {
            IReadOnlyList<DocumentError> documents = Array.AsReadOnly(loaded.Error.ToArray());
            return Result.Fail<HostComposition, HostComposeError>(
                new HostComposeError(
                    "hostCompose.profile.invalid",
                    string.Join("; ", documents.Select(static item => $"{item.Code}: {item.Message}")),
                    documents));
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(profilePath);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return Result.Fail<HostComposition, HostComposeError>(
                new HostComposeError("hostCompose.profile.invalid", ex.Message));
        }

        HostComposeOptions named = options with { ProfileName = fullPath };
        return await ComposeCoreAsync(
                loaded.Value,
                named,
                Path.GetDirectoryName(fullPath),
                sourceMedia,
                cancellationToken)
            .ConfigureAwait(false);
    }

    public static async Task<Result<ImageEvidence, Failure>> ApplyAsync(
        HostComposition composition,
        IElevatedPlanRunner? runner = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(composition);

        SourceIsoIdentity frozen = composition.Review.SourceMedia!.SourceIso;
        Result<bool, Failure> same =
            await frozen.MatchesCurrentAsync(composition.SourceIsoPath, cancellationToken).ConfigureAwait(false);
        if (!same.IsOk)
        {
            return Result.Fail<ImageEvidence, Failure>(same.Error);
        }

        if (!same.Value)
        {
            return Result.Fail<ImageEvidence, Failure>(
                new Failure(
                    "hostCompile.sourceIso.changed",
                    "Source ISO changed after composition; compose again before Apply."));
        }

        Directory.CreateDirectory(composition.WorkDirectory);
        ServicingRun run = new(
            composition.SourceIsoPath,
            composition.WorkDirectory,
            composition.OutputIsoPath,
            composition.Review.SourceMedia.Selected!.Index,
            frozen.Sha256,
            frozen.Length,
            composition.Review.SourceMedia.Selected);
        return await ImageServicing.ApplyAsync(
                composition.Artifacts,
                run,
                runner ?? new PwshElevatedPlanRunner(),
                cancellationToken)
            .ConfigureAwait(false);
    }

    private static async Task<Result<HostComposition, HostComposeError>> ComposeCoreAsync(
        Profile profile,
        HostComposeOptions options,
        string? sourceProfileDirectory,
        ISourceMediaProbe? sourceMedia,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(options);
        IReadOnlyList<string> authoredSelectionLabels = ReadOnly(
            options.AuthoredSelectionLabels
                ?.Where(static label => !string.IsNullOrWhiteSpace(label))
                .Select(static label => label.Trim())
            ?? []);
        if (string.IsNullOrWhiteSpace(options.SourceIsoPath))
        {
            return Result.Fail<HostComposition, HostComposeError>(
                new HostComposeError("hostCompose.sourceIso.missing", "Source ISO path is required."));
        }

        string source;
        string work;
        string output;
        try
        {
            source = Path.GetFullPath(options.SourceIsoPath.Trim());
            work = Path.GetFullPath(HostDefaults.ResolveWorkDirectory(options.ImageQuality, options.WorkDirectory));
            string stem = OutputIsoNaming.ProfileStem(options.ProfileName);
            output = string.IsNullOrWhiteSpace(options.OutputIsoPath)
                ? OutputIsoNaming.DefaultPath(work, stem + ".profile.json", options.ImageQuality)
                : Path.GetFullPath(options.OutputIsoPath.Trim());
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return Result.Fail<HostComposition, HostComposeError>(
                new HostComposeError("hostCompose.path.invalid", ex.Message));
        }

        int selectedIndex = options.WimIndex ?? ImageServicing.DefaultProWimIndex;
        Result<SourceMediaReview, Failure> probed = await (sourceMedia ?? SourceMediaProbe.Instance)
            .ProbeAsync(source, selectedIndex, cancellationToken)
            .ConfigureAwait(false);
        if (!probed.IsOk)
        {
            return ComposeFail<HostComposition>(probed.Error);
        }

        SourceMediaReview media = SnapshotMedia(probed.Value);
        if (media.Selected is null)
        {
            SourceMediaSelectionMismatch mismatch = media.SelectionMismatch
                ?? new SourceMediaSelectionMismatch(
                    selectedIndex,
                    "wim.probe.indexMissing",
                    $"Source ISO does not contain WIM index {selectedIndex}.");
            return Result.Fail<HostComposition, HostComposeError>(
                new HostComposeError(mismatch.Code, mismatch.Message));
        }
        if (string.IsNullOrWhiteSpace(media.Selected.Name)
            || string.IsNullOrWhiteSpace(media.Selected.Architecture)
            || string.IsNullOrWhiteSpace(media.Selected.Edition)
            || string.IsNullOrWhiteSpace(media.Selected.Build))
        {
            return Result.Fail<HostComposition, HostComposeError>(
                new HostComposeError(
                    "hostCompose.sourceMedia.incomplete",
                    "Selected WIM must report name, architecture, edition, and build."));
        }
        string selectedArchitecture = PackageCatalog.NormalizeArch(media.Selected.Architecture);
        if (!string.IsNullOrWhiteSpace(options.ImageArchitecture)
            && !string.Equals(
                PackageCatalog.NormalizeArch(options.ImageArchitecture),
                selectedArchitecture,
                StringComparison.Ordinal))
        {
            return Result.Fail<HostComposition, HostComposeError>(
                new HostComposeError(
                    "hostCompose.imageArchitecture.mismatch",
                    $"Selected WIM architecture '{media.Selected.Architecture}' does not match '{options.ImageArchitecture}'."));
        }

        int? selectedBuild = WimIndexInfo.TryParseFamily(media.Selected.Version, media.Selected.Build, out int family)
            ? family
            : null;
        if (options.WindowsBuild is int expectedBuild && selectedBuild != expectedBuild)
        {
            return Result.Fail<HostComposition, HostComposeError>(
                new HostComposeError(
                    "hostCompose.windowsBuild.mismatch",
                    $"Selected WIM Version family '{selectedBuild}' does not match '{expectedBuild}'."));
        }

        Profile ownedProfile = SnapshotProfile(profile);
        byte[] canonical = BuildPlan.SerializeProfile(ownedProfile);
        RunOptions run = ToRunOptions(options, source, output, selectedArchitecture, selectedBuild);
        Result<BuildArtifacts, Failure> planned = BuildPlan.Plan(ownedProfile, run);
        if (!planned.IsOk)
        {
            return ComposeFail<HostComposition>(planned.Error);
        }

        BuildArtifacts snapshot = SnapshotArtifacts(planned.Value);
        string stemValue = OutputIsoNaming.ProfileStem(options.ProfileName);
        HostReview review = CreateReview(
            ownedProfile,
            snapshot,
            media,
            work,
            output,
            stemValue,
            authoredSelectionLabels);
        return Result.Ok<HostComposition, HostComposeError>(
            new HostComposition(
                snapshot,
                review,
                canonical,
                sourceProfileDirectory,
                source,
                work,
                output));
    }

    private static HostReview CreateReview(
        Profile profile,
        BuildArtifacts artifacts,
        SourceMediaReview? media,
        string? work,
        string? output,
        string profileStem,
        IEnumerable<string>? authoredSelectionLabels) =>
        HostReviewFactory.Create(
            profile,
            artifacts,
            media,
            work,
            output,
            profileStem,
            authoredSelectionLabels);

    internal static Profile SnapshotProfile(Profile profile) =>
        profile.Snapshot();

    private static RunOptions ToRunOptions(
        HostComposeOptions options,
        string? sourceIsoPath = null,
        string? outputIsoPath = null,
        string? imageArchitecture = null,
        int? windowsBuild = null) =>
        new()
        {
            ImageQuality = options.ImageQuality,
            SourceIsoPath = sourceIsoPath ?? NullIfEmpty(options.SourceIsoPath),
            OutputIsoPath = outputIsoPath ?? NullIfEmpty(options.OutputIsoPath),
            ImageArchitecture = imageArchitecture ?? NullIfEmpty(options.ImageArchitecture),
            WindowsBuild = windowsBuild ?? options.WindowsBuild,
            PackageAuditStrict = options.PackageAuditStrict,
            PackageStrict = HostDefaults.ResolvePackageStrict(options.ImageQuality, options.PackageStrict),
            IncludeSmokeStubs = options.IncludeSmokeStubs,
            SmokePlumbing = options.SmokePlumbing,
            IncludeWslPlatform = options.IncludeWslPlatform,
            IncludeUsbMedia = options.IncludeUsbMedia,
            PackageCatalog = options.PackageCatalog,
        };

    private static string? NullIfEmpty(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value;

    private static BuildArtifacts SnapshotArtifacts(BuildArtifacts artifacts) =>
        artifacts with
        {
            Unattend = artifacts.Unattend with { },
            Jobs = artifacts.Jobs with
            {
                Jobs = ReadOnly(artifacts.Jobs.Jobs.Select(SnapshotJob)),
            },
            Stages = ReadOnly(artifacts.Stages),
            Dma = artifacts.Dma with
            {
                Settle = artifacts.Dma.Settle is null ? null : artifacts.Dma.Settle with { },
            },
            Manifest = artifacts.Manifest with { },
            Account = artifacts.Account with { },
            RemoveProvisionedAppx = ReadOnly(artifacts.RemoveProvisionedAppx),
            EffectivePackages = ReadOnly(artifacts.EffectivePackages),
            OfflinePolicies = ReadOnly(artifacts.OfflinePolicies),
            RemoveCapabilities = ReadOnly(artifacts.RemoveCapabilities),
            DisableOptionalFeatures = ReadOnly(artifacts.DisableOptionalFeatures),
            WingetImportJson = artifacts.WingetImportJson?.ToArray(),
            Drivers = artifacts.Drivers,
            OfflineDefaultUser = ReadOnly(artifacts.OfflineDefaultUser ?? []),
            EffectiveWinget = ReadOnly(artifacts.EffectiveWinget),
            EffectiveScoop = ReadOnly(artifacts.EffectiveScoop),
            EffectiveWsl = ReadOnly(artifacts.EffectiveWsl),
            PackageWireHonest = artifacts.PackageWireHonest,
        };

    internal static ProvisionJob SnapshotJob(ProvisionJob job) =>
        job with
        {
            WslFromFileAssetNames = job.WslFromFileAssetNames is null ? null : ReadOnly(job.WslFromFileAssetNames),
            ScoopBuckets = job.ScoopBuckets is null ? null : ReadOnly(job.ScoopBuckets),
        };

    private static SourceMediaReview SnapshotMedia(SourceMediaReview media) =>
        media with
        {
            Indexes = ReadOnly(media.Indexes.Select(static row => row with { })),
            Selected = media.Selected is null ? null : media.Selected with { },
            SelectionMismatch = media.SelectionMismatch is null ? null : media.SelectionMismatch with { },
        };

    internal static ReadOnlyCollection<T> ReadOnly<T>(IEnumerable<T> values) =>
        Array.AsReadOnly(values.ToArray());

    private static Result<T, HostComposeError> ComposeFail<T>(Failure failure) =>
        Result.Fail<T, HostComposeError>(new HostComposeError(failure.Code, failure.Message));
}
