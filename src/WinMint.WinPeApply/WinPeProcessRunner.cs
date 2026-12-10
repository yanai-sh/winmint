using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace WinMint.WinPeApply;

internal readonly record struct WinPeProcessResult(bool Started, bool TimedOut, int ExitCode, string StandardOutput);

/// <summary>Runs a hidden WinPE system tool with a hard timeout and process-tree kill on expiry.</summary>
internal static class WinPeProcessRunner
{
    internal static WinPeProcessResult Run(
        string fileName,
        string arguments,
        int timeoutMs,
        bool captureStandardOutput = false)
    {
        using Process process = new()
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = captureStandardOutput,
            },
        };

        StringBuilder? output = captureStandardOutput ? new StringBuilder() : null;
        if (captureStandardOutput)
        {
            process.OutputDataReceived += (_, e) =>
            {
                if (e.Data is not null)
                {
                    _ = output!.AppendLine(e.Data);
                }
            };
        }

        try
        {
            if (!process.Start())
            {
                return new WinPeProcessResult(Started: false, TimedOut: false, ExitCode: -1, StandardOutput: string.Empty);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
        {
            return new WinPeProcessResult(Started: false, TimedOut: false, ExitCode: -1, StandardOutput: string.Empty);
        }

        if (captureStandardOutput)
        {
            process.BeginOutputReadLine();
        }

        if (!process.WaitForExit(timeoutMs))
        {
            TryKillTree(process);
            return new WinPeProcessResult(Started: true, TimedOut: true, ExitCode: -1, StandardOutput: string.Empty);
        }

        if (captureStandardOutput)
        {
            process.WaitForExit();
        }

        return new WinPeProcessResult(
            Started: true,
            TimedOut: false,
            ExitCode: process.ExitCode,
            StandardOutput: output?.ToString() ?? string.Empty);
    }

    internal static void TryKillTree(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
        {
        }
    }
}
