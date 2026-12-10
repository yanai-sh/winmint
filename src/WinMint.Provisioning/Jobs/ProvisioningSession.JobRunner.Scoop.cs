using WinMint.Contracts;

namespace WinMint.Provisioning;

internal static partial class ProvisioningJobRunner
{
    private static async Task<(JobsRunResult? EarlyReturn, string? FileName, IReadOnlyList<string>? Arguments)>
        PrepareScoopJobAsync(JobContext context, CancellationToken ct)
    {
        JobRunnerEnv env = context.Env;
        ProvisionJob job = context.Job;

        if (string.IsNullOrWhiteSpace(job.PackageId))
        {
            string kindWire = job.Kind.ToWire();
            return (FailJob(env, "jobs.failed", $"Job '{job.Id}' kind {kindWire} requires packageId."), null, null);
        }

        if (env.Guest.ResolveScoopCmd is null)
        {
            return (FailJob(env, "jobs.failed", $"Job '{job.Id}' requires ResolveScoopCmd."), null, null);
        }

        (JobsRunResult? scoopReady, string? scoopCmd) = await EnsureScoopReadyAsync(context, ct)
            .ConfigureAwait(false);
        if (scoopReady is not null || scoopCmd is null)
        {
            return (scoopReady, null, null);
        }

        if (job.ScoopBuckets is { Count: > 0 })
        {
            foreach (string bucket in job.ScoopBuckets)
            {
                if (string.IsNullOrWhiteSpace(bucket)
                    || string.Equals(bucket, "main", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                ProcessStartResult bucketAdd;
                try
                {
                    bucketAdd = await env.Guest.Processes.RunAsync(
                            scoopCmd,
                            ["bucket", "add", bucket],
                            ct)
                        .ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    JobsRunResult? bucketFail = context.RecordPackageFailure(
                        "jobs.scoop.bucketFailed",
                        $"{job.Id}: scoop bucket add {bucket}: {ex.Message}");
                    return (bucketFail, null, null);
                }

                if (bucketAdd.ExitCode != 0)
                {
                    JobsRunResult? bucketFail = context.RecordPackageFailure(
                        "jobs.scoop.bucketFailed",
                        $"{job.Id}: scoop bucket add {bucket} exited {bucketAdd.ExitCode}.");
                    return (bucketFail, null, null);
                }
            }
        }

        IReadOnlyList<string> arguments;
        if (job.Kind is ProvisionJobKind.ScoopBatch)
        {
            string[] ids = job.PackageId.Split(
                ';',
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            arguments = ["install", .. ids];
        }
        else
        {
            arguments = ["install", job.PackageId];
        }

        return (null, scoopCmd, arguments);
    }

    private static async Task<(JobsRunResult? Failure, string? ScoopCmd)> EnsureScoopReadyAsync(
        JobContext context,
        CancellationToken ct)
    {
        JobRunnerEnv env = context.Env;
        string? scoopCmd = env.Guest.ResolveScoopCmd!();
        if (scoopCmd is not null)
        {
            return (null, scoopCmd);
        }

        ProcessStartResult bootstrap;
        try
        {
            bootstrap = await env.Guest.Processes.RunAsync(
                    "powershell.exe",
                    [
                        "-NoProfile",
                        "-ExecutionPolicy",
                        "Bypass",
                        "-Command",
                        """iex "& {$(irm get.scoop.sh)} -RunAsAdmin"; exit $LASTEXITCODE""",
                    ],
                    ct)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            JobsRunResult? fail = context.RecordPackageFailure(
                "jobs.scoop.bootstrapFailed",
                $"{context.Job.Id}: scoop bootstrap spawn: {ex.Message}",
                1);
            return (fail, null);
        }

        if (bootstrap.ExitCode != 0)
        {
            JobsRunResult? fail = context.RecordPackageFailure(
                "jobs.scoop.bootstrapFailed",
                $"{context.Job.Id}: scoop bootstrap exited {bootstrap.ExitCode} (network required).",
                bootstrap.ExitCode);
            return (fail, null);
        }

        scoopCmd = env.Guest.ResolveScoopCmd!();
        if (scoopCmd is null)
        {
            JobsRunResult? fail = context.RecordPackageFailure(
                "jobs.scoop.bootstrapFailed",
                $"{context.Job.Id}: scoop.cmd missing after bootstrap.",
                1);
            return (fail, null);
        }

        return (null, scoopCmd);
    }
}
