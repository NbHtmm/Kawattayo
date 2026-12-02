using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Media;

namespace ShareFileWatch;

/// @brief 記録内の接続だけを描画する。現在のライブ通信マップとは独立。
internal sealed class MapReplayGraphView : Canvas
{
    private const int Limit = 60;
    private static readonly IBrush Ordinary = new SolidColorBrush(Color.Parse("#718AA6"));
    private static readonly IBrush Highlight = new SolidColorBrush(Color.Parse("#FFCA55"));
    private readonly Dictionary<string, (string Key, Avalonia.Controls.Shapes.Path Stroke)> _visible = new(StringComparer.Ordinal);
    private Dictionary<string, MapReplayRow> _flows = new(StringComparer.Ordinal);
    private string? _selected;
    private string[] _baseFlows = [];
    internal event Action<string>? FlowClicked;
    internal int TotalFlows => _flows.Count;
    internal int VisibleFlows => _visible.Count;

    internal MapReplayGraphView()
    {
        Width = 900;
        Height = 360;
        Background = new SolidColorBrush(Color.Parse("#142033"));
    }

    internal void SetRows(IEnumerable<MapReplayRow> rows)
    {
        _flows = rows.Where(row => row.FlowKey.Length != 0)
            .GroupBy(row => row.FlowKey)
            .OrderByDescending(group => group.Count())
            .ThenBy(group => group.Key, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        _baseFlows = _flows.Keys.Take(Limit).ToArray();
        _selected = null;
        Rebuild();
    }

    internal void ShowFlow(string? key)
    {
        if (_selected == key) return;
        if (_selected is { } previous && _visible.TryGetValue(previous, out var old))
        {
            old.Stroke.Stroke = Ordinary;
            old.Stroke.StrokeThickness = 1.5;
            SetZ(old.Stroke, 0);
        }
        _selected = key;
        if (key is null || !_flows.ContainsKey(key)) return;
        if (!_visible.TryGetValue(key, out _))
        {
            Rebuild();
            return;
        }
        Emphasize(key);
    }

    private void Emphasize(string key)
    {
        if (!_visible.TryGetValue(key, out var match)) return;
        match.Stroke.Stroke = Highlight;
        match.Stroke.StrokeThickness = 3.5;
        SetZ(match.Stroke, 2);
    }

    private void Rebuild()
    {
        Children.Clear();
        _visible.Clear();
        var visible = _baseFlows.Select(key => _flows[key]).ToList();
        if (_selected is { } selected && _flows.TryGetValue(selected, out var current) && !_baseFlows.Contains(selected, StringComparer.Ordinal))
        {
            if (visible.Count == Limit) visible.RemoveAt(visible.Count - 1);
            visible.Add(current);
        }
        if (visible.Count == 0)
        {
            Height = 360;
            var empty = new TextBlock { Text = "接続線を描画できるパケットがありません。", Foreground = Brushes.White, Margin = new(16) };
            Children.Add(empty);
            return;
        }

        var nodes = visible.SelectMany(row => new[]
            {
                (Key: row.SourceKey, Label: row.SourceLabel),
                (Key: row.DestinationKey, Label: row.DestinationLabel)
            }).DistinctBy(item => item.Key).ToArray();
        var left = nodes.Where(item => item.Key.StartsWith("process:", StringComparison.Ordinal)).ToList();
        var right = nodes.Where(item => !item.Key.StartsWith("process:", StringComparison.Ordinal)).ToList();
        // IPしかない記録では、両列に箱を振り分ける。
        if (left.Count == 0 || right.Count == 0)
        {
            left = nodes.Where((_, index) => index % 2 == 0).ToList();
            right = nodes.Where((_, index) => index % 2 != 0).ToList();
        }
        Height = Math.Max(340, 50 + 58 * Math.Max(left.Count, right.Count));
        var positions = new Dictionary<string, Point>(StringComparer.Ordinal);
        AddNodes(left, 230, 33);
        AddNodes(right, 670, 33);

        var pairCounts = new Dictionary<(string, string), int>();
        foreach (var row in visible)
        {
            Point a = positions[row.SourceKey];
            Point b = positions[row.DestinationKey];
            string x = row.SourceKey;
            string y = row.DestinationKey;
            if (string.CompareOrdinal(x, y) > 0) (x, y) = (y, x);
            pairCounts.TryGetValue((x, y), out int order);
            pairCounts[(x, y)] = order + 1;
            var curve = MakeCurve(a, b, order);
            var line = new Avalonia.Controls.Shapes.Path { Data = curve, Stroke = Ordinary, StrokeThickness = 1.5, IsHitTestVisible = false };
            var hit = new Avalonia.Controls.Shapes.Path { Data = curve, Stroke = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)), StrokeThickness = 9, Cursor = new(StandardCursorType.Hand) };
            string key = row.FlowKey;
            string endpoints = $"{row.Packet.Protocol}  {row.Packet.Source} ↔ {row.Packet.Destination}";
            ToolTip.SetTip(hit, endpoints);
            hit.PointerPressed += (_, e) =>
            {
                if (!e.GetCurrentPoint(hit).Properties.IsLeftButtonPressed) return;
                e.Handled = true;
                FlowClicked?.Invoke(key);
            };
            SetZ(hit, 1);
            Children.Add(line);
            Children.Add(hit);
            _visible.Add(key, (key, line));
        }
        if (_selected is not null) Emphasize(_selected);

        void AddNodes(List<(string Key, string Label)> items, double x, double firstY)
        {
            for (int i = 0; i < items.Count; i++)
            {
                var item = items[i];
                double y = firstY + i * 58;
                positions[item.Key] = new(x, y + 17);
                var box = new Border
                {
                    Width = 190, Height = 34, CornerRadius = new(5), Padding = new(8, 0),
                    Background = new SolidColorBrush(Color.Parse("#21344D")),
                    BorderBrush = new SolidColorBrush(Color.Parse("#59728D")), BorderThickness = new(1),
                    Child = new TextBlock { Text = item.Label, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                        TextTrimming = TextTrimming.CharacterEllipsis, Foreground = Brushes.White }
                };
                ToolTip.SetTip(box, item.Label);
                SetLeft(box, x - 95);
                SetTop(box, y);
                SetZ(box, 3);
                Children.Add(box);
            }
        }
    }

    private static void SetZ(Control control, int index) => control.ZIndex = index;

    private static StreamGeometry MakeCurve(Point a, Point b, int parallel)
    {
        bool left = a.X < 450;
        bool sameLane = a.X == b.X;
        double signA = left ? 1 : -1;
        double signB = b.X < 450 ? 1 : -1;
        double offset = parallel == 0 ? 0 : (parallel % 2 == 0 ? -1 : 1) * Math.Min(112, 10 * ((parallel + 1) / 2));
        Point start = new(a.X + signA * 95, a.Y);
        Point end = new(b.X + signB * 95, b.Y);
        var graph = new StreamGeometry();
        using var path = graph.Open();
        path.BeginFigure(start, false);
        if (a == b)
        {
            double reach = 45 + Math.Min(90, parallel * 9);
            end = new(end.X, end.Y + 11);
            path.CubicBezierTo(new(start.X + signA * reach, start.Y - 28), new(end.X + signA * reach, end.Y + 27), end);
        }
        else if (sameLane)
        {
            double bend = 77 + offset * 0.55;
            path.CubicBezierTo(new(start.X + signA * bend, start.Y), new(end.X + signB * bend, end.Y), end);
        }
        else
            path.CubicBezierTo(new(start.X + signA * 95, start.Y + offset), new(end.X + signB * 95, end.Y + offset), end);
        path.EndFigure(false);
        return graph;
    }
}
