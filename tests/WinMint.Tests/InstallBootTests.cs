using WinMint.WinPeApply;

namespace WinMint.Tests;

public class InstallBootTests
{
    [Fact]
    public void Payload_selection_uses_the_boot_disk_even_when_a_decoy_is_first()
    {
        BootVolume source = new("boot", 4, 1, 2);
        BootVolume decoy = new("decoy", 3, 4, 8);
        BootVolume payload = new("payload", 4, 4, 8);

        Assert.Equal(payload, InstallBootHost.UniquePayload(source, [decoy, payload]));
        Assert.Null(InstallBootHost.UniquePayload(source, [decoy]));
        Assert.Null(InstallBootHost.UniquePayload(source, [decoy, payload, new("second", 4, 12, 8)]));
    }

    [Theory]
    [InlineData("Ramdisk:SourceUnidentified", null, null)]
    [InlineData("Ramdisk:SourceIdentified", "r:\\", "R")]
    [InlineData("Ramdisk:SourceIdentified", "E:", "E")]
    public void Boot_source_parses_the_complete_winpe_value(string state, string? value, string? expected)
    {
        Assert.Equal(expected, WinPeBootSource.ParseBootLetter(state, value));
    }

    [Theory]
    [InlineData("Ramdisk:SourceUnidentified", "R:\\")]
    [InlineData("Ramdisk:SourceIdentified", "R:\\folder")]
    [InlineData("Ramdisk:SourceIdentified", "X:\\")]
    [InlineData("Flat", "R:\\")]
    public void Boot_source_refuses_stale_or_non_source_paths(string state, string value)
    {
        Assert.Throws<IOException>(() => WinPeBootSource.ParseBootLetter(state, value));
    }

    [Fact]
    public void FromMarkers_probe_beats_install_and_applied()
    {
        InstallBootResult result = InstallBoot.FromMarkers(
            Sighting("Z", probe: true, install: true, applied: true));

        Assert.Equal(InstallBootOutcome.Probe, result.Outcome);
        Assert.Equal(10, InstallBoot.ExitCode(result.Outcome));
    }

    [Fact]
    public void FromMarkers_applied_without_reinstall_finishes()
    {
        InstallBootResult result = InstallBoot.FromMarkers(Sighting("Z", applied: true));

        Assert.Equal(InstallBootOutcome.Finished, result.Outcome);
        Assert.Equal(11, InstallBoot.ExitCode(result.Outcome));
    }

    [Fact]
    public void FromMarkers_reinstall_without_install_file_shuts_down()
    {
        InstallBootResult result = InstallBoot.FromMarkers(Sighting("Z", reinstall: true));

        Assert.Equal(InstallBootOutcome.ShutdownUnarmed, result.Outcome);
        Assert.Equal(12, InstallBoot.ExitCode(result.Outcome));
    }

    [Fact]
    public void FromMarkers_reinstall_with_install_file_arms()
    {
        InstallBootResult result = InstallBoot.FromMarkers(
            Sighting("Z", install: true, applied: true, reinstall: true));

        Assert.Equal(InstallBootOutcome.Armed, result.Outcome);
        Assert.True(result.Reinstall);
        Assert.Equal(0, InstallBoot.ExitCode(result.Outcome));
    }

    [Fact]
    public void FromMarkers_restore_esp_keeps_an_applied_stick_armed_with_install_file()
    {
        InstallBootResult result = InstallBoot.FromMarkers(
            Sighting("Z", install: true, applied: true, restoreEsp: true));

        Assert.Equal(InstallBootOutcome.Armed, result.Outcome);
        Assert.False(result.Reinstall);
    }

    [Fact]
    public void BindToBootDisk_refuses_when_boot_identity_is_missing()
    {
        InstallBootResult missing = InstallBoot.BindToBootDisk("Z", payloadDisk: 1, bootDisk: null, bootMissing: true);
        InstallBootResult empty = InstallBoot.BindToBootDisk("Z", payloadDisk: 1, bootDisk: null, bootMissing: false);

        Assert.Equal(InstallBootOutcome.FailBootDiskNotRecorded, missing.Outcome);
        Assert.Equal(InstallBootOutcome.FailBootDiskNotRecorded, empty.Outcome);
        Assert.Equal(14, InstallBoot.ExitCode(missing.Outcome));
    }

    [Fact]
    public void BindToBootDisk_refuses_when_payload_is_not_on_the_boot_disk()
    {
        InstallBootResult result = InstallBoot.BindToBootDisk("Z", payloadDisk: null, bootDisk: 1, bootMissing: false);

        Assert.Equal(InstallBootOutcome.FailPayloadNotOnBootDisk, result.Outcome);
        Assert.Equal(15, InstallBoot.ExitCode(result.Outcome));
        Assert.Equal(1, result.BootDisk);
    }

    [Fact]
    public void BindToBootDisk_continues_only_when_payload_matches_boot_disk()
    {
        InstallBootResult result = InstallBoot.BindToBootDisk(
            "Z",
            payloadDisk: 1,
            bootDisk: 1,
            bootMissing: false,
            reinstall: true);

        Assert.Equal(InstallBootOutcome.ContinueToTarget, result.Outcome);
        Assert.Equal("Z", result.InstallLetter);
        Assert.Equal(1, result.BootDisk);
        Assert.Equal(1, result.PayloadDisk);
        Assert.True(result.Reinstall);
        Assert.Equal(0, InstallBoot.ExitCode(result.Outcome));
    }

    [Fact]
    public void Host_reads_marker_files_from_a_temp_payload_root()
    {
        string root = NewTempDir();
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "sources"));
            File.WriteAllText(Path.Combine(root, "usb-media.json"), "{}");
            File.WriteAllText(Path.Combine(root, "sources", "install.wim"), "wim");
            File.WriteAllText(Path.Combine(root, "winmint-install.txt"), "ok");
            File.WriteAllText(Path.Combine(root, "winmint-reinstall.txt"), "again");

            Assert.True(InstallBootHost.IsPayloadRoot(root));
            PayloadSighting sighting = InstallBootHost.ReadSighting("Z", root);
            InstallBootResult result = InstallBoot.FromMarkers(sighting);

            Assert.True(sighting.Markers.InstallFile);
            Assert.True(sighting.Markers.Reinstall);
            Assert.Equal(InstallBootOutcome.Armed, result.Outcome);
            Assert.True(result.Reinstall);
            Assert.Contains("outcome=armed", InstallBootHost.Render(result), StringComparison.Ordinal);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public void Dispatch_routes_install_boot_without_starting_LaunchApply()
    {
        string path = Path.Combine(Path.GetTempPath(), "winmint-boot-" + Guid.NewGuid().ToString("N") + ".txt");
        bool ran = false;
        try
        {
            int code = WinPeApplyHost.Dispatch(
                ["--install-boot", "cleanup", path],
                () =>
                {
                    ran = true;
                    return 3;
                },
                () => { });

            Assert.False(ran);
            Assert.False(File.Exists(path));
            Assert.Equal(0, code);
        }
        finally
        {
            TryDelete(path);
        }
    }

    [Fact]
    public void LaunchApply_calls_install_boot_before_target_discovery()
    {
        string launch = File.ReadAllText(FindRepoFile("payload", "winpe", "LaunchApply.cmd"));

        int initAt = launch.IndexOf("call :winmint_init_pe", StringComparison.Ordinal);
        int resolveAt = launch.IndexOf("--install-boot resolve", StringComparison.Ordinal);
        int probeAt = launch.IndexOf("goto :winmint_boot_probe", StringComparison.Ordinal);
        int diskpartAt = launch.IndexOf("diskpart /s", StringComparison.Ordinal);
        Assert.True(initAt >= 0 && resolveAt > initAt && probeAt > resolveAt && diskpartAt > probeAt);
        Assert.Contains("--install-boot verify", launch, StringComparison.Ordinal);
        Assert.Contains("--install-boot cleanup", launch, StringComparison.Ordinal);
        Assert.DoesNotContain("call :winmint_see_payload", launch, StringComparison.Ordinal);
        Assert.DoesNotContain("call wpeinit", launch, StringComparison.Ordinal);
    }

    private static PayloadSighting Sighting(
        string letter,
        bool probe = false,
        bool install = false,
        bool applied = false,
        bool reinstall = false,
        bool restoreEsp = false,
        int? disk = null) =>
        new(
            letter,
            new PayloadMarkers(probe, install, applied, reinstall, restoreEsp),
            disk);

    private static string FindRepoFile(params string[] parts)
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "WinMint.slnx")))
        {
            dir = dir.Parent;
        }

        Assert.NotNull(dir);
        return Path.Combine([dir.FullName, .. parts]);
    }

    private static string NewTempDir()
    {
        string path = Path.Combine(Path.GetTempPath(), "winmint-install-boot-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
            else if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch
        {
            // ponytail: best-effort temp cleanup
        }
    }
}
