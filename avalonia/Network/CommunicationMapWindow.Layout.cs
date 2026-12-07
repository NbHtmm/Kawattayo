using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace ShareFileWatch;

internal sealed partial class CommunicationMapWindow
{
    private readonly LayoutTransformControl _zoomLayer = new();
    private readonly TextBlock _zoomLabel = Label("100%");
    private readonly MapLinkBundles _bundles = new();
    private readonly MapInstanceSlots _instanceSlots = new();
    private readonly Dictionary<Control, string> _edgeHits = new();
    private const double BoundaryDragThreshold = 4;
    private const string BoundaryTip = "境界線をドラッグして左右に移動";
    private readonly Dictionary<string, string> _placementKeys = new(StringComparer.Ordinal);
    private double _zoom = 1;
    private ScrollViewer? _mapViewport;
    private Border? _boundaryGrip;
    private Dictionary<string, MapPoint> _temporaryPositions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, MapBoxSize> _temporarySizes = new(StringComparer.Ordinal);
    private int? _temporaryBoundary;
    private MapDrag? _mapDrag;
    private MapDrawing? _lastDrawing;
    private sealed record MapDrag(IPointer Pointer, string? Group, string? Node, MapPoint Origin, Point Start, Border Preview,
        MapBox? ResizeBox, string? BoundaryEdge = null)
    {
        internal bool BoundaryDragStarted { get; set; }
    }

    private MapSetLayout? CurrentSetLayout =>
        SelectedGroup is { } group ? _preferences.SetLayouts.GetValueOrDefault(group) : null;

    private void SetZoom(double value)
    {
        if (MapGestureIsActive) return;
        _zoom = Math.Clamp(Math.Round(value, 2), .15, 2.5);
        _zoomLayer.LayoutTransform = new ScaleTransform(_zoom, _zoom);
        _zoomLabel.Text = $"{_zoom:P0}";
        UpdateBoundaryGrip();
        _scopeBackdrop?.InvalidateVisual();
        Avalonia.Threading.Dispatcher.UIThread.Post(UpdateSelfHover, Avalonia.Threading.DispatcherPriority.Loaded);
    }

    private void FitMap()
    {
        if (_mapViewport is not { } view || _lastDrawing is not { } drawing ||
            view.Viewport.Width <= 0 || view.Viewport.Height <= 0) return;
        double scale = Math.Min(view.Viewport.Width / (drawing.Width + 8), view.Viewport.Height / (drawing.Height + 36));
        SetZoom(Math.Min(1, Math.Floor(scale * 100) / 100));
        view.Offset = default;
    }

    private void InstallMapInteractions(ScrollViewer view)
    {
        _mapViewport = view;
        _boundaryFrames.Tick += (_, _) => PaintBoundaryPreview();
        InstallSelfHover(view);
        InstallMapPan(view);
        view.ScrollChanged += (_, _) => _scopeBackdrop?.InvalidateVisual();
        view.AddHandler(PointerWheelChangedEvent, (_, e) =>
        {
            if ((e.KeyModifiers & KeyModifiers.Control) == 0 || e.Delta.Y == 0) return;
            SetZoom(_zoom * (e.Delta.Y > 0 ? 1.15 : 1 / 1.15));
            e.Handled = true;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        _canvas.PointerMoved += (_, e) =>
        {
            if (_mapDrag is not { } drag || drag.Pointer != e.Pointer) return;
            var current = DragPointerPosition(e);
            // 境界はドラッグ中から箱・ピン・線を動かす。クリックで線を選ぶ既存動作は残す。
            if (drag.Node is null)
            {
                drag.BoundaryDragStarted |= Math.Abs((current.X - drag.Start.X) * _zoom) >= BoundaryDragThreshold;
                if (drag.BoundaryDragStarted)
                {
                    QueueBoundaryPreview(DragPosition(drag, current).X);
                    e.Handled = true;
                }
                return;
            }
            if (drag.ResizeBox is { } box)
            {
                var size = GetDragSize(box, current - drag.Start);
                drag.Preview.Width = size.Width;
                drag.Preview.Height = size.Height;
            }
            else
            {
                var point = DragPosition(drag, current);
                Canvas.SetLeft(drag.Preview, point.X);
                if (drag.Node is not null) Canvas.SetTop(drag.Preview, point.Y);
            }
            e.Handled = true;
        };
        _canvas.PointerReleased += (_, e) =>
        {
            if (_mapDrag is not { } drag || drag.Pointer != e.Pointer) return;
            var current = DragPointerPosition(e);
            var delta = current - drag.Start;
            EndMapDrag();
            if (_showingReplay)
            {
                if (Math.Abs(delta.X) >= 4 || Math.Abs(delta.Y) >= 4)
                {
                    SaveReplayPosition(drag, current);
                    RefreshReplayTopology(force: true);
                }
                // クリックだけでは動かさず、既存の範囲選択の表示を更新する。
                else
                {
                    RedrawBoxSelection();
                }
                e.Handled = true;
                return;
            }
            if (drag.Node is null)
            {
                if (SelectedGroup == drag.Group && Math.Abs(delta.X * _zoom) >= BoundaryDragThreshold)
                    SaveMapDrag(drag, current);
                else if (SelectedGroup == drag.Group && !drag.BoundaryDragStarted && Math.Abs(delta.Y * _zoom) < BoundaryDragThreshold &&
                    drag.BoundaryEdge is { } edge && _graph?.Edges.Any(item => item.Key == edge) == true)
                    Select(edge, e.KeyModifiers.HasFlag(KeyModifiers.Control));
            }
            else if (Math.Abs(delta.X) < 4 && Math.Abs(delta.Y) < 4)
            {
                Select(drag.Node);
            }
            else if (SelectedGroup == drag.Group)
            {
                SaveMapDrag(drag, current);
            }
            Render(true);
            e.Handled = true;
        };
        _canvas.PointerCaptureLost += (_, e) =>
        {
            if (_mapDrag?.Pointer != e.Pointer)
            {
                return;
            }
            EndMapDrag();
            if (_showingReplay) RefreshReplayTopology();
            else Render(true);
        };
    }

    /// @brief プレビューによる再配置でキャンバスが動いても、ウィンドウ内のポインター移動量だけを使う。
    private Point DragPointerPosition(PointerEventArgs e)
    {
        Point point = e.GetPosition(this);
        return new(point.X / _zoom, point.Y / _zoom);
    }

    private MapPoint DragPosition(MapDrag drag, Point current)
    {
        Vector delta = current - drag.Start;
        var point = MapSetLayout.Clamp(new(drag.Origin.X + (int)Math.Round(delta.X), drag.Origin.Y + (int)Math.Round(delta.Y)));
        if (drag.Node is { } node && node.StartsWith("remote:", StringComparison.Ordinal) && _lastDrawing is { } drawing)
            point = point with { X = Math.Max(point.X, drawing.ExternalZoneStart + CommunicationRoutes.ManualGap) };
        return point;
    }

    private static MapBoxSize GetDragSize(MapBox box, Vector delta) =>
        CommunicationRoutes.Resize(box, (int)Math.Round(delta.X), (int)Math.Round(delta.Y));

    private void DrawResizeGrip(MapNode node, MapBox box)
    {
        var grip = new Border { Width = 20, Height = 20, Background = Brushes.Transparent,
            Cursor = new Cursor(StandardCursorType.BottomRightCorner),
            Child = new Avalonia.Controls.Shapes.Path
            {
                Data = Geometry.Parse("M5,14 L14,5 M10,14 L14,10"),
                Stroke = MapBrush(Muted), StrokeThickness = 1.5, IsHitTestVisible = false
            } };
        AutomationProperties.SetName(grip, $"箱のサイズ変更: {NodeDisplayName(node)}");
        ToolTip.SetTip(grip, "右下の角をドラッグして箱のサイズを変更");
        grip.PointerPressed += (_, e) =>
            StartMapDrag(e, node.Key, new(box.X, box.Y), box.Width, box.Height, box);
        // ピンの当たり判定が枠の内側に 6 DIP 入る。つまみは内側へさらに離す。
        AddAt(new(box.X + box.Width - 28, box.Y + box.Height - 28), grip);
    }

    private void StartMapDrag(PointerPressedEventArgs e, string? node, MapPoint origin, int width, int height, MapBox? resizeBox = null,
        string? boundaryEdge = null)
    {
        if (_preferencesBlocked || MapGestureIsActive || !e.GetCurrentPoint(_canvas).Properties.IsLeftButtonPressed)
            return;
        // 再生では操作中の再描画を止めている。コマが進むと図が古くなるため、複数箱の操作と同じく再生を止める。
        if (_showingReplay)
        {
            _packetReplay.Pause();
        }
        _selectedBoxes.Clear();
        var preview = new Border { Width = width, Height = height, BorderBrush = MapBrush(SelectionColor),
            BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(node is null ? 0 : 8),
            IsHitTestVisible = false, IsVisible = node is not null, Opacity = .8 };
        _mapDrag = new(e.Pointer, SelectedGroup, node, origin, DragPointerPosition(e), preview, resizeBox, boundaryEdge);
        if (node is null)
        {
            BeginBoundaryPreview();
        }
        else
        {
            AddAt(new Point(origin.X, origin.Y), preview);
        }
        UpdateSelfHover();
        e.Pointer.Capture(_canvas);
        e.Handled = true;
    }

    private void EndMapDrag()
    {
        if (_mapDrag is not { } drag) return;
        _mapDrag = null;
        _canvas.Children.Remove(drag.Preview);
        EndBoundaryPreview();
        if (drag.Pointer.Captured == _canvas) drag.Pointer.Capture(null);
    }

    private void SaveMapDrag(MapDrag drag, Point current)
    {
        var point = DragPosition(drag, current);
        // 未登録の箱は同じ表示中だけ保持し、設定ファイルには書かない。
        if (drag.Node is { } temporary && !_placementKeys.ContainsKey(temporary))
        {
            _temporaryPositions[temporary] = drag.ResizeBox is { } oldBox ? new(oldBox.X, oldBox.Y) : point;
            if (drag.ResizeBox is { } resized)
            {
                var size = GetDragSize(resized, current - drag.Start);
                _temporarySizes[temporary] = size;
                if (!IsExternalKey(temporary))
                {
                    // 未登録の箱を広げても左上を動かさず、必要な境界幅だけ一時的に確保する。
                    _temporaryBoundary = Math.Min(MapSetLayout.MaxCoordinate,
                        Math.Max(_temporaryBoundary ?? 0, resized.X + size.Width + CommunicationRoutes.ManualGap));
                }
            }
            return;
        }
        Dictionary<string, MapPoint>? shifted = null;
        if (drag.Node is null && _lastDrawing is { } drawingBefore)
        {
            var internalBoxes = drawingBefore.Boxes
                .Where(pair => !pair.Key.StartsWith("remote:", StringComparison.Ordinal)).ToArray();
            var adjustment = BoundaryAdjustment(drawingBefore, point.X);
            point = point with { X = adjustment.Boundary };
            // 登録していない内部の箱も、表示中は同じ距離だけ動かす。
            shifted = internalBoxes.ToDictionary(pair => pair.Key,
                pair => new MapPoint(pair.Value.X + adjustment.Offset, pair.Value.Y), StringComparer.Ordinal);
        }
        if (drag.Group is not { } group)
        {
            if (shifted is null) return;
            int? before = _preferences.MapBoundary;
            _preferences.MapBoundary = point.X;
            if (PersistOrganization()) ApplyBoundaryShift(shifted, point.X);
            else _preferences.MapBoundary = before;
            return;
        }
        var previousLayout = CurrentSetLayout;
        var next = new MapSetLayout
        {
            Boundary = previousLayout?.Boundary ?? (_temporaryBoundary is null ? _lastDrawing?.ExternalZoneStart : _preferences.MapBoundary),
            Positions = previousLayout is null ? new(StringComparer.OrdinalIgnoreCase) : new(previousLayout.Positions, StringComparer.OrdinalIgnoreCase),
            Sizes = previousLayout is null ? new(StringComparer.OrdinalIgnoreCase) : new(previousLayout.Sizes, StringComparer.OrdinalIgnoreCase)
        };
        if (_lastDrawing is { } drawing)
        {
            // 既定の位置を保存するのは登録した箱だけ。
            foreach (var (nodeKey, placementKey) in _placementKeys)
                if (drawing.Boxes.TryGetValue(nodeKey, out var box))
                    next.Positions.TryAdd(placementKey, MapSetLayout.Clamp(new(box.X, box.Y)));
        }
        if (drag.Node is { } node && _placementKeys.TryGetValue(node, out var key))
        {
            if (drag.ResizeBox is { } box)
            {
                var size = GetDragSize(box, current - drag.Start);
                next.Sizes[key] = size.Normalize();
                point = new(box.X, box.Y);
                // 拡大時は箱の左上を動かさず、必要な分だけ内部エリアを広げる。
                if (!node.StartsWith("remote:", StringComparison.Ordinal))
                    next.Boundary = Math.Min(MapSetLayout.MaxCoordinate,
                        Math.Max(next.Boundary ?? 0, box.X + size.Width + CommunicationRoutes.ManualGap));
            }
            var ordered = new Dictionary<string, MapPoint>(StringComparer.OrdinalIgnoreCase) { [key] = point };
            foreach (var (otherKey, otherPoint) in next.Positions) ordered.TryAdd(otherKey, otherPoint);
            next = next with { Positions = ordered };
        }
        else if (shifted is not null)
        {
            foreach (var (nodeKey, placementKey) in _placementKeys)
                if (shifted.TryGetValue(nodeKey, out var position))
                    next.Positions[placementKey] = position;
            int delta = point.X - _lastDrawing!.ExternalZoneStart;
            foreach (string external in next.Positions.Keys.Where(k => k.StartsWith("remote:", StringComparison.Ordinal)).ToArray())
            {
                var prior = next.Positions[external];
                next.Positions[external] = MapSetLayout.Clamp(prior with { X = prior.X + delta });
            }
            next.Boundary = point.X;
        }
        else
            return;
        var members = _preferences.Groups[group].ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (string stale in next.Positions.Keys.Concat(next.Sizes.Keys).Distinct(StringComparer.OrdinalIgnoreCase)
                     .Where(key => !members.Contains(MapSetLayout.MemberOf(key))).ToArray())
        {
            next.Positions.Remove(stale);
            next.Sizes.Remove(stale);
        }
        _preferences.SetLayouts[group] = next;
        if (!PersistOrganization())
        {
            if (previousLayout is null) _preferences.SetLayouts.Remove(group);
            else _preferences.SetLayouts[group] = previousLayout;
        }
        else if (shifted is not null)
        {
            ApplyBoundaryShift(shifted, point.X);
        }
    }

    private void ApplyBoundaryShift(Dictionary<string, MapPoint> shifted, int boundary)
    {
        var previous = _lastDrawing!;
        int delta = boundary - previous.ExternalZoneStart;
        foreach (var (key, box) in previous.Boxes)
            if (IsExternalKey(key)) shifted[key] = new(box.X + delta, box.Y);
        _temporaryPositions = shifted;
        _temporaryBoundary = null;
    }

    private void ResetMapArrangement()
    {
        if (_mapDrag is not null || _preferencesBlocked) return;
        if (SelectedGroup is { } group)
        {
            if (_preferences.SetLayouts.Remove(group, out var old) && !PersistOrganization())
                _preferences.SetLayouts[group] = old;
        }
        else if (_preferences.MapBoundary is { } boundary)
        {
            _preferences.MapBoundary = null;
            if (!PersistOrganization()) _preferences.MapBoundary = boundary;
        }
        Render(true, reset: true);
    }

    private Border CreateBoundaryGrip()
    {
        var grip = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Stretch,
            Background = Brushes.Transparent,
            Cursor = new Cursor(StandardCursorType.SizeWestEast),
            Child = new Border
            {
                Height = 19, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 3, 0, 0),
                CornerRadius = new CornerRadius(3), Background = MapBrush(CanvasSurface),
                BorderBrush = MapBrush(RemoteScopeColor), BorderThickness = new Thickness(1),
                IsHitTestVisible = false,
                Child = new TextBlock { Text = "↔", FontSize = 10, HorizontalAlignment = HorizontalAlignment.Center }
            }
        };
        AutomationProperties.SetName(grip, "内部・外部の境界");
        ToolTip.SetTip(grip, BoundaryTip);
        grip.PointerMoved += (_, e) =>
        {
            if (_mapDrag is not null) return;
            var hit = FindBoundaryEdge(e.GetPosition(_canvas));
            ToolTip.SetTip(grip, hit is null ? BoundaryTip : ToolTip.GetTip(hit));
        };
        grip.PointerPressed += (_, e) =>
        {
            if (_lastDrawing is { } drawing && e.GetCurrentPoint(grip).Properties.IsLeftButtonPressed)
            {
                var hit = FindBoundaryEdge(e.GetPosition(_canvas));
                StartMapDrag(e, null, new(drawing.ExternalZoneStart, 0), 2,
                    (int)Math.Ceiling(Math.Max(drawing.Height, _scopeBackdrop?.Bounds.Height ?? 0)),
                    boundaryEdge: hit is null ? null : _edgeHits[hit]);
            }
        };
        return _boundaryGrip = grip;
    }

    // 境界の背後にあるキャンバスだけを調べ、通常の通信線と同じ当たり判定を使う。
    private Control? FindBoundaryEdge(Point position) =>
        _canvas.GetInputElementsAt(position).OfType<Control>().FirstOrDefault(_edgeHits.ContainsKey);

    private void UpdateBoundaryGrip()
    {
        if (_boundaryGrip is not { } grip) return;
        grip.IsVisible = ShowExternalZone && !_preferencesBlocked && _externalZoneStart > 0;
        // 倍率が変わってもクリック帯を必要以上に広げず、交差する通信線の操作を妨げない。
        grip.Width = 12 / _zoom;
        grip.Margin = new Thickness(Math.Max(0, _externalZoneStart + .5 - grip.Width / 2), 0, 0, 0);
    }

    private MapGraph IncludeSetMembers(MapGraph graph, MapSnapshot data, string[] paths)
    {
        _placementKeys.Clear();
        // 直接の通信相手も、パスが分かれば登録済みEXEと同じ安定キーで移動できる。
        _instanceSlots.Update(_preferences.Groups.Values.SelectMany(members => members)
            .Where(member => !IsExternalKey(member))
            .Concat(data.Processes.Values.Select(process => process.Path).OfType<string>()), data.Processes);
        var nodes = graph.Nodes.ToList();
        var present = data.Processes.Values.ToLookup(p => p.Path, StringComparer.OrdinalIgnoreCase);
        foreach (string path in paths.Where(p => !string.IsNullOrWhiteSpace(p) && !IsExternalKey(p)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var running = present[path];
            foreach (var process in running)
                _placementKeys.Add(process.Key, MapSetLayout.Key(path, _instanceSlots.GetSlot(path, process)));
            // 閉じたEXEもセットから消さず、プロセスが戻れば同じ配置キーを使う。
            if (!running.Any())
            {
                string placementKey = MapSetLayout.Key(path, 0);
                string key = MapSetLayout.MissingKey(placementKey);
                string name = _preferences.ProcessNames.GetValueOrDefault(path) ?? Path.GetFileNameWithoutExtension(path);
                int previous = nodes.FindIndex(n => n.Historical &&
                    string.Equals(n.Process?.Path, path, StringComparison.OrdinalIgnoreCase));
                if (previous >= 0)
                {
                    var archived = nodes[previous];
                    nodes[previous] = archived with { MissingPath = path };
                    _placementKeys.Add(archived.Key, placementKey);
                }
                else
                {
                    nodes.Add(new(key, name, null, []) { MissingPath = path });
                    _placementKeys.Add(key, placementKey);
                }
            }
        }
        if (_externalToggle.IsChecked == true)
        {
            foreach (string host in paths.Where(IsExternalKey).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!System.Net.IPAddress.TryParse(host.AsSpan(7), out var address)) continue;
                string key = "remote:" + address;
                int index = nodes.FindIndex(node => node.Key == key);
                if (index < 0) nodes.Add(new(key, address.ToString(), null, []) { MissingPath = key });
                else if (nodes[index].Historical) nodes[index] = nodes[index] with { MissingPath = key };
                _placementKeys.TryAdd(key, key);
            }
        }
        return graph with { Nodes = nodes.ToArray() };
    }
}
