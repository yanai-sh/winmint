using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WinMint.Orchestrator;

/// <summary>Apply work-directory layout. One construction site for every workdir leaf.</summary>
public sealed class ServicingWorkspace
{
    public const string LogsDirectoryName = "logs";
    public const string PayloadDirectoryName = "payload";
    public const string MediaDirectoryName = "media";
    public const string EvidenceFileName = "evidence.json";
    public const string ExpectedEvidenceFileName = "expected-evidence.json";
    public const string FailureFileName = "failure.json";
    public const string ApplyStatusFileName = "apply-status.txt";
    public const string ApplyEventsFileName = ApplyEvents.FileName;
    public const string DismTranscriptFileName = "dism-transcript.log";
    public const string StagesFileName = "stages.json";
    /// <summary>Plan honesty leaf (<c>requiresNetwork</c>) — survives Apply staging clear; not <see cref="WorkspaceFileName"/>.</summary>
    public const string PlanManifestFileName = "manifest.json";
    public const string WorkspaceFileName = "workspace.json";
    public const string InstallWimFileName = "install.wim";
    public const string UnattendFileName = "unattend.xml";
    public const string DigestsFileName = "digests.json";
    public const string PreparedMediaFileName = "prepared-media.json";
    public const string UsbMediaReceiptFileName = "usb-media.json";
    public const string IncomingMediaPrefix = "media.incoming-";
    public const string PreviousMediaPrefix = "media.previous-";
    public const string PoliciesFileName = "policies.json";
    public const string DefaultUserFileName = "default-user.json";
    public const string LayoutModificationFileName = "LayoutModification.xml";
    public const string PackageFamilyNamesFileName = "packageFamilyNames.json";
    public const string CapabilityNamesFileName = "capabilityNames.json";
    public const string FeatureNamesFileName = "featureNames.json";
    public const string WingetConfigurationFileName = "configuration.winget";
    public const string QualityPackagesDirectoryName = "quality-packages";

    public ServicingWorkspace(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        Root = Path.GetFullPath(root);
        Logs = Path.Combine(Root, LogsDirectoryName);
        Payload = Path.Combine(Root, PayloadDirectoryName);
        Media = Path.Combine(Root, MediaDirectoryName);
        Evidence = Path.Combine(Root, EvidenceFileName);
        ExpectedEvidence = Path.Combine(Root, ExpectedEvidenceFileName);
        Failure = Path.Combine(Root, FailureFileName);
        ApplyStatus = Path.Combine(Root, ApplyStatusFileName);
        ApplyEventsPath = Path.Combine(Root, ApplyEventsFileName);
        DismTranscript = Path.Combine(Root, DismTranscriptFileName);
        Stages = Path.Combine(Root, StagesFileName);
        PlanManifest = Path.Combine(Root, PlanManifestFileName);
        WorkspaceManifest = Path.Combine(Root, WorkspaceFileName);
        InstallWim = Path.Combine(Root, InstallWimFileName);
        Unattend = Path.Combine(Root, UnattendFileName);
        Digests = Path.Combine(Logs, DigestsFileName);
        PreparedMedia = Path.Combine(Root, PreparedMediaFileName);
        UsbMediaReceipt = Path.Combine(Root, UsbMediaReceiptFileName);
        QualityPackages = Path.Combine(Root, QualityPackagesDirectoryName);
    }

    public string Root { get; }
    public string Logs { get; }
    public string Payload { get; }
    public string Media { get; }
    public string Evidence { get; }
    public string ExpectedEvidence { get; }
    public string Failure { get; }
    public string ApplyStatus { get; }
    public string ApplyEventsPath { get; }
    public string DismTranscript { get; }
    public string Stages { get; }
    public string PlanManifest { get; }
    public string WorkspaceManifest { get; }
    public string InstallWim { get; }
    public string Unattend { get; }
    public string Digests { get; }
    public string PreparedMedia { get; }
    public string UsbMediaReceipt { get; }
    public string QualityPackages { get; }

    public static string HostPreparedMediaRoot => PreparedMediaIdentity.Root;

    public IReadOnlyDictionary<string, string> LeafMap() =>
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["root"] = Root,
            ["logs"] = Logs,
            ["payload"] = Payload,
            ["media"] = Media,
            ["evidence"] = Evidence,
            ["expectedEvidence"] = ExpectedEvidence,
            ["failure"] = Failure,
            ["applyStatus"] = ApplyStatus,
            ["applyEvents"] = ApplyEventsPath,
            ["dismTranscript"] = DismTranscript,
            ["stages"] = Stages,
            ["planManifest"] = PlanManifest,
            ["installWim"] = InstallWim,
            ["unattend"] = Unattend,
            ["digests"] = Digests,
            ["preparedMedia"] = PreparedMedia,
            ["usbMediaReceipt"] = UsbMediaReceipt,
            ["qualityPackages"] = QualityPackages,
            ["incomingMediaPrefix"] = IncomingMediaPrefix,
            ["previousMediaPrefix"] = PreviousMediaPrefix,
            ["hostPreparedMediaRoot"] = HostPreparedMediaRoot,
        };

    public ApplyProgress? TryReadProgress(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(ApplyStatus))
        {
            return null;
        }

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            // ponytail: small status file; Share ReadWrite so the elevated kernel loop can rewrite while we poll
            using FileStream stream = new(
                ApplyStatus,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            using StreamReader reader = new(stream);
            string? stage = null;
            string? log = null;
            long? seq = null;
            while (reader.ReadLine() is { } line)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (line.StartsWith("stage=", StringComparison.Ordinal))
                {
                    stage = line["stage=".Length..].Trim();
                }
                else if (line.StartsWith("log=", StringComparison.Ordinal))
                {
                    log = line["log=".Length..].Trim();
                }
                else if (line.StartsWith("seq=", StringComparison.Ordinal)
                    && long.TryParse(
                        line["seq=".Length..].Trim(),
                        NumberStyles.Integer,
                        CultureInfo.InvariantCulture,
                        out long parsed))
                {
                    seq = parsed;
                }
            }

            return stage is null
                ? null
                : new ApplyProgress(stage, string.IsNullOrWhiteSpace(log) ? null : log, seq);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    public ServicingFailure? TryReadFailure()
    {
        if (!File.Exists(Failure))
        {
            return null;
        }

        try
        {
            using FileStream stream = new(
                Failure,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            FailureFile? failure = JsonSerializer.Deserialize(
                stream,
                ServicingJsonContext.Default.FailureFile);
            if (failure is null)
            {
                return null;
            }

            string? opcode = string.IsNullOrWhiteSpace(failure.Opcode) ? null : failure.Opcode.Trim();
            string? message = string.IsNullOrWhiteSpace(failure.Message) ? null : failure.Message.Trim();
            return opcode is null && message is null ? null : new ServicingFailure(opcode, message);
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static ServicingFailure? TryReadFailure(string workDirectory) =>
        string.IsNullOrWhiteSpace(workDirectory)
            ? null
            : new ServicingWorkspace(workDirectory).TryReadFailure();

    public void WriteManifest()
    {
        Directory.CreateDirectory(Root);
        File.WriteAllBytes(
            WorkspaceManifest,
            JsonSerializer.SerializeToUtf8Bytes(
                new Dictionary<string, string>(LeafMap(), StringComparer.Ordinal),
                ServicingJsonContext.Default.DictionaryStringString));
    }
}

public readonly record struct ApplyProgress(string Stage, string? LogPath, long? Seq = null);

public readonly record struct ServicingFailure(string? Opcode, string? Message);

internal sealed record ExpectedEvidenceFile(
    [property: JsonPropertyName("schemaVersion")] string SchemaVersion,
    [property: JsonPropertyName("lane")] string Lane,
    [property: JsonPropertyName("packageStrict")] bool PackageStrict,
    [property: JsonPropertyName("expectDrivers")] bool ExpectDrivers,
    [property: JsonPropertyName("expectFuPosture")] bool ExpectFuPosture,
    [property: JsonPropertyName("requiredDigestKeys")] IReadOnlyList<string> RequiredDigestKeys,
    [property: JsonPropertyName("requiredDigestValues")] Dictionary<string, string> RequiredDigestValues,
    [property: JsonPropertyName("requiredJobKinds")] IReadOnlyList<string> RequiredJobKinds,
    [property: JsonPropertyName("requiredWingetIds")] IReadOnlyList<string> RequiredWingetIds,
    [property: JsonPropertyName("requiredWslPackageIds")] IReadOnlyList<string> RequiredWslPackageIds,
    // Frozen HostReview package-wire honesty — wipe-ready Gate B consumes this; do not re-derive in PS.
    [property: JsonPropertyName("packageWireHonest")] bool PackageWireHonest);

internal sealed record PreparedMediaAuditFile(
    [property: JsonPropertyName("schemaVersion")] string SchemaVersion,
    [property: JsonPropertyName("source.isoSha256")] string? SourceIsoSha256 = null,
    [property: JsonPropertyName("source.isoLength")] long? SourceIsoLength = null,
    [property: JsonPropertyName("source.index")] int? SourceIndex = null,
    [property: JsonPropertyName("mediaCache.schema")] int? MediaCacheSchema = null,
    [property: JsonPropertyName("mediaCache.key")] string? MediaCacheKey = null,
    [property: JsonPropertyName("mediaCache.entryPath")] string? MediaCacheEntryPath = null,
    [property: JsonPropertyName("mediaCache.outcome")] string? MediaCacheOutcome = null,
    [property: JsonPropertyName("mediaCache.installWimSha256")] string? MediaCacheInstallWimSha256 = null,
    [property: JsonPropertyName("mediaCache.bootWimSha256")] string? MediaCacheBootWimSha256 = null,
    [property: JsonPropertyName("mediaCache.copyMode")] string? MediaCacheCopyMode = null,
    [property: JsonPropertyName("mediaCache.recoveryAction")] string? MediaCacheRecoveryAction = null,
    [property: JsonPropertyName("mediaCache.previousMedia")] string? MediaCachePreviousMedia = null,
    [property: JsonPropertyName("timings.sourceHashMs")] int? TimingsSourceHashMs = null,
    [property: JsonPropertyName("timings.cacheValidateMs")] int? TimingsCacheValidateMs = null,
    [property: JsonPropertyName("timings.cachePrepareMs")] int? TimingsCachePrepareMs = null,
    [property: JsonPropertyName("timings.runMediaCopyMs")] int? TimingsRunMediaCopyMs = null,
    [property: JsonPropertyName("timings.mountMs")] int? TimingsMountMs = null,
    [property: JsonPropertyName("timings.exportMs")] int? TimingsExportMs = null,
    [property: JsonPropertyName("timings.buildIsoMs")] int? TimingsBuildIsoMs = null);
