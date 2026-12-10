using System.Globalization;

namespace WinMint.WinPeApply;

/// <summary>Compares install.wim index 1 to the Windows volume before that volume is formatted.</summary>
internal static class ImageFit
{
    internal static int Decide(long imageBytes, long volumeBytes)
    {
        if (imageBytes <= 0 || volumeBytes <= 0)
        {
            return 1;
        }

        return imageBytes <= volumeBytes ? 0 : 2;
    }

    internal static bool TryParseDismSize(string text, out long bytes)
    {
        bytes = 0;
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.Trim();
            if (!line.EndsWith("bytes", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            int colon = line.IndexOf(':');
            if (colon < 0)
            {
                continue;
            }

            string number = line[(colon + 1)..]
                .Replace("bytes", "", StringComparison.OrdinalIgnoreCase)
                .Replace(",", "", StringComparison.Ordinal)
                .Trim();
            if (long.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out long parsed) && parsed > 0)
            {
                bytes = parsed;
                return true;
            }
        }

        return false;
    }

    internal static int Run(string wim, string letter)
    {
        if (!TryDismBytes(wim, out long image) || !TryVolumeBytes(letter, out long volume))
        {
            return 1;
        }

        return Decide(image, volume);
    }

    private static bool TryDismBytes(string wim, out long bytes)
    {
        bytes = 0;
        WinPeProcessResult result = WinPeProcessRunner.Run(
            Path.Combine(Environment.SystemDirectory, "dism.exe"),
            "/English /Get-WimInfo /Index:1 /WimFile:\"" + wim + "\"",
            120_000,
            captureStandardOutput: true);
        return result.Started
            && !result.TimedOut
            && result.ExitCode == 0
            && TryParseDismSize(result.StandardOutput, out bytes);
    }

    private static bool TryVolumeBytes(string letter, out long bytes)
    {
        bytes = 0;
        string root = letter.Trim().TrimEnd('\\');
        if (root.Length == 1)
        {
            root += ":\\";
        }
        else if (root.Length == 2 && root[1] == ':')
        {
            root += "\\";
        }

        try
        {
            bytes = new DriveInfo(root).TotalSize;
            return bytes > 0;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or DriveNotFoundException)
        {
            return false;
        }
    }
}
