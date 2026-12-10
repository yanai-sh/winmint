using WinMint.WinPeApply;

namespace WinMint.Tests;

public sealed class WinPeBootSourceTests
{
    [Fact]
    public void Partition_type_guids_match_uefi_gpt_constants()
    {
        Assert.Equal(new Guid("c12a7328-f81f-11d2-ba4b-00a0c93ec93b"), WinPeBootSource.EfiType);
        Assert.Equal(new Guid("ebd0a0a2-b9e5-4433-87c0-68b6b72699c7"), WinPeBootSource.BasicDataType);
    }

    [Fact]
    public void ParseBootLetter_accepts_all_scan_letters_and_normalizes_case()
    {
        Assert.Null(WinPeBootSource.ParseBootLetter("Ramdisk:SourceUnidentified", null));

        foreach (char letter in InstallBoot.ScanLetters)
        {
            string upper = letter.ToString();
            string lower = char.ToLowerInvariant(letter).ToString();
            Assert.Equal(upper, WinPeBootSource.ParseBootLetter("Ramdisk:SourceIdentified", lower + ":"));
            Assert.Equal(upper, WinPeBootSource.ParseBootLetter("Ramdisk:SourceIdentified", lower + @":\"));
            Assert.Equal(upper, WinPeBootSource.ParseBootLetter("Ramdisk:SourceIdentified", upper + @":\"));
        }
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("Flat", @"C:\")]
    [InlineData("Ramdisk:SourceUnidentified", "")]
    [InlineData("Ramdisk:SourceUnidentified", @"E:\")]
    [InlineData("Ramdisk:SourceIdentified", null)]
    [InlineData("Ramdisk:SourceIdentified", "")]
    [InlineData("Ramdisk:SourceIdentified", "C")]
    [InlineData("Ramdisk:SourceIdentified", "C:/")]
    [InlineData("Ramdisk:SourceIdentified", @"C:\sources")]
    [InlineData("Ramdisk:SourceIdentified", @"A:\")]
    [InlineData("Ramdisk:SourceIdentified", @"B:\")]
    [InlineData("Ramdisk:SourceIdentified", @"X:\")]
    [InlineData("Ramdisk:SourceIdentified", @"1:\")]
    public void ParseBootLetter_rejects_unsupported_or_inconsistent_values(object? bootType, object? source)
    {
        Assert.Throws<IOException>(() => WinPeBootSource.ParseBootLetter(bootType, source));
    }

    [Fact]
    public void ParseBootLetter_rejects_non_string_source_value()
    {
        Assert.Throws<IOException>(() => WinPeBootSource.ParseBootLetter("Ramdisk:SourceIdentified", 42));
        Assert.Throws<IOException>(() => WinPeBootSource.ParseBootLetter(42, @"C:\"));
    }

    [Fact]
    public void SameExtent_compares_disk_offset_and_length_ignoring_volume_path()
    {
        BootVolume a = new(@"\\?\Volume{11111111-1111-1111-1111-111111111111}\", Disk: 2, Offset: 1048576, Length: 536870912);
        BootVolume sameWithOtherPath = a with { Path = @"\\?\Volume{22222222-2222-2222-2222-222222222222}\" };
        BootVolume otherDisk = a with { Disk = 3 };
        BootVolume otherOffset = a with { Offset = 2097152 };
        BootVolume otherLength = a with { Length = 1073741824 };

        Assert.True(WinPeBootSource.SameExtent(a, sameWithOtherPath));
        Assert.False(WinPeBootSource.SameExtent(a, otherDisk));
        Assert.False(WinPeBootSource.SameExtent(a, otherOffset));
        Assert.False(WinPeBootSource.SameExtent(a, otherLength));
    }

    [Fact]
    public void ResolveLetter_and_IsMapped_return_unmapped_for_unused_drive_letter()
    {
        string unused = FindUnusedScanLetter();
        BootVolume fake = new(@"\\?\Volume{00000000-0000-0000-0000-000000000000}\", Disk: 99, Offset: 0, Length: 4096);

        Assert.Null(WinPeBootSource.ResolveLetter(unused));
        Assert.False(WinPeBootSource.IsMapped(unused, fake));
    }

    [Fact]
    public void ResolveSource_returns_null_when_candidates_do_not_qualify()
    {
        using TempDir candidateDir = new("winmint-boot-candidate");
        BootVolume payload = new(@"\\?\Volume{aaaa}\", Disk: 99, Offset: 4096, Length: 8192);
        BootVolume otherDiskVolume = new(candidateDir.FullPath, Disk: 98, Offset: 1024, Length: 2048);
        BootVolume sameExtentAsPayload = payload with { Path = candidateDir.FullPath };

        // Empty volumes
        Assert.Null(WinPeBootSource.ResolveSource([], [payload], letter: null));

        // Candidate on different disk from payload
        Assert.Null(WinPeBootSource.ResolveSource([otherDiskVolume], [payload], letter: null));

        // Candidate has identical extent to payload (cannot be a separate EFI partition)
        Assert.Null(WinPeBootSource.ResolveSource([sameExtentAsPayload], [payload], letter: null));

        // Explicit unused letter resolves to null without invoking wpeutil
        Assert.Null(WinPeBootSource.ResolveSource([payload], [payload], letter: FindUnusedScanLetter()));
    }

    [Fact]
    public void Unmount_throws_IOException_when_drive_letter_is_not_mounted()
    {
        string unused = FindUnusedScanLetter();
        IOException ex = Assert.Throws<IOException>(() =>
            WinPeBootSource.Unmount(unused, @"\\?\Volume{00000000-0000-0000-0000-000000000000}\"));

        Assert.Contains(unused + @":\", ex.Message, StringComparison.Ordinal);
    }

    internal static string FindUnusedScanLetter()
    {
        HashSet<char> used =
        [
            .. DriveInfo.GetDrives().Select(static d => char.ToUpperInvariant(d.Name[0])),
        ];
        char free = InstallBoot.ScanLetters.Last(candidate => !used.Contains(candidate));
        return free.ToString();
    }
}
