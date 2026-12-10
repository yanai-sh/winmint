using System.Text;
using System.Text.Json;

using WinMint.Contracts;

namespace WinMint.Orchestrator;

internal static class StationPackExporter
{
    internal static Result<StationPackResult, Failure> ExportStationPack(
        HostComposition composition,
        string destinationDirectory)
    {
        ArgumentNullException.ThrowIfNull(composition);
        Result<Profile, IReadOnlyList<DocumentError>> parsed =
            BuildPlan.TryParseProfile(composition.GetProfileUtf8());
        if (!parsed.IsOk)
        {
            DocumentError first = parsed.Error[0];
            return Result.Fail<StationPackResult, Failure>(
                new Failure(first.Code, first.Message));
        }

        return ExportStationPack(
            new HostPlan(composition.Artifacts, composition.Review),
            parsed.Value,
            destinationDirectory,
            composition.SourceProfileDirectory);
    }

    internal static Result<StationPackResult, Failure> ExportStationPack(
        HostPlan plan,
        Profile applyProfile,
        string destinationDirectory,
        string? passwordSourceDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(applyProfile);
        if (string.IsNullOrWhiteSpace(destinationDirectory))
        {
            return Result.Fail<StationPackResult, Failure>(
                new Failure("stationPack.destination.missing", "Destination directory is required."));
        }

        string destination;
        try
        {
            destination = Path.GetFullPath(destinationDirectory.Trim());
            Directory.CreateDirectory(destination);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or IOException or UnauthorizedAccessException)
        {
            return Result.Fail<StationPackResult, Failure>(
                new Failure("stationPack.destination.invalid", ex.Message));
        }

        Result<(Profile Written, string ProfilePath), Failure> profileWrite =
            WriteStationPackProfile(applyProfile, destination, passwordSourceDirectory);
        if (!profileWrite.IsOk)
        {
            return Result.Fail<StationPackResult, Failure>(profileWrite.Error);
        }

        Result<Unit, Failure> siblings = ExportPlan(plan, destination);
        if (!siblings.IsOk)
        {
            return Result.Fail<StationPackResult, Failure>(siblings.Error);
        }

        return Result.Ok<StationPackResult, Failure>(
            new StationPackResult(destination, profileWrite.Value.ProfilePath));
    }

    internal static Result<Unit, Failure> ExportPlan(HostPlan plan, string destinationDirectory)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (string.IsNullOrWhiteSpace(destinationDirectory))
        {
            return Result.Fail<Unit, Failure>(
                new Failure("hostPlan.destination.missing", "Destination directory is required."));
        }

        try
        {
            string destination = Path.GetFullPath(destinationDirectory);
            Directory.CreateDirectory(destination);
            BuildArtifacts artifacts = plan.Artifacts;
            File.WriteAllText(Path.Combine(destination, "unattend.xml"), artifacts.Unattend.Xml);
            File.WriteAllText(Path.Combine(destination, "jobs.json"), JobsWire.Write(artifacts.Jobs.Jobs));
            File.WriteAllText(
                Path.Combine(destination, "stages.json"),
                BuildPlan.SerializePlanStagesFile(
                    artifacts.Stages,
                    artifacts.Drivers,
                    artifacts.Manifest.ImageQuality));
            File.WriteAllText(Path.Combine(destination, "manifest.json"), BuildPlan.SerializeManifestFile(artifacts.Manifest));
            WritePolicyRows(destination, ServicingWorkspace.PoliciesFileName, artifacts.OfflinePolicies);
            WritePolicyRows(
                destination,
                ServicingWorkspace.DefaultUserFileName,
                artifacts.OfflineDefaultUser ?? []);
            if (artifacts.WingetImportJson is { Length: > 0 })
            {
                File.WriteAllBytes(Path.Combine(destination, "winget-import.json"), artifacts.WingetImportJson);
                string? configurationYaml = BuildPlan.BuildWingetConfigurationYaml(artifacts.WingetImportJson);
                if (configurationYaml is not null)
                {
                    File.WriteAllText(
                        Path.Combine(destination, ServicingWorkspace.WingetConfigurationFileName),
                        configurationYaml);
                }
            }

            WriteNameList(destination, ServicingWorkspace.PackageFamilyNamesFileName, artifacts.RemoveProvisionedAppx);
            WriteNameList(destination, ServicingWorkspace.CapabilityNamesFileName, artifacts.RemoveCapabilities);
            WriteNameList(destination, ServicingWorkspace.FeatureNamesFileName, artifacts.DisableOptionalFeatures);
            return Result.Ok<Unit, Failure>(default);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return Result.Fail<Unit, Failure>(new Failure("hostPlan.export.failed", ex.Message));
        }
    }

    private static Result<(Profile Written, string ProfilePath), Failure> WriteStationPackProfile(
        Profile applyProfile,
        string destination,
        string? passwordSourceDirectory)
    {
        try
        {
            Profile written = applyProfile;
            string? secret = applyProfile.Account.Password;
            string? authoredPath = applyProfile.Account.PasswordPath;

            if (!string.IsNullOrEmpty(secret))
            {
                string leaf = ProfileSecrets.SidecarLeaf(authoredPath, HostCompile.StationPackPasswordFileName);
                File.WriteAllText(Path.Combine(destination, leaf), secret, Encoding.UTF8);
                written = applyProfile with
                {
                    Account = applyProfile.Account with
                    {
                        Password = null,
                        PasswordPath = leaf,
                    },
                };
            }
            else if (!string.IsNullOrWhiteSpace(authoredPath))
            {
                string leaf = ProfileSecrets.SidecarLeaf(authoredPath, HostCompile.StationPackPasswordFileName);
                Result<string, Failure> resolved = ProfileSecrets.TryResolveSidecarSource(
                    authoredPath.Trim(),
                    passwordSourceDirectory);
                if (!resolved.IsOk)
                {
                    return Result.Fail<(Profile, string), Failure>(resolved.Error);
                }

                File.Copy(resolved.Value, Path.Combine(destination, leaf), overwrite: true);
                written = applyProfile with
                {
                    Account = applyProfile.Account with
                    {
                        Password = null,
                        PasswordPath = leaf,
                    },
                };
            }

            string profilePath = Path.Combine(destination, HostCompile.StationPackProfileFileName);
            File.WriteAllBytes(profilePath, BuildPlan.SerializeProfile(written));
            return Result.Ok<(Profile, string), Failure>((written, profilePath));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return Result.Fail<(Profile, string), Failure>(
                new Failure("stationPack.export.failed", ex.Message));
        }
    }

    private static void WritePolicyRows(
        string destination,
        string fileName,
        IReadOnlyList<OfflinePolicyRow> rows) =>
        File.WriteAllBytes(
            Path.Combine(destination, fileName),
            JsonSerializer.SerializeToUtf8Bytes(
                [.. rows],
                ServicingJsonContext.Default.OfflinePolicyRowArray));

    private static void WriteNameList(
        string destination,
        string fileName,
        IReadOnlyList<string> names)
    {
        if (names.Count == 0)
        {
            return;
        }

        File.WriteAllBytes(
            Path.Combine(destination, fileName),
            JsonSerializer.SerializeToUtf8Bytes(
                [.. names],
                ServicingJsonContext.Default.StringArray));
    }
}
