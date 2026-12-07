using WinMint.WinPeApply;

namespace WinMint.Tests;

public class WinPeApplyHostTests
{
    [Theory]
    [InlineData("0123456789abcdef0123456789abcdef", true)]
    [InlineData("0123456789abcdef0123456789abcde", false)]
    [InlineData("0123456789abcdef0123456789abcdef\r\n", false)]
    [InlineData("0123456789abcdef0123456789abcdeF", false)]
    [InlineData("0123456789abcdef0123456789abcde&", false)]
    [InlineData("0123456789abcdef0123456789abcdé", false)]
    [InlineData("0123456789abcdef0123456789abcde\0", false)]
    [InlineData(null, false)]
    public void Boot_probe_challenge_accepts_only_exact_lowercase_ascii_hex(string? marker, bool valid)
    {
        DirectoryInfo directory = Directory.CreateTempSubdirectory("winmint-boot-challenge");
        try
        {
            string input = Path.Combine(directory.FullName, "input.txt");
            string output = Path.Combine(directory.FullName, "challenge.txt");
            if (marker is not null)
            {
                File.WriteAllText(input, marker);
            }

            int code = WinPeApplyHost.Dispatch(
                ["--read-probe-challenge", input, output],
                () => throw new InvalidOperationException("Probe validation must not start the launcher."),
                () => throw new InvalidOperationException("Probe validation must not show the splash."));

            Assert.Equal(valid ? 0 : 1, code);
            if (valid)
            {
                Assert.Equal(marker, File.ReadAllText(output));
                Assert.Equal(32, new FileInfo(output).Length);
            }
            else
            {
                Assert.False(File.Exists(output));
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void Escape_before_format_stops_the_launcher()
    {
        Assert.True(WinPeApplyHost.KillForEscape(requested: true, formatStarted: false));
        Assert.False(WinPeApplyHost.KillForEscape(requested: true, formatStarted: true));
        Assert.False(WinPeApplyHost.KillForEscape(requested: false, formatStarted: false));
    }

    [Fact]
    public void Missing_launcher_fails_without_opening_a_console()
    {
        string dir = Directory.CreateTempSubdirectory("winmint-winpe-apply").FullName;
        try
        {
            int code = WinPeApplyHost.Run(dir, holdFailureConsole: false);
            Assert.Equal(1, code);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Run_captures_LaunchApply_stdout_on_success()
    {
        string dir = Directory.CreateTempSubdirectory("winmint-winpe-apply-run").FullName;
        try
        {
            StageCmdAndLaunch(dir, "@echo off\r\necho hello-from-launch\r\nexit /b 0\r\n");

            int code = WinPeApplyHost.Run(dir, holdFailureConsole: false);

            Assert.Equal(0, code);
            Assert.Contains("hello-from-launch", ReadApplyLog(), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Run_captures_LaunchApply_stdout_on_failure()
    {
        string dir = Directory.CreateTempSubdirectory("winmint-winpe-apply-fail").FullName;
        try
        {
            StageCmdAndLaunch(dir, "@echo off\r\necho fail-from-launch\r\nexit /b 1\r\n");

            int code = WinPeApplyHost.Run(dir, holdFailureConsole: false);

            Assert.Equal(1, code);
            Assert.Contains("fail-from-launch", ReadApplyLog(), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    private static void StageCmdAndLaunch(string system32, string launchBody)
    {
        string log = Path.Combine(Path.GetTempPath(), "winmint-apply.log");
        if (File.Exists(log))
        {
            File.Delete(log);
        }

        File.Copy(
            Path.Combine(Environment.SystemDirectory, "cmd.exe"),
            Path.Combine(system32, "cmd.exe"));
        File.WriteAllText(Path.Combine(system32, WinPeApplyHost.LaunchName), launchBody);
    }

    private static string ReadApplyLog()
    {
        string log = Path.Combine(Path.GetTempPath(), "winmint-apply.log");
        Assert.True(File.Exists(log), "LaunchApply stdout should land in winmint-apply.log");
        return File.ReadAllText(log);
    }
}
