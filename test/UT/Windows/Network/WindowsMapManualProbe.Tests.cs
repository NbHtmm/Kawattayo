using System.Net;
using Xunit;

namespace ShareFileWatch;

public sealed class WindowsMapManualProbeTests
{
    [Theory]
    [InlineData("127.0.0.1", "-4", false)]
    [InlineData("::1", "-6", false)]
    [InlineData("127.0.0.1", "-4", true)]
    [InlineData("::1", "-6", true)]
    public void BuildsBoundedDirectCommandForOnlyTheSelectedAddress(string ip, string family, bool trace)
    {
        var command = WindowsMapManualProbe.Command(IPAddress.Parse(ip), trace);
        Assert.Equal(trace ? "tracert.exe" : "ping.exe", Path.GetFileName(command.Executable));
        Assert.Contains(family, command.Arguments);
        Assert.Equal(ip, command.Arguments[^1]);
        Assert.Equal(trace ? ["-d", "-h", "16", "-w", "350", family, ip] :
            new[] { family, "-n", "3", "-w", "1000", ip }, command.Arguments);
    }

    [Theory]
    [InlineData("0.0.0.0")]
    [InlineData("::")]
    [InlineData("255.255.255.255")]
    [InlineData("224.0.0.1")]
    [InlineData("ff02::1")]
    [InlineData("fe80::1")]
    public void RejectsUnspecifiedBroadcastMulticastAndAmbiguousLinkLocal(string ip)
    {
        var target = IPAddress.Parse(ip);
        Assert.False(WindowsMapManualProbe.CanProbe(target));
        Assert.Throws<ArgumentException>(() => WindowsMapManualProbe.Command(target, false));
        Assert.Throws<ArgumentException>(() => WindowsMapManualProbe.Command(target, true));
    }
}
