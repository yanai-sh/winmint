using System.Diagnostics;
using System.Runtime.InteropServices;

using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Storage.FileSystem;
using Windows.Win32.System.Ioctl;

namespace WinMint.WinPeApply;

internal sealed record BootVolume(string Path, int Disk, long Offset, long Length);

/// <summary>Resolves the WinPE ramdisk source and maps local volumes without DiskPart.</summary>
internal static class WinPeBootSource
{
    private const string ControlPath = @"SYSTEM\CurrentControlSet\Control";
    private const string BootWimPath = @"sources\boot.wim";
    internal static readonly Guid EfiType = new("c12a7328-f81f-11d2-ba4b-00a0c93ec93b");
    internal static readonly Guid BasicDataType = new("ebd0a0a2-b9e5-4433-87c0-68b6b72699c7");

    internal static string? ReadBootLetter()
    {
        using Process? update = Process.Start(new ProcessStartInfo(
            Path.Combine(Environment.SystemDirectory, "wpeutil.exe"), "UpdateBootInfo")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        });
        if (update is null)
        {
            throw new IOException("Could not start wpeutil UpdateBootInfo.");
        }

        if (!update.WaitForExit(15_000))
        {
            update.Kill();
            throw new IOException("WinPE boot information refresh timed out.");
        }

        if (update.ExitCode != 0)
        {
            throw new IOException($"WinPE boot information refresh failed ({update.ExitCode}).");
        }

        using RegistryKey? control = Registry.LocalMachine.OpenSubKey(ControlPath);
        object? source = control?.GetValue("PEBootRamdiskSourceDrive");
        return ParseBootLetter(control?.GetValue("PEBootType"), source);
    }

    internal static string? ParseBootLetter(object? bootType, object? source)
    {
        if (Equals(bootType, "Ramdisk:SourceUnidentified") && source is null)
        {
            return null;
        }

        if (!Equals(bootType, "Ramdisk:SourceIdentified") || source is not string root
            || root.Length is not (2 or 3) || root[1] != ':' || (root.Length == 3 && root[2] != '\\')
            || !InstallBoot.ScanLetters.Contains(char.ToUpperInvariant(root[0]), StringComparison.Ordinal))
        {
            throw new IOException("WinPE reported an unsupported or inconsistent boot source.");
        }

        return char.ToUpperInvariant(root[0]).ToString();
    }

    internal static unsafe List<BootVolume> EnumerateVolumes()
    {
        List<BootVolume> volumes = [];
        Span<char> name = stackalloc char[64];
        using FindVolumeCloseSafeHandle search = PInvoke.FindFirstVolume(name);
        if (search.IsInvalid)
        {
            throw new IOException($"Volume enumeration failed ({Marshal.GetLastPInvokeError()}).");
        }

        do
        {
            string path = ReadVolumePath(name);
            if (ReadExtent(path) is BootVolume volume
                && !volumes.Exists(existing => SameExtent(existing, volume)))
            {
                volumes.Add(volume);
            }
        }
        while (PInvoke.FindNextVolume(new HANDLE(search.DangerousGetHandle()), name));

        if (Marshal.GetLastPInvokeError() != 18) // ERROR_NO_MORE_FILES
        {
            throw new IOException($"Volume enumeration was incomplete ({Marshal.GetLastPInvokeError()}).");
        }

        return volumes;
    }

    internal static unsafe BootVolume? ResolveLetter(string letter)
    {
        Span<char> path = stackalloc char[64];
        return PInvoke.GetVolumeNameForVolumeMountPoint(letter + @":\", path) ? ReadExtent(ReadVolumePath(path)) : null;
    }

    internal static bool SameExtent(BootVolume left, BootVolume right) =>
        left.Disk == right.Disk && left.Offset == right.Offset && left.Length == right.Length;

    private static string ReadVolumePath(ReadOnlySpan<char> path)
    {
        int end = path.IndexOf('\0');
        if (end < 1 || path[end - 1] != '\\')
        {
            throw new IOException("Windows returned an invalid volume path.");
        }

        return new string(path[..end]);
    }

    private static unsafe BootVolume? ReadExtent(string path)
    {
        using SafeFileHandle volume = PInvoke.CreateFile(
            path[..^1],
            0,
            FILE_SHARE_MODE.FILE_SHARE_READ | FILE_SHARE_MODE.FILE_SHARE_WRITE | FILE_SHARE_MODE.FILE_SHARE_DELETE,
            lpSecurityAttributes: null,
            FILE_CREATION_DISPOSITION.OPEN_EXISTING,
            FILE_FLAGS_AND_ATTRIBUTES.FILE_ATTRIBUTE_NORMAL,
            hTemplateFile: null);
        Span<byte> output = stackalloc byte[sizeof(VOLUME_DISK_EXTENTS)];
        if (volume.IsInvalid
            || !PInvoke.DeviceIoControl(volume, PInvoke.IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS, [], output, out uint bytes)
            || bytes != output.Length)
        {
            // A failed or multi-extent volume cannot be used for USB binding.
            return null;
        }

        VOLUME_DISK_EXTENTS extents = MemoryMarshal.Read<VOLUME_DISK_EXTENTS>(output);
        DISK_EXTENT extent = extents.Extents[0];
        return extents.NumberOfDiskExtents == 1 && extent.DiskNumber <= int.MaxValue
            && extent.StartingOffset >= 0 && extent.ExtentLength > 0
            ? new BootVolume(path, (int)extent.DiskNumber, extent.StartingOffset, extent.ExtentLength)
            : null;
    }

    internal static unsafe Guid? PartitionType(BootVolume volume)
    {
        using SafeFileHandle disk = DiskBusList.OpenDisk(volume.Disk);
        // A WinMint GPT uses two entries. This also accommodates a full 128-entry GPT.
        Span<byte> output = stackalloc byte[DRIVE_LAYOUT_INFORMATION_EX.SizeOf(128)];
        if (disk.IsInvalid
            || !PInvoke.DeviceIoControl(disk, PInvoke.IOCTL_DISK_GET_DRIVE_LAYOUT_EX, [], output, out uint bytes)
            || bytes < sizeof(DRIVE_LAYOUT_INFORMATION_EX) || bytes > output.Length)
        {
            return null;
        }

        fixed (byte* buffer = output)
        {
            DRIVE_LAYOUT_INFORMATION_EX* layout = (DRIVE_LAYOUT_INFORMATION_EX*)buffer;
            if (layout->PartitionStyle != (uint)PARTITION_STYLE.PARTITION_STYLE_GPT
                || layout->PartitionCount > 1 + ((bytes - sizeof(DRIVE_LAYOUT_INFORMATION_EX)) / sizeof(PARTITION_INFORMATION_EX)))
            {
                return null;
            }

            PARTITION_INFORMATION_EX* partitions = (PARTITION_INFORMATION_EX*)(&layout->PartitionEntry);
            Guid? type = null;
            for (int index = 0; index < layout->PartitionCount; index++)
            {
                PARTITION_INFORMATION_EX part = partitions[index];
                if (part.PartitionStyle == PARTITION_STYLE.PARTITION_STYLE_GPT
                    && part.StartingOffset == volume.Offset && part.PartitionLength == volume.Length)
                {
                    if (type is not null)
                    {
                        return null;
                    }

                    type = part.Anonymous.Gpt.PartitionType;
                }
            }

            return type;
        }
    }

    internal static BootVolume? ResolveSource(IReadOnlyList<BootVolume> volumes, IReadOnlyList<BootVolume> payloads, string? letter)
    {
        if (letter is not null)
        {
            BootVolume? source = ResolveLetter(letter);
            return source is not null && File.Exists(Path.Combine(source.Path, BootWimPath)) ? source : null;
        }

        foreach (BootVolume candidate in volumes)
        {
            if (!payloads.Any(payload => payload.Disk == candidate.Disk && !SameExtent(payload, candidate))
                || PartitionType(candidate) != EfiType
                || !File.Exists(Path.Combine(candidate.Path, BootWimPath)))
            {
                continue;
            }

            string temporaryLetter = Mount(candidate);
            bool identified;
            try
            {
                string? sourceLetter = ReadBootLetter();
                identified = sourceLetter is not null;
                if (identified && (sourceLetter != temporaryLetter || !IsMapped(temporaryLetter, candidate)))
                {
                    throw new IOException("WinPE reported an unexpected boot volume during EFI discovery.");
                }
            }
            finally
            {
                Unmount(temporaryLetter, candidate.Path);
            }

            if (ReadBootLetter() is not null)
            {
                throw new IOException("WinPE retained a boot source after the temporary letter was removed.");
            }

            if (identified)
            {
                return candidate;
            }
        }

        return null;
    }

    internal static bool IsMapped(string letter, BootVolume volume) =>
        ResolveLetter(letter) is BootVolume resolved
        && SameExtent(volume, resolved)
        && string.Equals(volume.Path, resolved.Path, StringComparison.OrdinalIgnoreCase);

    internal static unsafe string Mount(BootVolume volume)
    {
        uint drives = PInvoke.GetLogicalDrives();
        char letter = InstallBoot.ScanLetters.FirstOrDefault(candidate => (drives & (1u << (candidate - 'A'))) == 0);
        if (drives == 0 || letter == default)
        {
            throw new IOException("No free drive letter for WinMint USB media.");
        }

        string name = letter.ToString();
        if (!PInvoke.SetVolumeMountPoint(name + @":\", volume.Path))
        {
            throw new IOException($"Could not mount WinMint USB volume {volume.Path} ({Marshal.GetLastPInvokeError()}).");
        }

        if (!IsMapped(name, volume))
        {
            Unmount(name, volume.Path);
            throw new IOException("The new USB drive letter does not map to the intended volume.");
        }

        return name;
    }

    internal static unsafe void Unmount(string letter, string path)
    {
        Span<char> current = stackalloc char[64];
        string root = letter + @":\";
        if (!PInvoke.GetVolumeNameForVolumeMountPoint(root, current)
            || !string.Equals(ReadVolumePath(current), path, StringComparison.OrdinalIgnoreCase)
            || !PInvoke.DeleteVolumeMountPoint(root))
        {
            throw new IOException($"Could not remove the owned WinMint drive letter {root}.");
        }

        uint drives = PInvoke.GetLogicalDrives();
        if (drives == 0 || (drives & (1u << (letter[0] - 'A'))) != 0)
        {
            throw new IOException($"WinMint drive letter {root} remained occupied after cleanup.");
        }
    }
}
