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
        Reject(() => _ = new MessageCodec(schema.Expand(badPlacement).Format), "message does not end on a byte boundary");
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

        RepeatAndDefault();
        CodegenLayoutOptions();
        CodegenEnums();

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

    /// <summary>繰り返し（固定回数・回数項目つき）と初期値を、展開・送受信・保存形式・コード生成で確かめる。</summary>
    private static void RepeatAndDefault()
    {
        var item = Definition("item", true, UInt("id"), UInt("level", 4), UInt("flag", 4));
        var list = Definition("list", false, new() { Name = "kind", Bits = 8, Default = "7" }, UInt("count"),
            new() { Name = "items", Kind = "Repeat", Structure = "item", CountFrom = "count", MaxCount = 3 },
            new() { Name = "tail", Kind = "Repeat", Bits = 16, Count = 2 },
            new() { Name = "label", Kind = "Text", Bytes = 4, Default = "OK" });
        var definitions = new List<MessageFormat> { item, list };
        var expanded = new FormatSchema(definitions).Expand(list).Format;
        Assert(expanded.Fields.Select(f => f.Name).SequenceEqual(new[] { "kind", "count", "items[0].id", "items[0].level", "items[0].flag",
            "items[1].id", "items[1].level", "items[1].flag", "items[2].id", "items[2].level", "items[2].flag", "tail[0]", "tail[1]", "label" }),
            "repeat expands up to the maximum count");
        var codec = new MessageCodec(expanded);
        var values = new Dictionary<string, string> { ["kind"] = "1", ["count"] = "2", ["items[0].id"] = "10", ["items[0].level"] = "1",
            ["items[0].flag"] = "2", ["items[1].id"] = "11", ["items[1].level"] = "3", ["items[1].flag"] = "4",
            ["tail[0]"] = "258", ["tail[1]"] = "3", ["label"] = "ABCD" };
        byte[] wire = codec.Encode(values);
        Assert(wire.SequenceEqual(Convert.FromHexString("01020A120B3401020003" + "41424344")), "only counted items are sent");
        var decoded = codec.Read(new MemoryStream(wire), datagram: true).Values;
        Assert(decoded["items[1].id"] == "11" && !decoded.ContainsKey("items[2].id") && decoded["tail[1]"] == "3", "counted items decode");
        values["count"] = "4";
        Reject(() => codec.Encode(values), "count above the maximum");
        Reject(() => codec.Read(new MemoryStream(Convert.FromHexString("0104")), datagram: true), "received count above the maximum");
        values["count"] = "0";
        Assert(codec.Encode(values).Length == 1 + 1 + 4 + 4, "zero items");
        var tolerant = codec.ActiveFields(new() { ["count"] = "x" }, tolerant: true);
        Assert(tolerant.All(f => !f.Name.StartsWith("items", StringComparison.Ordinal)), "invalid count hides counted items in the trial form");

        var sample = FormatSample.Build(expanded, new string[expanded.Fields.Count]);
        Assert(sample.Bytes[0] == 7 && sample.Bytes[1] == 1 && sample.Bytes[^4..].SequenceEqual("OK  "u8.ToArray()),
            "defaults and one sample item fill the preview");
        var bad = Definition("bad", false, new MessageField { Name = "small", Bits = 4, Default = "16" });
        Reject(() => new FormatSchema([bad]).Expand(bad), "default above the width");
        var countUsedTwice = Definition("twice", false, UInt("n"),
            new() { Name = "a", Kind = "Repeat", Bits = 8, CountFrom = "n", MaxCount = 2 },
            new() { Name = "b", Kind = "Repeat", Bits = 8, CountFrom = "n", MaxCount = 2 });
        Reject(() => new FormatSchema([countUsedTwice]).Expand(countUsedTwice), "one count field for two repeats");
        var unbounded = Definition("unbounded", false, UInt("n"), new() { Name = "a", Kind = "Repeat", Bits = 8, CountFrom = "n" });
        Reject(() => new FormatSchema([unbounded]).Expand(unbounded), "counted repeat without a maximum");

        string document = ProtocolDocument.Write(definitions);
        var restored = ProtocolDocument.Parse(Format.Utf8.GetBytes(document));
        Assert(document.Contains("\"version\": 4", StringComparison.Ordinal) && ProtocolDocument.Write(restored) == document,
            "repeat and default survive the protocol document");
        Reject(() => ProtocolDocument.Parse(Format.Utf8.GetBytes(document.Replace("\"version\": 4", "\"version\": 3", StringComparison.Ordinal))),
            "repeat in an older document version");

        // 名前付きのコードでは、繰り返しを配列として扱う。
        list.Names = ProtocolNames.Create("一覧", "List", null, null);
        item.Names = ProtocolNames.Create("要素", "Item", null, null);
        string csharp = CodecSourceGenerator.Generate(definitions);
        Assert(csharp.Contains("public Item[] Items { get; } = [new(), new(), new()];", StringComparison.Ordinal) &&
            csharp.Contains("value.Items[1].Id", StringComparison.Ordinal) && csharp.Contains("public string[] Tail", StringComparison.Ordinal),
            "named C# code exposes repeats as arrays");
        using var zip = new System.IO.Compression.ZipArchive(new MemoryStream(PortableCodecGenerator.Generate(definitions)));
        string Read(string path)
        {
            using var reader = new StreamReader(zip.GetEntry(path)!.Open());
            return reader.ReadToEnd();
        }
        string header = Read("c/protocol_codec.h"), python = Read("python/protocol_codec.py");
        Assert(header.Contains("tl_msg_Item Items[3];", StringComparison.Ordinal) && header.Contains("value->Items[2].Flag", StringComparison.Ordinal),
            "named C code exposes repeats as fixed arrays");
        Assert(python.Contains("Items: _types.list", StringComparison.Ordinal) && python.Contains("\"count\": 3", StringComparison.Ordinal),
            "Python code keeps lists and the count limit");
    }

    private static void CodegenLayoutOptions()
    {
        var padded = Definition("padded", false, UInt("tag"),
            new() { Name = "align", Kind = "Padding", AlignmentBytes = 2 },
            new() { Name = "text", Kind = "Text", TerminatorHex = "00", MinBytes = 1, MaxBytes = 6 });
        padded.Names = ProtocolNames.Create(null, null, "Padded", null);
        string source = CodecSourceGenerator.Generate([padded]);
        Assert(source.Contains("AlignmentBytes = 2", StringComparison.Ordinal) &&
            source.Contains("TerminatorHex = \"00\"", StringComparison.Ordinal) &&
            source.Contains("MinBytes = 1L, TerminatorHex", StringComparison.Ordinal) &&
            source.Contains("public string Text { get; set; }", StringComparison.Ordinal) &&
            !source.Contains("public string Align { get; set; }", StringComparison.Ordinal),
            "C# export preserves wire layout options but exposes no padding value");

        var alignmentOnly = Definition("alignment", false, UInt("tag"),
            new() { Name = "align", Kind = "Padding", AlignmentBytes = 2 });
        var terminatedOnly = Definition("terminated", false, UInt("tag"),
            new() { Name = "data", Kind = "Hex", TerminatorHex = "FF", MaxBytes = 6 });
        var minimumOnly = Definition("minimum", false, UInt("size"),
            new() { Name = "data", Kind = "Hex", LengthFrom = "size", MinBytes = 1, MaxBytes = 6 });
        using var legacy = new System.IO.Compression.ZipArchive(
            new MemoryStream(PortableCodecGenerator.Generate([Definition("legacy", false, UInt("size"),
                new() { Name = "data", Kind = "Hex", LengthFrom = "size", MinBytes = 0, MaxBytes = 6 })])));
        Assert(legacy.GetEntry("c/protocol_codec.c") != null && legacy.GetEntry("python/protocol_codec.py") != null,
            "explicit minimum zero remains supported by portable codecs");
        Reject(() => PortableCodecGenerator.Generate([alignmentOnly]), "portable output with automatic padding");
        Reject(() => PortableCodecGenerator.Generate([terminatedOnly]), "portable output with a terminator");
        Reject(() => PortableCodecGenerator.Generate([minimumOnly]), "portable output with positive minimum length");
    }

    private static void CodegenEnums()
    {
        var table = Definition("mode", true, new MessageField { Name = "on", Default = "0x01" });
        table.IsEnum = true;
        var message = Definition("command", false, new MessageField { Name = "mode", EnumType = "mode" });
        string source = CodecSourceGenerator.Generate([table, message]);
        Assert(source.Contains("public static class Mode", StringComparison.Ordinal) &&
            source.Contains("public const string On = \"on\";", StringComparison.Ordinal) &&
            source.Contains("[\"on\"] = BigInteger.Parse(\"1\", CultureInfo.InvariantCulture)", StringComparison.Ordinal),
            "C# export includes enum symbols and their numeric mapping");
        Reject(() => PortableCodecGenerator.Generate([table, message]), "portable output with an enum");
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
