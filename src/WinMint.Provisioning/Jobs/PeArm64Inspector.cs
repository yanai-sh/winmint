using System.Reflection.PortableExecutable;

using WinMint.Contracts;

namespace WinMint.Provisioning;

internal static class PeArm64Inspector
{
    internal static IEnumerable<string> GuiBinaryPaths(string wingetId)
    {
        if (wingetId.Equals(PackageIds.Cursor, StringComparison.OrdinalIgnoreCase)
            || wingetId.Equals(PackageIds.ZenBrowser, StringComparison.OrdinalIgnoreCase))
        {
            return ShellChromeLayout.Candidates(wingetId);
        }

        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        return wingetId switch
        {
            "Brave.Brave" =>
            [
                Path.Combine(programFiles, "BraveSoftware", "Brave-Browser", "Application", "brave.exe"),
                Path.Combine(localAppData, "BraveSoftware", "Brave-Browser", "Application", "brave.exe"),
            ],
            "Microsoft.VisualStudioCode" =>
            [
                Path.Combine(localAppData, "Programs", "Microsoft VS Code", "Code.exe"),
                Path.Combine(programFiles, "Microsoft VS Code", "Code.exe"),
            ],
            "ZedIndustries.Zed" =>
            [
                Path.Combine(localAppData, "Programs", "Zed", "Zed.exe"),
                Path.Combine(programFiles, "Zed", "Zed.exe"),
            ],
            _ => [],
        };
    }

    internal static bool IsArm64NativeBinary(string path)
    {
        using FileStream stream = File.OpenRead(path);
        PEReader reader = new(stream);
        return reader.PEHeaders.CoffHeader.Machine == Machine.Arm64;
    }
}
