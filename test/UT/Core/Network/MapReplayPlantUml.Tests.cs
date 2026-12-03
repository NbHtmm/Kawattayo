using System.Net;
using Xunit;

namespace ShareFileWatch;

public sealed class MapReplayPlantUmlTests
{
    [Fact]
    public void Build_KeepsJapaneseAndChronologicalDirection()
    {
        var alpha = new MapReplayOwner(1, 0, "中継装置", null);
        var bravo = new MapReplayOwner(2, 0, "制御装置", null);
        var send = Row(1, alpha, bravo);
        var response = Row(2, bravo, alpha);
        string text = MapReplayPlantUml.Build("装置間", [send, response], [0, 1],
            packet => packet.Number == 1 ? "要求" : "応答");

        Assert.Contains("participant \"中継装置  <U+005B>1<U+005D>\" as P1", text);
        Assert.Contains("P1 -> P2 : 1970-01-01 00:00:00.001 UTC  UDP  要求", text);
        Assert.Contains("P2 -> P1 : 1970-01-01 00:00:00.002 UTC  UDP  応答", text);
        Assert.DoesNotContain("private.pcap", text);
    }

    [Fact]
    public void Build_TreatsParticipantAndMessageMarkupAsText()
    {
        const string dangerous = "\"\r\n!include https://example.invalid\n@enduml [[x]] <img:secret> %getenv(x) \\n";
        var actor = new MapReplayOwner(1, 0, dangerous, null);
        var peer = new MapReplayOwner(2, 0, "通常", null);
        string text = MapReplayPlantUml.Build(dangerous, [Row(1, actor, peer)], [0], _ => dangerous);

        Assert.Equal(1, text.Split('\n').Count(line => line == "@enduml"));
        Assert.DoesNotContain("!include", text);
        Assert.DoesNotContain("[[", text);
        Assert.DoesNotContain("<img:", text);
        Assert.DoesNotContain("%getenv", text);
        Assert.DoesNotContain("\\n", text);
        Assert.Contains("<U+0022>", text);
        Assert.Contains("<U+0021>include", text);
    }

    [Fact]
    public void Build_ExportsEverySelectedPacketBeyondTheFirstPage()
    {
        var sender = new MapReplayOwner(1, 0, "装置", null);
        var destination = new MapReplayOwner(2, 0, "装置", null);
        MapReplayRow[] rows = Enumerable.Range(1, 66).Select(index => Row(index, sender, destination)).ToArray();
        var selected = Enumerable.Range(0, 66).Where(index => (index & 1) == 0).ToArray();
        string text = MapReplayPlantUml.Build("全ページ", rows, selected, _ => "");

        Assert.Equal(33, text.Split('\n').Count(line => line.StartsWith("P1 -> P2 : ", StringComparison.Ordinal)));
        Assert.Contains("00:00:00.065 UTC", text);
        Assert.DoesNotContain("00:00:00.066 UTC", text);
        Assert.Throws<ArgumentException>(() => MapReplayPlantUml.Build("大きい記録", rows,
            new int[MapReplayPlantUml.MaxPackets + 1], _ => ""));
    }

    [Fact]
    public void Build_GroupsDistinctDevicesEvenWithIdenticalExeAndUsesSavedIpNames()
    {
        var a = new MapReplayOwner(40, 0, "Unit.exe", @"C:\Sim\Unit.exe") { Machine = "pc-a", MachineLabel = "装置A" };
        var b = a with { Machine = "pc-b", MachineLabel = "装置B" };
        var first = Row(1, a, b);
        var second = Row(2, b, a) with { DestinationOwner = null };
        var names = new Dictionary<string, string> { ["remote:192.0.2.2"] = "外部受信機" };
        string text = MapReplayPlantUml.Build("装置間", [first, second], [0, 1], _ => "通知", names);
        Assert.Contains("box \"装置A\"\nparticipant \"装置A <U+002F> Unit.exe", text);
        Assert.Contains("box \"装置B\"\nparticipant \"装置B <U+002F> Unit.exe", text);
        Assert.Contains("外部受信機 (192.0.2.2)", text);
        Assert.Contains("P1 -> P2", text);
        Assert.Contains("P2 -> P3", text);
        Assert.DoesNotContain(@"C:\Sim", text);
    }

    private static MapReplayRow Row(int index, MapReplayOwner sender, MapReplayOwner destination) =>
        new("private.pcap", new(index, DateTimeOffset.UnixEpoch.AddMilliseconds(index), "UDP",
            new(IPAddress.Parse("192.0.2.1"), 1000), new(IPAddress.Parse("192.0.2.2"), 2000), 0, 0, [], 0), sender, destination);
}
