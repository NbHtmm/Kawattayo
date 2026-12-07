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
        var arrangement = CurrentSetLayout;
        if (reset)
        {
            _temporaryPositions.Clear();
            _temporarySizes.Clear();
            _temporaryBoundary = null;
        }
        var positions = new Dictionary<string, MapPoint>(StringComparer.Ordinal);
        var sizes = new Dictionary<string, MapBoxSize>(StringComparer.Ordinal);
        if (arrangement is not null)
        {
            var nodeByPlacement = _placementKeys.ToDictionary(pair => pair.Value, pair => pair.Key, StringComparer.OrdinalIgnoreCase);
            foreach (var (key, position) in arrangement.Positions)
                if (nodeByPlacement.TryGetValue(key, out var node)) positions.Add(node, position);
            foreach (var (key, size) in arrangement.Sizes)
                if (nodeByPlacement.TryGetValue(key, out var node)) sizes[node] = size;
        }
        foreach (var node in graph.Nodes)
        {
            if (_temporaryPositions.TryGetValue(node.Key, out var shifted)) positions.TryAdd(node.Key, shifted);
            if (_temporarySizes.TryGetValue(node.Key, out var resized)) sizes.TryAdd(node.Key, resized);
        }
        int? boundary = arrangement?.Boundary ?? _preferences.MapBoundary;
        if (_temporaryBoundary is int expanded) boundary = Math.Max(boundary ?? _lastDrawing?.ExternalZoneStart ?? 0, expanded);
        DrawMapDrawing(graph, RouteTopology(graph, _layout, reset, boundary, positions, sizes));
    }

    private MapDrawing RouteTopology(MapGraph graph, CommunicationMapLayout layout, bool reset, int? boundary,
        Dictionary<string, MapPoint>? positions, Dictionary<string, MapBoxSize>? sizes)
    {
        sizes ??= new(StringComparer.Ordinal);
        var ports = MapPortPresentation.Create(graph, _bundles, keepSelfPins: _showingReplay);
        foreach (var node in ports.Diagram.Nodes)
        {
            int summaries = (ports.Inactive(node.Key).Any() ? 1 : 0) + (ports.SelfOnly(node.Key).Any() ? 1 : 0);
            // 件数表示を2行追加する場合も、名前とPIDを押しつぶさない。
            if (summaries == 0)
            {
                continue;
            }
            var size = sizes.GetValueOrDefault(node.Key, new MapBoxSize(138, 60));
            sizes[node.Key] = new(Math.Max(size.Width, 208), Math.Max(size.Height, 72 + 14 * summaries));
        }
        var normal = WithoutSelfLinks(ports.Diagram);
        var places = layout.Place(normal, reset);
        return CommunicationRoutes.Route(normal, places, _preferences.Display.PreferStraightLinks,
            boundary, positions, _preferences.Display.StraightOnly, sizes, layout.Shape);
    }

    private void DrawMapDrawing(MapGraph graph, MapDrawing drawing, bool boundaryPreview = false)
    {
        // ドラッグ中に表示を差し替えてよいのは、開始時の図を使う境界プレビューだけ。
        if (MapGestureIsActive && !boundaryPreview)
        {
            return;
        }
        _lastDrawing = drawing;
        _lastDrawnGraph = graph;
        _selectedBoxes.IntersectWith(drawing.Boxes.Keys);
        var ports = MapPortPresentation.Create(graph, _bundles, keepSelfPins: _showingReplay);
        _canvas.Children.Clear();
        _displayRoutes.Clear();
        _edgeHits.Clear();
        _selfPins.Clear();
        if (graph.Nodes.Length == 0) _selfOverlay.Children.Clear();
        UpdateScopeLayout(drawing.ExternalZoneStart);
        _canvas.Width = drawing.Width;
        _canvas.Height = drawing.Height;
        if (graph.Nodes.Length == 0)
        {
            AddAt(new Point(25, 40), Label(_showingReplay ? "この時点までに描画できる接続はありません。" : "左の一覧からプロセスを選択してください。"));
            UpdateTraceOverlay();
            return;
        }
        if (_showingReplay)
        {
            DrawReplayDeviceFrames(graph, drawing);
        }
        bool focused = !_showingReplay && graph.Edges.Any(IsHighlighted);
        var routes = _preferences.Display.StraightOnly
            ? drawing.Routes.ToDictionary(p => p.Key, p => new MapDisplayRoute(p.Value, []), StringComparer.Ordinal)
            : MapLineBridges.Decorate(drawing);
        var normalEdges = graph.Edges.Where(e => e.LeftNode != e.RightNode).ToArray();
        var orderedEdges = normalEdges.Where(e => routes.ContainsKey(e.Key)).OrderBy(IsHighlighted).ToArray();
        if (orderedEdges.Length < normalEdges.Length)
            AddAt(new Point(25, drawing.Height - 26), Hint($"配線できない接続: {normalEdges.Length - orderedEdges.Length} 件"));
        foreach (var edge in orderedEdges)
        {
            var path = routes[edge.Key];
            _displayRoutes.Add(edge.Key, path.Points);
            DrawEdge(graph, edge, path.Points, drawing.Routes[edge.Key], focused && !IsHighlighted(edge));
        }
        // アーチが選択順で変化しないよう、すべての通常線を描いた後で重ねる。
        foreach (var edge in orderedEdges)
        {
            foreach (var bridge in routes[edge.Key].Bridges)
            {
                Point[] curve = ToCanvasPoints(bridge);
                string background = ShowExternalZone && bridge[0].X >= drawing.ExternalZoneStart
                    ? RemoteZone : LocalZone;
                AddEdgeStroke(curve, MapBrush(background), 8);
                DrawEdgeStroke(edge, curve, focused && !IsHighlighted(edge));
                AddEdgeHit(graph, edge, curve);
            }
        }
        BuildSelfPinGeometry(graph, drawing);
        if (_showingReplay)
        {
            _replayHighlight.Width = drawing.Width;
            _replayHighlight.Height = drawing.Height;
            _canvas.Children.Add(_replayHighlight);
            PaintReplayHighlight();
        }
        _canvas.Children.Add(_selfOverlay);
        foreach (var node in ports.Diagram.Nodes)
        {
            DrawNode(node, drawing.Boxes[node.Key], ports, graph.Omitted != 0);
        }
        RefreshSelfWireActivity(graph);
        UpdateTraceOverlay();
    }

    private static bool IsExternalKey(string key) => key.StartsWith("remote:", StringComparison.OrdinalIgnoreCase);
    private static bool IsExternal(MapNode node) => IsExternalKey(node.Key);
    /// @brief 見た目で別ホストとして示す箱。ライブの外部の箱に加え、再生で記録した PC の外と判断した端点も含む。
    private static bool LooksExternal(MapNode node) => IsExternal(node) || node.ReplayExternal;

    private static string NodeScope(MapNode node) => node.MissingPath is not null ? "未検出・表示セットに登録済み" :
        node.Historical ? "以前に検出・現在は未確認" : IsExternal(node) ? "別ホスト" :
        node.ReplayExternal ? "別ホスト（記録した PC の外）" :
        node.Process is null ? "この PC・プロセス不明" : "この PC・プロセス";

    private static Point[] ToCanvasPoints(MapPoint[] points) => points.Select(p => new Point(p.X, p.Y)).ToArray();

    private void AddEdgeStroke(Point[] path, IBrush brush, double width, double opacity = 1, Canvas? target = null) =>
        (target ?? _canvas).Children.Add(new Polyline { Points = path, Stroke = brush, StrokeThickness = width,
            StrokeJoin = PenLineJoin.Round, Opacity = opacity, IsHitTestVisible = false });

    private IBrush DrawEdgeStroke(MapEdge edge, Point[] path, bool dimmed)
    {
        IBrush color = edge.IsIdle ? MapBrush(Muted) : ProtocolBrush(edge.Protocol);
        if (dimmed && color is ISolidColorBrush brush)
        {
            color = new SolidColorBrush(brush.Color, 0.38);
        }
        bool selected = IsLineSelected(edge.Key);
        // 選択した配線に外枠を付けても、元のプロトコル色は上に残す。
        if (selected)
        {
            AddEdgeStroke(path, MapBrush(SelectionColor), 6, 0.45);
        }
        AddEdgeStroke(path, color, selected ? 3 : 2.35);
        return color;
    }

    private void AddEdgeHit(MapGraph graph, MapEdge edge, Point[] path)
    {
        // 目に見える線より広い当たり判定にして、細い線でも選択できるようにする。
        var hit = new Polyline { Points = path, Stroke = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)), StrokeThickness = 12 };
        hit.PointerPressed += (_, args) =>
        {
            if (args.GetCurrentPoint(hit).Properties.IsLeftButtonPressed)
            {
                if (_showingReplay) _packetReplay.ShowNearestPacket(edge.Key);
                else Select(edge.Key, args.KeyModifiers.HasFlag(KeyModifiers.Control));
                args.Handled = true;
            }
        };
        ToolTip.SetTip(hit, EdgeEndpoints(graph, edge) + "\n" + (_showingReplay ? "記録したパケットへ移動" : EdgeActivity(edge)));
        hit.ContextRequested += (_, e) =>
        {
            OpenLineActions(hit, graph, edge);
            e.Handled = true;
        };
        _edgeHits.Add(hit, edge.Key);
        _canvas.Children.Add(hit);
    }

    private void DrawEdge(MapGraph graph, MapEdge edge, MapPoint[] points, MapPoint[] original, bool dimmed)
    {
        var path = ToCanvasPoints(points);
        var color = DrawEdgeStroke(edge, path, dimmed);
        AddEdgeHit(graph, edge, path);
        if (_showingReplay) return; // 再生では選択中の1本だけに矢印を重ねる。
        // 矢印と役割はアーチではなく、元のピンから出る方向に揃える。
        path = ToCanvasPoints(original);
        if ((edge.Data & MapDataDirection.ToRight) != 0)
        {
            DrawArrow(path[^1], path[^2], color);
        }
        if ((edge.Data & MapDataDirection.ToLeft) != 0)
        {
            DrawArrow(path[0], path[1], color);
        }
        if (_preferences.Display.ShowRoles && !edge.IsIdle && edge.Server != MapServer.Unknown)
        {
            AddRole(path[0], path[1], edge.Server == MapServer.Left ? "S" : "C");
            AddRole(path[^1], path[^2], edge.Server == MapServer.Right ? "S" : "C");
        }
    }

    private void DrawArrow(Point tip, Point from, IBrush brush, Canvas? target = null)
    {
        var delta = tip - from;
        var length = Math.Sqrt(delta.X * delta.X + delta.Y * delta.Y);
        if (length < 1)
        {
            return;
        }
        var forward = new Vector(delta.X / length, delta.Y / length);
        var sideways = new Vector(-forward.Y, forward.X);
        var head = tip - forward * 6;
        var tail = head - forward * 8;
        (target ?? _canvas).Children.Add(new Polygon
        {
            Points = new[] { head, tail + sideways * 4, tail - sideways * 4 },
            Fill = brush, IsHitTestVisible = false
        });
    }

    private void AddRole(Point pin, Point near, string text)
    {
        var label = Label(text);
        label.IsHitTestVisible = false;
        label.FontSize = 11;
        label.Foreground = MapBrush(TcpColor);
        var difference = near - pin;
        var offset = Math.Abs(difference.Y) > Math.Abs(difference.X)
            ? new Vector(9, difference.Y > 0 ? 6 : -18) : new Vector(difference.X > 0 ? 10 : -18, -18);
        AddAt(pin + offset, label);
    }

    private void DrawNode(MapNode node, MapBox box, MapPortPresentation ports, bool hasOmissions)
    {
        string displayName = _showingReplay && node.Process is not null ? node.Name : NodeDisplayName(node);
        string? mockName = !_showingReplay && node.Process is { } owner ? _mockEditor?.MockName(owner) : null;
        var name = SectionTitle(mockName is null ? displayName : "模擬 · " + mockName);
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        name.TextWrapping = TextWrapping.NoWrap;
        // 同じ EXE の複数起動を区別するため、PID は名前と別の行に表示する。
        string label = displayName;
        Control content = name;
        if (node.MissingPath is not null)
        {
            label += "（未検出）";
            content = new StackPanel { Spacing = 2, Children = { name, Hint("未検出") } };
        }
        else if (node.Process is { } process)
        {
            string pid = $"PID {process.Pid}";
            label = $"{displayName} / {pid}";
            var processId = Hint(pid);
            processId.FontSize = 12;
            processId.TextWrapping = TextWrapping.NoWrap;
            content = new StackPanel { Spacing = 2, Children = { name, processId } };
        }
        var summaries = new[]
        {
            MakePortSummary(ports.Inactive(node.Key), hasOmissions ? "線未表示" : "未接続・未観測",
                "MapInactivePortSummary", "図に対応する通信線がないポートです。"),
            MakePortSummary(ports.SelfOnly(node.Key), "自己通信のみ", "MapSelfPortSummary",
                "同じプロセス内だけで通信するポートです。箱を選ぶと詳細を確認できます。")
        }.OfType<TextBlock>().ToArray();
        // ピンを増やさず、プロトコル別の件数を箱の中に表示する。
        if (summaries.Length != 0)
        {
            var stack = content as StackPanel ?? new StackPanel { Spacing = 2, Children = { content } };
            stack.Children.AddRange(summaries);
            content = stack;
        }
        var button = new Button
        {
            Width = box.Width, Height = box.Height, Padding = new Thickness(10, 4),
            HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Center,
            CornerRadius = new CornerRadius(10),
            Background = MapBrush(_selected == node.Key ? SelectedSurface : LooksExternal(node) ? RemoteSurface : LocalNodeSurface),
            BorderBrush = MapBrush(_selected == node.Key ? SelectionColor : LooksExternal(node) ? RemoteNodeBorder : LocalNodeBorder),
            BorderThickness = new Thickness(_selected == node.Key ? 2 : 1.5),
            Content = content
        };
        if (node.MissingPath is not null)
        {
            button.Opacity = .7;
            button.Background = MapBrush(CanvasSurface);
            button.BorderBrush = MapBrush(Muted);
            name.Foreground = MapBrush(Muted);

        }
        else if (node.Historical)
        {
            button.Background = MapBrush(CanvasSurface);
            button.BorderBrush = MapBrush(Muted);
            name.Foreground = MapBrush(Muted);
            label += "（以前に検出）";
        }
        ApplyMockAppearance(button, node, name, ref label);
        if (_selectedBoxes.Contains(node.Key))
        {
            button.BorderThickness = new Thickness(3);
            button.BorderBrush = MapBrush(SelectionColor);
        }
        bool movable = !_preferencesBlocked;
        AutomationProperties.SetName(button, label);
        AutomationProperties.SetAutomationId(button, "MapTopologyNode");
        string tip = label;
        foreach (var summary in summaries)
        {
            tip += "\n" + summary.Text;
        }
        if (movable) tip += _placementKeys.ContainsKey(node.Key) ? "\nドラッグして配置を変更" : "\nドラッグして一時的に移動";
        ToolTip.SetTip(button, tip);
        button.Click += (_, _) =>
        {
            if (!_showingReplay)
            {
                Select(node.Key);
            }
        };
        if (movable) button.Cursor = new Cursor(StandardCursorType.SizeAll);
        var member = _showingReplay ? null : IsExternal(node) ? node.Key : node.Process?.Path;
        button.ContextRequested += (_, e) =>
        {
            OpenBoxActions(button, node, member);
            e.Handled = true;
        };
        if (movable || member is not null)
        {
            button.AddHandler(PointerPressedEvent, async (_, e) =>
            {
                if ((e.KeyModifiers & KeyModifiers.Control) != 0 && member is not null &&
                    e.GetCurrentPoint(button).Properties.IsLeftButtonPressed)
                {
                    e.Handled = true;
                    await DragProcess(e, member);
                }
                else if (movable)
                {
                    if (!TryStartBoxGroupMove(e, node.Key))
                    {
                        StartMapDrag(e, node.Key, new(box.X, box.Y), box.Width, box.Height);
                    }
                }
            }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        }
        AddAt(new Point(box.X, box.Y), button);
        if (movable && !_showingReplay) DrawResizeGrip(node, box);
        foreach (var pin in node.Pins)
        {
            if (!box.Pins.TryGetValue(pin.Key, out var position)) continue;
            string key = PinSelection(node, pin);
            IBrush color = ProtocolBrush(pin.Protocol);
            bool self = _selfPins.ContainsKey(key);
            var dot = new Button
            {
                Width = 12, Height = 12, Padding = new Thickness(0),
                CornerRadius = new CornerRadius(self ? 1 : 6), BorderThickness = new Thickness(2),
                BorderBrush = color, Background = MapBrush(_selected == key ? SelectionColor : CanvasSurface)
            };
            ToolTip.SetTip(dot, $"{PinText(node, pin)} · {pin.Status}" + (self ? " · 自プロセス内の通信" : ""));
            if (node.Pins.Length <= 8 && AliasKey(node, pin) is { } aliasKey &&
                _preferences.Aliases.TryGetValue(aliasKey, out var alias))
            {
                var caption = Label(alias);
                caption.FontSize = 10;
                caption.MaxWidth = PinCaptionWidth(box, position);
                caption.TextWrapping = TextWrapping.NoWrap;
                caption.TextTrimming = TextTrimming.CharacterEllipsis;
                caption.IsHitTestVisible = false;
                var offset = position.Side switch
                {
                    MapPinSide.Top => new Vector(-caption.MaxWidth / 2, -23),
                    MapPinSide.Bottom => new Vector(-caption.MaxWidth / 2, 8),
                    MapPinSide.Left => new Vector(-64, -8),
                    _ => new Vector(8, -8)
                };
                if (!position.Horizontal)
                {
                    caption.Width = caption.MaxWidth;
                    caption.TextAlignment = TextAlignment.Center;
                }
                AddAt(new Point(position.Point.X, position.Point.Y) + offset, caption);
            }
            AutomationProperties.SetName(dot, PinText(node, pin));
            AutomationProperties.SetAutomationId(dot, "MapTopologyPin");
            if (self) AutomationProperties.SetHelpText(dot, "自プロセス内の通信");
            dot.Click += (_, _) => Select(key);
            dot.ContextRequested += (_, e) =>
            {
                OpenPinActions(dot, node, pin);
                e.Handled = true;
            };
            AddAt(new Point(position.Point.X - 6, position.Point.Y - 6), dot);
        }
    }

    /// @brief 非表示ポートの件数を既存の箱に収まる短い書式で返す。
    private static TextBlock? MakePortSummary(IEnumerable<MapPin> pins, string title, string id, string help)
    {
        string counts = string.Join(" / ", pins.GroupBy(pin => pin.Protocol).OrderBy(group => group.Key)
            .Select(group => $"{group.Key} {group.Select(pin => pin.Endpoint.Port).Distinct().Count()}"));
        // 該当するポートがない分類は、空の行を表示しない。
        if (counts.Length == 0)
        {
            return null;
        }
        var summary = Hint($"{title}: {counts}");
        summary.FontSize = 11;
        summary.TextWrapping = TextWrapping.NoWrap;
        AutomationProperties.SetAutomationId(summary, id);
        ToolTip.SetTip(summary, help);
        return summary;
    }

    // 上下に並ぶ別名は隣のピンへ被せない。全文はツールチップとインスペクターに残る。
    private static double PinCaptionWidth(MapBox box, MapPinPlacement pin) =>
        pin.Horizontal ? 58 : Math.Min(58, box.Pins.Values
            .Where(other => other.Side == pin.Side && other.Point != pin.Point)
            .Select(other => Math.Abs(other.Point.X - pin.Point.X) - 4).DefaultIfEmpty(58).Min());

    /// @brief 線の相手両端に用途名と既知ポートを表示する。ラベルは識別キーには使わない。
    private string EdgeEndpoints(MapGraph graph, MapEdge edge)
    {
        var left = graph.Nodes.First(n => n.Key == edge.LeftNode);
        var right = graph.Nodes.First(n => n.Key == edge.RightNode);
        var members = _bundles.Members(edge);
        string Describe(MapEdge m) => PinText(left, left.Pins.First(p => p.Key == m.LeftPin)) + "  ─  " +
            PinText(right, right.Pins.First(p => p.Key == m.RightPin));
        return members.Count == 1 ? Describe(edge) :
            $"集約: {members.Count} 接続\n" + string.Join("\n", members.Select(Describe));
    }

    private void AddAt(Point p, Control control)
    {
        Canvas.SetLeft(control, p.X);
        Canvas.SetTop(control, p.Y);
        _canvas.Children.Add(control);
    }

    private static string PinSelection(MapNode node, MapPin pin) => node.Key + "/" + pin.Key;

    private readonly HashSet<string> _selectedLines = new(StringComparer.Ordinal);

    private bool IsLineSelected(string key) => _selected == key || _selectedLines.Contains(key);

    private bool IsHighlighted(MapEdge edge)
    {
        if (_showingReplay) return false;
        if (IsLineSelected(edge.Key) || edge.LeftNode == _selected || edge.RightNode == _selected) return true;
        if (_selected is null) return false;
        return _bundles.Members(edge).Any(member => _selected == member.LeftNode + "/" + member.LeftPin ||
            _selected == member.RightNode + "/" + member.RightPin);
    }

    private void Select(string? key, bool extend = false)
    {
        if (_showingReplay) return;
        _selectedBoxes.Clear();
        if (key is not null && extend && _graph?.Edges.Any(e => e.Key == key) == true)
        {
            if (_selected is { } primary && _graph.Edges.Any(e => e.Key == primary))
                _selectedLines.Add(primary);
            if (_selectedLines.Add(key))
                _selected = key;
            else
            {
                _selectedLines.Remove(key);
                _selected = _selectedLines.LastOrDefault();
            }
        }
        else
        {
            _selectedLines.Clear();
            _selected = key;
        }
        RefreshTimeline();
        if (_graph is { } graph && _lastDrawing is { } drawing)
        {
            // 選択色の変更では、箱の配置やピン・経路を再計算しない。
            DrawMapDrawing(graph, drawing);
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
        if (_selectedBoxes.Count > 0)
        {
            _details.Children.Add(SectionTitle($"箱を {_selectedBoxes.Count} 個選択中"));
            _details.Children.Add(Hint("選んだ箱をドラッグしてまとめて移動できます。空白クリックで解除します。"));
            return;
        }
        var lines = graph.Edges.Where(e => IsLineSelected(e.Key)).ToArray();
        if (lines.Length > 1)
        {
            _details.Children.Add(SectionTitle($"通信線を {lines.Length} 本選択中"));
            AddPacketCaptureAction(graph, lines);
            _details.Children.Add(Hint("Ctrl＋クリックで追加・解除できます。"));
            foreach (var line in lines)
                _details.Children.Add(new SelectableTextBlock { Text = EdgeEndpoints(graph, line), TextWrapping = TextWrapping.Wrap });
            return;
        }
        var edge = lines.FirstOrDefault();
        if (edge is not null)
        {
            ShowEdge(graph, edge);
            return;
        }
        var node = graph.Nodes.FirstOrDefault(n => n.Key == _selected ||
            _selected?.StartsWith(n.Key + "/", StringComparison.Ordinal) == true);
        if (node is null)
        {
            _details.Children.Add(Hint("箱・ピン・線を選ぶと詳細が表示されます。Ctrl＋クリックで線を複数選択できます。"));
            return;
        }
        _details.Children.Add(Hint(NodeScope(node)));
        _details.Children.Add(SectionTitle(NodeDisplayName(node)));
        if (node.MissingPath is { } missing)
        {
            _details.Children.Add(new SelectableTextBlock { Text = IsExternal(node) ? node.Name : missing, TextWrapping = TextWrapping.Wrap });
            _details.Children.Add(ActionButton("表示セットから外す", () => UpdateGroup(missing, remove: true)));
            return;
        }
        // 同一PCで所有プロセスが不明な場合も、IPをキーに名前を設定できる。
        if (HostNameKey(node) is { } hostKey)
        {
            _details.Children.Add(new SelectableTextBlock { Text = hostKey["remote:".Length..] });
            if (node.Key == _selected)
            {
                var rename = new Button { Content = "IP の表示名を変更", IsEnabled = !_preferencesBlocked };
                AutomationProperties.SetAutomationId(rename, "MapRenameHost");
                rename.Click += async (_, _) => await EditHostName(hostKey);
                _details.Children.Add(rename);
            }
            if (IsExternal(node) && SelectedGroup is { } hostGroup)
            {
                bool member = _preferences.Groups[hostGroup].Contains(node.Key, StringComparer.OrdinalIgnoreCase);
                _details.Children.Add(ActionButton(member ? "表示セットから外す" : "表示セットに追加", () => UpdateGroup(node.Key, member)));
            }
        }
        _details.Children.Add(Hint($"ポート数: {node.Pins.Length}"));
        if (node.Process is { } process)
        {
            _details.Children.Add(Label($"PID {process.Pid}"));
            _details.Children.Add(new SelectableTextBlock { Text = process.Path ?? "実行パスを取得できません", TextWrapping = TextWrapping.Wrap });
            if (node.Key == _selected && process.Path is not null)
            {
                var rename = new Button { Content = "EXE の表示名を変更", IsEnabled = !_preferencesBlocked };
                AutomationProperties.SetAutomationId(rename, "MapRenameProcess");
                rename.Click += async (_, _) => await EditProcessName(process);
                _details.Children.Add(rename);
            }
            if (node.Key == _selected && !node.Historical) AddProcessCaptureAction(process);
            if (process.Path is { } path && SelectedGroup is { } group)
            {
                bool member = _preferences.Groups[group].Contains(path, StringComparer.OrdinalIgnoreCase);
                _details.Children.Add(ActionButton(member ? "表示セットから外す" : "表示セットに追加", () => UpdateGroup(path, member)));
            }
        }
        var ports = MapPortPresentation.Create(graph, _bundles);
        var inactive = ports.Inactive(node.Key).Select(pin => pin.Key).ToHashSet(StringComparer.Ordinal);
        var selfOnly = ports.SelfOnly(node.Key).Select(pin => pin.Key).ToHashSet(StringComparer.Ordinal);
        var hidden = new StackPanel { Spacing = 4 };
        var selfGroup = new StackPanel { Spacing = 4 };
        foreach (var pin in node.Pins.OrderBy(p => p.Protocol).ThenBy(p => p.Endpoint.Port))
        {
            var panel = inactive.Contains(pin.Key) ? hidden : selfOnly.Contains(pin.Key) ? selfGroup : _details;
            string key = PinSelection(node, pin);
            var item = ActionButton(PinText(node, pin) + (key == _selected ? "  ✓" : ""), () => Select(key));
            panel.Children.Add(item);
            if (key == _selected)
            {
                _details.Children.Add(Label(pin.Status));
                AddPinCaptureAction(pin);
                AddAliasEditor(node, pin);
                foreach (var link in graph.Edges)
                {
                    var members = _bundles.Members(link);
                    var peers = members.SelectMany(e =>
                        (e.LeftNode == node.Key && e.LeftPin == pin.Key ? new[] { e.RightPin } : Array.Empty<string>())
                        .Concat(e.RightNode == node.Key && e.RightPin == pin.Key ? new[] { e.LeftPin } : Array.Empty<string>()));
                    foreach (string peer in peers.Distinct()) _details.Children.Add(ActionButton(peer, () => Select(link.Key)));
                }
            }
        }
        AddPortGroup(node, hidden, inactive, "未接続・未観測");
        AddPortGroup(node, selfGroup, selfOnly, "自己通信のみ");
    }

    private readonly HashSet<(string Node, string Group)> _expandedPortGroups = [];

    /// @brief 自己通信・未接続の内訳は必要になったときだけ展開する。
    private void AddPortGroup(MapNode node, StackPanel panel, HashSet<string> keys, string title)
    {
        if (panel.Children.Count == 0)
        {
            return;
        }
        var group = (node.Key, title);
        var list = new Expander
        {
            Header = $"{title} ({panel.Children.Count})", Content = panel,
            IsExpanded = _expandedPortGroups.Contains(group) || node.Pins.Any(pin =>
                keys.Contains(pin.Key) && PinSelection(node, pin) == _selected)
        };
        list.Expanded += (_, _) =>
        {
            _expandedPortGroups.RemoveWhere(item => item.Group == title);
            _expandedPortGroups.Add(group);
        };
        list.Collapsed += (_, _) => _expandedPortGroups.Remove(group);
        _details.Children.Add(list);
    }

    private static string EdgeActivity(MapEdge edge) => edge.IsHistorical
        ? edge.IsIdle ? "以前に検出・現在は未確認" : "直近の通信を保持中・現在は未確認"
        : edge.IsIdle ? "30秒以上送受信なし" : "検出中";

    private void ShowEdge(MapGraph graph, MapEdge edge)
    {
        _details.Children.Add(new TextBlock { Text = edge.Protocol, FontWeight = FontWeight.SemiBold, Foreground = edge.IsIdle ? MapBrush(Muted) : ProtocolBrush(edge.Protocol) });
        var left = graph.Nodes.First(n => n.Key == edge.LeftNode);
        var right = graph.Nodes.First(n => n.Key == edge.RightNode);
        string arrow = edge.Data switch
        {
            MapDataDirection.ToRight => " → ",
            MapDataDirection.ToLeft => " ← ",
            MapDataDirection.ToLeft | MapDataDirection.ToRight => " ↔ ",
            _ => " ─ "
        };
        _details.Children.Add(SectionTitle(NodeDisplayName(left) + arrow + NodeDisplayName(right)));
        _details.Children.Add(new SelectableTextBlock { Text = EdgeEndpoints(graph, edge), TextWrapping = TextWrapping.Wrap });
        if (edge.Server != MapServer.Unknown)
        {
            var server = edge.Server == MapServer.Left ? left : right;
            var client = edge.Server == MapServer.Left ? right : left;
            _details.Children.Add(Label($"サーバー（推定）: {NodeDisplayName(server)}"));
            _details.Children.Add(Label($"クライアント（推定）: {NodeDisplayName(client)}"));
        }
        _details.Children.Add(Label(EdgeActivity(edge)));
        _details.Children.Add(Label(edge.Data == MapDataDirection.None ? "データの送受信方向は未観測" :
            "矢印は観測した送受信の向きです。"));
        AddPacketCaptureAction(graph, [edge]);
    }
}
