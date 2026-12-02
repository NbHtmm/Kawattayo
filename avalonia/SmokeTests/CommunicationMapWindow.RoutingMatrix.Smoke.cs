#if KAWATTAYO_SMOKE
using System.Net;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace ShareFileWatch;

internal sealed partial class CommunicationMapWindow
{
    // 記録する図・計測は架空の接続だけを使う。ETWや外部通信を開始しない。
    private async Task VerifyRoutingMatrixForSmoke(string directory)
    {
        var cases = new (string Name, int Local, int Remote, (int, int)[] Links, bool Manual)[]
        {
            ("chain", 5, 0, [(0, 1), (1, 2), (2, 3), (3, 4)], false),
            ("hub", 7, 3, [.. Enumerable.Range(1, 9).Select(i => (0, i)), (2, 5)], false),
            ("parallel", 2, 0, [.. Enumerable.Repeat((0, 1), 10)], false),
            ("mesh", 7, 2, [(0, 2), (0, 3), (0, 7), (1, 2), (1, 4), (1, 8), (2, 5), (2, 6),
                (3, 4), (3, 5), (3, 7), (4, 6), (4, 8), (5, 6), (6, 0)], false),
            ("manual", 6, 2, [(0, 3), (0, 4), (1, 2), (1, 5), (2, 3), (3, 4), (4, 5), (2, 6), (5, 7)], true),
            ("obstacle", 3, 0, [(0, 2)], true)
        };
        var rows = new List<string> { "case,mode,edges,routed,box_hits,crossings,overlaps,zoom" };
        Width = 1440;
        Height = 860;
        foreach (var (name, local, remote, links, manual) in cases)
        {
            _snapshot = new(DateTimeOffset.Now, [], new Dictionary<int, MapProcess>(), [], false);
            FillProcesses();
            _selected = null;
            _details.Children.Clear();
            _graph = Fixture(local, remote, links);
            _mapCount.Text = $"{local} プロセス · {links.Length} 接続";
            var slots = new CommunicationMapLayout().Place(_graph, true);
            var positions = manual ? _graph.Nodes.Select((n, i) => (n.Key, Position: name == "obstacle"
                ? new MapPoint(30 + i * 220, 120)
                : i < local ? new MapPoint(38 + (i % 2) * 245, 32 + ((i * 5) % local) / 2 * 116)
                : new MapPoint(710, 64 + (i - local) * 155))).ToDictionary(p => p.Key, p => p.Position) : null;
            foreach (var (mode, hybrid, straight) in new[] { ("orthogonal", false, false), ("hybrid", true, false), ("straight", false, true) })
            {
                _preferences.Display = _preferences.Display with { PreferStraightLinks = hybrid, StraightOnly = straight };
                var drawing = CommunicationRoutes.Route(_graph, slots, hybrid, manual ? 640 : null, positions, straight);
                DrawMapDrawing(_graph, drawing);
                foreach (var edge in _graph.Edges)
                {
                    if (!drawing.Routes.TryGetValue(edge.Key, out var path)) continue;
                    if (path.Length < 2 || path[0] != drawing.Boxes[edge.LeftNode].Pins[edge.LeftPin].Point ||
                        path[^1] != drawing.Boxes[edge.RightNode].Pins[edge.RightPin].Point ||
                        path.Any(p => p.X < 0 || p.Y < 0 || p.X > drawing.Width || p.Y > drawing.Height) ||
                        (straight && (!_displayRoutes.TryGetValue(edge.Key, out var shown) || shown.Length != 2)) ||
                        (!straight && !hybrid && path.Zip(path.Skip(1)).Any(p => p.First.X != p.Second.X && p.First.Y != p.Second.Y)))
                        throw new InvalidOperationException($"ピンと配線が一致しません: {name}/{mode}/{edge.Key}");
                }
                var (hits, crossings, overlaps) = MeasureRoutesForSmoke(_graph, drawing);
                if (drawing.Routes.Count != links.Length ||
                    (!straight && hits != 0) ||
                    ((name is "chain" or "parallel") && (hits != 0 || crossings != 0 || overlaps != 0)))
                    throw new InvalidOperationException($"模擬配線の回帰: {name}/{mode}（線 {drawing.Routes.Count}/{links.Length}、箱 {hits}、交差 {crossings}、重なり {overlaps}）");
                // 小さい文字の縮小画像だけで判断しないよう、通常倍率を上限に全体が収まる倍率にする。
                SetZoom(Math.Min(1, Math.Min(875d / drawing.Width, 645d / drawing.Height)));
                if (_mapViewport is { } view) view.Offset = default;
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
                var content = (Control)Content!;
                using var image = new RenderTargetBitmap(new PixelSize((int)Math.Ceiling(content.Bounds.Width),
                    (int)Math.Ceiling(content.Bounds.Height)));
                image.Render(content);
                image.Save(System.IO.Path.Combine(directory, $"routing-{name}-{mode}.png"), PngBitmapEncoderOptions.Default);
                rows.Add($"{name},{mode},{links.Length},{drawing.Routes.Count},{hits},{crossings},{overlaps},{(int)Math.Round(_zoom * 100)}");
                if (name == "mesh" && mode == "orthogonal")
                {
                    Select(_graph.Nodes[0].Key);
                    if (!ReferenceEquals(drawing, _lastDrawing) ||
                        _graph.Edges.Count(IsHighlighted) != links.Count(link => link.Item1 == 0 || link.Item2 == 0))
                        throw new InvalidOperationException("選択で配線が再配置されたか、関連線の強調が一致しません。");
                    await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
                    image.Render(content);
                    image.Save(System.IO.Path.Combine(directory, "routing-mesh-focus.png"), PngBitmapEncoderOptions.Default);
                    Select(null);
                }
                SetZoom(1);
            }
        }
        File.WriteAllLines(System.IO.Path.Combine(directory, "routing-matrix.csv"), rows);

        static MapGraph Fixture(int local, int remote, (int Left, int Right)[] links)
        {
            var addresses = Enumerable.Range(0, local + remote)
                .Select(i => i < local ? IPAddress.Loopback : IPAddress.Parse($"192.0.2.{20 + i}")).ToArray();
            var pins = addresses.Select(_ => new List<MapPin>()).ToArray();
            var processes = Enumerable.Range(0, local).Select(i => new MapProcess(4100 + i, $"App{i + 1:00}.exe", null, 1)).ToArray();
            string Key(int i) => i < local ? processes[i].Key : $"remote:{addresses[i]}";
            var edges = links.Select((link, i) =>
            {
                var (left, right) = link;
                string protocol = i % 3 == 1 ? "UDP" : "TCP";
                string lp = AddPin(left, i, protocol);
                string rp = AddPin(right, i, protocol);
                return new MapEdge($"flow-{i:00}", Key(left), lp, Key(right), rp, MapServer.Unknown, protocol)
                    { IsIdle = i % 5 == 4 };
            }).ToArray();
            return new(addresses.Select((ip, i) => new MapNode(Key(i), i < local ? processes[i].Name : ip.ToString(),
                i < local ? processes[i] : null, pins[i].ToArray())).ToArray(), edges, 0);

            string AddPin(int node, int flow, string protocol)
            {
                var endpoint = new IPEndPoint(addresses[node], 7100 + flow * 2 + pins[node].Count % 2);
                var key = CommunicationMap.PinKey(protocol, endpoint);
                pins[node].Add(new(key, endpoint, protocol, "接続中"));
                return key;
            }
        }
    }

    // 交差・重なりは線分ごとに数える。端点を共有するだけなら交差・重なりとしない。
    private static (int Hits, int Crossings, int Overlaps) MeasureRoutesForSmoke(MapGraph graph, MapDrawing drawing)
    {
        var segments = drawing.Routes.ToDictionary(r => r.Key, r => r.Value.Zip(r.Value.Skip(1)).ToArray());
        int hits = 0, crossings = 0, overlaps = 0;
        foreach (var edge in graph.Edges)
        {
            if (!segments.TryGetValue(edge.Key, out var path)) continue;
            hits += drawing.Boxes.Count(box => box.Key != edge.LeftNode && box.Key != edge.RightNode &&
                path.Any(seg => Hits(seg.First, seg.Second, box.Value)));
        }
        var lines = segments.Values.ToArray();
        for (int i = 0; i < lines.Length; i++)
            for (int j = 0; j < i; j++)
                foreach (var (a, b) in lines[i])
                    foreach (var (c, d) in lines[j])
                    {
                        if (Crosses(a, b, c, d)) crossings++;
                        else if (Turn(a, b, c) == 0 && Turn(a, b, d) == 0 &&
                            ((a.X != b.X && Overlap(a.X, b.X, c.X, d.X)) ||
                             (a.Y != b.Y && Overlap(a.Y, b.Y, c.Y, d.Y)))) overlaps++;
                    }
        return (hits, crossings, overlaps);

        static bool Hits(MapPoint a, MapPoint b, MapBox box)
        {
            // 内側の矩形との交差を判定し、枠線に沿うだけの場合は除く。
            int l = box.X + 1, r = box.X + box.Width - 1, t = box.Y + 1, d = box.Y + box.Height - 1;
            return Inside(a) || Inside(b) || Crosses(a, b, new(l, t), new(r, t)) ||
                Crosses(a, b, new(r, t), new(r, d)) || Crosses(a, b, new(r, d), new(l, d)) ||
                Crosses(a, b, new(l, d), new(l, t));
            bool Inside(MapPoint p) => p.X >= l && p.X <= r && p.Y >= t && p.Y <= d;
        }

        static long Turn(MapPoint a, MapPoint b, MapPoint c) =>
            (long)(b.X - a.X) * (c.Y - a.Y) - (long)(b.Y - a.Y) * (c.X - a.X);
        static bool Crosses(MapPoint a, MapPoint b, MapPoint c, MapPoint d) =>
            Math.Sign(Turn(a, b, c)) * Math.Sign(Turn(a, b, d)) == -1 &&
            Math.Sign(Turn(c, d, a)) * Math.Sign(Turn(c, d, b)) == -1;
        static bool Overlap(int a, int b, int c, int d) =>
            Math.Max(Math.Min(a, b), Math.Min(c, d)) < Math.Min(Math.Max(a, b), Math.Max(c, d));
    }
}
#endif
