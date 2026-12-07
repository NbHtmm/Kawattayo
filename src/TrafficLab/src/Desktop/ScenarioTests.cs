using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace TrafficLab;

internal static class ScenarioTests
{
    private static void Check(bool ok, string note)
    {
        if (!ok) throw new InvalidOperationException("Scenario test: " + note);
    }

    private static void Reject(Action attempt, string note)
    {
        try { attempt(); }
        catch (Exception e) when (e is InvalidDataException or EndOfStreamException) { return; }
        throw new InvalidOperationException("Expected rejection: " + note);
    }

    public static void Run(string workerPath)
    {
        CodecCases();
        VerifyWire(workerPath).GetAwaiter().GetResult();
        WideWire(workerPath).GetAwaiter().GetResult();
        LargeRepeatWire(workerPath).GetAwaiter().GetResult();
    }

    private static void CodecCases()
    {
        var plan = ProtocolScenario.Example(false).Compile(false);
        var codec = plan.Codec("request");
        byte[] a = [0x21, 2, 0xC3, 0xA9], b = [0x63, 0];
        var vals = codec.Read(new MemoryStream(a), true).Values;
        Check(vals["type"] == "1" && vals["flags"] == "1" && vals["body"] == "é", "bit fields and UTF-8 width");
        vals["body"] = "あ";
        Check(codec.Encode(vals).SequenceEqual(new byte[] {0x21, 3, 0xE3, 0x81, 0x82}), "auto byte length");
        using (var stream = new MemoryStream([..a, ..b]))
        {
            Check(codec.Read(stream).Bytes.SequenceEqual(a) && codec.Read(stream).Bytes.SequenceEqual(b) &&
                codec.Read(stream) == null, "two frames in one stream");
        }
        Reject(() => codec.Read(new MemoryStream([..a, 0]), true), "excess datagram bytes");
        Reject(() => codec.Read(new MemoryStream(a[..^1]), true), "truncated body");
        Reject(() => codec.Read(new MemoryStream([0x20, 1, 0xFF]), true), "invalid UTF-8");
        var le = new MessageCodec(new MessageFormat { Name = "LE", Fields = new() {
            new() { Name = "i", Bits = 16, LittleEndian = true },
            new() { Name = "b", Kind = "Hex", Bytes = 2 }
        }});
        Check(le.Encode(new() { ["i"] = "0x1234", ["b"] = "AbCd" }).SequenceEqual(new byte[] {0x34, 0x12, 0xAB, 0xCD}),
            "little-endian integer and hex");
        Reject(() => le.Encode(new() { ["i"] = "65536", ["b"] = "1111" }), "number too large");
        Reject(() => new MessageCodec(new MessageFormat { Name = "bad", Fields = new() { new() { Name = "x", Bits = 3 } } }),
            "incomplete octet");
        WideCodecCases();
        var invalid = ProtocolScenario.Example(false);
        invalid.States[0].Rules[0].Next = "missing";
        Reject(() => invalid.Compile(false), "invalid state");
    }

    internal static MessageFormat WideFormat() => new() { Name = "wide", Fields = [
        new() { Name = "status", Bits = 50 }, new() { Name = "identifier", Bits = 100 },
        new() { Name = "flags", Bits = 10 }
    ] };

    internal const string WideId = "0xFEDCBA9876543210012345678";
    private const string WideDecimal = "1262016597560548381939687773816";
    private const string Max100 = "1267650600228229401496703205375";
    private const string WideHex = "FFB72EA61D953FB72EA61D950C840048D159E155";

    private static void WideCodecCases()
    {
        var codec = new MessageCodec(WideFormat());
        var expected = Convert.FromHexString(WideHex);
        var values = new Dictionary<string, string> {
            ["status"] = "0x3FEDCBA987654", ["identifier"] = WideId, ["flags"] = "341"
        };
        Check(codec.Encode(values).SequenceEqual(expected), "50 + 100 + 10 bits at non-byte boundaries");
        Check(codec.Read(new MemoryStream(expected), true).Values["identifier"] == WideDecimal, "unsigned high bit and decimal precision");
        values["identifier"] = Max100;
        Check(codec.Read(new MemoryStream(codec.Encode(values)), true).Values["identifier"] == Max100, "exact 100-bit maximum");
        values["identifier"] = "1267650600228229401496703205376";
        Reject(() => codec.Encode(values), "100-bit decimal overflow");
        values["identifier"] = "0x10000000000000000000000000";
        Reject(() => codec.Encode(values), "100-bit hexadecimal overflow");

        var wideLe = new MessageCodec(new MessageFormat { Name = "LE128", Fields = [
            new() { Name = "value", Bits = 128, LittleEndian = true }
        ] });
        var littleEndian = Convert.FromHexString("1032547698BADCFEEFCDAB8967452381");
        Check(wideLe.Encode(new() { ["value"] = "0x8123456789ABCDEFFEDCBA9876543210" }).SequenceEqual(littleEndian) &&
            wideLe.Encode(wideLe.Read(new MemoryStream(littleEndian), true).Values).SequenceEqual(littleEndian),
            "128-bit little-endian round trip");

        var length = new MessageCodec(new MessageFormat { Name = "wide length", Fields = [
            new() { Name = "len", Bits = 104 }, new() { Name = "body", Kind = "Text", LengthFrom = "len" }
        ] });
        var packed = new byte[15];
        packed[12] = 2;
        packed[13] = (byte)'O';
        packed[14] = (byte)'K';
        Check(length.Encode(new() { ["body"] = "OK" }).SequenceEqual(packed), "wide automatic length");
        packed[0] = 1;
        Reject(() => length.Read(new MemoryStream(packed), true), "reject oversized wide length without truncating");

        var maxField = new MessageFormat { Name = "max", Fields = [
            new() { Name = "value", Bits = MessageCodec.MaxIntegerBits }
        ] };
        var maxCodec = new MessageCodec(maxField);
        var full = Enumerable.Repeat((byte)255, MessageCodec.MaxIntegerBits / 8).ToArray();
        Check(maxCodec.Encode(maxCodec.Read(new MemoryStream(full), true).Values).SequenceEqual(full),
            "full message width and maximal value");
        maxField.Fields[0].Bits++;
        Reject(() => new MessageCodec(maxField), "field exceeds message limit");
    }

    private static async Task LargeRepeatWire(string workerPath)
    {
        var topology = new Topology();
        var node = topology.NewNode("Scenario");
        node.Scenario = new ProtocolScenario
        {
            Formats = [new() { Name = "large", Fields = [new() { Name = "items", Kind = "Repeat", Bits = 8, Count = 1201 }] }],
            States = [new() { Name = "start", RequestFormat = "large", Rules = [
                new() { Name = "last value", Match = new() { ["items[1200]"] = "253" },
                    ReplyFormat = "large", Reply = Enumerable.Range(0, 1201).ToDictionary(i => $"items[{i}]", i => i == 1200 ? "254" : "0") }
            ] }]
        };
        node.Scenario = ProtocolScenario.FromJson(node.Scenario.ToJson());
        await using var simulation = await TrafficSimulation.StartAsync(topology, workerPath);
        var endpoint = simulation.GetNodes().Single();
        byte[] request = new byte[1201], expected = new byte[1201];
        request[^1] = 253;
        expected[^1] = 254;
        using var time = new CancellationTokenSource(5000);
        using var udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        udp.Connect(IPAddress.Loopback, endpoint.UdpPort);
        await udp.SendAsync(request);
        Check((await udp.ReceiveAsync(time.Token)).Buffer.SequenceEqual(expected), "1201 repeat UDP worker round trip");
        using var tcp = new TcpClient(AddressFamily.InterNetwork);
        await tcp.ConnectAsync(IPAddress.Loopback, endpoint.TcpPort, time.Token);
        using var stream = tcp.GetStream();
        await stream.WriteAsync(request, time.Token);
        var reply = new byte[expected.Length];
        await stream.ReadExactlyAsync(reply, time.Token);
        Check(reply.SequenceEqual(expected), "1201 repeat TCP worker round trip");
    }

    private static async Task WideWire(string workerPath)
    {
        var topology = new Topology();
        var node = topology.NewNode("Scenario");
        node.Scenario = new ProtocolScenario {
            Formats = [WideFormat()],
            States = [new() { Name = "start", RequestFormat = "wide", Rules = [
                new() { Name = "echo", Match = new() { ["identifier"] = WideId }, ReplyFormat = "wide",
                    Reply = new() { ["status"] = "0x3FEDCBA987654", ["identifier"] = WideId, ["flags"] = "341" } }
            ] }]
        };
        // Exercise the saved configuration, worker decoder, wide-value matching and encoder
        // together using an independent byte fixture.
        node.Scenario = ProtocolScenario.FromJson(node.Scenario.ToJson());
        await using var simulation = await TrafficSimulation.StartAsync(topology, workerPath);
        var endpoint = simulation.GetNodes().Single();
        var frame = Convert.FromHexString(WideHex);
        using var time = new CancellationTokenSource(3000);
        using var udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        udp.Connect(IPAddress.Loopback, endpoint.UdpPort);
        await udp.SendAsync(frame);
        Check((await udp.ReceiveAsync(time.Token)).Buffer.SequenceEqual(frame), "wide UDP worker round trip");
        using var tcp = new TcpClient(AddressFamily.InterNetwork);
        await tcp.ConnectAsync(IPAddress.Loopback, endpoint.TcpPort, time.Token);
        using var stream = tcp.GetStream();
        await stream.WriteAsync(frame, time.Token);
        var reply = new byte[frame.Length];
        await stream.ReadExactlyAsync(reply, time.Token);
        Check(reply.SequenceEqual(frame), "wide TCP worker round trip");
    }

    private static async Task VerifyWire(string workerPath)
    {
        var topology = Topology.ScenarioSample();
        string config = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".json");
        try
        {
            topology.Save(config);
            topology = Topology.Load(config);
            Check(topology.Nodes.Single(n => n.Kind == "Relay").Scenario.States.Count == 2, "saved scenario");
        }
        finally { File.Delete(config); }

        await using var sim = await TrafficSimulation.StartAsync(topology, workerPath);
        var endpoint = sim.GetNodes().Single(n => n.Kind == "Scenario");
        var relay = sim.GetNodes().Single(n => n.Kind == "Relay");
        byte[] begin = [0x20, 2, 0x48, 0x49], task = [0x60, 0];
        byte[] ready = [0x40, 5, 0x52, 0x45, 0x41, 0x44, 0x59];
        byte[] ok = [0x80, 2, 0x4F, 0x4B], ng = [0x80, 2, 0x4E, 0x47];
        using (var peer = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)))
        {
            peer.Connect(IPAddress.Loopback, relay.UdpPort);
            using var time = new CancellationTokenSource(3000);
            await peer.SendAsync(begin);
            Check((await peer.ReceiveAsync(time.Token)).Buffer.SequenceEqual(ready), "relayed UDP begin");
            await peer.SendAsync(task);
            Check((await peer.ReceiveAsync(time.Token)).Buffer.SequenceEqual(ng), "relayed UDP reply rewrite and state");
        }
        using (var peer = new TcpClient(AddressFamily.InterNetwork))
        {
            await peer.ConnectAsync(IPAddress.Loopback, relay.TcpPort);
            using var stream = peer.GetStream();
            using var time = new CancellationTokenSource(3000);
            await stream.WriteAsync(begin.AsMemory(0, 1), time.Token);
            await Task.Delay(30, time.Token);
            await stream.WriteAsync(((byte[])[..begin[1..], ..task]), time.Token);
            var response = new byte[ready.Length + ng.Length];
            await stream.ReadExactlyAsync(response, time.Token);
            Check(response.SequenceEqual((byte[])[..ready, ..ng]), "TCP fragmentation, concatenation and relay");
        }
        using (var peer = new TcpClient(AddressFamily.InterNetwork))
        {
            await peer.ConnectAsync(IPAddress.Loopback, endpoint.TcpPort);
            using var stream = peer.GetStream();
            using var time = new CancellationTokenSource(3000);
            // A second connection starts from the initial state. Its first unmatched frame does
            // not reply or advance state. The next two frames must be answered normally.
            await stream.WriteAsync(((byte[])[..task, ..begin, ..task]), time.Token);
            var response = new byte[ready.Length + ok.Length];
            await stream.ReadExactlyAsync(response, time.Token);
            Check(response.SequenceEqual((byte[])[..ready, ..ok]), "direct responder and per-connection state");
        }
        var events = sim.DrainEvents();
        Check(events.Any(e => e.NodeId == relay.Id && e.Kind == "FWD" && e.Detail == "21024849"), "request bit rewritten");
    }
}
