using System.Diagnostics;

using WinMint.Contracts;

namespace WinMint.Provisioning;

internal static class ProcessWaitHelper
{
    internal static bool UsesPackageJobTimeout(ProvisionJobKind kind) => kind is
        ProvisionJobKind.Winget
        or ProvisionJobKind.WingetImport
        or ProvisionJobKind.Scoop
        or ProvisionJobKind.ScoopBatch;

    /// <summary>
    /// Run a package installer with <see cref="JobRunnerEnv.PackageJobTimeout"/>.
    /// Cancel kills the Process.RunAsync child tree (winget→msiexec).
    /// </summary>
    internal static async Task<ProcessStartResult> RunPackageProcessAsync(
        JobRunnerEnv env,
        ProvisionJobKind kind,
        string fileName,
        IReadOnlyList<string> arguments,
        CancellationToken ct)
    {
        TimeSpan limit = env.PackageJobTimeout;
        if (!UsesPackageJobTimeout(kind) || limit <= TimeSpan.Zero)
        {
            return await env.Guest.Processes.RunAsync(fileName, arguments, ct).ConfigureAwait(false);
        }

        using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        linked.CancelAfter(limit);
        try
        {
            return await env.Guest.Processes.RunAsync(fileName, arguments, linked.Token)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && IsPackageJobCancel(ex))
        {
            // AggregateException / TaskCanceledException on AOT cancel — must not shell.crash.
            TryKillOrphanMsiexec();
            throw new TimeoutException(
                $"package install timed out after {limit.TotalMinutes:0.#}m (installer tree cancelled).",
                ex);
        }
    }

    private static bool IsPackageJobCancel(Exception ex) =>
        ex is OperationCanceledException or TimeoutException
        || (ex is AggregateException agg && agg.Flatten().InnerExceptions.Any(IsPackageJobCancel));

    private static void TryKillOrphanMsiexec()
    {
        // ponytail: Process.RunAsync cancel kills the winget tree; orphan msiexec (WiX CA) is rare.
        // Cap: same interactive session only (not session-0) — JobObject if orphans return.
        try
        {
            int session = Process.GetCurrentProcess().SessionId;
            foreach (Process msiexec in Process.GetProcessesByName("msiexec"))
            {
                try
                {
                    if (msiexec.SessionId != session)
                    {
                        continue;
                    }

                    msiexec.Kill(entireProcessTree: true);
                }
                catch
                {
                    // best-effort
                }
                finally
                {
                    msiexec.Dispose();
                }
            }
        }
        catch
        {
            // best-effort
        }
    }
}
