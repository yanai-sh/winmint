using WinMint.Contracts;
using WinMint.Orchestrator;

namespace WinMint.Cli;

/// <summary>Command execution handlers for validate, plan, pack, emit-defaults, packages-check, and build.</summary>
internal static class CliCommandHandlers
{
    internal static int RunPack(FileInfo profilePath, DirectoryInfo outDir, HostComposeOptions options)
    {
        if (!TryLoadPlan(profilePath, out HostPlan? plan, out Profile? profile, out int exit, options))
        {
            return exit;
        }

        string? passwordSource = Path.GetDirectoryName(Path.GetFullPath(profilePath.FullName));
        Result<StationPackResult, Failure> packed =
            HostCompile.ExportStationPack(plan!, profile!, outDir.FullName, passwordSource);
        if (!packed.IsOk)
        {
            WriteErr($"{packed.Error.Code}: {packed.Error.Message}");
            return 1;
        }

        WriteOut($"Wrote Station pack to {packed.Value.Directory} (Apply Profile: {packed.Value.ProfilePath})");
        WritePlanHonesty(plan!.Review);
        return 0;
    }

    internal static int RunEmitDefaults(DirectoryInfo outDir)
    {
        HostDmaSettleSnapshot dma = HostDmaSettle.Capture();
        Result<CuratedEmitResult, Failure> emitted = CuratedDefaults.TryEmit(
            outDir.FullName,
            new DmaSettleTarget(
                dma.Locale,
                dma.GeoId,
                dma.TimeZoneId,
                dma.LocationServicesEnabled));
        if (!emitted.IsOk)
        {
            WriteErr($"{emitted.Error.Code}: {emitted.Error.Message}");
            return 1;
        }

        WriteOut($"Wrote curated Profile {emitted.Value.ProfilePath} (bootstrap password: {emitted.Value.PasswordPath})");
        return 0;
    }

    internal static async Task<int> RunPackagesCheckAsync(CancellationToken ct)
    {
        string toolkitRoot;
        try
        {
            toolkitRoot = ToolkitRoot.FindRoot("config", "packages.json");
        }
        catch (DirectoryNotFoundException ex)
        {
            WriteErr($"packages.proof.toolkitMissing: {ex.Message}");
            return 1;
        }

        Result<PackagesProofRefreshResult, Failure> refreshed =
            await PackagesProof.RefreshAsync(toolkitRoot, ct).ConfigureAwait(false);
        if (!refreshed.IsOk)
        {
            WriteErr($"{refreshed.Error.Code}: {refreshed.Error.Message}");
            return 1;
        }

        WriteOut($"Refreshed {refreshed.Value.EntryCount} package proofs: {refreshed.Value.ProofPath}");
        return 0;
    }

    internal static int RunValidate(FileInfo profilePath, HostComposeOptions options)
    {
        if (!TryLoadPlan(profilePath, out _, out _, out int exit, options))
        {
            return exit;
        }

        WriteOut("Profile OK; plan OK.");
        return 0;
    }

    internal static int RunPlan(FileInfo profilePath, DirectoryInfo outDir, HostComposeOptions options)
    {
        if (!TryLoadPlan(profilePath, out HostPlan? plan, out _, out int exit, options))
        {
            return exit;
        }

        Result<Unit, Failure> exported = HostCompile.ExportPlan(plan!, outDir.FullName);
        if (!exported.IsOk)
        {
            WriteErr($"{exported.Error.Code}: {exported.Error.Message}");
            return 1;
        }

        WriteOut($"Wrote plan artifacts to {outDir.FullName}");
        WritePlanHonesty(plan!.Review);
        return 0;
    }

    internal static async Task<int> RunBuildAsync(
        FileInfo profilePath,
        DirectoryInfo work,
        HostComposeOptions options,
        CancellationToken ct)
    {
        Result<HostComposition, HostComposeError> composed = await HostCompile.ComposeFileAsync(
                profilePath.FullName,
                options,
                cancellationToken: ct)
            .ConfigureAwait(false);
        if (!composed.IsOk)
        {
            if (composed.Error.Documents is { } documents)
            {
                foreach (DocumentError issue in documents)
                {
                    string pathSuffix = issue.Path is null ? "" : $" ({issue.Path})";
                    WriteErr($"{issue.Code}: {issue.Message}{pathSuffix}");
                }
            }
            else
            {
                WriteErr($"{composed.Error.Code}: {composed.Error.Message}");
            }

            WriteErr($"Work directory preserved: {work.FullName}");
            return 1;
        }

        HostComposition composition = composed.Value;
        if (composition.Review.ImageQuality == ImageQualityLane.Release)
        {
            WriteErr("ImageQuality=Release uses compression=max + cleanup=full — prefer Test for iterative builds. The Output ISO is unstable. Do not write it to USB or install from it.");
        }

        WritePlanHonesty(composition.Review);

        Result<ImageEvidence, Failure> applied =
            await HostCompile.ApplyAsync(
                    composition,
                    new PwshElevatedPlanRunner(OnApplyProgress),
                    ct)
                .ConfigureAwait(false);
        if (!applied.IsOk)
        {
            WriteErr($"{applied.Error.Code}: {applied.Error.Message}");
            WriteErr($"Work directory preserved: {work.FullName}");
            return 1;
        }

        WriteOut($"Image OK: {applied.Value.OutputIsoPath}");
        WriteErr("Output ISO is unstable. Do not write it to USB. Do not boot it. Do not install from it. Live posture: post-install/Apply-LivePosture.ps1.");
        WriteOut($"Shell stamp: {applied.Value.ShellStampTargetPath}");
        WriteOut($"Lane: {applied.Value.Lane}");
        return 0;
    }

    internal static bool TryLoadPlan(
        FileInfo profilePath,
        out HostPlan? plan,
        out Profile? profile,
        out int exitCode,
        HostComposeOptions? options = null)
    {
        plan = null;
        profile = null;
        if (!profilePath.Exists)
        {
            WriteErr($"Profile not found: {profilePath.FullName}");
            exitCode = 1;
            return false;
        }

        Result<Profile, IReadOnlyList<DocumentError>> parsed = ProfileFile.TryLoad(profilePath.FullName);
        if (!parsed.IsOk)
        {
            foreach (DocumentError issue in parsed.Error)
            {
                string pathSuffix = issue.Path is null ? "" : $" ({issue.Path})";
                WriteErr($"{issue.Code}: {issue.Message}{pathSuffix}");
            }

            exitCode = 1;
            return false;
        }

        Result<HostPlan, HostComposeError> planned = HostCompile.PlanDocument(parsed.Value, options);
        if (!planned.IsOk)
        {
            WriteErr($"{planned.Error.Code}: {planned.Error.Message}");
            exitCode = 1;
            return false;
        }

        plan = planned.Value;
        profile = parsed.Value;
        exitCode = 0;
        return true;
    }

    internal static void OnApplyProgress(string line)
    {
        if (line.StartsWith("quiet ", StringComparison.Ordinal))
        {
            WriteErr(line);
            return;
        }

        WriteOut(line);
    }

    internal static void WritePlanHonesty(HostReview review)
    {
        WriteOut($"Lane: {review.ImageQuality}");
        string honesty = review.Honesty;
        foreach (string line in honesty.Split(["\r\n", "\n"], StringSplitOptions.None))
        {
            if (line.StartsWith("Warning:", StringComparison.Ordinal))
            {
                WriteErr(line);
            }
            else if (line.Length > 0)
            {
                WriteOut(line);
            }
        }
    }

    internal static void WriteOut(string line) => Console.WriteLine(line);

    internal static void WriteErr(string line) => Console.Error.WriteLine(line);
}
