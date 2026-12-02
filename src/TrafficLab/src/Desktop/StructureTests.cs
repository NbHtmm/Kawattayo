using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace TrafficLab;

internal static class StructureTests
{
    private static MessageField Ref(string name, string type) => new() { Name = name, Kind = "Struct", Structure = type };
    private static MessageField UInt(string name, int bits = 8) => new() { Name = name, Bits = bits };
    private static MessageFormat Definition(string name, bool shared, params MessageField[] fields) =>
        new() { Name = name, IsStructure = shared, Fields = fields.ToList() };

    internal static ProtocolScenario Example() => new() {
        Formats = [
            Definition("report", false, Ref("origin", "point"), Ref("destination", "point")),
            Definition("point", true, Ref("position", "coordinate"), Ref("time", "clock")),
            Definition("coordinate", true, UInt("latitude", 16), UInt("longitude", 16)),
            Definition("clock", true, UInt("hour"), UInt("minute"), UInt("second"))
        ],
        States = [new() { Name = "start", RequestFormat = "report", Rules = [
            new() { Name = "return report", Match = new() { ["origin.time.hour"] = "9", ["destination.time.hour"] = "10" },
                ReplyFormat = "report", Reply = ExampleValues() }
        ] }]
    };

    internal static Dictionary<string, string> ExampleValues() => new() {
        ["origin.position.latitude"] = "3450", ["origin.position.longitude"] = "13520",
        ["origin.time.hour"] = "9", ["origin.time.minute"] = "12", ["origin.time.second"] = "15",
        ["destination.position.latitude"] = "3500", ["destination.position.longitude"] = "13590",
        ["destination.time.hour"] = "10", ["destination.time.minute"] = "20", ["destination.time.second"] = "30"
    };

    internal static ProtocolScenario BitExample() => new() {
        Formats = [
            Definition("byte-frame", false, UInt("prefix", 2), Ref("first", "packed"), Ref("second", "packed")),
            Definition("packed", true, Ref("flags", "sub-byte")),
            Definition("sub-byte", true, UInt("enabled", 1), UInt("mode", 2))
        ],
        States = [new() { Name = "start", RequestFormat = "byte-frame", Rules = [
            new() { Name = "return packed data", ReplyFormat = "byte-frame", Reply = BitValues() }
        ] }]
    };

    private static Dictionary<string, string> BitValues() => new() {
        ["prefix"] = "2", ["first.flags.enabled"] = "1", ["first.flags.mode"] = "1",
        ["second.flags.enabled"] = "0", ["second.flags.mode"] = "3"
    };

    internal static async Task Run(string workerPath)
    {
        var scenario = ProtocolScenario.FromJson(Example().ToJson());
        byte[] wire = Convert.FromHexString("0D7A34D0090C0F0DAC35160A141E");
        var codec = scenario.Compile(false).Codec("report");
        Assert(codec.Encode(ExampleValues()).SequenceEqual(wire), "the same nested type expands twice with distinct values");
        var outcome = codec.Read(new MemoryStream(wire), datagram: true).Values;
        Assert(outcome["origin.time.hour"] == "9" && outcome["destination.time.hour"] == "10", "nested paths survive round trip");

        var packet = Definition("packet", false, UInt("prefix", 3), Ref("first", "payload"), UInt("gap", 3), Ref("second", "payload"));
        var payload = Definition("payload", true, UInt("pad", 5), UInt("size"),
            new() { Name = "text", Kind = "Text", LengthFrom = "size" });
        var schema = new FormatSchema([packet, payload]);
        var expanded = schema.Expand(packet);
        Assert(expanded.RootRows.SequenceEqual(new[] { 0, 1, 1, 1, 2, 3, 3, 3 }), "physical offsets keep source rows");
        var contextual = new MessageCodec(expanded.Format);
        byte[] bytes = contextual.Encode(new() { ["prefix"] = "1", ["first.pad"] = "1", ["first.text"] = "é",
            ["gap"] = "2", ["second.pad"] = "2", ["second.text"] = "ABC" });
        Assert(bytes.SequenceEqual(Convert.FromHexString("2102C3A94203414243")), "packed and nested lengths are independent");
        var read = contextual.Read(new MemoryStream(bytes), true).Values;
        Assert(read["first.size"] == "2" && read["second.size"] == "3", "the length reference stays local to each instance");
        var badPlacement = Definition("bad", false, Ref("first", "payload"));
        Reject(() => _ = new MessageCodec(schema.Expand(badPlacement).Format), "byte field follows unaligned bits");
        var missing = Definition("missing", true, Ref("x", "undefined"));
        Reject(() => new FormatSchema([missing]).Expand(missing), "missing type");
        var a = Definition("a", true, Ref("x", "b"));
        var b = Definition("b", true, Ref("x", "a"));
        Reject(() => new FormatSchema([a, b]).Expand(a), "cycle");
        var duplicate = Definition("duplicate", false, Ref("part", "payload"), Ref("part", "payload"));
        Reject(() => new FormatSchema([duplicate, payload]).Expand(duplicate), "duplicate name");
        var notShared = Definition("ordinary", false, UInt("value"));
        var wrong = Definition("wrong", false, Ref("x", "ordinary"));
        Reject(() => new FormatSchema([wrong, notShared]).Expand(wrong), "normal message is not a shared type");

        var bitScenario = BitExample();
        var bitCodec = bitScenario.Compile(false).Codec("byte-frame");
        byte[] packedFrame = [0xAB];
        Assert(bitCodec.Encode(BitValues()).SequenceEqual(packedFrame), "two 3-bit nested structs stay adjacent without padding");
        Assert(bitCodec.Read(new MemoryStream(packedFrame), true).Values["second.flags.mode"] == "3", "bit-precise decode");
        var standalone = new FormatSchema(bitScenario.Formats).Expand(bitScenario.Formats[1]).Format;
        Reject(() => _ = new MessageCodec(standalone), "partial structure is not a standalone wire message");
        var sample = FormatSample.Build(standalone, ["1", "1"], sharedPreview: true);
        Assert(sample.Bytes.SequenceEqual(new byte[] { 0xA0 }) && sample.Fields.Sum(f => f.Width) == 3,
            "preview only pads a 3-bit type for display");

        var topology = new Topology();
        var route = topology.NewNode("Scenario");
        route.Scenario = scenario;
        var bitRoute = topology.NewNode("Scenario");
        bitRoute.Scenario = bitScenario;
        await using var simulation = await TrafficSimulation.StartAsync(topology, workerPath);
        var endpoint = simulation.GetNodes().Single(n => n.Id == route.Id);
        using var time = new CancellationTokenSource(3000);
        using var udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        udp.Connect(IPAddress.Loopback, endpoint.UdpPort);
        await udp.SendAsync(wire);
        Assert((await udp.ReceiveAsync(time.Token)).Buffer.SequenceEqual(wire), "worker UDP nested round trip");
        using var tcp = new TcpClient(AddressFamily.InterNetwork);
        await tcp.ConnectAsync(IPAddress.Loopback, endpoint.TcpPort, time.Token);
        using var stream = tcp.GetStream();
        await stream.WriteAsync(wire, time.Token);
        var response = new byte[wire.Length];
        await stream.ReadExactlyAsync(response, time.Token);
        Assert(response.SequenceEqual(wire), "worker TCP nested round trip");
        using var bitUdp = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        bitUdp.Connect(IPAddress.Loopback, simulation.GetNodes().Single(n => n.Id == bitRoute.Id).UdpPort);
        await bitUdp.SendAsync(packedFrame);
        Assert((await bitUdp.ReceiveAsync(time.Token)).Buffer.SequenceEqual(packedFrame), "worker UDP bit-structure round trip");
    }

    private static void Assert(bool condition, string note)
    {
        if (!condition) throw new InvalidOperationException("Structure test: " + note);
    }

    private static void Reject(Action action, string note)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException("Structure test failed to reject: " + note);
    }
}
