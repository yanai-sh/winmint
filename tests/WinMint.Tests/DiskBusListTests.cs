using System.Buffers.Binary;

using WinMint.WinPeApply;

namespace WinMint.Tests;

public sealed class DiskBusListTests
{
    [Fact]
    public void Name_maps_the_buses_the_installer_skips()
    {
        Assert.Equal("USB", DiskBusList.Name(7));
        Assert.Equal("SD", DiskBusList.Name(12));
        Assert.Equal("MMC", DiskBusList.Name(13));
        Assert.Equal("Virtual", DiskBusList.Name(14));
        Assert.Equal("FileBackedVirtual", DiskBusList.Name(15));
        Assert.Equal("NVMe", DiskBusList.Name(17));
    }

    [Fact]
    public void IsComplete_rejects_an_empty_scan_and_a_hole()
    {
        Assert.False(DiskBusList.IsComplete([]));
        Assert.True(DiskBusList.IsComplete([(0, "NVMe")]));
        Assert.True(DiskBusList.IsComplete([(0, "USB"), (1, "NVMe")]));
        Assert.False(DiskBusList.IsComplete([(0, "NVMe"), (2, "USB")]));
        Assert.False(DiskBusList.IsComplete([(1, "NVMe")]));
    }

    [Theory]
    [InlineData(40, 40, 40, true)]
    [InlineData(40, 40, 32, false)]
    [InlineData(40, 40, 65, false)]
    [InlineData(8, 40, 40, false)]
    [InlineData(40, 39, 40, false)]
    [InlineData(40, 64, 40, false)]
    public void Bus_type_requires_a_complete_device_descriptor(uint version, uint size, uint returned, bool expected)
    {
        Span<byte> output = stackalloc byte[64];
        output.Clear();
        BinaryPrimitives.WriteUInt32LittleEndian(output, version);
        BinaryPrimitives.WriteUInt32LittleEndian(output[4..], size);
        BinaryPrimitives.WriteUInt32LittleEndian(output[28..], 7);

        Assert.Equal(expected, DiskBusList.TryReadBus(output, returned, out var bus));
        if (expected)
        {
            Assert.Equal("USB", DiskBusList.Name(bus));
        }
    }

    [Fact]
    public void Render_prints_disk_number_and_bus_name()
    {
        string text = DiskBusList.Render([(0, "USB"), (1, "NVMe")]);
        Assert.Equal("0 USB\r\n1 NVMe\r\n", text);
    }
}
