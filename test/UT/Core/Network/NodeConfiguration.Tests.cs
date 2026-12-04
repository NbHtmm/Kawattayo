using System.IO;
using TrafficLab;
using Xunit;

namespace ShareFileWatch.Tests;

public sealed class NodeConfigurationTests
{
    [Fact]
    public void SaveLoad_UsesOnlyTheProfileAndKeepsEditedMessageAndSequence()
    {
        var topology = Topology.ScenarioSample();
        var endpoint = topology.Nodes.Single(n => n.Kind == "Scenario");
        var config = NodeConfiguration.Export(topology, endpoint, (node, _) => node.Port);
        config.Scenario.Formats[1].Names = new ProtocolNames("応答メッセージ", "Response", "Response", "試験用");
        config.Scenario.States[0].Rules[0].Reply["body"] = "EDITED";
        config.TcpListenPort = 15001;
        config.UdpListenPort = 15002;
        var directory = Directory.CreateTempSubdirectory("Kawattayo-node-ut-");
        var path = Path.Combine(directory.FullName, "node.json");
        try
        {
            config.Save(path);
            var loaded = NodeConfiguration.Load(path);
            Assert.Equal("応答メッセージ", loaded.Scenario.Formats[1].Names.Japanese);
            Assert.Equal("EDITED", loaded.Scenario.States[0].Rules[0].Reply["body"]);
            Assert.Equal("127.0.0.1", loaded.ListenAddress);
            Assert.Equal(15001, loaded.PortFor("TCP"));
            Assert.Equal(15002, loaded.PortFor("UDP"));
            Assert.Single(Directory.GetFiles(directory.FullName));
        }
        finally { File.Delete(path); Directory.Delete(directory.FullName); }
    }

    [Fact]
    public void Export_UsesResolvedPortsAndRejectsAnUnresolvedDestination()
    {
        var topology = Topology.Sample();
        var sender = topology.Nodes[0];
        Assert.Throws<InvalidDataException>(() => NodeConfiguration.Export(topology, sender, (_, _) => 0));
        var config = NodeConfiguration.Export(topology, sender, (node, protocol) =>
            12000 + node.Id + (protocol == "TCP" ? 0 : 100));
        Assert.Contains(config.Destinations, d => d.Protocol == "TCP" && d.Port == 12002);
        Assert.Contains(config.Destinations, d => d.Protocol == "UDP" && d.Port == 12103);
        Assert.All(config.Destinations, d => Assert.Equal("127.0.0.1", d.Address));
    }

    [Theory]
    [InlineData("0.0.0.0")]
    [InlineData("224.0.0.1")]
    [InlineData("::1")]
    [InlineData("localhost")]
    public void Address_RejectsWildcardMulticastAndUnsupportedForms(string address) =>
        Assert.Throws<InvalidDataException>(() => NodeConfiguration.Address(address));
}
