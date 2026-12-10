using System.Text.Json;
using System.Text.Json.Serialization;

using WinMint.Contracts;

namespace WinMint.Orchestrator;

public static partial class BuildPlan
{
    /// <summary>Parse and validate a <c>winmint.profile/v1</c> UTF-8 document into a <see cref="Profile"/>.</summary>
    public static Result<Profile, IReadOnlyList<DocumentError>> TryParseProfile(ReadOnlySpan<byte> utf8Json)
    {
        if (utf8Json.IsEmpty)
        {
            return Result.Fail<Profile, IReadOnlyList<DocumentError>>(InvalidJson("Document is empty."));
        }

        ProfileDocument? doc;
        try
        {
            doc = JsonSerializer.Deserialize(utf8Json, BuildPlanJsonContext.Default.ProfileDocument);
        }
        catch (JsonException ex)
        {
            return Result.Fail<Profile, IReadOnlyList<DocumentError>>(InvalidJson(ex.Message));
        }

        if (doc is null)
        {
            return Result.Fail<Profile, IReadOnlyList<DocumentError>>(InvalidJson("Document deserialized to null."));
        }

        List<DocumentError> issues = [];

        if (string.IsNullOrWhiteSpace(doc.SchemaVersion))
        {
            issues.Add(new DocumentError("document.schemaVersion.missing", "schemaVersion is required.", "schemaVersion"));
        }
        else if (!string.Equals(doc.SchemaVersion, ProfileSchemaVersion, StringComparison.Ordinal))
        {
            issues.Add(new DocumentError(
                "document.schemaVersion.unsupported",
                $"Unsupported schemaVersion '{doc.SchemaVersion}'. Expected '{ProfileSchemaVersion}'.",
                "schemaVersion"));
        }

        if (doc.Account is null)
        {
            issues.Add(new DocumentError("account.missing", "account is required.", "account"));
        }

        if (doc.Dma is null)
        {
            issues.Add(new DocumentError("dma.missing", "dma is required.", "dma"));
        }
        else if (doc.Dma.Settle is null)
        {
            issues.Add(new DocumentError("dma.settle.missing", "dma.settle is required.", "dma.settle"));
        }

        if (doc.Account is not null)
        {
            if (string.IsNullOrWhiteSpace(doc.Account.Mode))
            {
                issues.Add(new DocumentError("account.mode.missing", "account.mode is required.", "account.mode"));
            }
            else if (!string.Equals(doc.Account.Mode, AccountProfile.LocalAutoLogonMode, StringComparison.Ordinal))
            {
                issues.Add(new DocumentError(
                    "account.mode.unsupported",
                    $"Unsupported account.mode '{doc.Account.Mode}'. Expected {AccountProfile.LocalAutoLogonMode} (username + password required at build).",
                    "account.mode"));
            }
            else
            {
                if (string.IsNullOrWhiteSpace(doc.Account.Username))
                {
                    issues.Add(new DocumentError(
                        "account.username.missing",
                        "account.username is required.",
                        "account.username"));
                }

                bool hasPassword = !string.IsNullOrWhiteSpace(doc.Account.Password);
                bool hasPasswordPath = !string.IsNullOrWhiteSpace(doc.Account.PasswordPath);
                if (!hasPassword && !hasPasswordPath)
                {
                    issues.Add(new DocumentError(
                        "account.password.missing",
                        "account.password or account.passwordPath is required before building the ISO.",
                        "account"));
                }
            }
        }

        if (issues.Count > 0)
        {
            return Result.Fail<Profile, IReadOnlyList<DocumentError>>(issues);
        }

        DmaSettleDocument settle = doc.Dma!.Settle!;
        if (string.IsNullOrWhiteSpace(settle.Locale)
            || string.IsNullOrWhiteSpace(settle.TimeZoneId)
            || settle.GeoId is null
            || settle.LocationServicesEnabled is null)
        {
            issues.Add(new DocumentError(
                "dma.settle.incomplete",
                "dma.settle requires locale, geoId, timeZoneId, and locationServicesEnabled.",
                "dma.settle"));
            return Result.Fail<Profile, IReadOnlyList<DocumentError>>(issues);
        }

        // Default true: real-hardware contract shows OOBE Network; Smoke Profiles set false explicitly.
        bool requireWifi = doc.Account!.RequireWifiDuringOobe ?? true;

        string? password = doc.Account.Password;
        string? passwordPath = string.IsNullOrWhiteSpace(doc.Account.PasswordPath)
            ? null
            : doc.Account.PasswordPath.Trim();
        // Host materializes passwordPath via ProfileFile; BuildPlan stays pure (issue 91).
        if (!string.IsNullOrEmpty(password) && passwordPath is not null)
        {
            return Result.Fail<Profile, IReadOnlyList<DocumentError>>(
            [
                new DocumentError(
                    "account.password.sources.conflict",
                    "account.password and account.passwordPath cannot both be set.",
                    "account"),
            ]);
        }

        if (!ProductPosture.TryNormalizeDohProvider(doc.Policies?.DohProvider, out string? doh, out string? dohError))
        {
            return Result.Fail<Profile, IReadOnlyList<DocumentError>>(
            [
                new DocumentError("policies.dohProvider.unsupported", dohError!, "policies.dohProvider"),
            ]);
        }

        PoliciesProfile? policies = null;
        if (doc.Policies is not null || doh is not null)
        {
            policies = new PoliciesProfile(DohProvider: doh);
        }

        DriversProfile? drivers = null;
        if (doc.Drivers is not null)
        {
            if (string.IsNullOrWhiteSpace(doc.Drivers.Source))
            {
                return Result.Fail<Profile, IReadOnlyList<DocumentError>>(
                [
                    new DocumentError("drivers.source.missing", "drivers.source is required.", "drivers.source"),
                ]);
            }

            if (string.IsNullOrWhiteSpace(doc.Drivers.DeviceId))
            {
                return Result.Fail<Profile, IReadOnlyList<DocumentError>>(
                [
                    new DocumentError("drivers.deviceId.missing", "drivers.deviceId is required.", "drivers.deviceId"),
                ]);
            }

            drivers = new DriversProfile(doc.Drivers.Source.Trim(), doc.Drivers.DeviceId.Trim());
        }

        DebloatMode debloatMode = DebloatMode.Online;
        if (doc.Debloat?.Mode is not null)
        {
            if (string.Equals(doc.Debloat.Mode, "online", StringComparison.OrdinalIgnoreCase))
            {
                debloatMode = DebloatMode.Online;
            }
            else if (string.Equals(doc.Debloat.Mode, "offline", StringComparison.OrdinalIgnoreCase))
            {
                debloatMode = DebloatMode.Offline;
            }
            else
            {
                return Result.Fail<Profile, IReadOnlyList<DocumentError>>(
                [
                    new DocumentError(
                        "debloat.mode.unsupported",
                        $"Unsupported debloat.mode '{doc.Debloat.Mode}'. Expected online|offline.",
                        "debloat.mode"),
                ]);
            }
        }

        string username = string.IsNullOrWhiteSpace(doc.Account.Username)
            ? ""
            : doc.Account.Username.Trim();
        Profile profile = new(
            new AccountProfile(username, password, requireWifi, passwordPath, doc.Account.Mode!),
            new DmaProfile(
                doc.Dma.Enabled ?? true,
                new DmaSettleTarget(
                    settle.Locale,
                    settle.GeoId,
                    settle.TimeZoneId,
                    settle.LocationServicesEnabled)),
            debloatMode,
            NormalizeRemoveList(doc.Debloat?.RemoveProvisionedAppx),
            NormalizeRemoveList(doc.Packages?.Winget),
            NormalizeRemoveList(doc.Packages?.WingetNeedsReboot),
            NormalizeRemoveList(doc.Packages?.Scoop),
            NormalizeRemoveList(doc.Packages?.ScoopNeedsReboot),
            NormalizeRemoveList(doc.Packages?.Wsl),
            NormalizeRemoveList(doc.Packages?.WslNeedsReboot),
            NormalizeRemoveList(doc.Debloat?.RemoveCapabilities),
            NormalizeRemoveList(doc.Debloat?.DisableOptionalFeatures),
            policies,
            drivers);

        return Result.Ok<Profile, IReadOnlyList<DocumentError>>(profile);
    }

    /// <summary>Inverse of <see cref="TryParseProfile"/> — omit empty packages/debloat objects (same as former host composer).</summary>
    public static byte[] SerializeProfile(Profile profile)
    {
        PackagesDocument? packages = null;
        if (profile.WingetPackages.Count > 0 || profile.WingetNeedsReboot.Count > 0
            || profile.ScoopPackages.Count > 0 || profile.ScoopNeedsReboot.Count > 0
            || profile.WslDistros.Count > 0 || profile.WslNeedsReboot.Count > 0)
        {
            packages = new PackagesDocument(
                profile.WingetPackages.Count == 0 ? null : [.. profile.WingetPackages],
                profile.WingetNeedsReboot.Count == 0 ? null : [.. profile.WingetNeedsReboot],
                profile.ScoopPackages.Count == 0 ? null : [.. profile.ScoopPackages],
                profile.ScoopNeedsReboot.Count == 0 ? null : [.. profile.ScoopNeedsReboot],
                profile.WslDistros.Count == 0 ? null : [.. profile.WslDistros],
                profile.WslNeedsReboot.Count == 0 ? null : [.. profile.WslNeedsReboot]);
        }

        DebloatDocument? debloat = null;
        if (profile.DebloatMode == DebloatMode.Offline
            || profile.RemoveProvisionedAppx.Count > 0
            || profile.RemoveCapabilities.Count > 0
            || profile.DisableOptionalFeatures.Count > 0)
        {
            debloat = new DebloatDocument(
                profile.DebloatMode == DebloatMode.Offline ? "offline" : null,
                profile.RemoveProvisionedAppx.Count == 0 ? null : [.. profile.RemoveProvisionedAppx],
                profile.RemoveCapabilities.Count == 0 ? null : [.. profile.RemoveCapabilities],
                profile.DisableOptionalFeatures.Count == 0 ? null : [.. profile.DisableOptionalFeatures]);
        }

        PoliciesProfile effective = profile.EffectivePolicies;
        PoliciesDocument? policies = string.IsNullOrWhiteSpace(effective.DohProvider)
            ? null
            : new PoliciesDocument(effective.DohProvider);

        DriversDocument? drivers = profile.Drivers is null
            ? null
            : new DriversDocument(profile.Drivers.Source, profile.Drivers.DeviceId);

        ProfileDocument doc = new(
            ProfileSchemaVersion,
            new AccountDocument(
                profile.Account.Mode,
                string.IsNullOrEmpty(profile.Account.Username) ? null : profile.Account.Username,
                profile.Account.PasswordPath is null ? profile.Account.Password : null,
                profile.Account.RequireWifiDuringOobe,
                profile.Account.PasswordPath),
            new DmaDocument(
                profile.Dma.Enabled,
                new DmaSettleDocument(
                    profile.Dma.Settle.Locale,
                    profile.Dma.Settle.GeoId,
                    profile.Dma.Settle.TimeZoneId,
                    profile.Dma.Settle.LocationServicesEnabled)),
            debloat,
            packages,
            policies,
            drivers);

        return JsonSerializer.SerializeToUtf8Bytes(doc, BuildPlanJsonContext.Default.ProfileDocument);
    }

    private static string[] NormalizeRemoveList(string[]? raw)
    {
        if (raw is null || raw.Length == 0)
        {
            return [];
        }

        return [.. raw
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    private static IReadOnlyList<DocumentError> InvalidJson(string message) =>
        [new DocumentError("document.invalidJson", message)];
}

internal sealed record ProfileDocument(
    [property: JsonPropertyName("schemaVersion")] string? SchemaVersion,
    [property: JsonPropertyName("account")] AccountDocument? Account,
    [property: JsonPropertyName("dma")] DmaDocument? Dma,
    [property: JsonPropertyName("debloat")] DebloatDocument? Debloat,
    [property: JsonPropertyName("packages")] PackagesDocument? Packages,
    [property: JsonPropertyName("policies")] PoliciesDocument? Policies = null,
    [property: JsonPropertyName("drivers")] DriversDocument? Drivers = null);

internal sealed record DriversDocument(
    [property: JsonPropertyName("source")] string? Source,
    [property: JsonPropertyName("deviceId")] string? DeviceId);

internal sealed record PoliciesDocument(
    [property: JsonPropertyName("dohProvider")] string? DohProvider);

internal sealed record PackagesDocument(
    [property: JsonPropertyName("winget")] string[]? Winget,
    [property: JsonPropertyName("wingetNeedsReboot")] string[]? WingetNeedsReboot,
    [property: JsonPropertyName("scoop")] string[]? Scoop,
    [property: JsonPropertyName("scoopNeedsReboot")] string[]? ScoopNeedsReboot,
    [property: JsonPropertyName("wsl")] string[]? Wsl,
    [property: JsonPropertyName("wslNeedsReboot")] string[]? WslNeedsReboot);

internal sealed record DebloatDocument(
    [property: JsonPropertyName("mode")] string? Mode,
    [property: JsonPropertyName("removeProvisionedAppx")] string[]? RemoveProvisionedAppx,
    [property: JsonPropertyName("removeCapabilities")] string[]? RemoveCapabilities,
    [property: JsonPropertyName("disableOptionalFeatures")] string[]? DisableOptionalFeatures);

internal sealed record AccountDocument(
    [property: JsonPropertyName("mode")] string? Mode,
    [property: JsonPropertyName("username")] string? Username,
    [property: JsonPropertyName("password")] string? Password,
    [property: JsonPropertyName("requireWifiDuringOobe")] bool? RequireWifiDuringOobe,
    [property: JsonPropertyName("passwordPath")] string? PasswordPath = null);

internal sealed record DmaDocument(
    [property: JsonPropertyName("enabled")] bool? Enabled,
    [property: JsonPropertyName("settle")] DmaSettleDocument? Settle);

internal sealed record DmaSettleDocument(
    [property: JsonPropertyName("locale")] string? Locale,
    [property: JsonPropertyName("geoId")] int? GeoId,
    [property: JsonPropertyName("timeZoneId")] string? TimeZoneId,
    [property: JsonPropertyName("locationServicesEnabled")] bool? LocationServicesEnabled);

[JsonSerializable(typeof(ProfileDocument))]
[JsonSourceGenerationOptions(
    WriteIndented = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
internal sealed partial class BuildPlanJsonContext : JsonSerializerContext;
