using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace ShareFileWatch;

internal sealed partial class CommunicationMapWindow
{
    private const int BoxDragThreshold = 4;
    private const int BoxLayoutMargin = 24;
    private readonly HashSet<string> _selectedBoxes = new(StringComparer.Ordinal);
    private BoxGesture? _boxGesture;
    private bool MapGestureIsActive => _mapDrag is not null || _boxGesture is not null;

    /// @brief 操作中の座標・配置先を固定し、通信の更新や倍率と混同しない。
    private sealed record BoxGesture(IPointer Pointer, Point Start, Point PointerStart, MapDrawing Drawing, bool Replay, string? Group,
        MapMovingBox[] Moving, MapBox[] Fixed, Border[] Previews, MapReplayTopology? Timeline)
    {
        internal bool IsRange => Moving.Length == 0;
    }

    private void InstallBoxGestures()
    {
        _canvas.Focusable = true;
        _canvas.PointerPressed += StartBoxRange;
        _canvas.PointerMoved += UpdateBoxGesture;
        _canvas.PointerReleased += FinishBoxGesture;
        _canvas.PointerCaptureLost += (_, e) =>
        {
            if (_boxGesture?.Pointer == e.Pointer)
            {
                EndBoxGesture();
                RedrawBoxSelection();
            }
        };
    }

    private void StartBoxRange(object? sender, PointerPressedEventArgs e)
    {
        // 背景の左ドラッグのみ。線・ピン・境界・既存のCtrlドラッグは別の操作。
        if (!ReferenceEquals(e.Source, _canvas) || MapGestureIsActive ||
            !e.GetCurrentPoint(_canvas).Properties.IsLeftButtonPressed || _lastDrawing is not { } drawing)
        {
            return;
        }
        var overlay = CreateSelectionPreview(0, 0, isRange: true);
        AddAt(e.GetPosition(_canvas), overlay);
        BeginBoxGesture(e, drawing, [], [], [overlay]);
    }

    private bool TryStartBoxGroupMove(PointerPressedEventArgs e, string key)
    {
        if (!_selectedBoxes.Contains(key) || _preferencesBlocked || MapGestureIsActive ||
            !e.GetCurrentPoint(_canvas).Properties.IsLeftButtonPressed || _lastDrawing is not { } drawing)
        {
            return false;
        }
        MapMovingBox[] moving = drawing.Boxes.Where(pair => _selectedBoxes.Contains(pair.Key))
            .Select(pair => new MapMovingBox(pair.Key, pair.Value, BoxMoveArea(drawing, pair.Key))).ToArray();
        if (moving.Length < 2)
        {
            return false;
        }
        var fixedBoxes = drawing.Boxes.Where(pair => !_selectedBoxes.Contains(pair.Key)).Select(pair => pair.Value).ToArray();
        Border[] previews = moving.Select(item =>
        {
            var preview = CreateSelectionPreview(item.Box.Width, item.Box.Height, isRange: false);
            AddAt(new Point(item.Box.X, item.Box.Y), preview);
            return preview;
        }).ToArray();
        BeginBoxGesture(e, drawing, moving, fixedBoxes, previews);
        return true;
    }

    private void BeginBoxGesture(PointerPressedEventArgs e, MapDrawing drawing, MapMovingBox[] moving, MapBox[] obstacles,
        Border[] previews)
    {
        // ドラッグ中にコマが切り替わり、別の箱へ座標を保存することを防ぐ。
        if (_showingReplay)
        {
            _packetReplay.Pause();
        }
        _boxGesture = new(e.Pointer, e.GetPosition(_canvas), DragPointerPosition(e), drawing, _showingReplay,
            _showingReplay ? _packetReplay.ReplaySetName : SelectedGroup, moving, obstacles, previews,
            _showingReplay ? _packetReplay.Topology : null);
        _canvas.Focus();
        e.Pointer.Capture(_canvas);
        e.Handled = true;
    }

    private Border CreateSelectionPreview(double width, double height, bool isRange) => new()
    {
        Width = width, Height = height, IsHitTestVisible = false, IsVisible = false,
        Background = isRange ? MapBrush(SelectedSurface) : Brushes.Transparent,
        BorderBrush = MapBrush(SelectionColor), BorderThickness = new Thickness(isRange ? 1.5 : 2),
        Opacity = isRange ? .45 : .8, CornerRadius = new CornerRadius(isRange ? 2 : 8)
    };

    private void UpdateBoxGesture(object? sender, PointerEventArgs e)
    {
        if (_boxGesture is not { } gesture || gesture.Pointer != e.Pointer)
        {
            return;
        }
        Point current = gesture.Start + (DragPointerPosition(e) - gesture.PointerStart);
        if (!BoxGestureMoved(gesture, current))
        {
            foreach (var preview in gesture.Previews)
            {
                preview.IsVisible = false;
            }
        }
        else if (gesture.IsRange)
        {
            var range = new Rect(new Point(Math.Min(gesture.Start.X, current.X), Math.Min(gesture.Start.Y, current.Y)),
                new Size(Math.Abs(gesture.Start.X - current.X), Math.Abs(gesture.Start.Y - current.Y)));
            SetBoxOverlay(gesture.Previews[0], range.X, range.Y);
            gesture.Previews[0].Width = range.Width;
            gesture.Previews[0].Height = range.Height;
        }
        else
        {
            bool valid = MapBoxMovement.TryMove(gesture.Moving, gesture.Fixed, Difference(gesture.Start, current), out var delta);
            for (int index = 0; index < gesture.Moving.Length; index++)
            {
                var box = gesture.Moving[index].Box;
                var preview = gesture.Previews[index];
                SetBoxOverlay(preview, box.X + delta.X, box.Y + delta.Y);
                preview.BorderBrush = MapBrush(valid ? SelectionColor : Muted);
            }
        }
        e.Handled = true;
    }

    private static void SetBoxOverlay(Border preview, double x, double y)
    {
        Canvas.SetLeft(preview, x);
        Canvas.SetTop(preview, y);
        preview.IsVisible = true;
    }

    private void FinishBoxGesture(object? sender, PointerReleasedEventArgs e)
    {
        if (_boxGesture is not { } gesture || gesture.Pointer != e.Pointer)
        {
            return;
        }
        Point current = gesture.Start + (DragPointerPosition(e) - gesture.PointerStart);
        bool moved = BoxGestureMoved(gesture, current);
        EndBoxGesture();
        e.Handled = true;
        if (gesture.Replay != _showingReplay ||
            gesture.Group != (_showingReplay ? _packetReplay.ReplaySetName : SelectedGroup) ||
            (_showingReplay && !ReferenceEquals(gesture.Timeline, _packetReplay.Topology)))
        {
            RedrawBoxSelection();
            return;
        }
        if (gesture.IsRange)
        {
            // ピンや線の選択は、箱の範囲選択と同時に残さない。
            _selectedBoxes.Clear();
            if (!_showingReplay)
            {
                _selected = null;
                _selectedLines.Clear();
                RefreshTimeline();
            }
            if (moved)
            {
                _selectedBoxes.UnionWith(MapBoxMovement.InRange(gesture.Drawing.Boxes, ToMapPoint(gesture.Start), ToMapPoint(current)));
            }
            RedrawBoxSelection();
            return;
        }
        if (moved && MapBoxMovement.TryMove(gesture.Moving, gesture.Fixed, Difference(gesture.Start, current), out var delta) &&
            delta != default && SaveBoxGroupMove(gesture, delta))
        {
            if (_showingReplay)
            {
                RefreshReplayTopology(force: true);
            }
            else
            {
                Render(force: true);
            }
        }
        else
        {
            RedrawBoxSelection();
        }
    }

    private void EndBoxGesture()
    {
        if (_boxGesture is not { } gesture)
        {
            return;
        }
        _boxGesture = null;
        foreach (var preview in gesture.Previews)
        {
            _canvas.Children.Remove(preview);
        }
        if (gesture.Pointer.Captured == _canvas)
        {
            gesture.Pointer.Capture(null);
        }
    }

    private void RedrawBoxSelection()
    {
        if (_showingReplay && _replayDrawing is { } replay)
        {
            var graph = _packetReplay.Topology.ObserveThrough(_packetReplay.PacketIndex,
                overview: _replayAllParticipants.IsChecked == true);
            // 操作中にシークなどで端点が変わっていた場合は、古い配置で描かずに配置から作り直す。
            if (!ReferenceEquals(_replayNodes, graph.Nodes))
            {
                RefreshReplayTopology();
                return;
            }
            DrawMapDrawing(graph, replay);
        }
        else if (!_showingReplay && _graph is { } graph && _lastDrawing is { } live)
        {
            DrawMapDrawing(graph, live);
            ShowSelection();
        }
    }

    private Rect ReplayLane(string key)
    {
        string? machine = _replayNodes?.FirstOrDefault(node => node.Key == key)?.Machine;
        if (machine is not null && _replayDeviceOffsets.TryGetValue(machine, out int offset) &&
            _replayDeviceHeights.TryGetValue(machine, out int height))
        {
            return new Rect(0, offset + 44, MapSetLayout.MaxCoordinate, Math.Max(1, height - 59));
        }
        return new Rect(0, BoxLayoutMargin, MapSetLayout.MaxCoordinate, MapSetLayout.MaxCoordinate - BoxLayoutMargin);
    }

    private MapBoxArea BoxMoveArea(MapDrawing drawing, string key)
    {
        if (_showingReplay)
        {
            var lane = ReplayLane(key);
            return new(BoxLayoutMargin, (int)lane.Top, MapSetLayout.MaxCoordinate - CommunicationRoutes.ManualGap, (int)lane.Bottom);
        }
        return IsExternalKey(key)
            ? new(drawing.ExternalZoneStart + CommunicationRoutes.ManualGap, BoxLayoutMargin,
                MapSetLayout.MaxCoordinate, MapSetLayout.MaxCoordinate)
            : new(BoxLayoutMargin, BoxLayoutMargin, drawing.ExternalZoneStart - CommunicationRoutes.ManualGap, MapSetLayout.MaxCoordinate);
    }

    private bool SaveBoxGroupMove(BoxGesture gesture, MapPoint delta)
    {
        var keys = _showingReplay ? _replayPlacementKeys : _placementKeys;
        var temporary = _showingReplay ? _replayTemporaryPositions : _temporaryPositions;
        var updates = new Dictionary<string, MapPoint>(StringComparer.OrdinalIgnoreCase);
        var oneTime = new Dictionary<string, MapPoint>(StringComparer.Ordinal);
        // 再生では、選んでいない自動配置の箱が一括移動に合わせて詰め直されないようにする。
        if (_showingReplay)
        {
            KeepReplayAutoPositions();
        }
        foreach (var item in gesture.Moving)
        {
            int offset = _showingReplay && _replayNodes?.FirstOrDefault(n => n.Key == item.Key)?.Machine is { } machine
                ? _replayDeviceOffsets.GetValueOrDefault(machine) : 0;
            var point = new MapPoint(item.Box.X + delta.X, item.Box.Y + delta.Y - offset);
            if (gesture.Group is not null && keys.TryGetValue(item.Key, out string? placement))
            {
                updates[placement] = point;
            }
            else
            {
                oneTime[item.Key] = point;
            }
        }
        // 複数箱を同時に確定する。保存に失敗した場合は一時位置も動かさない。
        if (gesture.Group is { } group && updates.Count > 0 && !SaveBoxGroupLayout(group, updates, gesture.Drawing))
        {
            return false;
        }
        foreach (var (key, point) in oneTime)
        {
            temporary[key] = point;
        }
        return true;
    }

    private bool SaveBoxGroupLayout(string group, Dictionary<string, MapPoint> updates, MapDrawing drawing)
    {
        _preferences.SetLayouts.TryGetValue(group, out var previous);
        if (previous is not null)
        {
            foreach (var (key, position) in previous.Positions)
            {
                updates.TryAdd(key, position);
            }
        }
        var layout = previous ?? new MapSetLayout { Boundary = _showingReplay ? null : drawing.ExternalZoneStart };
        _preferences.SetLayouts[group] = layout with { Positions = updates };
        if (PersistOrganization())
        {
            return true;
        }
        if (previous is null)
        {
            _preferences.SetLayouts.Remove(group);
        }
        else
        {
            _preferences.SetLayouts[group] = previous;
        }
        return false;
    }

    private bool BoxGestureMoved(BoxGesture gesture, Point current)
    {
        var shift = current - gesture.Start;
        return Math.Abs(shift.X * _zoom) >= BoxDragThreshold || Math.Abs(shift.Y * _zoom) >= BoxDragThreshold;
    }

    private static MapPoint Difference(Point first, Point last) => ToMapPoint(new Point(last.X - first.X, last.Y - first.Y));
    private static MapPoint ToMapPoint(Point value) => new((int)Math.Round(value.X), (int)Math.Round(value.Y));
}
