using Xunit;

namespace ShareFileWatch;

public sealed class PacketCaptureOptionsTests
{
    [Fact]
    public void Parse_NormalizesAndRetainsUserSettings()
    {
        var options = PacketCaptureOptions.Parse("30", "1024", "2001:0db8::/64", "443", "TCP");
        Assert.Equal(new PacketCaptureOptions(30, 1024, "2001:db8::/64", 443, "TCP"), options);
        Assert.True(options.HasFilters);
        Assert.False(new PacketCaptureOptions().HasFilters);
    }

    [Theory]
    [InlineData("0", "512", "", "", "")]
    [InlineData("241", "512", "", "", "")]
    [InlineData("15", "63", "", "", "")]
    [InlineData("15", "8193", "", "", "")]
    [InlineData("15", "512", "example.test", "", "")]
    [InlineData("15", "512", "192.0.2.0/33", "", "")]
    [InlineData("15", "512", "::1 -p 80", "", "")]
    [InlineData("15", "512", "", "65536", "TCP")]
    [InlineData("15", "512", "", "53", "ICMP")]
    public void Parse_RejectsInvalidValuesRatherThanFallingBackToAllTraffic(string time, string size, string ip, string port, string protocol)
    {
        Assert.Throws<ArgumentException>(() => PacketCaptureOptions.Parse(time, size, ip, port, protocol));
    }

    [Fact]
    public void StopReason_UsesConfiguredBoundariesIndependentlyOfReserve()
    {
        var options = new PacketCaptureOptions(32, 1024);
        long free = PacketCaptureOptions.FreeSpaceReserve;
        Assert.Null(options.StopReason(TimeSpan.FromMinutes(31), options.SizeBytes - 1, free));
        Assert.Contains("32分", options.StopReason(TimeSpan.FromMinutes(32), 0, free));
        Assert.Contains("1024 MiB", options.StopReason(TimeSpan.Zero, options.SizeBytes, free));
        Assert.Contains("空き容量", options.StopReason(TimeSpan.Zero, 0, free - 1));
    }
}
