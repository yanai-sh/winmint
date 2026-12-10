namespace WinMint.Orchestrator;

public static partial class PackagesProof
{
    internal static Result<PackagesProofFile, Failure> Reconcile(
        PackagesCheckRequestFile request,
        PackagesCheckOutcomeFile? outcome,
        int processExitCode)
    {
        if (outcome is null)
        {
            return ReconcileFailure("Outcome JSON deserialized to null.");
        }

        if (!string.IsNullOrEmpty(outcome.FatalError))
        {
            return ReconcileFailure($"Packages check reported a fatal error: {outcome.FatalError}");
        }

        if (processExitCode != 0)
        {
            return ReconcileFailure($"Packages check process exited {processExitCode}.");
        }

        IReadOnlyList<string> requestDuplicates = DuplicateIdentities(
            request.Entries.Select(
                entry => new PackagesProofEntry(
                    entry.Source ?? "",
                    entry.Id ?? "",
                    entry.Bucket)));
        if (requestDuplicates.Count > 0)
        {
            return ReconcileFailure(
                $"Request contains duplicate identities: {string.Join(", ", requestDuplicates)}.");
        }

        if (!string.Equals(outcome.SchemaVersion, OutcomeSchemaVersion, StringComparison.Ordinal))
        {
            return ReconcileFailure($"Outcome schemaVersion must be {OutcomeSchemaVersion}.");
        }

        if (!string.Equals(outcome.Architecture, request.Architecture, StringComparison.Ordinal)
            || !string.Equals(outcome.CatalogSha256, request.CatalogSha256, StringComparison.Ordinal))
        {
            return ReconcileFailure("Outcome identity does not match the request.");
        }

        PackagesCheckHostFile? host = outcome.Host;
        if (host is null
            || !string.Equals(host.OsArchitecture, "Arm64", StringComparison.OrdinalIgnoreCase)
            || !string.Equals(host.ProcessArchitecture, "Arm64", StringComparison.OrdinalIgnoreCase)
            || !string.Equals(host.ProcessorArchitecture, "ARM64", StringComparison.OrdinalIgnoreCase)
            || !host.ProcessorArchitectureW6432Present
            || (!string.IsNullOrWhiteSpace(host.ProcessorArchitectureW6432)
                && !string.Equals(
                    host.ProcessorArchitectureW6432,
                    "ARM64",
                    StringComparison.OrdinalIgnoreCase))
            || string.IsNullOrWhiteSpace(host.WingetVersion))
        {
            return ReconcileFailure(
                "Outcome host diagnostics are missing or do not prove a native ARM64 host with winget.");
        }

        if (outcome.CompletedAtUtc is null
            || outcome.CompletedAtUtc == default
            || outcome.CompletedAtUtc.Value.Offset != TimeSpan.Zero)
        {
            return ReconcileFailure("Outcome completedAtUtc must be a valid UTC timestamp.");
        }

        List<PackagesCheckResultFile?> results = outcome.Results ?? [];
        if (results.Count != request.Entries.Count)
        {
            return ReconcileFailure(
                $"Outcome result count must be exactly {request.Entries.Count} (got {results.Count}).");
        }

        List<PackagesProofEntryFile?> proofEntries = new(request.Entries.Count);
        for (int i = 0; i < request.Entries.Count; i++)
        {
            PackagesCheckEntryFile expected = request.Entries[i];
            PackagesCheckResultFile? actual = results[i];
            if (actual is null
                || string.IsNullOrWhiteSpace(actual.Source)
                || string.IsNullOrWhiteSpace(actual.Id))
            {
                return ReconcileFailure($"Outcome result {i} is malformed.");
            }

            if (!string.Equals(actual.Source, expected.Source, StringComparison.Ordinal)
                || !string.Equals(actual.Id, expected.Id, StringComparison.Ordinal)
                || !string.Equals(actual.Bucket, expected.Bucket, StringComparison.Ordinal))
            {
                return ReconcileFailure($"Outcome result {i} identity or bucket does not match the request.");
            }

            string method = ExpectedMethod(expected.Source!);
            if (!string.Equals(actual.Method, method, StringComparison.Ordinal))
            {
                return ReconcileFailure($"Outcome result {i} method must be {method}.");
            }

            if (!actual.Succeeded)
            {
                return ReconcileFailure(
                    $"Package target {actual.Source}:{actual.Id} failed: {actual.Error ?? "unknown error"}");
            }

            if (!string.IsNullOrEmpty(actual.Error))
            {
                return ReconcileFailure(
                    $"Successful outcome result {actual.Source}:{actual.Id} must not contain an error.");
            }

            if (!IsAllowedResolution(expected.Source!, actual.Resolution))
            {
                return ReconcileFailure(
                    $"Outcome result {i} resolution must be {AllowedResolutions(expected.Source!)}.");
            }

            proofEntries.Add(new PackagesProofEntryFile
            {
                Source = expected.Source,
                Id = expected.Id,
                Bucket = expected.Bucket,
                Method = actual.Method,
                Resolution = actual.Resolution,
            });
        }

        return Result.Ok<PackagesProofFile, Failure>(new PackagesProofFile
        {
            SchemaVersion = SchemaVersion,
            Architecture = request.Architecture,
            CatalogSha256 = request.CatalogSha256,
            ProveSetSha256 = ProveSetSha256(
                [.. request.Entries.Select(
                    e => new PackagesProofEntry(e.Source!, e.Id!, e.Bucket))]),
            ProvenAtUtc = outcome.CompletedAtUtc,
            Host = new PackagesProofHostFile
            {
                OsArchitecture = host.OsArchitecture,
                ProcessArchitecture = host.ProcessArchitecture,
                ProcessorArchitecture = host.ProcessorArchitecture,
                ProcessorArchitectureW6432 = host.ProcessorArchitectureW6432,
                WingetVersion = host.WingetVersion,
            },
            Entries = proofEntries,
        });
    }

    private static Result<PackagesProofFile, Failure> ReconcileFailure(string message) =>
        Result.Fail<PackagesProofFile, Failure>(
            new Failure("packages.proof.outcomeMismatch", message));
}
