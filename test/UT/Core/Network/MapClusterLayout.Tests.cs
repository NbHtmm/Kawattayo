using Xunit;

namespace ShareFileWatch.Tests;

public sealed class MapClusterLayoutTests
{
    private static MapNode Process(string key, int pid) => new(key, key, new MapProcess(pid, key, null, 1), []);
    private static MapNode Host(string key, bool external = true) => new(key, key, null, []) { ReplayExternal = external };

    /// @brief 相手ごとに別のピン（通信口）でつながる線。TCP のクライアントのように、接続ごとに通信口が違う場合に当たる。
    private static MapLink Link(string left, string right) => new(left, "to:" + right, right, "to:" + left);
    private static MapLink[] Links(IEnumerable<(string Left, string Right)> pairs) => pairs.Select(pair => Link(pair.Left, pair.Right)).ToArray();

    /// @brief 2 つのプロセスが専用の相手と共有の相手を持つ図。
    private static (MapNode[] Nodes, MapLink[] Links) TwoHubs()
    {
        MapNode[] nodes = [Host("s"), Host("a3"), Process("B", 2), Host("b1"), Host("a1"), Process("A", 1), Host("a2"), Host("b2")];
        (string, string)[] links = [("B", "s"), ("A", "a1"), ("b1", "B"), ("A", "a2"), ("A", "s"), ("A", "a3"), ("B", "b2"), ("A", "a1")];
        return (nodes, Links(links));
    }

    [Fact]
    public void Plan_PutsPeersBesideTheirHubAndSharedPeersBetweenHubs()
    {
        var (nodes, links) = TwoHubs();
        var plan = MapClusterLayout.Plan(nodes, links);
        var a = plan.Places["A"];
        var b = plan.Places["B"];
        // 中心は同じ列に縦に並び、相手はすべて隣の列に入る。
        Assert.Equal(a.Lane, b.Lane);
        Assert.NotEqual(a.Slot, b.Slot);
        Assert.All(nodes.Where(node => node.Process is null), node => Assert.Equal(1, Math.Abs(plan.Places[node.Key].Lane - a.Lane)));
        // 専用の相手は、もう一方の中心より自分の中心に近い行（同じ距離までを含む）に置く。
        Assert.All(new[] { "a1", "a2", "a3" }, key =>
            Assert.True(Math.Abs(plan.Places[key].Slot - a.Slot) <= Math.Abs(plan.Places[key].Slot - b.Slot)));
        Assert.All(new[] { "b1", "b2" }, key =>
            Assert.True(Math.Abs(plan.Places[key].Slot - b.Slot) < Math.Abs(plan.Places[key].Slot - a.Slot)));
        // 両方と通信する相手は、2 つの中心の行の間に置く。
        Assert.InRange(plan.Places["s"].Slot, Math.Min(a.Slot, b.Slot), Math.Max(a.Slot, b.Slot));
        Assert.Equal(nodes.Length, plan.Places.Values.Distinct().Count());
        Assert.Equal(3, plan.Lanes);
        Assert.Equal(plan.Places.Values.Max(place => place.Slot) + 1, plan.Slots);
    }

    [Fact]
    public void Plan_DoesNotDependOnTheOrderOfBoxesAndLines()
    {
        var (nodes, links) = TwoHubs();
        var plan = MapClusterLayout.Plan(nodes, links);
        var reversed = MapClusterLayout.Plan(nodes.Reverse().ToArray(), links.Reverse().Select(link => new MapLink(link.Right, link.RightPin, link.Left, link.LeftPin)));
        Assert.Equal(plan.Places.OrderBy(pair => pair.Key), reversed.Places.OrderBy(pair => pair.Key));
        Assert.Equal((plan.Lanes, plan.Slots), (reversed.Lanes, reversed.Slots));
    }

    [Fact]
    public void Plan_KeepsEachGroupTogetherAndWrapsATallGraphIntoSeveralBands()
    {
        // つながりのない 12 組（プロセス 1 つと相手 2 つ）。縦 1 列に積むと 12 行の縦長になる。
        var nodes = Enumerable.Range(0, 12).SelectMany(i => new[] { Process($"p{i:D2}", i + 1), Host($"p{i:D2}-x"), Host($"p{i:D2}-y") }).ToArray();
        var links = Enumerable.Range(0, 12).SelectMany(i => new[] { ($"p{i:D2}", $"p{i:D2}-x"), ($"p{i:D2}", $"p{i:D2}-y") }).ToArray();
        var plan = MapClusterLayout.Plan(nodes, Links(links));
        Assert.True(plan.Lanes > 3, $"lanes {plan.Lanes}");
        Assert.True(plan.Slots < 12, $"slots {plan.Slots}");
        Assert.Equal(nodes.Length, plan.Places.Values.Distinct().Count());
        for (int i = 0; i < 12; i++)
        {
            var hub = plan.Places[$"p{i:D2}"];
            // 相手は中心と同じ行の左右に置く。
            Assert.Equal(hub.Slot, plan.Places[$"p{i:D2}-x"].Slot);
            Assert.Equal(hub.Slot, plan.Places[$"p{i:D2}-y"].Slot);
            Assert.Equal(new[] { hub.Lane - 1, hub.Lane + 1 },
                new[] { plan.Places[$"p{i:D2}-x"].Lane, plan.Places[$"p{i:D2}-y"].Lane }.Order());
        }
    }

    [Fact]
    public void Plan_KeepsAConnectedGroupInOneBandEvenWhenItIsTallerThanTheOthers()
    {
        // 共有の相手でつながる 4 つのプロセス（合計 6 行）と、単独の 3 組。
        var nodes = new List<MapNode> { Host("dns") };
        var links = new List<(string, string)>();
        for (int i = 0; i < 4; i++)
        {
            nodes.Add(Process($"hub{i}", i + 1));
            links.Add(($"hub{i}", "dns"));
            for (int j = 0; j < 3; j++)
            {
                nodes.Add(Host($"hub{i}-{j}"));
                links.Add(($"hub{i}", $"hub{i}-{j}"));
            }
        }
        for (int i = 0; i < 3; i++)
        {
            nodes.Add(Process($"solo{i}", 10 + i));
            nodes.Add(Host($"solo{i}-x"));
            links.Add(($"solo{i}", $"solo{i}-x"));
        }
        var plan = MapClusterLayout.Plan(nodes, Links(links));
        int band = plan.Places["hub0"].Lane;
        Assert.All(Enumerable.Range(0, 4), i => Assert.Equal(band, plan.Places[$"hub{i}"].Lane));
        // 単独の組は別の段か、つながった集まりより下の行に置き、集まりの中に割り込ませない。
        int last = Enumerable.Range(0, 4).Max(i => plan.Places[$"hub{i}"].Slot);
        Assert.All(Enumerable.Range(0, 3), i =>
            Assert.True(plan.Places[$"solo{i}"].Lane != band || plan.Places[$"solo{i}"].Slot > last));
        Assert.True(plan.Lanes > 3, $"lanes {plan.Lanes}");
        Assert.Equal(nodes.Count, plan.Places.Values.Distinct().Count());
    }

    [Fact]
    public void Plan_UsesTwoColumnsPerSideOnlyForAHubWithVeryManyPeers()
    {
        MapNode[] few = [Process("hub", 1), .. Enumerable.Range(0, 16).Select(i => Host($"h{i:D2}"))];
        var narrow = MapClusterLayout.Plan(few, few.Skip(1).Select(node => Link("hub", node.Key)));
        Assert.Equal(3, narrow.Lanes);
        Assert.Equal(8, narrow.Slots);

        MapNode[] many = [Process("hub", 1), .. Enumerable.Range(0, 30).Select(i => Host($"h{i:D2}"))];
        var wide = MapClusterLayout.Plan(many, many.Skip(1).Select(node => Link("hub", node.Key)));
        Assert.Equal(5, wide.Lanes);
        Assert.Equal(8, wide.Slots);
        Assert.Equal(2, wide.Places["hub"].Lane);
        Assert.Equal(many.Length, wide.Places.Values.Distinct().Count());
    }

    [Fact]
    public void Plan_PutsPeersOfTheSamePinOnOneSideSoThatNoLineWrapsAroundTheBox()
    {
        // 1 つの通信口（待ち受けや UDP）で 6 つの相手と通信する箱。ピンは箱の片側にしか出せない。
        MapNode[] nodes = [Process("server", 1), .. Enumerable.Range(0, 6).Select(i => Host($"c{i}"))];
        var shared = nodes.Skip(1).Select(node => new MapLink("server", "listen", node.Key, "out")).ToArray();
        var plan = MapClusterLayout.Plan(nodes, shared);
        int hub = plan.Places["server"].Lane;
        Assert.All(nodes.Skip(1), node => Assert.Equal(hub + 1, plan.Places[node.Key].Lane));
        Assert.Equal(2, plan.Lanes);
        Assert.Equal(6, plan.Slots);
        Assert.InRange(plan.Places["server"].Slot, 2, 3);

        // 通信口が 2 つなら、通信口ごとに左右へ分ける。同じ通信口の相手は分けない。
        var two = nodes.Skip(1).Select((node, i) => new MapLink("server", i < 4 ? "listen" : "control", node.Key, "out")).ToArray();
        var split = MapClusterLayout.Plan(nodes, two);
        int center = split.Places["server"].Lane;
        Assert.All(nodes.Skip(1).Take(4), node => Assert.Equal(center + 1, split.Places[node.Key].Lane));
        Assert.All(nodes.Skip(5), node => Assert.Equal(center - 1, split.Places[node.Key].Lane));
        Assert.Equal(4, split.Slots);

        // 片側が 1 列の上限を超えたら、その側だけ 2 列に分ける。
        MapNode[] many = [Process("server", 1), .. Enumerable.Range(0, 12).Select(i => Host($"c{i:D2}"))];
        var wide = MapClusterLayout.Plan(many, many.Skip(1).Select(node => new MapLink("server", "listen", node.Key, "out")));
        Assert.Equal(6, wide.Slots);
        Assert.Equal(new[] { 1, 2 }, many.Skip(1).Select(node => wide.Places[node.Key].Lane - wide.Places["server"].Lane).Distinct().Order());
        Assert.Equal(many.Length, wide.Places.Values.Distinct().Count());
    }

    [Fact]
    public void Plan_PlacesBoxesWithoutLinesBelowAndIgnoresUnknownOrSelfLinks()

    {
        MapNode[] nodes = [Process("a", 1), Host("x"), Host("alone1"), Host("alone2"), Process("self", 2)];
        var plan = MapClusterLayout.Plan(nodes, [Link("a", "x"), Link("self", "self"), Link("a", "missing")]);
        Assert.Equal(nodes.Length, plan.Places.Values.Distinct().Count());
        int linked = Math.Max(plan.Places["a"].Slot, plan.Places["x"].Slot);
        Assert.All(new[] { "alone1", "alone2", "self" }, key => Assert.True(plan.Places[key].Slot > linked));
        // 左端に箱のない列を残さない。
        Assert.Contains(plan.Places.Values, place => place.Lane == 0);

        var empty = MapClusterLayout.Plan([], []);
        Assert.Empty(empty.Places);
        Assert.Equal((0, 0), (empty.Lanes, empty.Slots));
    }

    [Fact]
    public void Plan_ZonedPlacesOnlyProcessesWithExternalPeersAndAddsExternalColumnsForManyHosts()
    {
        MapNode[] nodes = [Process("app", 1), Process("helper", 2), Process("idle", 3), Process("web", 4),
            .. Enumerable.Range(0, 18).Select(i => new MapNode($"remote:192.0.2.{i + 1}", "host", null, [])),
            new MapNode("remote:198.51.100.1", "host", null, [])];
        var links = nodes.Skip(4).Take(18).Select(node => ("app", node.Key))
            .Append(("helper", "app")).Append(("web", "remote:198.51.100.1")).ToArray();
        var plan = MapClusterLayout.Plan(nodes, Links(links), zoned: true);
        Assert.InRange(plan.Lanes, 4, 2 + MapClusterLayout.MaxExternalLanes);
        // 外部と通信するプロセスは外部の区画の隣（列 1）、外部の相手は列 2 以降で、自分のプロセスの行の近くに置く。
        Assert.Equal(1, plan.Places["app"].Lane);
        Assert.Equal(1, plan.Places["web"].Lane);
        Assert.All(nodes.Skip(4), node => Assert.True(plan.Places[node.Key].Lane >= 2));
        Assert.Equal(plan.Places["web"].Slot, plan.Places["remote:198.51.100.1"].Slot);
        int[] rows = nodes.Skip(4).Take(18).Select(node => plan.Places[node.Key].Slot).ToArray();
        Assert.InRange(plan.Places["app"].Slot, rows.Min(), rows.Max());
        Assert.DoesNotContain(plan.Places["web"].Slot, rows);
        Assert.True(plan.Slots < 18, $"slots {plan.Slots}");
        Assert.Equal(plan.Places.Count, plan.Places.Values.Distinct().Count());
        // この PC の中だけで通信する箱の場所は決めない（呼び出し側が近くの空きへ置く）。
        Assert.False(plan.Places.ContainsKey("helper"));
        Assert.False(plan.Places.ContainsKey("idle"));

        // 相手の少ない図では、外部は従来どおり 1 列にする。
        MapNode[] small = [Process("app", 1), new("remote:192.0.2.1", "host", null, [])];
        var simple = MapClusterLayout.Plan(small, [Link("app", "remote:192.0.2.1")], zoned: true);
        Assert.Equal(3, simple.Lanes);
        Assert.Equal((1, 0), simple.Places["app"]);
        Assert.Equal((2, 0), simple.Places["remote:192.0.2.1"]);
        Assert.Equal(3, MapClusterLayout.Plan([Process("app", 1)], [], zoned: true).Lanes);
    }

    [Fact]
    public void Plan_ArrangesTheLargestReplayTopologyWithoutOverlap()
    {
        // 上限の 160 端点。中心 20 個が隣の中心と相手を共有する。
        var nodes = new List<MapNode>();
        var links = new List<(string, string)>();
        for (int i = 0; i < 20; i++)
        {
            nodes.Add(Process($"hub{i:D2}", i + 1));
            for (int j = 0; j < 7; j++)
            {
                nodes.Add(Host($"hub{i:D2}-{j}"));
                links.Add(($"hub{i:D2}", $"hub{i:D2}-{j}"));
            }
            links.Add(($"hub{(i * 7 + 3) % 20:D2}", $"hub{i:D2}-0"));
        }
        var plan = MapClusterLayout.Plan(nodes, Links(links));
        Assert.Equal(160, plan.Places.Count);
        Assert.Equal(160, plan.Places.Values.Distinct().Count());
        Assert.All(plan.Places.Values, place => Assert.InRange(place.Lane, 0, plan.Lanes - 1));
        Assert.True(plan.Lanes > 3 && plan.Slots < 80, $"lanes {plan.Lanes}, slots {plan.Slots}");
    }
}
