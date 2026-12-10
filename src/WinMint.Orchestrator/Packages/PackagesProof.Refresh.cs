using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace WinMint.Orchestrator;

public sealed record PackagesProofRefreshResult(string ProofPath, int EntryCount);

public static partial class PackagesProof
{
    internal const string RequestSchemaVersion = "winmint.packages.check.request/v1";
    internal const string OutcomeSchemaVersion = "winmint.packages.check.outcome/v1";

    /// <summary>
    /// Proves the shipped ARM64 package catalog through one native PowerShell invocation and
    /// atomically replaces <c>config/packages.proof.json</c> only after exact reconciliation.
    /// </summary>
    public static async Task<Result<PackagesProofRefreshResult, Failure>> RefreshAsync(
        string toolkitRoot,
        CancellationToken ct = default)
    {
        string root = Path.GetFullPath(toolkitRoot);
        string catalogPath = Path.Combine(root, "config", "packages.json");
        string proofPath = Path.Combine(root, "config", "packages.proof.json");
        string scriptPath = Path.Combine(root, "tools", "host", "Invoke-PackagesCheck.ps1");

        Result<PackageCatalog, Failure> loaded = PackageCatalog.TryLoadFromFile(catalogPath);
        if (!loaded.IsOk)
        {
            return Result.Fail<PackagesProofRefreshResult, Failure>(loaded.Error);
        }

        IReadOnlyList<string> catalogErrors = loaded.Value.Validate();
        if (catalogErrors.Count > 0)
        {
            return Result.Fail<PackagesProofRefreshResult, Failure>(
                new Failure("packages.proof.catalogInvalid", string.Join(Environment.NewLine, catalogErrors)));
        }

        IReadOnlyList<PackagesProofEntry> proveSet =
            BuildProveSet(loaded.Value, DefaultArchitecture);
        IReadOnlyList<string> duplicates = DuplicateIdentities(proveSet);
        if (duplicates.Count > 0)
        {
            return Result.Fail<PackagesProofRefreshResult, Failure>(
                new Failure(
                    "packages.proof.duplicateIdentity",
                    $"Catalog prove set contains duplicate identities: {string.Join(", ", duplicates)}"));
        }

        IReadOnlyList<string> missingConstants = MissingProductConstants(loaded.Value);
        if (missingConstants.Count > 0)
        {
            return Result.Fail<PackagesProofRefreshResult, Failure>(
                new Failure(
                    "packages.proof.productConstants",
                    $"Product constants are missing or stubbed: {string.Join(", ", missingConstants)}"));
        }

        if (!File.Exists(scriptPath))
        {
            return Result.Fail<PackagesProofRefreshResult, Failure>(
                new Failure("packages.proof.scriptMissing", $"Packages check script not found: {scriptPath}"));
        }

        Architecture osArchitecture = RuntimeInformation.OSArchitecture;
        Architecture processArchitecture = RuntimeInformation.ProcessArchitecture;
        if (osArchitecture is not Architecture.Arm64 || processArchitecture is not Architecture.Arm64)
        {
            return Result.Fail<PackagesProofRefreshResult, Failure>(
                new Failure(
                    "packages.proof.nativeArm64Required",
                    "packages-check requires native ARM64 "
                    + $"(OSArchitecture={osArchitecture}, ProcessArchitecture={processArchitecture}, "
                    + $"PROCESSOR_ARCHITECTURE={Environment.GetEnvironmentVariable("PROCESSOR_ARCHITECTURE") ?? "<unset>"}, "
                    + $"PROCESSOR_ARCHITEW6432={Environment.GetEnvironmentVariable("PROCESSOR_ARCHITEW6432") ?? "<unset>"})."));
        }

        PackagesCheckRequestFile request = new()
        {
            SchemaVersion = RequestSchemaVersion,
            Architecture = DefaultArchitecture,
            CatalogSha256 = CatalogSha256(catalogPath),
            Entries = [.. proveSet
                .Select(e => new PackagesCheckEntryFile
                {
                    Source = e.Source,
                    Id = e.Id,
                    Bucket = e.ScoopBucket,
                })],
        };

        string runDirectory = Path.Combine(
            root,
            ".scratch",
            "packages-check",
            Guid.NewGuid().ToString("N"));
        string requestPath = Path.Combine(runDirectory, "request.json");
        string outcomePath = Path.Combine(runDirectory, "outcome.json");

        try
        {
            string? pwshPath = PwshElevatedPlanRunner.ResolvePwshPath();
            if (pwshPath is null)
            {
                return Failed("packages.proof.processStart", "Native pwsh not found.", runDirectory);
            }

            Directory.CreateDirectory(runDirectory);
            AtomicFileWriter.WriteJson(
                requestPath,
                request,
                PackagesProofJsonContext.Default.PackagesCheckRequestFile);

            ProcessStartInfo startInfo = new()
            {
                FileName = pwshPath,
                WorkingDirectory = root,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                ArgumentList =
                {
                    "-NoProfile",
                    "-File",
                    scriptPath,
                    "-RequestPath",
                    requestPath,
                    "-OutcomePath",
                    outcomePath,
                },
            };

            ProcessTextOutput captured = await Process.RunAndCaptureTextAsync(startInfo, ct).ConfigureAwait(false);
            if (captured.ExitStatus.Canceled || ct.IsCancellationRequested)
            {
                return Failed("packages.proof.cancelled", "Packages check was cancelled.", runDirectory);
            }

            string stdout = captured.StandardOutput;
            string stderr = captured.StandardError;
            int exitCode = captured.ExitStatus.ExitCode;

            if (!File.Exists(outcomePath))
            {
                return Failed(
                    "packages.proof.outcomeMissing",
                    $"Packages check exited {exitCode} without an outcome. {ProcessDetail(stdout, stderr)}",
                    runDirectory);
            }

            PackagesCheckOutcomeFile? outcome;
            try
            {
                outcome = JsonSerializer.Deserialize(
                    File.ReadAllBytes(outcomePath),
                    PackagesProofJsonContext.Default.PackagesCheckOutcomeFile);
            }
            catch (JsonException ex)
            {
                return Failed("packages.proof.outcomeInvalid", ex.Message, runDirectory);
            }

            Result<PackagesProofFile, Failure> reconciled = Reconcile(request, outcome, exitCode);
            if (!reconciled.IsOk)
            {
                return Failed(
                    reconciled.Error.Code,
                    $"{reconciled.Error.Message} {ProcessDetail(stdout, stderr)}",
                    runDirectory);
            }

            File.WriteAllText(Path.Combine(runDirectory, "stdout.txt"), stdout);
            File.WriteAllText(Path.Combine(runDirectory, "stderr.txt"), stderr);
            Result<PackagesProofFile, Failure> replaced = ReplaceProofAfterScratchCleanup(
                proofPath,
                runDirectory,
                reconciled.Value);
            if (!replaced.IsOk)
            {
                bool preserved = PreserveRunDiagnostics(
                    runDirectory,
                    request,
                    outcome!,
                    stdout,
                    stderr);
                return Failed(
                    replaced.Error.Code,
                    replaced.Error.Message,
                    runDirectory,
                    preserved);
            }

            return Result.Ok<PackagesProofRefreshResult, Failure>(
                new PackagesProofRefreshResult(proofPath, request.Entries.Count));
        }
        catch (OperationCanceledException)
        {
            return Failed("packages.proof.cancelled", "Packages check was cancelled.", runDirectory);
        }
        catch (Exception ex) when (
            ex is IOException
                or UnauthorizedAccessException
                or System.ComponentModel.Win32Exception
                or InvalidOperationException)
        {
            return Failed("packages.proof.refreshFailed", ex.Message, runDirectory);
        }
    }

    private static Result<PackagesProofRefreshResult, Failure> Failed(
        string code,
        string message,
        string runDirectory,
        bool runDirectoryPreserved = true) =>
        Result.Fail<PackagesProofRefreshResult, Failure>(
            new Failure(
                code,
                runDirectoryPreserved
                    ? $"{message} Run directory preserved: {runDirectory}"
                    : $"{message} Failed to recreate run diagnostics at: {runDirectory}"));

    private static string ProcessDetail(string stdout, string stderr)
    {
        string detail = string.Join(
            Environment.NewLine,
            new[] { stdout.Trim(), stderr.Trim() }.Where(s => s.Length > 0));
        if (detail.Length == 0)
        {
            return "";
        }

        const int maxLength = 1200;
        return detail.Length <= maxLength ? detail : detail[^maxLength..];
    }

    internal static Result<PackagesProofFile, Failure> ReplaceProofAfterScratchCleanup(
        string proofPath,
        string runDirectory,
        PackagesProofFile proof)
    {
        string stagedProofPath;
        try
        {
            stagedProofPath = AtomicFileWriter.StageJson(
                proofPath,
                proof,
                PackagesProofJsonContext.Default.PackagesProofFile);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Result.Fail<PackagesProofFile, Failure>(
                new Failure("packages.proof.stageFailed", ex.Message));
        }

        try
        {
            Directory.Delete(runDirectory, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AtomicFileWriter.TryDelete(stagedProofPath);
            return Result.Fail<PackagesProofFile, Failure>(
                new Failure(
                    "packages.proof.scratchCleanupFailed",
                    $"Could not remove successful run directory: {ex.Message}"));
        }

        try
        {
            AtomicFileWriter.CommitStaged(stagedProofPath, proofPath);
            return Result.Ok<PackagesProofFile, Failure>(proof);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Result.Fail<PackagesProofFile, Failure>(
                new Failure("packages.proof.replaceFailed", ex.Message));
        }
        finally
        {
            AtomicFileWriter.TryDelete(stagedProofPath);
        }
    }

    private static bool PreserveRunDiagnostics(
        string runDirectory,
        PackagesCheckRequestFile request,
        PackagesCheckOutcomeFile outcome,
        string stdout,
        string stderr)
    {
        try
        {
            Directory.CreateDirectory(runDirectory);
            AtomicFileWriter.WriteJson(
                Path.Combine(runDirectory, "request.recovered.json"),
                request,
                PackagesProofJsonContext.Default.PackagesCheckRequestFile);
            AtomicFileWriter.WriteJson(
                Path.Combine(runDirectory, "outcome.recovered.json"),
                outcome,
                PackagesProofJsonContext.Default.PackagesCheckOutcomeFile);
            File.WriteAllText(Path.Combine(runDirectory, "stdout.recovered.txt"), stdout);
            File.WriteAllText(Path.Combine(runDirectory, "stderr.recovered.txt"), stderr);
            return true;
        }
        catch (Exception ex) when (
            ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return false;
        }
    }
}
