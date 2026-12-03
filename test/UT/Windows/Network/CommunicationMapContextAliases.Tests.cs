using System.Net;
using Xunit;

namespace ShareFileWatch;

public sealed class CommunicationMapContextAliasesTests
{
    [Fact]
    public void UsesTheLiveAliasKeyForAnExternalReplayBoxBeforeItsPinsAppear()
    {
        const string ip = "2001:db8::42";
        var current = new MapNode("remote:" + ip, ip, null, []);
        var recorded = new MapNode("replay:address:" + ip, ip, null, []) { ReplayAddress = IPAddress.Parse(ip) };
        Assert.Equal(CommunicationMapWindow.HostNameKey(current), CommunicationMapWindow.HostNameKey(recorded));
        Assert.Equal("remote:" + ip, CommunicationMapWindow.HostNameKey(recorded));
    }

    [Fact]
    public void KeepsDeviceScopedLoopbackSeparateFromTheSharedExternalAliasDictionary()
    {
        var recorded = new MapNode("replay:address:device-A/127.0.0.1", "device-A / 127.0.0.1", null, [])
            { ReplayAddress = IPAddress.Loopback };
        Assert.Null(CommunicationMapWindow.HostNameKey(recorded));
    }
}
