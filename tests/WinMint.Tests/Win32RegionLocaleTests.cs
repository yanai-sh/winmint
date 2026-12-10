using System.Runtime.Versioning;

using WinMint.Provisioning;

namespace WinMint.Tests;

/// <summary>
/// GetUserDefaultLocaleName is a real kernel32 export (NativeMethods.txt).
/// Do not call the locale setter from just check — user locale is host global.
/// </summary>
[SupportedOSPlatform("windows10.0.19041.0")]
public sealed class Win32RegionLocaleTests
{
    [Fact]
    public void Read_locale_comes_from_GetUserDefaultLocaleName()
    {
        RegionState state = new Win32RegionSnapshot().Read();
        Assert.False(string.IsNullOrWhiteSpace(state.Locale));
        Assert.True(state.Locale.Length >= 2, $"locale '{state.Locale}'");
    }

    [Fact]
    public void WaitForUserLocaleApplied_succeeds_immediately_without_waiting()
    {
        int sleeps = 0;

        (bool matched, string? lastRead) = Win32RegionSnapshot.WaitForUserLocaleApplied(
            "en-US",
            () => "en-US",
            TimeSpan.FromSeconds(10),
            TimeSpan.FromMilliseconds(250),
            _ => sleeps++);

        Assert.True(matched);
        Assert.Equal("en-US", lastRead);
        Assert.Equal(0, sleeps);
    }

    [Fact]
    public void WaitForUserLocaleApplied_polls_until_async_importer_commits()
    {
        int reads = 0;
        int retries = 0;
        TimeSpan waited = TimeSpan.Zero;

        (bool matched, string? lastRead) = Win32RegionSnapshot.WaitForUserLocaleApplied(
            "en-US",
            () => ++reads >= 4 ? "en-US" : "en-IE",
            TimeSpan.FromSeconds(10),
            TimeSpan.FromMilliseconds(250),
            step => waited += step,
            retryInvoke: () => retries++,
            retryAfter: TimeSpan.FromSeconds(5));

        Assert.True(matched);
        Assert.Equal("en-US", lastRead);
        Assert.Equal(4, reads);
        Assert.Equal(0, retries);
        Assert.Equal(TimeSpan.FromMilliseconds(750), waited);
    }

    [Fact]
    public void WaitForUserLocaleApplied_retries_once_and_succeeds_on_second_invoke()
    {
        int retries = 0;
        bool applied = false;

        (bool matched, string? lastRead) = Win32RegionSnapshot.WaitForUserLocaleApplied(
            "en-US",
            () => applied ? "en-US" : "en-IE",
            TimeSpan.FromSeconds(4),
            TimeSpan.FromSeconds(1),
            _ => { },
            retryInvoke: () =>
            {
                retries++;
                applied = true;
            },
            retryAfter: TimeSpan.FromSeconds(2));

        Assert.True(matched);
        Assert.Equal("en-US", lastRead);
        Assert.Equal(1, retries);
    }

    [Fact]
    public void WaitForUserLocaleApplied_returns_false_with_last_locale_on_timeout()
    {
        int retries = 0;

        (bool matched, string? lastRead) = Win32RegionSnapshot.WaitForUserLocaleApplied(
            "en-US",
            () => "en-IE",
            TimeSpan.FromSeconds(2),
            TimeSpan.FromSeconds(1),
            _ => { },
            retryInvoke: () => retries++,
            retryAfter: TimeSpan.FromSeconds(1));

        Assert.False(matched);
        Assert.Equal("en-IE", lastRead);
        Assert.Equal(1, retries);
    }
}
