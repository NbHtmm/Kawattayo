using System.Buffers.Binary;
using Xunit;

namespace ShareFileWatch.Tests;

public sealed class WindowsMapSnapshotTests
{
    [Fact]
    public void Udp6Table_DecodesScopeAndPortInNetworkByteOrder()
    {
        byte[] bytes = new byte[32];
        bytes[0] = 1;
        bytes[4] = 0xfe;
        bytes[5] = 0x80;
        bytes[19] = 1;
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(20), 5);
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(24), 6000);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(28), 42);
        var found = new List<MapSocket>();
        Assert.True(WindowsMapSnapshot.Parse(found, bytes, true, true));
        var row = Assert.Single(found);
        Assert.Equal(42, row.Pid);
        Assert.Equal("[fe80::1%5]:6000", row.Local.ToString());
        Assert.Null(row.Remote);
        Assert.False(WindowsMapSnapshot.Parse(found, bytes.AsSpan(0, 31), true, true));
    }
}
