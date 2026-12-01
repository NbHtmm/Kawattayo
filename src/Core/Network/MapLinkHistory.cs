namespace ShareFileWatch;

/// @brief 画面を開いている間だけ、検出できた接続を有限の履歴に残す。
internal sealed class MapLinkHistory
{
    internal static readonly TimeSpan IdleAfter = TimeSpan.FromSeconds(30);
    private const int MaxMissing = 48;
    private const int MaxScopes = 12;
    private readonly Dictionary<string, Scope> _scopes = new(StringComparer.Ordinal);
    private sealed record Scope(Dictionary<string, Entry> Links)
    {
        internal long Used { get; set; }
    }
    private sealed record Entry(MapEdge Edge, MapNode Left, MapPin LeftPin, MapNode Right, MapPin RightPin,
        DateTimeOffset FirstSeen, DateTimeOffset LastSeen, DateTimeOffset? LastTraffic);
    private long _sequence;

    internal void ClearScopes(string prefix)
    {
        foreach (string key in _scopes.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).ToArray())
            _scopes.Remove(key);
    }

    internal MapGraph Apply(string? scopeKey, MapGraph current, IReadOnlyList<MapTraffic> reports,
        DateTimeOffset now, bool observing)
    {
        if (scopeKey is null) return current;
        if (!_scopes.TryGetValue(scopeKey, out var scope))
        {
            if (_scopes.Count >= MaxScopes) _scopes.Remove(_scopes.MinBy(p => p.Value.Used).Key);
            _scopes.Add(scopeKey, scope = new(new(StringComparer.Ordinal)));
        }
        scope.Used = ++_sequence;
        var nodes = current.Nodes.ToDictionary(n => n.Key, StringComparer.Ordinal);
        // 直近のETWイベントはソケットと所有PIDの両方で照合し、別の通信を活動中とみなさない。
        var observations = reports.ToLookup(MapFlowMotion.EventKey);
        var live = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<MapEdge>(current.Edges.Length);
        foreach (var edge in current.Edges)
        {
            live.Add(edge.Key);
            var left = nodes[edge.LeftNode];
            var right = nodes[edge.RightNode];
            bool Matches(MapTraffic t, int? pid) =>
                pid == t.Pid && (left.Process is { } a && a.Pid == pid && t.Time.UtcTicks >= a.Started ||
                                 right.Process is { } b && b.Pid == pid && t.Time.UtcTicks >= b.Started);
            var newest = observations[MapFlowMotion.Forward(edge)].Where(t => Matches(t, t.Send ? left.Process?.Pid : right.Process?.Pid))
                .Concat(observations[MapFlowMotion.Backward(edge)].Where(t => Matches(t, t.Send ? right.Process?.Pid : left.Process?.Pid)))
                .Select(t => (DateTimeOffset?)t.Time).Max();
            var previous = scope.Links.GetValueOrDefault(edge.Key);
            DateTimeOffset? last = newest > previous?.LastTraffic || previous?.LastTraffic is null ? newest : previous.LastTraffic;
            var first = previous?.FirstSeen ?? now;
            var entry = new Entry(edge, left with { Pins = [] }, left.Pins.First(p => p.Key == edge.LeftPin),
                right with { Pins = [] }, right.Pins.First(p => p.Key == edge.RightPin), first, now, last);
            scope.Links[edge.Key] = entry;
            result.Add(edge with { IsIdle = observing && now - (last ?? first) >= IdleAfter });
        }
        var missing = scope.Links.Where(p => !live.Contains(p.Key)).OrderByDescending(p => p.Value.LastSeen).ToArray();
        var historyPins = new Dictionary<string, List<MapPin>>(StringComparer.Ordinal);
        for (int i = 0; i < missing.Length; i++)
        {
            var (key, entry) = missing[i];
            if (i >= MaxMissing)
            {
                scope.Links.Remove(key);
                continue;
            }
            Add(entry.Left, entry.LeftPin);
            Add(entry.Right, entry.RightPin);
            result.Add(entry.Edge with
            {
                IsIdle = entry.LastTraffic is not { } traffic || now - traffic >= IdleAfter,
                IsHistorical = true
            });
        }
        foreach (var (key, pins) in historyPins)
        {
            var node = nodes[key];
            nodes[key] = node with { Pins = node.Pins.Concat(pins).DistinctBy(p => p.Key).ToArray() };
        }
        return current with { Nodes = nodes.Values.ToArray(), Edges = result.ToArray() };

        void Add(MapNode archived, MapPin pin)
        {
            nodes.TryAdd(archived.Key, archived with { Historical = true });
            if (!historyPins.TryGetValue(archived.Key, out var pins)) historyPins.Add(archived.Key, pins = []);
            pins.Add(pin with { Status = "以前に検出" });
        }
    }
}
