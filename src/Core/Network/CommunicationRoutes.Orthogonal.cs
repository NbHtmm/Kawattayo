namespace ShareFileWatch;

internal static partial class CommunicationRoutes
{
    // ネットワーク仕様はここで座標と制約へ変換する。ルーターはプロセス・履歴・描画を知らない。
    private static Dictionary<string, MapPoint[]> RouteOrthogonally(MapGraph graph, Dictionary<string, MapBox> boxes, int split)
    {
        var obstacles = boxes.Values.Select(box => new OrthogonalRouter.Obstacle(box.X, box.Y, box.X + box.Width,
            box.Y + box.Height)).ToArray();
        var wires = graph.Edges.Where(edge => edge.LeftNode != edge.RightNode).Select(edge =>
        {
            var a = boxes[edge.LeftNode].Pins[edge.LeftPin];
            var b = boxes[edge.RightNode].Pins[edge.RightPin];
            int maxX = IsRemote(edge.LeftNode) || IsRemote(edge.RightNode) ? int.MaxValue : split - 2;
            return new OrthogonalRouter.Wire(edge.Key, new(a.Point, a.Side), new(b.Point, b.Side), maxX);
        }).ToArray();
        return OrthogonalRouter.Route(obstacles, wires);
    }
}
