using System.Runtime.InteropServices;
using System.Text;

using Microsoft.Win32.SafeHandles;

using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Storage.FileSystem;
using Windows.Win32.System.Ioctl;

namespace WinMint.WinPeApply;

/// <summary>
/// Disk number and <c>STORAGE_BUS_TYPE</c>, the same property <c>Get-Disk</c> <c>BusType</c> reads.
/// </summary>
internal static class DiskBusList
{
    internal static string Render(IEnumerable<(int Disk, string Bus)> rows)
    {
        StringBuilder text = new();
        foreach ((int disk, string bus) in rows)
        {
            text.Append(disk);
            text.Append(' ');
            text.Append(bus);
            text.Append("\r\n");
        }

        return text.ToString();
    }

    internal static string Name(uint bus) => Name((STORAGE_BUS_TYPE)bus);

    internal static string Name(STORAGE_BUS_TYPE bus) => bus switch
    {
        STORAGE_BUS_TYPE.BusTypeUsb => "USB",
        STORAGE_BUS_TYPE.BusTypeSd => "SD",
        STORAGE_BUS_TYPE.BusTypeMmc => "MMC",
        STORAGE_BUS_TYPE.BusTypeVirtual => "Virtual",
        STORAGE_BUS_TYPE.BusTypeFileBackedVirtual => "FileBackedVirtual",
        STORAGE_BUS_TYPE.BusTypeNvme => "NVMe",
        STORAGE_BUS_TYPE.BusTypeSata => "SATA",
        STORAGE_BUS_TYPE.BusTypeScsi => "SCSI",
        STORAGE_BUS_TYPE.BusTypeRAID => "RAID",
        STORAGE_BUS_TYPE.BusTypeAta => "ATA",
        _ => "Other",
    };

    /// <summary>
    /// Every disk from 0 through the last one that opened. A hole or an empty scan is incomplete:
    /// LaunchApply refuses to format when this is false.
    /// </summary>
    internal static (bool Complete, List<(int Disk, string Bus)> Rows) Query()
    {
        List<(int Disk, string Bus)> rows = [];
        bool queryFailed = false;
        for (int disk = 0; disk < 32; disk++)
        {
            using SafeFileHandle handle = OpenDisk(disk);
            if (handle.IsInvalid)
            {
                queryFailed |= Marshal.GetLastPInvokeError() is not (2 or 3); // File/path not found.
                continue;
            }

            if (TryQuery(handle, out STORAGE_BUS_TYPE bus))
            {
                rows.Add((disk, Name(bus)));
            }
            else
            {
                queryFailed = true;
            }
        }

        return (!queryFailed && IsComplete(rows), rows);
    }

    internal static bool IsComplete(IReadOnlyList<(int Disk, string Bus)> rows)
    {
        if (rows.Count == 0)
        {
            return false;
        }

        for (int i = 0; i < rows.Count; i++)
        {
            if (rows[i].Disk != i)
            {
                return false;
            }
        }

        return true;
    }

    internal static unsafe SafeFileHandle OpenDisk(int disk) =>
        PInvoke.CreateFile(
            $@"\\.\PhysicalDrive{disk}",
            (uint)GENERIC_ACCESS_RIGHTS.GENERIC_READ,
            FILE_SHARE_MODE.FILE_SHARE_READ | FILE_SHARE_MODE.FILE_SHARE_WRITE,
            lpSecurityAttributes: null,
            FILE_CREATION_DISPOSITION.OPEN_EXISTING,
            FILE_FLAGS_AND_ATTRIBUTES.FILE_ATTRIBUTE_NORMAL,
            hTemplateFile: null);

    private static unsafe bool TryQuery(SafeFileHandle handle, out STORAGE_BUS_TYPE bus)
    {
        STORAGE_PROPERTY_QUERY query = new()
        {
            PropertyId = STORAGE_PROPERTY_ID.StorageDeviceProperty,
            QueryType = STORAGE_QUERY_TYPE.PropertyStandardQuery,
        };
        ReadOnlySpan<byte> input = MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref query, 1));
        Span<byte> output = stackalloc byte[512];
        bool ok = PInvoke.DeviceIoControl(handle, PInvoke.IOCTL_STORAGE_QUERY_PROPERTY, input, output, out uint returned);
        uint size = ok && returned >= sizeof(STORAGE_DESCRIPTOR_HEADER)
            ? MemoryMarshal.Read<STORAGE_DESCRIPTOR_HEADER>(output).Size
            : 0;

        if (!ok && Marshal.GetLastPInvokeError() is 122 or 234)
        {
            Span<byte> header = stackalloc byte[sizeof(STORAGE_DESCRIPTOR_HEADER)];
            if (PInvoke.DeviceIoControl(handle, PInvoke.IOCTL_STORAGE_QUERY_PROPERTY, input, header, out uint headerBytes)
                && headerBytes == header.Length)
            {
                size = MemoryMarshal.Read<STORAGE_DESCRIPTOR_HEADER>(header).Size;
            }
        }

        if (size > output.Length && size <= 64 * 1024)
        {
            byte[] expanded = new byte[size];
            ok = PInvoke.DeviceIoControl(handle, PInvoke.IOCTL_STORAGE_QUERY_PROPERTY, input, expanded, out returned);
            return TryReadBus(ok ? expanded : [], returned, out bus);
        }

        return TryReadBus(ok ? output : [], returned, out bus);
    }

    internal static unsafe bool TryReadBus(ReadOnlySpan<byte> output, uint returned, out STORAGE_BUS_TYPE bus)
    {
        bus = default;
        if (returned < sizeof(STORAGE_DEVICE_DESCRIPTOR) || returned > output.Length)
        {
            return false;
        }

        STORAGE_DEVICE_DESCRIPTOR descriptor = MemoryMarshal.Read<STORAGE_DEVICE_DESCRIPTOR>(output);
        if (descriptor.Version < sizeof(STORAGE_DEVICE_DESCRIPTOR) || descriptor.Version > descriptor.Size
            || descriptor.Size > returned)
        {
            return false;
        }

        bus = descriptor.BusType;
        return true;
    }
}
