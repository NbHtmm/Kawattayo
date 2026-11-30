using System.Buffers.Binary;
using Xunit;

namespace ShareFileWatch.Tests;

public sealed class WindowsTrafficEventsTests
{
    [Fact]
    public void ReceivePayload_UsesOwningPidAndOrderedAddresses()
    {
        byte[] bytes = new byte[20];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, 42);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), 128);
        new byte[] { 127, 0, 0, 1, 192, 0, 2, 1 }.CopyTo(bytes, 8);
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(16), 6000);
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(18), 55000);
        var e = Assert.IsType<MapTraffic>(WindowsTrafficEvents.Decode(bytes, "UDP", 11, DateTimeOffset.UtcNow));
        Assert.Equal(42, e.Pid);
        Assert.Equal("127.0.0.1:6000", e.Destination.ToString());
        Assert.Equal("192.0.2.1:55000", e.Source.ToString());
        Assert.False(e.Send);
        Assert.Equal(128u, e.Bytes);
        Assert.Null(WindowsTrafficEvents.Decode(bytes, "UDP", 27, DateTimeOffset.UtcNow));
    }
}
