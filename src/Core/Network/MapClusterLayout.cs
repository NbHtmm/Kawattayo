namespace ShareFileWatch;

/// @brief つながり全体から決めた箱の列と行。再生位置が進んでも、同じ箱は同じ場所に出す。
/// @brief 配置を決める材料にする通信線。箱とピン（通信口）の組で表す。
internal readonly record struct MapLink(string Left, string LeftPin, string Right, string RightPin);

internal sealed record MapLayoutPlan(IReadOnlyDictionary<string, (int Lane, int Slot)> Places, int Lanes, int Slots);

/// @brief 通信の中心になる箱を縦に並べ、その相手を左右に置いて、つながる箱どうしを一か所にまとめる。
///
/// 1. どの通信線も少なくとも片側が「中心」になるように中心を選ぶ（プロセスを優先）。残りは中心の「相手」。
/// 2. つながっている箱の集まり（クラスター）ごとに、相手を共有する中心が近くなる順へ並べる。
/// 3. クラスターを大きい順に縦へ積み、図が縦長になりすぎないように複数の段へ分ける。
/// 4. 相手は中心の左右に置く。複数の中心と通信する相手は、その中ほどの中心の横に置く。
///    中心の同じピン（通信口）につながる相手は同じ側にまとめる。ピンは箱の片側にしか出せず、
///    反対側の相手への線は箱を回り込むことになるため。
///
/// 外部の区画を分けるライブの図（zoned）では、外部と通信する中心と外部の相手の場所だけを決める。
/// この PC の中だけで通信する箱は、呼び出し側がつながる箱の近くへ置く（プロセス間の通信が多い図を縦長にしない）。
internal static class MapClusterLayout
{
    // 片側 1 列に並べる相手の上限。これを超える側は 2 列を使って縦の長さを抑える。
    private const int SideLimit = 8;
    private const int OrderBudget = 4000;
    // 図の横：縦の目安。一般的なウィンドウで全体が見やすい比にする。
    private const double TargetAspect = 1.6;
    // クラスターを段の途中で 1 回切ることの重さ（縦横比の対数と比べる）。
    private const double SplitPenalty = 0.5;
    // 列と行のおおよその間隔（箱の寸法＋通路）。段数を決めるための見積もりにだけ使う。
    private const int LanePitch = 257, RowPitch = 106;

    private enum Role { Undecided, Hub, Satellite, Loose }

    /// @brief 外部の区画（列 2 以降）を持つ図で使える外部の列数の上限。
    internal const int MaxExternalLanes = 3;

    internal static MapLayoutPlan Plan(IReadOnlyList<MapNode> nodes, IEnumerable<MapLink> links,
        bool zoned = false)
    {
        // 箱がなければ、列も行もない計画を返す。
        if (nodes.Count == 0)
        {
            return new(new Dictionary<string, (int Lane, int Slot)>(StringComparer.Ordinal), 0, 0);
        }
        return new Planner(nodes, links).Run(zoned);
    }

    /// @brief 中心に付く相手の数から、その中心が使う行数を見積もる（並びを比べるための概算。左右に均等に分かれる場合の値）。
    private static int EstimatedRows(int satellites) => satellites <= 2 * SideLimit
        ? Math.Max(1, (satellites + 1) / 2)
        : Math.Max(SideLimit, (satellites + 3) / 4);

    /// @brief 片側に置く相手の数から、その側が使う行数を求める。
    private static int SideRows(int count) => count <= SideLimit ? count : (count + 1) / 2;

    private sealed class Planner
    {
        private readonly IReadOnlyList<MapNode> _nodes;
        private readonly Dictionary<int, int>[] _peers;
        private readonly Role[] _roles;
        private readonly int[] _rank;
        private readonly int[][] _hubsOf;
        private readonly int[] _position;
        private readonly int[] _home;
        private readonly int[] _homeCount;
        private readonly int[] _hubRow;
        private readonly Dictionary<(int Node, int Peer), string> _pins = new();
        private readonly int[][] _right;
        private readonly int[][] _left;
        private readonly int[] _rows;

        internal Planner(IReadOnlyList<MapNode> nodes, IEnumerable<MapLink> links)
        {
            _nodes = nodes;
            int count = nodes.Count;
            var index = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < count; i++)
            {
                index.TryAdd(nodes[i].Key, i);
            }
            _peers = Enumerable.Range(0, count).Select(_ => new Dictionary<int, int>()).ToArray();
            foreach (var link in links)
            {
                // 図にない箱への線と、同じ箱の中の通信は配置に使わない。
                if (!index.TryGetValue(link.Left, out int a) || !index.TryGetValue(link.Right, out int b) || a == b)
                {
                    continue;
                }
                _peers[a][b] = _peers[a].GetValueOrDefault(b) + 1;
                _peers[b][a] = _peers[b].GetValueOrDefault(a) + 1;
                RememberPin(a, b, link.LeftPin);
                RememberPin(b, a, link.RightPin);
            }
            _roles = new Role[count];
            _rank = new int[count];
            _hubsOf = new int[count][];
            _position = new int[count];
            _home = new int[count];
            _homeCount = new int[count];
            _hubRow = new int[count];
            _right = new int[count][];
            _left = new int[count][];
            _rows = new int[count];
        }

        /// @brief 相手ごとに、こちら側で使うピンを 1 つ覚える。複数あれば名前順で最初のものにして、入力の並びに依存させない。
        private void RememberPin(int node, int peer, string pin)
        {
            // 初めての相手、または名前順で前のピンが来たときだけ覚え直す。
            if (!_pins.TryGetValue((node, peer), out var known) || string.CompareOrdinal(pin, known) < 0)
            {
                _pins[(node, peer)] = pin;
            }
        }

        internal MapLayoutPlan Run(bool zoned)
        {
            int count = _nodes.Count;
            // プロセス、記録した PC の中、相手の多い順に中心の候補にする。入力の並びには依存させない。
            int[] order = Enumerable.Range(0, count)
                .OrderByDescending(i => _nodes[i].Process is not null)
                .ThenBy(i => IsExternal(_nodes[i]))
                .ThenByDescending(i => _peers[i].Count)
                .ThenByDescending(i => _peers[i].Values.Sum())
                .ThenBy(i => _nodes[i].Key, StringComparer.Ordinal).ToArray();
            for (int i = 0; i < count; i++)
            {
                _rank[order[i]] = i;
            }
            foreach (int node in order)
            {
                // 通信線のない箱は、どのクラスターにも入れない。
                if (_peers[node].Count == 0)
                {
                    _roles[node] = Role.Loose;
                    continue;
                }
                // まだ中心のいない相手が残っていれば、この箱を中心にする。相手がすべて中心なら、その相手になる。
                _roles[node] = _peers[node].Keys.Any(peer => _roles[peer] == Role.Undecided) ? Role.Hub : Role.Satellite;
            }
            foreach (int node in order)
            {
                _hubsOf[node] = _roles[node] == Role.Satellite
                    ? _peers[node].Keys.OrderBy(peer => _rank[peer]).ToArray() : [];
            }

            var clusters = Clusters(order);
            int[] sequence = clusters.SelectMany(cluster => cluster.Hubs).ToArray();
            int[] satellites = order.Where(node => _roles[node] == Role.Satellite).ToArray();
            AssignHomes(sequence, satellites);
            int[] loose = order.Where(node => _roles[node] == Role.Loose).ToArray();
            // 外部の区画を分ける図は、この PC の 2 列と外部の列に固定する。
            if (zoned)
            {
                return PlaceZoned(sequence, satellites, loose);
            }
            // どこかの中心で片側の相手が 1 列の上限を超えたら、全部の段で片側 2 列を使えるようにする。
            int arms = sequence.Any(hub => _right[hub].Length > SideLimit || _left[hub].Length > SideLimit) ? 2 : 1;
            var columns = Pack(clusters, loose.Length, 2 * arms + 1);
            return Place(columns, loose, arms);
        }

        private static bool IsExternal(MapNode node) =>
            node.ReplayExternal || node.Key.StartsWith("remote:", StringComparison.Ordinal);

        private sealed record Cluster(int[] Hubs, int Rows, int First);

        /// @brief つながっている箱の集まりごとに中心を並べ、行数の多い集まりから返す。
        private List<Cluster> Clusters(int[] order)
        {
            int[] parent = Enumerable.Range(0, _nodes.Count).ToArray();
            int Find(int node)
            {
                while (parent[node] != node)
                {
                    parent[node] = parent[parent[node]];
                    node = parent[node];
                }
                return node;
            }
            for (int node = 0; node < parent.Length; node++)
            {
                foreach (int peer in _peers[node].Keys)
                {
                    parent[Find(node)] = Find(peer);
                }
            }
            var result = new List<Cluster>();
            foreach (var group in order.Where(node => _roles[node] != Role.Loose).GroupBy(Find))
            {
                int[] hubs = group.Where(node => _roles[node] == Role.Hub).ToArray();
                int[] satellites = group.Where(node => _roles[node] == Role.Satellite).ToArray();
                var hubLinks = hubs.SelectMany(hub => _peers[hub].Keys
                    .Where(peer => _roles[peer] == Role.Hub && _rank[hub] < _rank[peer]).Select(peer => (hub, peer))).ToArray();
                int[] sequence = OrderHubs(hubs, satellites, hubLinks);
                AssignHomes(sequence, satellites);
                AssignSides(sequence, satellites);
                result.Add(new(sequence, sequence.Sum(hub => _rows[hub]), _rank[hubs[0]]));
            }
            return result.OrderByDescending(cluster => cluster.Rows).ThenBy(cluster => cluster.First).ToList();
        }

        /// @brief 中心ごとに、相手を左右のどちらへ置くかと、使う行数を決める。
        private void AssignSides(int[] sequence, int[] satellites)
        {
            var homed = satellites.ToLookup(satellite => _home[satellite]);
            foreach (int hub in sequence)
            {
                // 中心の同じピンにつながる相手は 1 組にして、同じ側へ置く。大きい組から、相手の少ない側（同数なら右）へ入れる。
                var groups = homed[hub].GroupBy(satellite => _pins[(hub, satellite)], StringComparer.Ordinal)
                    .Select(group => group.ToArray())
                    .OrderByDescending(group => group.Length).ThenBy(group => group.Min(satellite => _rank[satellite]));
                var right = new List<int>();
                var left = new List<int>();
                foreach (int[] group in groups)
                {
                    (left.Count < right.Count ? left : right).AddRange(group);
                }
                // 上の中心とも通信する相手は上の行、下の中心とも通信する相手は下の行へ寄せる。
                _right[hub] = right.OrderBy(satellite => Lean(satellite, hub)).ThenBy(satellite => _rank[satellite]).ToArray();
                _left[hub] = left.OrderBy(satellite => Lean(satellite, hub)).ThenBy(satellite => _rank[satellite]).ToArray();
                _rows[hub] = Math.Max(1, Math.Max(SideRows(right.Count), SideRows(left.Count)));
            }
        }

        /// @brief 相手を共有する中心・直接つながる中心が近くなるように、1 つずつ場所を移して良くなる並びを探す。
        private int[] OrderHubs(int[] hubs, int[] satellites, (int A, int B)[] hubLinks)
        {
            int[] sequence = hubs.ToArray();
            // 中心が 2 つまでなら、どう並べても線の長さは同じ。
            if (sequence.Length < 3)
            {
                return sequence;
            }
            long best = Measure(sequence, satellites, hubLinks);
            int[] trial = new int[sequence.Length];
            int budget = OrderBudget;
            bool improved = true;
            // 全部の並びは試さない。上限の範囲で、移すと良くなる中心がなくなるまで繰り返す。
            while (improved && budget > 0)
            {
                improved = false;
                for (int from = 0; from < sequence.Length && budget > 0; from++)
                {
                    for (int to = 0; to < sequence.Length && budget > 0; to++)
                    {
                        // 同じ場所へは移さない。
                        if (to == from)
                        {
                            continue;
                        }
                        budget--;
                        Move(sequence, trial, from, to);
                        long cost = Measure(trial, satellites, hubLinks);
                        // 良くなった並びだけ採用する。同点では動かさず、結果を入力の順に依存させない。
                        if (cost < best)
                        {
                            best = cost;
                            Array.Copy(trial, sequence, trial.Length);
                            improved = true;
                        }
                    }
                }
            }
            return sequence;
        }

        private static void Move(int[] source, int[] target, int from, int to)
        {
            int write = 0;
            for (int read = 0; read < source.Length; read++)
            {
                // 移す箱は、移動先の位置でまとめて書く。
                if (read == from)
                {
                    continue;
                }
                // 移動先に来たら、先に移す箱を書く。
                if (write == to)
                {
                    target[write++] = source[from];
                }
                target[write++] = source[read];
            }
            // 末尾へ移す場合は、最後に書く。
            if (write == to)
            {
                target[write] = source[from];
            }
        }

        /// @brief 並びを縦 1 列に置いたときの、線の縦の長さの合計。直接つながる中心の間に別の中心が挟まる分は重く数える。
        private long Measure(int[] sequence, int[] satellites, (int A, int B)[] hubLinks)
        {
            AssignHomes(sequence, satellites);
            int row = 0;
            foreach (int hub in sequence)
            {
                int rows = EstimatedRows(_homeCount[hub]);
                _hubRow[hub] = row + (rows - 1) / 2;
                row += rows;
            }
            long cost = 0;
            foreach (int satellite in satellites)
            {
                foreach (int hub in _hubsOf[satellite])
                {
                    cost += Math.Abs(_hubRow[hub] - _hubRow[_home[satellite]]);
                }
            }
            foreach (var (a, b) in hubLinks)
            {
                cost += Math.Abs(_hubRow[a] - _hubRow[b]) + 2 * (Math.Abs(_position[a] - _position[b]) - 1);
            }
            return cost;
        }

        /// @brief 相手ごとに、並びの中ほどにある中心を置き場所（横に置く中心）にする。
        private void AssignHomes(int[] sequence, int[] satellites)
        {
            for (int i = 0; i < sequence.Length; i++)
            {
                _position[sequence[i]] = i;
                _homeCount[sequence[i]] = 0;
            }
            foreach (int satellite in satellites)
            {
                int[] hubs = _hubsOf[satellite];
                int home = hubs[0];
                // 複数の中心と通信する相手は、並び順で中央の中心を選ぶ。どの中心への線も長くなりすぎない。
                if (hubs.Length > 1)
                {
                    int middle = (hubs.Length - 1) / 2;
                    foreach (int candidate in hubs)
                    {
                        int before = 0;
                        foreach (int other in hubs)
                        {
                            // 並びで手前にある中心の数が、中央の順位と一致する中心を探す。
                            if (_position[other] < _position[candidate])
                            {
                                before++;
                            }
                        }
                        // 中央の順位の中心が見つかったら、それを置き場所にする。
                        if (before == middle)
                        {
                            home = candidate;
                            break;
                        }
                    }
                }
                _home[satellite] = home;
                _homeCount[home]++;
            }
        }

        private sealed record Column(List<int> Hubs, int Rows);

        /// @brief 縦に積んだ中心を複数の段に分け、図の縦横比が目安に最も近い分け方を選ぶ。
        private List<Column> Pack(List<Cluster> clusters, int loose, int lanesPerColumn)
        {
            int total = Math.Max(1, clusters.Sum(cluster => cluster.Rows));
            int tallest = clusters.SelectMany(cluster => cluster.Hubs).Select(hub => _rows[hub]).DefaultIfEmpty(1).Max();
            int looseRows = (loose + lanesPerColumn - 1) / lanesPerColumn;
            List<Column>? best = null;
            double bestScore = double.MaxValue;
            // 1 段の行数の上限を長い方から試す。
            for (int limit = total; limit >= tallest; limit--)
            {
                var (columns, split) = Fill(clusters, limit);
                int height = Math.Max(columns.Max(column => column.Rows), columns.Min(column => column.Rows) + looseRows);
                double aspect = (double)(columns.Count * lanesPerColumn * LanePitch) / (Math.Max(1, height) * RowPitch);
                // クラスターを段の途中で切ると、段をまたぐ長い線ができる。縦横比が多少悪くても切らない方を選ぶ。
                double score = Math.Abs(Math.Log(aspect / TargetAspect)) + SplitPenalty * split;
                // 良くなった分け方だけ採用する。同じ評価なら、先に試した段の少ない方を残す。
                if (score < bestScore - 1e-9)
                {
                    best = columns;
                    bestScore = score;
                }
            }
            return best!;
        }

        private (List<Column> Columns, int Split) Fill(List<Cluster> clusters, int limit)
        {
            var columns = new List<Column>();
            var hubs = new List<int>();
            int rows = 0, split = 0;
            void Close()
            {
                columns.Add(new(hubs, rows));
                hubs = [];
                rows = 0;
            }
            foreach (var cluster in clusters)
            {
                // 途中の段に収まらないクラスターは、分けずに次の段の先頭から置く。
                if (rows > 0 && rows + cluster.Rows > limit && cluster.Rows <= limit)
                {
                    Close();
                }
                bool first = true;
                foreach (int hub in cluster.Hubs)
                {
                    int height = _rows[hub];
                    // 1 段より長いクラスターは、中心の切れ目で次の段へ続ける。
                    if (rows > 0 && rows + height > limit)
                    {
                        Close();
                        split += first ? 0 : 1;
                    }
                    hubs.Add(hub);
                    rows += height;
                    first = false;
                }
            }
            // 最後の段、または箱が線を持たない図でも 1 段は作る。
            if (hubs.Count > 0 || columns.Count == 0)
            {
                Close();
            }
            return (columns, split);
        }

        private MapLayoutPlan Place(List<Column> columns, int[] loose, int arms)
        {
            int lanesPerColumn = 2 * arms + 1;
            var places = new (int Lane, int Slot)[_nodes.Count];
            for (int column = 0; column < columns.Count; column++)
            {
                int row = 0;
                foreach (int hub in columns[column].Hubs)
                {
                    int center = column * lanesPerColumn + arms;
                    places[hub] = (center, row + (_rows[hub] - 1) / 2);
                    PlaceSide(places, _right[hub], center, 1, row, _rows[hub]);
                    PlaceSide(places, _left[hub], center, -1, row, _rows[hub]);
                    row += _rows[hub];
                }
            }
            // 線のない箱は、いちばん短い段の下に横へ並べる。
            int shortest = Enumerable.Range(0, columns.Count).OrderBy(column => columns[column].Rows).First();
            for (int i = 0; i < loose.Length; i++)
            {
                places[loose[i]] = (shortest * lanesPerColumn + i % lanesPerColumn, columns[shortest].Rows + i / lanesPerColumn);
            }

            // 箱が 1 つもない列は詰める（相手が右側だけの図で、左端に空の列を残さない）。
            int[] used = places.Select(place => place.Lane).Distinct().Order().ToArray();
            var result = new Dictionary<string, (int Lane, int Slot)>(StringComparer.Ordinal);
            for (int node = 0; node < _nodes.Count; node++)
            {
                result[_nodes[node].Key] = (Array.IndexOf(used, places[node].Lane), places[node].Slot);
            }
            return new(result, used.Length, places.Max(place => place.Slot) + 1);
        }

        /// @brief 片側の相手を、中心の行を中心にして縦に並べる。上限を超える側だけ、内側と外側の 2 列に分ける。
        private static void PlaceSide((int Lane, int Slot)[] places, int[] side, int center, int direction, int start, int rows)
        {
            bool wide = side.Length > SideLimit;
            int first = start + (rows - SideRows(side.Length)) / 2;
            for (int i = 0; i < side.Length; i++)
            {
                places[side[i]] = wide ? (center + direction * (1 + i % 2), first + i / 2) : (center + direction, first + i);
            }
        }

        /// @brief 外部と通信する中心を列 1 に縦に並べ、外部の相手をその右（列 2 以降）に置く。ほかの箱の場所は決めない。
        private MapLayoutPlan PlaceZoned(int[] sequence, int[] satellites, int[] loose)
        {
            var outer = sequence.ToDictionary(hub => hub, _ => new List<int>());
            foreach (int satellite in satellites.Where(satellite => IsExternal(_nodes[satellite]))
                         .OrderBy(satellite => Lean(satellite, _home[satellite])).ThenBy(satellite => _rank[satellite]))
            {
                outer[_home[satellite]].Add(satellite);
            }
            int[] hubs = sequence.Where(hub => outer[hub].Count > 0).ToArray();
            int[] looseOuter = loose.Where(node => IsExternal(_nodes[node])).ToArray();
            // この PC の箱は 2 列に並ぶ。外部の相手が少ない図では、その行数の中ほどに中心を置く。
            int localRows = Math.Max(1, (_nodes.Count(node => !IsExternal(node)) + 1) / 2);
            int RowsOf(int hub, int arms) => (outer[hub].Count + arms - 1) / arms;
            int Total(int arms) => hubs.Sum(hub => RowsOf(hub, arms)) + (looseOuter.Length + arms - 1) / arms;

            // 外部の列を増やすと縦が短くなる。縦横比が目安に最も近い列数を選び、同じなら少ない方にする。
            int lanes = 1;
            double bestScore = double.MaxValue;
            for (int arms = 1; arms <= MaxExternalLanes; arms++)
            {
                double aspect = (double)((2 + arms) * LanePitch) / (Math.Max(localRows, Total(arms)) * RowPitch);
                double score = Math.Abs(Math.Log(aspect / TargetAspect));
                if (score < bestScore - 1e-9)
                {
                    lanes = arms;
                    bestScore = score;
                }
            }

            var result = new Dictionary<string, (int Lane, int Slot)>(StringComparer.Ordinal);
            int row = Math.Max(0, (localRows - Total(lanes)) / 2);
            foreach (int hub in hubs)
            {
                int rows = RowsOf(hub, lanes);
                // 相手の行の中ほどに中心を置く。線が水平に近くなる。
                result[_nodes[hub].Key] = (1, row + (rows - 1) / 2);
                for (int i = 0; i < outer[hub].Count; i++)
                {
                    result[_nodes[outer[hub][i]].Key] = (2 + i % lanes, row + i / lanes);
                }
                row += rows;
            }
            // 線のない外部の箱は下に並べる。
            for (int i = 0; i < looseOuter.Length; i++)
            {
                result[_nodes[looseOuter[i]].Key] = (2 + i % lanes, row + i / lanes);
            }
            return new(result, 2 + lanes, result.Count == 0 ? 0 : result.Values.Max(place => place.Slot) + 1);
        }

        /// @brief 置き場所の中心から見て、他の中心が上（負）と下（正）のどちらに多いか。
        private int Lean(int satellite, int home)
        {
            int lean = 0;
            foreach (int hub in _hubsOf[satellite])
            {
                lean += Math.Sign(_position[hub] - _position[home]);
            }
            return Math.Sign(lean);
        }
    }
}
