using WinMint.WinPeApply;

namespace WinMint.Tests;

[Collection(ConsoleCaptureDefinition.Name)]
public sealed class InstallBootTests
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
        using TempDir root = new("winmint-install-boot");
        Directory.CreateDirectory(root.Combine("sources"));
        File.WriteAllText(root.Combine("usb-media.json"), "{}");
        File.WriteAllText(root.Combine("sources", "install.wim"), "wim");
        File.WriteAllText(root.Combine("winmint-install.txt"), "ok");
        File.WriteAllText(root.Combine("winmint-reinstall.txt"), "again");

        Assert.True(InstallBootHost.IsPayloadRoot(root.FullPath));
        PayloadSighting sighting = InstallBootHost.ReadSighting("Z", root.FullPath);
        InstallBootResult result = InstallBoot.FromMarkers(sighting);

        Assert.True(sighting.Markers.InstallFile);
        Assert.True(sighting.Markers.Reinstall);
        Assert.Equal(InstallBootOutcome.Armed, result.Outcome);
        Assert.True(result.Reinstall);
        Assert.Contains("outcome=armed", InstallBootHost.Render(result), StringComparison.Ordinal);
    }

    [Fact]
    public void Dispatch_routes_install_boot_without_starting_LaunchApply()
    {
        using TempDir dir = new("winmint-boot");
        string path = dir.Combine("boot.txt");
        bool ran = false;
        int code = WinPeApplyHost.Dispatch(
            ["--install-boot", "cleanup", path],
            () =>
            {
                ran = true;
                return 3;
            });

        Assert.False(ran);
        Assert.False(File.Exists(path));
        Assert.Equal(0, code);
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

    [Theory]
    [InlineData()]
    [InlineData("--install-boot")]
    [InlineData("--install-boot", "cleanup")]
    [InlineData("--other", "cleanup", "result.txt")]
    [InlineData("--install-boot", "unknown-cmd", "result.txt")]
    public void Host_Run_rejects_invalid_command_lines(params string[] args)
    {
        Assert.Equal(1, InstallBootHost.Run(args));
    }

    [Fact]
    public void Host_Run_cleanup_handles_absent_clean_malformed_and_unmounted_result_files()
    {
        using TempDir dir = new("winmint-host-cleanup");

        // Missing file is a no-op
        Assert.Equal(0, InstallBootHost.Run(["--install-boot", "cleanup", dir.Combine("absent.txt")]));

        // Result file without owned lines succeeds and remains untouched
        string cleanPath = dir.Combine("clean.txt");
        File.WriteAllText(cleanPath, "outcome=armed\r\ninstall=E\r\nreinstall=0\r\n");
        Assert.Equal(0, InstallBootHost.Run(["--install-boot", "cleanup", cleanPath]));
        Assert.Equal("outcome=armed\r\ninstall=E\r\nreinstall=0\r\n", File.ReadAllText(cleanPath));

        // Malformed owned metadata fails closed
        string[] malformedBodies =
        [
            "outcome=continue\r\nowned=EE\r\nowned-volume=\\\\?\\Volume{1}\\\r\n",
            "outcome=continue\r\nowned=X\r\nowned-volume=\\\\?\\Volume{1}\\\r\n",
            "outcome=continue\r\nowned=A\r\nowned-volume=\\\\?\\Volume{1}\\\r\n",
            "outcome=continue\r\nowned=E\r\n",
            "outcome=continue\r\nowned-volume=\\\\?\\Volume{1}\\\r\n",
        ];
        for (int i = 0; i < malformedBodies.Length; i++)
        {
            string badPath = dir.Combine($"malformed-{i}.txt");
            File.WriteAllText(badPath, malformedBodies[i]);
            Assert.Equal(1, InstallBootHost.Run(["--install-boot", "cleanup", badPath]));
        }

        // Valid owned letter that is not mounted fails closed via caught IOException
        string unused = WinPeBootSourceTests.FindUnusedScanLetter();
        string unmountedPath = dir.Combine("unmounted.txt");
        File.WriteAllText(
            unmountedPath,
            $"outcome=continue\r\nowned={unused}\r\nowned-volume=\\\\?\\Volume{{00000000-0000-0000-0000-000000000000}}\\\r\n");
        TextWriter originalErr = Console.Error;
        using StringWriter capturedErr = new();
        Console.SetError(capturedErr);
        try
        {
            Assert.Equal(1, InstallBootHost.Run(["--install-boot", "cleanup", unmountedPath]));
        }
        finally
        {
            Console.SetError(originalErr);
        }

        Assert.Contains("WinMint could not verify USB media.", capturedErr.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Host_Run_verify_fails_closed_when_result_file_is_missing()
    {
        using TempDir dir = new("winmint-host-verify-missing");
        TextWriter originalErr = Console.Error;
        using StringWriter capturedErr = new();
        Console.SetError(capturedErr);
        try
        {
            Assert.Equal(1, InstallBootHost.Run(["--install-boot", "verify", dir.Combine("missing.txt")]));
        }
        finally
        {
            Console.SetError(originalErr);
        }

        Assert.Contains("WinMint could not verify USB media.", capturedErr.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Host_IsPayloadRoot_and_ReadSighting_require_files_not_directories()
    {
        using TempDir root = new("winmint-host-markers");
        Assert.False(InstallBootHost.IsPayloadRoot(root.FullPath));

        File.WriteAllText(root.Combine("usb-media.json"), "{}");
        Assert.False(InstallBootHost.IsPayloadRoot(root.FullPath));

        Directory.CreateDirectory(root.Combine("sources"));
        File.WriteAllText(root.Combine("sources", "install.wim"), "wim");
        Assert.True(InstallBootHost.IsPayloadRoot(root.FullPath));

        // A directory named like a marker file must not count as a marker file
        Directory.CreateDirectory(root.Combine("winmint-install.txt"));
        File.WriteAllText(root.Combine("winmint-boot-probe.txt"), "");
        File.WriteAllText(root.Combine("winmint-applied.txt"), "");
        File.WriteAllText(root.Combine("winmint-reinstall.txt"), "");
        File.WriteAllText(root.Combine("winmint-restore-esp.txt"), "");

        PayloadSighting sighting = InstallBootHost.ReadSighting("E", root.FullPath);
        Assert.Equal("E", sighting.Letter);
        Assert.False(sighting.Markers.InstallFile);
        Assert.True(sighting.Markers.BootProbe);
        Assert.True(sighting.Markers.Applied);
        Assert.True(sighting.Markers.Reinstall);
        Assert.True(sighting.Markers.RestoreEsp);
    }

    [Fact]
    public void Host_Render_emits_outcome_token_and_optional_fields_with_crlf()
    {
        (InstallBootOutcome Outcome, string Token)[] cases =
        [
            (InstallBootOutcome.ShutdownUnarmed, "shutdown-unarmed"),
            (InstallBootOutcome.Probe, "probe"),
            (InstallBootOutcome.Finished, "finished"),
            (InstallBootOutcome.Armed, "armed"),
            (InstallBootOutcome.ContinueToTarget, "continue"),
            (InstallBootOutcome.FailMissingPayload, "missing-payload"),
            (InstallBootOutcome.FailBootDiskNotRecorded, "boot-unrecorded"),
            (InstallBootOutcome.FailPayloadNotOnBootDisk, "payload-not-on-boot"),
        ];

        foreach ((InstallBootOutcome outcome, string expectedToken) in cases)
        {
            InstallBootResult minimal = new(outcome);
            Assert.Equal($"outcome={expectedToken}\r\nreinstall=0\r\n", InstallBootHost.Render(minimal));

            InstallBootResult full = new(outcome, InstallLetter: "E", BootDisk: 2, PayloadDisk: 2, Reinstall: true);
            Assert.Equal(
                $"outcome={expectedToken}\r\ninstall=E\r\nbootdisk=2\r\npayloaddisk=2\r\nreinstall=1\r\n",
                InstallBootHost.Render(full));
        }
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
}
