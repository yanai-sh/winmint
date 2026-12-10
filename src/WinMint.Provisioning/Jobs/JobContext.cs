using WinMint.Contracts;

namespace WinMint.Provisioning;

internal sealed class JobContext(
    JobRunnerEnv env,
    List<PackageFailureEntry> packageFailures,
    ProvisionJob job,
    int index)
{
    public JobRunnerEnv Env { get; } = env;

    public ProvisionJob Job { get; } = job;

    public JobsRunResult? RecordPackageFailure(
        string code,
        string message,
        int exitCode = 1)
    {
        if (!IsPackageKind(Job.Kind) || Env.PackageStrict)
        {
            return ProvisioningJobRunner.FailJob(Env, code, message);
        }

        packageFailures.Add(
            new PackageFailureEntry(Job.Id, Job.Kind.ToWire(), exitCode, message));
        return null;
    }

    public JobsRunResult? RecordNamedPackageFailure(string packageId, int exitCode, string message)
    {
        if (!IsPackageKind(Job.Kind) || Env.PackageStrict)
        {
            return ProvisioningJobRunner.FailJob(Env, "jobs.failed", message);
        }

        packageFailures.Add(new PackageFailureEntry(packageId, Job.Kind.ToWire(), exitCode, message));
        return null;
    }

    public JobsRunResult RequestReboot()
    {
        int nextJobIndex = index + 1;
        SessionStatus reboot = new(
            "jobs.reboot",
            $"Job '{Job.Id}' requires reboot; checkpoint jobs:{nextJobIndex}.");
        return new JobsRunResult(JobsRunKind.NeedsReboot, reboot, nextJobIndex);
    }

    internal static bool IsPackageKind(ProvisionJobKind kind) => kind is
        ProvisionJobKind.Winget
        or ProvisionJobKind.WingetImport
        or ProvisionJobKind.Scoop
        or ProvisionJobKind.ScoopBatch
        or ProvisionJobKind.ShellStamp;
}
