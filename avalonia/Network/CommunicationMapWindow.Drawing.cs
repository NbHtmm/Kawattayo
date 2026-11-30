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
        AddAt(new Point(26, 2), Hint("この PC"));
        if (graph.Nodes.Any(n => n.Key.StartsWith("remote:", StringComparison.Ordinal)))
        {
            AddAt(new Point(618, 2), Hint("外部の通信相手"));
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
        IBrush color = ProtocolBrush(edge.Protocol);
        bool selected = _selected == edge.Key;
        // 選択した配線に外枠を付けても、元のプロトコル色は上に残す。
        if (selected)
        {
            _canvas.Children.Add(new Polyline { Points = path, Stroke = MapBrush(SelectionColor),
                StrokeThickness = 6, Opacity = 0.45, IsHitTestVisible = false });
        }
        var stroke = new Polyline { Points = path, Stroke = color, StrokeThickness = selected ? 2.8 : 2,
            IsHitTestVisible = false };
        // UDPは破線も使い、選択色やテーマに関係なくTCPと区別する。
        if (edge.Protocol == "UDP")
        {
            stroke.StrokeDashArray = new Avalonia.Collections.AvaloniaList<double>(4, 2);
        }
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
        label.Foreground = MapBrush(TcpColor);
        AddAt(new Point(near.X > pin.X ? pin.X + 10 : pin.X - 18, pin.Y - 18), label);
    }

    private void DrawNode(MapNode node, MapBox box)
    {
        var name = SectionTitle(node.Name);
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        name.TextWrapping = TextWrapping.NoWrap;
        var button = new Button
        {
            Width = box.Width, Height = box.Height, Padding = new Thickness(14, 5),
            HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Center,
            CornerRadius = new CornerRadius(10),
            Background = MapBrush(_selected == node.Key ? SelectedSurface : node.Process is null ? RemoteSurface : Surface),
            BorderBrush = MapBrush(_selected == node.Key ? SelectionColor : Divider), BorderThickness = new Thickness(1.5),
            Content = new StackPanel { Spacing = 5,
                Children = { Hint(node.Process is null ? "ネットワーク" : "ローカルプロセス"), name, Hint(node.Process is { } p ? $"PID {p.Pid}  /  ポート {node.Pins.Length}" : $"ポート {node.Pins.Length}") } }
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
            IBrush color = ProtocolBrush(pin.Protocol);
            var dot = new Button
            {
                Width = 12, Height = 12, Padding = new Thickness(0),
                CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(2),
                BorderBrush = color, Background = MapBrush(_selected == key ? SelectionColor : CanvasSurface)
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
            _details.Children.Add(Hint("箱・ピン・線を選ぶと、接続先やポートの詳細が表示されます。"));
            return;
        }
        _details.Children.Add(SectionTitle(node.Name));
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
        _details.Children.Add(new TextBlock { Text = edge.Protocol, FontWeight = FontWeight.SemiBold, Foreground = ProtocolBrush(edge.Protocol) });
        var left = graph.Nodes.First(n => n.Key == edge.LeftNode);
        var right = graph.Nodes.First(n => n.Key == edge.RightNode);
        string arrow = edge.Data switch
        {
            MapDataDirection.ToRight => " → ",
            MapDataDirection.ToLeft => " ← ",
            MapDataDirection.ToLeft | MapDataDirection.ToRight => " ↔ ",
            _ => " ─ "
        };
        _details.Children.Add(SectionTitle(left.Name + arrow + right.Name));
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
