using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Controls.Shapes;

namespace ShareFileWatch;

internal sealed partial class CommunicationMapWindow
{
    private static readonly IBrush TcpBrush = new SolidColorBrush(Color.Parse("#267ED0"));
    private static readonly IBrush UdpBrush = new SolidColorBrush(Color.Parse("#D28116"));
    private static readonly IBrush SelectionBrush = new SolidColorBrush(Color.Parse("#E09820"));

    private void DrawGraph(MapGraph graph, bool reset)
    {
        var drawing = CommunicationRoutes.Route(graph, _layout.Place(graph, reset));
        _canvas.Children.Clear();
        _canvas.Width = drawing.Width;
        _canvas.Height = drawing.Height;
        if (graph.Nodes.Length == 0)
        {
            AddAt(new Point(25, 40), Label("左の一覧からプロセスを選択してください。"));
            return;
        }
        AddAt(new Point(26, 1), Label("このPC"));
        if (graph.Nodes.Any(n => n.Key.StartsWith("remote:", StringComparison.Ordinal)))
        {
            AddAt(new Point(618, 1), Label("外部"));
        }
        foreach (var edge in graph.Edges)
        {
            DrawEdge(edge, drawing.Routes[edge.Key]);
        }
        foreach (var node in graph.Nodes)
        {
            DrawNode(node, drawing.Boxes[node.Key]);
        }
    }

    private void DrawEdge(MapEdge edge, MapPoint[] points)
    {
        Point[] path = points.Select(p => new Point(p.X, p.Y)).ToArray();
        IBrush color = _selected == edge.Key ? SelectionBrush : edge.Protocol == "UDP" ? UdpBrush : TcpBrush;
        var stroke = new Polyline { Points = path, Stroke = color, StrokeThickness = _selected == edge.Key ? 3 : 2,
            IsHitTestVisible = false };
        _canvas.Children.Add(stroke);
        // 目に見える線より広い当たり判定にして、細い線でも選択できるようにする。
        var hit = new Polyline { Points = path, Stroke = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)), StrokeThickness = 12 };
        hit.PointerPressed += (_, args) =>
        {
            if (args.GetCurrentPoint(hit).Properties.IsLeftButtonPressed)
            {
                Select(edge.Key);
                args.Handled = true;
            }
        };
        ToolTip.SetTip(hit, edge.LeftPin + " / " + edge.RightPin);
        _canvas.Children.Add(hit);
        if ((edge.Data & MapDataDirection.ToRight) != 0)
        {
            DrawArrow(path[^1], path[^2], color);
        }
        if ((edge.Data & MapDataDirection.ToLeft) != 0)
        {
            DrawArrow(path[0], path[1], color);
        }
        if (edge.Server != MapServer.Unknown)
        {
            AddRole(path[0], path[1], edge.Server == MapServer.Left ? "S" : "C");
            AddRole(path[^1], path[^2], edge.Server == MapServer.Right ? "S" : "C");
        }
    }

    private void DrawArrow(Point tip, Point from, IBrush brush)
    {
        int sign = tip.X > from.X ? 1 : -1;
        double x = tip.X - sign * 6;
        _canvas.Children.Add(new Polygon
        {
            Points = new[] { new Point(x, tip.Y), new Point(x - sign * 8, tip.Y - 4), new Point(x - sign * 8, tip.Y + 4) },
            Fill = brush, IsHitTestVisible = false
        });
    }

    private void AddRole(Point pin, Point near, string text)
    {
        var label = Label(text);
        label.IsHitTestVisible = false;
        label.FontSize = 11;
        AddAt(new Point(near.X > pin.X ? near.X : near.X - 8, pin.Y - 14), label);
    }

    private void DrawNode(MapNode node, MapBox box)
    {
        var name = Label(node.Name);
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        name.TextWrapping = TextWrapping.NoWrap;
        var button = new Button
        {
            Width = box.Width, Height = box.Height, Padding = new Thickness(14, 5),
            HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Center,
            BorderBrush = _selected == node.Key ? SelectionBrush : TcpBrush, BorderThickness = new Thickness(1.5),
            Content = new StackPanel { Spacing = 5,
                Children = { name, Label(node.Process is { } p ? $"PID {p.Pid} · 通信口 {node.Pins.Length}" : $"通信口 {node.Pins.Length}") } }
        };
        AutomationProperties.SetName(button, node.Name);
        ToolTip.SetTip(button, node.Process?.Path ?? node.Name);
        button.Click += (_, _) => Select(node.Key);
        if (node.Process?.Path is { } path)
        {
            button.AddHandler(PointerPressedEvent, async (_, e) =>
            {
                if ((e.KeyModifiers & KeyModifiers.Control) != 0 && e.GetCurrentPoint(button).Properties.IsLeftButtonPressed)
                {
                    e.Handled = true;
                    await DragProcess(e, path);
                }
            }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        }
        AddAt(new Point(box.X, box.Y), button);
        foreach (var pin in node.Pins)
        {
            var position = box.Pins[pin.Key];
            string key = PinSelection(node, pin);
            IBrush color = pin.Protocol == "UDP" ? UdpBrush : TcpBrush;
            var dot = new Button
            {
                Width = 12, Height = 12, Padding = new Thickness(0),
                CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(2),
                BorderBrush = color, Background = _selected == key ? SelectionBrush : Brushes.Transparent
            };
            ToolTip.SetTip(dot, $"{PinText(node, pin)} · {pin.Status}");
            if (node.Pins.Length <= 8 && AliasKey(node, pin) is { } aliasKey &&
                _preferences.Aliases.TryGetValue(aliasKey, out var alias))
            {
                var caption = Label(alias);
                caption.FontSize = 10;
                caption.MaxWidth = 58;
                caption.TextWrapping = TextWrapping.NoWrap;
                caption.TextTrimming = TextTrimming.CharacterEllipsis;
                caption.IsHitTestVisible = false;
                AddAt(new Point(position.Point.X + (position.Right ? 8 : -64), position.Point.Y - 16), caption);
            }
            AutomationProperties.SetName(dot, PinText(node, pin));
            dot.Click += (_, _) => Select(key);
            AddAt(new Point(position.Point.X - 6, position.Point.Y - 6), dot);
        }
    }

    private void AddAt(Point p, Control control)
    {
        Canvas.SetLeft(control, p.X);
        Canvas.SetTop(control, p.Y);
        _canvas.Children.Add(control);
    }

    private static string PinSelection(MapNode node, MapPin pin) => node.Key + "/" + pin.Key;

    private void Select(string key)
    {
        _selected = key;
        RefreshTimeline();
        if (_graph is { } graph)
        {
            DrawGraph(graph, false);
        }
        ShowSelection();
    }

    private void ShowSelection()
    {
        _details.Children.Clear();
        if (_graph is not { } graph)
        {
            return;
        }
        var edge = graph.Edges.FirstOrDefault(e => e.Key == _selected);
        if (edge is not null)
        {
            ShowEdge(graph, edge);
            return;
        }
        var node = graph.Nodes.FirstOrDefault(n => n.Key == _selected ||
            _selected?.StartsWith(n.Key + "/", StringComparison.Ordinal) == true);
        if (node is null)
        {
            _details.Children.Add(Label("箱・ピン・線を選ぶと詳細を表示"));
            return;
        }
        _details.Children.Add(Label(node.Name));
        if (node.Process is { } process)
        {
            _details.Children.Add(Label($"PID {process.Pid}"));
            _details.Children.Add(new SelectableTextBlock { Text = process.Path ?? "実行パスを取得できません", TextWrapping = TextWrapping.Wrap });
            if (process.Path is { } path && SelectedGroup is { } group)
            {
                bool member = _preferences.Groups[group].Contains(path, StringComparer.OrdinalIgnoreCase);
                _details.Children.Add(ActionButton(member ? "表示セットから外す" : "表示セットに追加", () => UpdateGroup(path, member)));
            }
        }
        foreach (var pin in node.Pins)
        {
            string key = PinSelection(node, pin);
            var item = ActionButton(PinText(node, pin) + (key == _selected ? "  ✓" : ""), () => Select(key));
            _details.Children.Add(item);
            if (key == _selected)
            {
                _details.Children.Add(Label(pin.Status));
                AddAliasEditor(node, pin);
                foreach (var link in graph.Edges.Where(e => (e.LeftNode == node.Key && e.LeftPin == pin.Key) ||
                             (e.RightNode == node.Key && e.RightPin == pin.Key)))
                {
                    string peer = link.LeftNode == node.Key ? link.RightPin : link.LeftPin;
                    _details.Children.Add(ActionButton(peer, () => Select(link.Key)));
                }
            }
        }
    }

    private void ShowEdge(MapGraph graph, MapEdge edge)
    {
        _details.Children.Add(Label("選択した通信 · " + edge.Protocol));
        var left = graph.Nodes.First(n => n.Key == edge.LeftNode);
        var right = graph.Nodes.First(n => n.Key == edge.RightNode);
        string arrow = edge.Data switch
        {
            MapDataDirection.ToRight => " → ",
            MapDataDirection.ToLeft => " ← ",
            MapDataDirection.ToLeft | MapDataDirection.ToRight => " ↔ ",
            _ => " ─ "
        };
        _details.Children.Add(Label(left.Name + arrow + right.Name));
        _details.Children.Add(new SelectableTextBlock { Text = edge.LeftPin + "\n" + edge.RightPin, TextWrapping = TextWrapping.Wrap });
        if (edge.Server != MapServer.Unknown)
        {
            var server = edge.Server == MapServer.Left ? left : right;
            var client = edge.Server == MapServer.Left ? right : left;
            _details.Children.Add(Label($"サーバー（推定）: {server.Name}"));
            _details.Children.Add(Label($"クライアント（推定）: {client.Name}"));
        }
        _details.Children.Add(Label(edge.Data == MapDataDirection.None ? "データの送受信方向は未観測" :
            "矢印は直近の観測窓でデータが確認できた向きです。"));
        AddRecordingControls(left, right, edge);
    }
}
