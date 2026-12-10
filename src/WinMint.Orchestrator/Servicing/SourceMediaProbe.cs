using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace WinMint.Orchestrator;

public readonly record struct SourceIsoIdentity(string Sha256, long Length)
{
    public static async Task<Result<SourceIsoIdentity, Failure>> FromFileAsync(
        string path,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return Result.Fail<SourceIsoIdentity, Failure>(
                new Failure("sourceIso.missing", $"Source ISO not found: {path}"));
        }

        try
        {
            FileInfo info = new(path);
            await using FileStream stream = new(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                1024 * 1024,
                useAsync: true);
            byte[] hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
            return Result.Ok<SourceIsoIdentity, Failure>(
                new SourceIsoIdentity(Convert.ToHexStringLower(hash), info.Length));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Result.Fail<SourceIsoIdentity, Failure>(
                new Failure("sourceIso.unreadable", ex.Message));
        }
    }

    public async Task<Result<bool, Failure>> MatchesCurrentAsync(
        string path,
        CancellationToken cancellationToken = default)
    {
        Result<SourceIsoIdentity, Failure> current =
            await FromFileAsync(path, cancellationToken).ConfigureAwait(false);
        if (!current.IsOk)
        {
            return Result.Fail<bool, Failure>(current.Error);
        }

        return Result.Ok<bool, Failure>(
            string.Equals(current.Value.Sha256, Sha256, StringComparison.Ordinal)
            && current.Value.Length == Length);
    }
}

public sealed partial record WimIndexInfo(
    int Index,
    string Name,
    string? Architecture,
    string? Edition,
    string? Version,
    string? Build,
    string? Languages = null)
{
    public static bool IsSupportedSourceLanguage(string? languages)
    {
        if (string.IsNullOrWhiteSpace(languages))
        {
            return false;
        }

        MatchCollection tags = LanguageTag().Matches(languages);
        if (tags.Count == 0)
        {
            return false;
        }

        // DISM prints "en-US (Default)" and may list fallbacks. The default tag is the install language.
        string? marked = null;
        int markedCount = 0;
        foreach (Match tag in tags)
        {
            if (!tag.Groups["mark"].Success)
            {
                continue;
            }

            markedCount++;
            marked = tag.Groups["tag"].Value;
        }

        string? primary = markedCount == 1
            ? marked
            : tags.Count == 1 ? tags[0].Groups["tag"].Value : null;
        return primary is not null
            && primary.Equals(BuildPlan.SupportedSourceInstallLanguage, StringComparison.OrdinalIgnoreCase);
    }

    [GeneratedRegex(
        @"\b(?<tag>[A-Za-z]{2,3}-[A-Za-z]{2})\b(?:\s*\(\s*(?<mark>default)\s*\))?",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LanguageTag();

    public static int ResolveSelection(
        IReadOnlyList<WimIndexInfo> rows,
        int currentIndex,
        bool userChose,
        int hostDefault) =>
        userChose && rows.Any(row => row.Index == currentIndex) ? currentIndex : hostDefault;

    public string DisplayLabel
    {
        get
        {
            List<string> bits = [];
            if (!string.IsNullOrWhiteSpace(Architecture)) bits.Add(Architecture);
            if (!string.IsNullOrWhiteSpace(Edition)) bits.Add(Edition);
            if (!string.IsNullOrWhiteSpace(Build)) bits.Add(Build);
            else if (!string.IsNullOrWhiteSpace(Version)) bits.Add(Version);
            string suffix = bits.Count == 0 ? "" : $" ({string.Join(", ", bits)})";
            return $"{Index} — {Name}{suffix}";
        }
    }

    /// <summary>
    /// OS family (26100) from DISM <c>Version</c> <c>10.0.family[.ubr]</c>.
    /// <c>ServicePack Build</c> is the UBR (8037 after quality) — not family, not image identity.
    /// Fallback: SP Build only when Version is missing and the value looks like a family (≥ 10000).
    /// </summary>
    public static bool TryParseFamily(string? version, string? servicePackBuild, out int family)
    {
        family = 0;
        if (!string.IsNullOrWhiteSpace(version))
        {
            string[] parts = version.Trim().Split('.');
            if (parts.Length >= 3 && int.TryParse(parts[2], out int fromVersion) && fromVersion > 0)
            {
                family = fromVersion;
                return true;
            }
        }

        // RTM Get-WimInfo often prints ServicePack Build equal to the family (26100).
        if (int.TryParse(servicePackBuild, out int sp) && sp >= 10000)
        {
            family = sp;
            return true;
        }

        return false;
    }
}

public sealed record SelectedWim(
    int Index,
    string Name,
    string? Architecture,
    string? Edition,
    string? Version,
    string? Build);

public sealed record SourceMediaReview(
    string SourceIsoPath,
    SourceIsoIdentity SourceIso,
    IReadOnlyList<WimIndexInfo> Indexes,
    SelectedWim? Selected,
    SourceMediaSelectionMismatch? SelectionMismatch = null);

public sealed record SourceMediaSelectionMismatch(
    int RequestedWimIndex,
    string Code,
    string Message);

/// <summary>Unelevated Source ISO identity and WIM metadata seam.</summary>
public interface ISourceMediaProbe
{
    /// <summary>WIM index list only — must not SHA-256 the ISO. Compose hashes once via <see cref="ProbeAsync"/>.</summary>
    Task<Result<IReadOnlyList<WimIndexInfo>, Failure>> ListIndexesAsync(
        string sourceIsoPath,
        CancellationToken cancellationToken = default);

    Task<Result<SourceMediaReview, Failure>> ProbeAsync(
        string sourceIsoPath,
        int wimIndex,
        CancellationToken cancellationToken = default);
}

public sealed class SourceMediaProbe : ISourceMediaProbe
{
    public static SourceMediaProbe Instance { get; } = new();

    public Task<Result<IReadOnlyList<WimIndexInfo>, Failure>> ListIndexesAsync(
        string sourceIsoPath,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sourceIsoPath) || !File.Exists(sourceIsoPath.Trim()))
        {
            return Task.FromResult(Result.Fail<IReadOnlyList<WimIndexInfo>, Failure>(
                new Failure("wim.probe.isoMissing", $"Source ISO not found: {sourceIsoPath}")));
        }

        return PwshWimIndexSource.ListFromIsoAsync(Path.GetFullPath(sourceIsoPath.Trim()), cancellationToken);
    }

    public async Task<Result<SourceMediaReview, Failure>> ProbeAsync(
        string sourceIsoPath,
        int wimIndex,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sourceIsoPath) || !File.Exists(sourceIsoPath.Trim()))
        {
            return Result.Fail<SourceMediaReview, Failure>(
                new Failure("wim.probe.isoMissing", $"Source ISO not found: {sourceIsoPath}"));
        }

        string fullPath = Path.GetFullPath(sourceIsoPath.Trim());
        Result<IReadOnlyList<WimIndexInfo>, Failure> listed =
            await PwshWimIndexSource.ListFromIsoAsync(fullPath, cancellationToken).ConfigureAwait(false);
        if (!listed.IsOk)
        {
            return Result.Fail<SourceMediaReview, Failure>(listed.Error);
        }

        WimIndexInfo? selected = listed.Value.FirstOrDefault(row => row.Index == wimIndex);

        if (selected is not null && !WimIndexInfo.IsSupportedSourceLanguage(selected.Languages))
        {
            return Result.Fail<SourceMediaReview, Failure>(
                new Failure(
                    "sourceIso.language.unsupported",
                    $"WinMint alpha supports English (US) Source ISO only (install.wim Languages must be "
                    + $"{BuildPlan.SupportedSourceInstallLanguage}; got '{selected.Languages ?? "missing"}')."));
        }

        Result<SourceIsoIdentity, Failure> hashed =
            await SourceIsoIdentity.FromFileAsync(fullPath, cancellationToken).ConfigureAwait(false);
        if (!hashed.IsOk)
        {
            return Result.Fail<SourceMediaReview, Failure>(hashed.Error);
        }

        return Result.Ok<SourceMediaReview, Failure>(
            new SourceMediaReview(
                fullPath,
                hashed.Value,
                Array.AsReadOnly(listed.Value.ToArray()),
                selected is null
                    ? null
                    : new SelectedWim(
                        selected.Index,
                        selected.Name,
                        selected.Architecture,
                        selected.Edition,
                        selected.Version,
                        selected.Build),
                selected is null
                    ? new SourceMediaSelectionMismatch(
                        wimIndex,
                        "wim.probe.indexMissing",
                        $"Source ISO does not contain WIM index {wimIndex}.")
                    : null));
    }
}
