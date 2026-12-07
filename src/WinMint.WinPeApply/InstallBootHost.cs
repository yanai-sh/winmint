using System.ComponentModel;
using System.Globalization;
using System.Text;

namespace WinMint.WinPeApply;

/// <summary>
/// Filesystem adapter and result-file I/O for <see cref="InstallBoot"/>.
/// LaunchApply calls <c>--install-boot</c>; tests prefer <see cref="InstallBoot"/> with fixtures.
/// </summary>
internal static class InstallBootHost
{
    private const string UsbMediaName = "usb-media.json";
    private const string InstallWimRelative = @"sources\install.wim";
    private const string ProbeName = "winmint-boot-probe.txt";
    private const string InstallName = "winmint-install.txt";
    private const string AppliedName = "winmint-applied.txt";
    private const string ReinstallName = "winmint-reinstall.txt";
    private const string RestoreEspName = "winmint-restore-esp.txt";

    internal static int Run(string[] args)
    {
        if (args.Length < 3 || !string.Equals(args[0], "--install-boot", StringComparison.Ordinal))
        {
            return 1;
        }

        string resultPath = args[2];
        try
        {
            return args[1] switch
            {
                "resolve" => ResolveAndWrite(resultPath),
                "verify" => Verify(resultPath),
                "cleanup" => Cleanup(resultPath),
                _ => 1,
            };
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or Win32Exception)
        {
            Console.Error.WriteLine($"WinMint could not verify USB media. {error.Message}");
            return 1;
        }
    }

    private static int ResolveAndWrite(string resultPath)
    {
        if (Cleanup(resultPath) != 0)
        {
            return 1;
        }

        File.Delete(resultPath);
        (InstallBootResult result, string identity, BootVolume? owned) = Resolve(allowMount: true);
        try
        {
            string output = Render(result) + identity;
            if (owned is not null)
            {
                output += $"owned={result.InstallLetter}\r\nowned-volume={owned.Path}\r\n";
            }

            File.WriteAllText(resultPath, output, Encoding.ASCII);
            return InstallBoot.ExitCode(result.Outcome);
        }
        catch
        {
            if (owned is not null)
            {
                WinPeBootSource.Unmount(result.InstallLetter!, owned.Path);
            }

            throw;
        }
    }

    private static int Verify(string resultPath)
    {
        string previous = string.Concat(File.ReadLines(resultPath)
            .Where(line => !line.StartsWith("owned", StringComparison.Ordinal))
            .Select(line => line + "\r\n"));
        (InstallBootResult current, string identity, _) = Resolve(allowMount: false);
        return current.Outcome == InstallBootOutcome.ContinueToTarget && previous == Render(current) + identity ? 0 : 1;
    }

    private static int Cleanup(string resultPath)
    {
        if (!File.Exists(resultPath))
        {
            return 0;
        }

        string[] lines = File.ReadAllLines(resultPath);
        string? letter = lines.FirstOrDefault(line => line.StartsWith("owned=", StringComparison.Ordinal))?[6..];
        string? path = lines.FirstOrDefault(line => line.StartsWith("owned-volume=", StringComparison.Ordinal))?[13..];
        if (letter is not null || path is not null)
        {
            if (letter is not { Length: 1 } || path is null
                || !InstallBoot.ScanLetters.Contains(letter[0], StringComparison.Ordinal))
            {
                return 1;
            }

            WinPeBootSource.Unmount(letter, path);
            File.WriteAllLines(resultPath, lines.Where(line => !line.StartsWith("owned", StringComparison.Ordinal)), Encoding.ASCII);
        }

        return 0;
    }

    private static (InstallBootResult Result, string Identity, BootVolume? Owned) Resolve(bool allowMount)
    {
        string? bootLetter = WinPeBootSource.ReadBootLetter();
        List<BootVolume> volumes = WinPeBootSource.EnumerateVolumes();
        BootVolume[] payloads = [.. volumes.Where(volume =>
            IsPayloadRoot(volume.Path) && WinPeBootSource.PartitionType(volume) == WinPeBootSource.BasicDataType)];
        if (payloads.Length == 0)
        {
            return (new InstallBootResult(InstallBootOutcome.FailMissingPayload), "", null);
        }

        BootVolume? source = WinPeBootSource.ResolveSource(volumes, payloads, bootLetter);
        if (source is null)
        {
            return (new InstallBootResult(InstallBootOutcome.FailBootDiskNotRecorded), "", null);
        }

        BootVolume? payload = UniquePayload(source, payloads);
        if (payload is null)
        {
            return (new InstallBootResult(InstallBootOutcome.FailPayloadNotOnBootDisk, BootDisk: source.Disk), "", null);
        }

        string? letter = FindPayloadLetter(payload);
        if (letter is null && !allowMount)
        {
            return (new InstallBootResult(InstallBootOutcome.FailPayloadNotOnBootDisk, BootDisk: source.Disk), "", null);
        }

        BootVolume? owned = letter is null ? payload : null;
        letter ??= WinPeBootSource.Mount(payload);
        try
        {
            if (!WinPeBootSource.IsMapped(letter, payload) || !IsPayloadRoot(payload.Path))
            {
                throw new IOException("The WinMint USB payload changed during boot discovery.");
            }

            PayloadSighting sighting = ReadSighting(letter, payload.Path);
            InstallBootResult markers = InstallBoot.FromMarkers(sighting);
            InstallBootResult result = markers.Outcome == InstallBootOutcome.Armed
                ? InstallBoot.BindToBootDisk(letter, payload.Disk, source.Disk, bootMissing: false, markers.Reinstall)
                : markers;
            string identity = FormattableString.Invariant(
                $"source={source.Path}|{source.Disk}|{source.Offset}|{source.Length}\r\npayload={payload.Path}|{payload.Disk}|{payload.Offset}|{payload.Length}\r\nrestore={sighting.Markers.RestoreEsp}\r\n");
            return (result, identity, owned);
        }
        catch
        {
            if (owned is not null)
            {
                WinPeBootSource.Unmount(letter, owned.Path);
            }

            throw;
        }
    }

    internal static BootVolume? UniquePayload(BootVolume source, IReadOnlyList<BootVolume> payloads)
    {
        BootVolume? match = null;
        foreach (BootVolume payload in payloads)
        {
            if (payload.Disk != source.Disk)
            {
                continue;
            }

            if (match is not null)
            {
                return null;
            }

            match = payload;
        }

        return match;
    }

    private static string? FindPayloadLetter(BootVolume payload)
    {
        foreach (char drive in InstallBoot.ScanLetters)
        {
            string letter = drive.ToString();
            if (WinPeBootSource.IsMapped(letter, payload))
            {
                return letter;
            }
        }

        return null;
    }

    /// <summary>Read marker presence from a payload root (letter drive or test directory).</summary>
    internal static PayloadSighting ReadSighting(string letter, string root)
    {
        PayloadMarkers markers = new(
            BootProbe: MarkerExists(Path.Combine(root, ProbeName)),
            InstallFile: MarkerExists(Path.Combine(root, InstallName)),
            Applied: MarkerExists(Path.Combine(root, AppliedName)),
            Reinstall: MarkerExists(Path.Combine(root, ReinstallName)),
            RestoreEsp: MarkerExists(Path.Combine(root, RestoreEspName)));
        return new PayloadSighting(letter, markers);
    }

    private static bool MarkerExists(string path)
    {
        try
        {
            return (File.GetAttributes(path) & FileAttributes.Directory) == 0;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
    }

    internal static bool IsPayloadRoot(string root) =>
        File.Exists(Path.Combine(root, UsbMediaName))
        && File.Exists(Path.Combine(root, InstallWimRelative));

    internal static string Render(InstallBootResult result)
    {
        StringBuilder text = new();
        text.Append("outcome=");
        text.Append(OutcomeToken(result.Outcome));
        text.Append("\r\n");
        if (!string.IsNullOrEmpty(result.InstallLetter))
        {
            text.Append("install=");
            text.Append(result.InstallLetter);
            text.Append("\r\n");
        }

        if (result.BootDisk is int boot)
        {
            text.Append("bootdisk=");
            text.Append(boot.ToString(CultureInfo.InvariantCulture));
            text.Append("\r\n");
        }

        if (result.PayloadDisk is int payload)
        {
            text.Append("payloaddisk=");
            text.Append(payload.ToString(CultureInfo.InvariantCulture));
            text.Append("\r\n");
        }

        text.Append("reinstall=");
        text.Append(result.Reinstall ? "1" : "0");
        text.Append("\r\n");
        return text.ToString();
    }

    private static string OutcomeToken(InstallBootOutcome outcome) => outcome switch
    {
        InstallBootOutcome.ShutdownUnarmed => "shutdown-unarmed",
        InstallBootOutcome.Probe => "probe",
        InstallBootOutcome.Finished => "finished",
        InstallBootOutcome.Armed => "armed",
        InstallBootOutcome.ContinueToTarget => "continue",
        InstallBootOutcome.FailMissingPayload => "missing-payload",
        InstallBootOutcome.FailBootDiskNotRecorded => "boot-unrecorded",
        InstallBootOutcome.FailPayloadNotOnBootDisk => "payload-not-on-boot",
        _ => "unknown",
    };
}
