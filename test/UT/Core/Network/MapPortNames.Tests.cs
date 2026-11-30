using Xunit;

namespace ShareFileWatch.Tests;

public sealed class MapPortNamesTests
{
    [Theory]
    [InlineData("TCP", 443, "HTTPS")]
    [InlineData("UDP", 53, "DNS")]
    [InlineData("UDP", 161, "SNMP")]
    [InlineData("TCP", 853, "DNS over TLS")]
    [InlineData("UDP", 853, "DNS over QUIC")]
    [InlineData("UDP", 22, null)]
    [InlineData("TCP", 53111, null)]
    public void Resolve_UsesBothTransportAndPort(string transport, int port, string? name) =>
        Assert.Equal(name, MapPortNames.Resolve(transport, port));
}
