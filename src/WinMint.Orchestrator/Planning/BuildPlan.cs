using System.Text.Json.Serialization;

using WinMint.Contracts;

namespace WinMint.Orchestrator;

public static partial class BuildPlan
{
    public const string ProfileSchemaVersion = "winmint.profile/v1";
    public const string PlanStagesSchemaVersion = "winmint.plan.stages/v1";

    public const string IrelandSetupLocale = DmaInterop.IrelandLocale;
    public const int IrelandSetupGeoId = DmaInterop.IrelandGeoId;
    public const string IrelandSetupGeoName = DmaInterop.IrelandGeoName;

    /// <summary>
    /// Alpha: English (US) retail/business Source ISO only (<c>install.wim</c> DISM Languages = en-US).
    /// Matches <see cref="SourceUiLanguage"/> in unattend.
    /// </summary>
    public const string SupportedSourceInstallLanguage = "en-US";

    /// <summary>
    /// Display language of the English (US) Source ISO. <see cref="IrelandSetupLocale"/> is a locale, not an
    /// installed MUI pack — <c>UILanguage=en-IE</c> logs "not installed" and OOBE can reseal to Recovery.
    /// </summary>
    public const string SourceUiLanguage = SupportedSourceInstallLanguage;

    /// <summary>
    /// Whether FirstLogon needs outbound network before jobs.
    /// Derived from planned job kinds (winget/scoop/WSL install/online AppX) — not a Profile field.
    /// </summary>
    public static bool PlanRequiresNetwork(IEnumerable<ProvisionJob> jobs) =>
        jobs.Any(static j => JobRequiresOutboundNetwork(j.Kind));

    /// <summary>Job kinds that need outbound connectivity before they can run.</summary>
    public static bool JobRequiresOutboundNetwork(ProvisionJobKind kind) =>
        kind is ProvisionJobKind.Winget
            or ProvisionJobKind.WingetImport
            or ProvisionJobKind.Scoop
            or ProvisionJobKind.ScoopBatch
            or ProvisionJobKind.Wsl
            or ProvisionJobKind.AppxSafetyNet;

    /// <summary>Compose plan artifacts (jobs, stages, unattend, manifest) from a validated <see cref="Profile"/>.</summary>
    public static Result<BuildArtifacts, Failure> Plan(Profile profile, RunOptions? run = null)
    {
        RunOptions options = run ?? new RunOptions();

        if (string.Equals(profile.Account.Mode, AccountProfile.LocalAutoLogonMode, StringComparison.Ordinal)
            && string.IsNullOrEmpty(profile.Account.Password))
        {
            profile = profile with
            {
                Account = profile.Account with { Password = AccountProfile.DefaultLocalPassword },
            };
        }

        IReadOnlyList<string> appx = ProductPosture.UnionAppx(profile.RemoveProvisionedAppx);
        foreach (string id in appx)
        {
            if (!ProvisionedAppxCatalog.Ids.Contains(id))
            {
                return Result.Fail<BuildArtifacts, Failure>(
                    new Failure(
                        "debloat.removeProvisionedAppx.unknown",
                        $"removeProvisionedAppx id '{id}' is not in the shipped provisioned AppX catalog."));
            }
        }

        foreach (string id in profile.RemoveCapabilities)
        {
            if (!CapabilityCatalog.Ids.Contains(id))
            {
                return Result.Fail<BuildArtifacts, Failure>(
                    new Failure(
                        "debloat.removeCapabilities.unknown",
                        $"removeCapabilities id '{id}' is not in the shipped capability catalog."));
            }
        }

        foreach (string id in profile.DisableOptionalFeatures)
        {
            if (!OptionalFeatureCatalog.Ids.Contains(id))
            {
                return Result.Fail<BuildArtifacts, Failure>(
                    new Failure(
                        "debloat.disableOptionalFeatures.unknown",
                        $"disableOptionalFeatures id '{id}' is not in the shipped optional-feature catalog."));
            }
        }

        if (profile.Drivers is not null)
        {
            Failure? driverFail = ValidateDrivers(profile.Drivers, options);
            if (driverFail is not null)
            {
                return Result.Fail<BuildArtifacts, Failure>(driverFail.Value);
            }
        }

        if (options.SmokePlumbing)
        {
            if (!options.IncludeSmokeStubs)
            {
                return Result.Fail<BuildArtifacts, Failure>(
                    new Failure(
                        "run.smokePlumbing.stubsRequired",
                        "SmokePlumbing requires IncludeSmokeStubs (Smoke harness only)."));
            }

            if (options.ImageQuality != ImageQualityLane.Test)
            {
                return Result.Fail<BuildArtifacts, Failure>(
                    new Failure(
                        "run.smokePlumbing.testLaneRequired",
                        "SmokePlumbing is Test-lane only (not Release/Primary)."));
            }
        }

        PackageCatalog catalog = options.PackageCatalog ?? PackageCatalog.Default;
        string imageArchitecture = string.IsNullOrWhiteSpace(options.ImageArchitecture)
            ? PackageCatalog.DefaultImageArchitecture
            : PackageCatalog.NormalizeArch(options.ImageArchitecture);
        Result<PackagePlanSlice, Failure> packages = SoftwarePlan.TryPlan(
            profile,
            catalog,
            imageArchitecture,
            options.PackageAuditStrict,
            smokePlumbing: options.SmokePlumbing,
            includeWslPlatform: options.IncludeWslPlatform);
        if (!packages.IsOk)
        {
            return Result.Fail<BuildArtifacts, Failure>(packages.Error);
        }
        PackagePlanSlice packageSlice = packages.Value;

        string unattendXml = BuildOobeUnattendXml(profile);

        PoliciesProfile policies = profile.EffectivePolicies;
        if (!ProductPosture.TryNormalizeDohProvider(policies.DohProvider, out string? dohProvider, out string? dohPlanError))
        {
            return Result.Fail<BuildArtifacts, Failure>(
                new Failure("policies.dohProvider.unsupported", dohPlanError!));
        }

        // Product-constant FirstLogon jobs (ADR-005) + debloat safety net when remove-list non-empty.
        // smoke.stub.* only when RunOptions.IncludeSmokeStubs (Smoke/acceptance harness).
        List<ProvisionJob> jobList = [];
        if (options.IncludeSmokeStubs)
        {
            jobList.Add(new ProvisionJob("smoke.stub.ready", ProvisionJobKind.Stub));
            jobList.Add(new ProvisionJob("smoke.stub.complete", ProvisionJobKind.Stub));
        }

        jobList.Add(new ProvisionJob("onedrive.uninstall", ProvisionJobKind.OneDriveUninstall));
        jobList.Add(new ProvisionJob("reservedStorage.disable", ProvisionJobKind.ReservedStorageDisable));
        jobList.Add(new ProvisionJob("workstation.quiet", ProvisionJobKind.WorkstationQuiet));
        if (dohProvider is not null)
        {
            DohProviderSpec? doh = ProductPosture.ResolveDoh(dohProvider);
            if (doh is null)
            {
                return Result.Fail<BuildArtifacts, Failure>(
                    new Failure(
                        "policies.dohProvider.unsupported",
                        $"policies.dohProvider '{dohProvider}' is unsupported (use cloudflare, google, or quad9)."));
            }

            jobList.Add(new ProvisionJob(
                $"doh.{dohProvider}",
                ProvisionJobKind.DohSet,
                PackageId: dohProvider,
                DohPrimary: doh.Primary,
                DohSecondary: doh.Secondary,
                DohTemplate: doh.DohTemplate));
        }

        if (appx.Count > 0 && profile.DebloatMode == DebloatMode.Online && !options.SmokePlumbing)
        {
            jobList.Add(new ProvisionJob("debloat.appx.safetyNet", ProvisionJobKind.AppxSafetyNet));
        }

        jobList.AddRange(packageSlice.Jobs);
        jobList.Add(new ProvisionJob("shell.chrome", ProvisionJobKind.ShellChrome));
        if (packageSlice.EffectivePackages.Any(IsDesktopSurfacePackage))
        {
            jobList.Add(new ProvisionJob("shell.desktop", ProvisionJobKind.ShellDesktop));
        }

        JobsArtifact jobs = new(JobsWire.SchemaVersion, jobList);

        // Stamp HKLM policies before AppX/capability/driver DISM mutations.
        bool injectDrivers = profile.Drivers is not null;
        bool braveSelected = packageSlice.EffectivePackages.Any(
            package => package.Source is EffectivePackageSource.Winget or EffectivePackageSource.Store
                && string.Equals(
                    package.ResolvedInstallId,
                    ProductPosture.BraveWingetId,
                    StringComparison.OrdinalIgnoreCase));
        IReadOnlyList<OfflinePolicyRow> policyRows = ProductPosture.ComposePolicies(
            includeBraveDebloat: braveSelected,
            includeDriverHygiene: injectDrivers);

        List<ServicingOpcode> stages =
        [
            ServicingOpcode.MountInstallWim,
            ServicingOpcode.StampOfflinePolicies,
            ServicingOpcode.EraseOfflineOneDrive,
        ];

        // Offline DISM remove whenever the effective remove-list is non-empty.
        // DebloatMode.Online still runs FirstLogon safety net; Offline is the image-time pass.
        if (appx.Count > 0)
        {
            stages.Add(ServicingOpcode.RemoveProvisionedAppx);
        }

        if (profile.RemoveCapabilities.Count > 0)
        {
            stages.Add(ServicingOpcode.RemoveCapabilities);
        }

        if (profile.DisableOptionalFeatures.Count > 0)
        {
            stages.Add(ServicingOpcode.DisableOptionalFeatures);
        }

        DriverInject? drivers = null;
        if (injectDrivers)
        {
            SurfaceDriverDevice device = SurfaceDriverCatalog.Devices[profile.Drivers!.DeviceId];
            stages.Add(ServicingOpcode.InjectDrivers);
            // The USB image for this Surface gets the classified offline set. Smoke's Test
            // apply does not publish USB media, so its install.wim stays on the boot subset.
            // ImageQuality stays whatever the caller set; this does not select Release export.
            string installDriverSet = options.IncludeUsbMedia
                && string.Equals(device.Id, "surface-laptop-7", StringComparison.OrdinalIgnoreCase)
                ? "Classified"
                : "Boot";
            drivers = new DriverInject(
                device.Id,
                device.DetailsUrl,
                device.ExpectedFileNameRegex,
                installDriverSet);
        }

        stages.Add(ServicingOpcode.StagePayload);
        stages.Add(ServicingOpcode.StampOfflineDefaultUser);
        stages.Add(ServicingOpcode.StageOobeUnattend);
        stages.Add(ServicingOpcode.StampOfflineShell);
        stages.Add(ServicingOpcode.AddQualityUpdates);
        stages.Add(ServicingOpcode.PatchBootWimApply);
        stages.Add(ServicingOpcode.ExportWim);
        if (options.IncludeUsbMedia)
        {
            stages.Add(ServicingOpcode.PublishUsbMedia);
        }

        stages.Add(ServicingOpcode.BuildIso);

        BuildArtifacts artifacts = new(
            new UnattendArtifact(unattendXml),
            jobs,
            stages,
            new DmaContract(profile.Dma.Enabled, profile.Dma.Enabled ? profile.Dma.Settle : null),
            new BuildManifest(options.ImageQuality, PlanRequiresNetwork(jobList)),
            profile.Account,
            appx,
            packageSlice.EffectivePackages,
            policyRows,
            profile.RemoveCapabilities,
            profile.DisableOptionalFeatures,
            packageSlice.WingetImportJson,
            options.PackageStrict,
            braveSelected,
            drivers,
            ProductPosture.ComposeDefaultUserRows(),
            packageSlice.EffectiveWinget,
            packageSlice.EffectiveScoop,
            packageSlice.EffectiveWsl,
            packageSlice.PackageWireHonest);

        return Result.Ok<BuildArtifacts, Failure>(artifacts);
    }

    internal static string BuildOobeUnattendXml(Profile profile) =>
        UnattendXmlBuilder.BuildOobeUnattendXml(profile);

    private static Failure? ValidateDrivers(DriversProfile drivers, RunOptions options)
    {
        if (!string.Equals(drivers.Source, SurfaceDriverCatalog.SourceSurfaceCatalog, StringComparison.OrdinalIgnoreCase))
        {
            return new Failure(
                "drivers.source.unsupported",
                $"drivers.source '{drivers.Source}' is unsupported (only '{SurfaceDriverCatalog.SourceSurfaceCatalog}' in this vertical).");
        }

        if (!SurfaceDriverCatalog.TryGet(drivers.DeviceId, out SurfaceDriverDevice? device) || device is null)
        {
            return new Failure(
                "drivers.deviceId.unknown",
                $"drivers.deviceId '{drivers.DeviceId}' is not in the Surface driver catalog.");
        }

        if (!string.IsNullOrWhiteSpace(options.ImageArchitecture))
        {
            string imageArch = SurfaceDriverCatalog.NormalizeArchitecture(options.ImageArchitecture);
            if (!string.Equals(imageArch, device.Architecture, StringComparison.OrdinalIgnoreCase))
            {
                return new Failure(
                    "drivers.architecture.mismatch",
                    $"drivers.deviceId '{device.Id}' targets {device.Architecture}, but the image architecture is {options.ImageArchitecture}.");
            }
        }

        if (options.WindowsBuild is int build && build < device.MinimumWindowsBuild)
        {
            return new Failure(
                "drivers.windowsBuild.tooLow",
                $"drivers.deviceId '{device.Id}' requires Windows build {device.MinimumWindowsBuild} or later; source build is {build}.");
        }

        return null;
    }

    private static bool IsDesktopSurfacePackage(EffectivePackageFact package) =>
        package.Source is EffectivePackageSource.Winget or EffectivePackageSource.Store
        && (string.Equals(package.ResolvedInstallId, ProductPosture.YasbWingetId, StringComparison.OrdinalIgnoreCase)
            || string.Equals(package.ResolvedInstallId, ProductPosture.KomorebiWingetId, StringComparison.OrdinalIgnoreCase));
}

internal sealed record WingetImportFile(
    [property: JsonPropertyName("$schema")] string Schema,
    [property: JsonPropertyName("CreationDate")] DateTimeOffset CreationDate,
    [property: JsonPropertyName("Sources")] WingetImportSourceFile[] Sources);

internal sealed record WingetImportSourceFile(
    [property: JsonPropertyName("SourceDetails")] WingetSourceDetailsFile SourceDetails,
    [property: JsonPropertyName("Packages")] IReadOnlyList<WingetImportPackageFile> Packages);

internal sealed record WingetSourceDetailsFile(
    [property: JsonPropertyName("Name")] string Name,
    [property: JsonPropertyName("Identifier")] string Identifier,
    [property: JsonPropertyName("Argument")] string Argument,
    [property: JsonPropertyName("Type")] string Type);

internal sealed record WingetImportPackageFile(
    [property: JsonPropertyName("PackageIdentifier")] string PackageIdentifier,
    [property: JsonPropertyName("InitialOverrideArguments")] string? InitialOverrideArguments);

[JsonSerializable(typeof(WingetImportFile))]
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
internal sealed partial class WingetImportJsonContext : JsonSerializerContext;
