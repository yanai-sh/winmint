namespace WinMint.WinPeApply;

/// <summary>
/// Outcome of the WinPE install-boot decision through the point where target discovery may begin.
/// </summary>
internal enum InstallBootOutcome
{
    /// <summary>ADR-020: no Install file (and no probe/applied/reinstall marker that overrides).</summary>
    ShutdownUnarmed,

    /// <summary>Boot probe marker wins over Install file and applied state.</summary>
    Probe,

    /// <summary>Applied marker without reinstall or ESP restore. Do not touch the disk.</summary>
    Finished,

    /// <summary>Install file present. Boot-disk binding still required before target discovery.</summary>
    Armed,

    /// <summary>Payload is on the recorded boot disk. Target discovery may begin.</summary>
    ContinueToTarget,

    /// <summary>No volume with usb-media.json and sources\install.wim.</summary>
    FailMissingPayload,

    /// <summary>WinPE boot disk could not be recorded from PEBootRamdiskSourceDrive.</summary>
    FailBootDiskNotRecorded,

    /// <summary>install.wim letter is not on the recorded boot disk.</summary>
    FailPayloadNotOnBootDisk,
}

/// <summary>Marker files on a payload volume. Presence only; content is not authorization.</summary>
internal readonly record struct PayloadMarkers(
    bool BootProbe,
    bool InstallFile,
    bool Applied,
    bool Reinstall,
    bool RestoreEsp);

/// <summary>One volume that looks like WinMint USB payload media.</summary>
internal readonly record struct PayloadSighting(string Letter, PayloadMarkers Markers, int? DiskNumber = null);

/// <summary>Result of <see cref="InstallBoot"/> for LaunchApply and tests.</summary>
internal readonly record struct InstallBootResult(
    InstallBootOutcome Outcome,
    string? InstallLetter = null,
    int? BootDisk = null,
    int? PayloadDisk = null,
    bool Reinstall = false);

/// <summary>
/// Owns whether WinPE shuts down, probes, finishes, or may begin target discovery (ADR-020).
/// Marker precedence and the install decision live here; partition mutation stays in LaunchApply.
/// </summary>
internal static class InstallBoot
{
    /// <summary>Drive letters LaunchApply scans. Skips A/B (probe mounts) and X.</summary>
    internal static readonly string ScanLetters = "CDEFGHIJKLMNOPQRSTUVWYZ";

    /// <summary>
    /// Marker precedence after a payload letter is known, before boot-disk binding.
    /// Probe beats applied and Install file. Applied without reinstall/restore finishes.
    /// Reinstall alone is not permission (ADR-020).
    /// </summary>
    internal static InstallBootResult FromMarkers(PayloadSighting payload)
    {
        if (payload.Markers.BootProbe)
        {
            return new InstallBootResult(InstallBootOutcome.Probe, payload.Letter);
        }

        if (payload.Markers.Applied && !payload.Markers.Reinstall && !payload.Markers.RestoreEsp)
        {
            return new InstallBootResult(InstallBootOutcome.Finished, payload.Letter);
        }

        if (!payload.Markers.InstallFile)
        {
            return new InstallBootResult(InstallBootOutcome.ShutdownUnarmed, payload.Letter);
        }

        return new InstallBootResult(
            InstallBootOutcome.Armed,
            payload.Letter,
            Reinstall: payload.Markers.Reinstall);
    }

    /// <summary>
    /// Armed path. The payload letter must sit on the recorded WinPE boot disk before target discovery.
    /// </summary>
    internal static InstallBootResult BindToBootDisk(
        string installLetter,
        int? payloadDisk,
        int? bootDisk,
        bool bootMissing,
        bool reinstall = false)
    {
        if (bootMissing || bootDisk is null)
        {
            return new InstallBootResult(
                InstallBootOutcome.FailBootDiskNotRecorded,
                installLetter,
                Reinstall: reinstall);
        }

        if (payloadDisk is null || payloadDisk.Value != bootDisk.Value)
        {
            return new InstallBootResult(
                InstallBootOutcome.FailPayloadNotOnBootDisk,
                installLetter,
                bootDisk,
                Reinstall: reinstall);
        }

        return new InstallBootResult(
            InstallBootOutcome.ContinueToTarget,
            installLetter,
            bootDisk,
            payloadDisk,
            reinstall);
    }

    /// <summary>Exit codes LaunchApply branches on. Stable for the cmd harness.</summary>
    internal static int ExitCode(InstallBootOutcome outcome) => outcome switch
    {
        InstallBootOutcome.ContinueToTarget => 0,
        InstallBootOutcome.Armed => 0,
        InstallBootOutcome.Probe => 10,
        InstallBootOutcome.Finished => 11,
        InstallBootOutcome.ShutdownUnarmed => 12,
        InstallBootOutcome.FailMissingPayload => 13,
        InstallBootOutcome.FailBootDiskNotRecorded => 14,
        InstallBootOutcome.FailPayloadNotOnBootDisk => 15,
        _ => 1,
    };
}
