using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;

namespace ShareFileWatch;

internal sealed partial class CommunicationMapWindow
{
    private readonly Dictionary<string, MapPoint> _replayTemporaryPositions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _replayPlacementKeys = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _replayDeviceOffsets = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _replayDeviceHeights = new(StringComparer.Ordinal);
    private MapReplayRecording? _replayPositionRecording;
    private MapReplayTopology? _replayPositionTopology;
    private readonly CheckBox _replayAllParticipants = new() { Content = "最初から箱・線・ピンを表示" };
    private bool _replayHasDeviceFrames;
    private string? _replayFrameGroup;
    private Dictionary<string, MapPoint> _replayLivePositions = new(StringComparer.OrdinalIgnoreCase);

    private Control ReplayParticipantsSwitch()
    {
        AutomationProperties.SetAutomationId(_replayAllParticipants, "MapReplayAllParticipants");
        ToolTip.SetTip(_replayAllParticipants, "オフ：現在位置までに出た通信だけ。オン：表示範囲全体の箱・線・ピン（線は最大42本、現在の通信を優先）。");
        _replayAllParticipants.IsCheckedChanged += (_, _) => RefreshReplayTopology();
        return _replayAllParticipants;
    }

    /// @brief 保存していないライブのセット配置も、同じ画面から移るときに引き継ぐ。
    private void CaptureLivePositionsForReplay()
    {
        _replayFrameGroup = SelectedGroup;
        _replayLivePositions.Clear();
        if (_replayFrameGroup is null || _lastDrawing is not { } drawing)
        {
            return;
        }
        foreach (var (node, placement) in _placementKeys)
        {
            if (drawing.Boxes.TryGetValue(node, out var box))
            {
                _replayLivePositions[placement] = new(box.X, box.Y);
            }
        }
    }

    private void SetReplayPlacementKeys(MapReplayTopology timeline)
    {
        // 記録が変わった時だけ一時位置を破棄する。セットの切替は同一記録に含まれる。
        if (!ReferenceEquals(_replayPositionRecording, _packetReplay.RecordingIdentity))
        {
            _replayPositionRecording = _packetReplay.RecordingIdentity;
            _replayTemporaryPositions.Clear();
        }
        if (ReferenceEquals(_replayPositionTopology, timeline))
        {
            return;
        }
        _replayPositionTopology = timeline;
        _replayDeviceHeights.Clear();
        _selectedBoxes.Clear();
        _replayPlacementKeys.Clear();
        if (_packetReplay.ReplaySetName is not { } set || !_preferences.Groups.TryGetValue(set, out var registered))
        {
            return;
        }
        var members = registered.ToHashSet(StringComparer.OrdinalIgnoreCase);
        // 全原本の所有者から割り当て、装置やセットの絞り込みで番号を再利用しない。
        var byPath = _packetReplay.RecordingIdentity!.Rows
            .SelectMany(row => new[] { row.SourceOwner, row.DestinationOwner })
            .OfType<MapReplayOwner>()
            .Where(owner => owner.Path is { } path && members.Contains(path))
            .DistinctBy(owner => owner.Key, StringComparer.Ordinal)
            .GroupBy(owner => owner.Path!, StringComparer.OrdinalIgnoreCase);
        foreach (var path in byPath)
        {
            int slot = 0;
            foreach (var owner in path.OrderBy(owner => owner.Machine, StringComparer.Ordinal)
                         .ThenBy(owner => owner.Started).ThenBy(owner => owner.Pid))
            {
                _replayPlacementKeys["replay:" + owner.Key] = MapSetLayout.Key(path.Key, slot++);
            }
        }
        foreach (var node in timeline.Participants)
        {
            if (node.ReplayAddress is { } address)
            {
                string member = "remote:" + address;
                if (members.Contains(member) && !_replayPlacementKeys.ContainsValue(member))
                {
                    _replayPlacementKeys[node.Key] = member;
                }
            }
        }
    }

    private MapDrawing ArrangeReplay(MapGraph graph, bool reset)
    {
        string? set = _packetReplay.ReplaySetName;
        var layout = set is null ? null : _preferences.SetLayouts.GetValueOrDefault(set);
        var sizes = new Dictionary<string, MapBoxSize>(StringComparer.Ordinal);
        var positions = new Dictionary<string, MapPoint>(StringComparer.Ordinal);
        var devices = _packetReplay.Topology.Participants.Where(n => n.Machine is not null)
            .Select(n => n.Machine!).Distinct(StringComparer.Ordinal).ToArray();
        _replayHasDeviceFrames = devices.Length > 0;
        _replayDeviceOffsets.Clear();
        int next = 0;
        foreach (var device in devices)
        {
            _replayDeviceOffsets.Add(device, next);
            int measured = AddReplayDevicePositions(graph, device, layout, sizes, positions, next);
            // 枠を下へ広げることはできるが、上へ動かして別装置を引き寄せない。
            int height = Math.Max(_replayDeviceHeights.GetValueOrDefault(device), measured);
            _replayDeviceHeights[device] = height;
            next += height;
        }
        foreach (var node in graph.Nodes.Where(n => n.Machine is null))
        {
            if (TryReplayPosition(node, layout, out var saved))
            {
                positions[node.Key] = saved;
            }
            else if (_replayHasDeviceFrames)
            {
                // 帰属が分からないIPをいずれかの装置の枠に入れない。
                int index = positions.Values.Count(p => p.Y >= next);
                positions[node.Key] = new(48 + index % 3 * 260, next + 52 + index / 3 * 118);
            }
            AddReplaySize(sizes, layout, node);
        }
        int? boundary = layout?.Boundary;
        if (positions.Count != 0)
        {
            // リプレイは外部区画を持たない。ドラッグ先が既定の境界で切られないように幅を広げる。
            int needed = positions.Max(pair => pair.Value.X +
                Math.Max(sizes.GetValueOrDefault(pair.Key).Width, _replayDrawing?.Boxes.GetValueOrDefault(pair.Key)?.Width ?? 180)
                + CommunicationRoutes.ManualGap);
            boundary = Math.Min(MapSetLayout.MaxCoordinate, Math.Max(boundary ?? 0, needed));
        }
        var drawing = RouteTopology(graph, _replayLayout, reset, boundary, positions, sizes);
        return _replayHasDeviceFrames ? drawing with { Width = drawing.Width + 20, Height = drawing.Height + 20 } : drawing;
    }

    private int AddReplayDevicePositions(MapGraph graph, string device, MapSetLayout? layout,
        Dictionary<string, MapBoxSize> sizes, Dictionary<string, MapPoint> positions, int offset)
    {
        // 端点がまだ出ていない時点でも、全記録から装置ごとのスペースと並びを予約する。
        var known = _packetReplay.Topology.Participants.Where(n => n.Machine == device).Take(160).ToArray();
        var visible = graph.Nodes.Where(n => n.Machine == device).ToDictionary(n => n.Key, StringComparer.Ordinal);
        int index = 0;
        int bottom = 0;
        foreach (var node in known.Concat(visible.Values).DistinctBy(n => n.Key))
        {
            AddReplaySize(sizes, layout, node);
            if (!TryReplayPosition(node, layout, out var point))
            {
                point = new(48 + index % 2 * 275, 60 + index / 2 * 140);
            }
            bottom = Math.Max(bottom, point.Y + sizes.GetValueOrDefault(node.Key, new MapBoxSize(138, 100)).Height);
            if (visible.ContainsKey(node.Key))
            {
                positions[node.Key] = point with { Y = point.Y + offset };
            }
            index++;
        }
        return Math.Max(160, bottom + 85);
    }

    private bool TryReplayPosition(MapNode node, MapSetLayout? layout, out MapPoint position)
    {
        if (_replayPlacementKeys.TryGetValue(node.Key, out var key))
        {
            if (layout?.Positions.TryGetValue(key, out position) == true ||
                (string.Equals(_replayFrameGroup, _packetReplay.ReplaySetName, StringComparison.Ordinal) &&
                 _replayLivePositions.TryGetValue(key, out position)))
            {
                return true;
            }
        }
        return _replayTemporaryPositions.TryGetValue(node.Key, out position);
    }

    private void AddReplaySize(Dictionary<string, MapBoxSize> sizes, MapSetLayout? layout, MapNode node)
    {
        if (_replayPlacementKeys.TryGetValue(node.Key, out var key) &&
            layout?.Sizes.TryGetValue(key, out var size) == true)
        {
            sizes[node.Key] = size;
        }
    }

    private void SaveReplayPosition(MapDrag drag, Point current)
    {
        if (drag.Node is not { } key || _replayNodes?.FirstOrDefault(n => n.Key == key) is not { } node)
        {
            return;
        }
        var delta = current - drag.Start;
        int offset = node.Machine is { } machine ? _replayDeviceOffsets.GetValueOrDefault(machine) : 0;
        var at = MapSetLayout.Clamp(new(drag.Origin.X + (int)Math.Round(delta.X),
            Math.Max(44, drag.Origin.Y + (int)Math.Round(delta.Y) - offset)));
        if (_packetReplay.ReplaySetName is not { } set || !_replayPlacementKeys.TryGetValue(key, out var placement))
        {
            _replayTemporaryPositions[key] = at;
            return;
        }
        _preferences.SetLayouts.TryGetValue(set, out var previous);
        var next = previous is null ? new MapSetLayout() :
            previous with { Positions = new(previous.Positions, StringComparer.OrdinalIgnoreCase) };
        next.Positions[placement] = at;
        _preferences.SetLayouts[set] = next;
        if (!PersistOrganization())
        {
            if (previous is null)
            {
                _preferences.SetLayouts.Remove(set);
            }
            else
            {
                _preferences.SetLayouts[set] = previous;
            }
        }
    }

    private void DrawReplayDeviceFrames(MapGraph graph, MapDrawing drawing)
    {
        foreach (var device in graph.Nodes.Where(n => n.Machine is not null && drawing.Boxes.ContainsKey(n.Key))
                     .GroupBy(n => n.Machine!, StringComparer.Ordinal))
        {
            var boxes = device.Select(n => drawing.Boxes[n.Key]).ToArray();
            double left = boxes.Min(x => x.X) - 14;
            double top = Math.Max(0, boxes.Min(x => x.Y) - 30);
            var label = Hint(device.First().MachineLabel ?? "装置 " + device.Key);
            label.Margin = new Thickness(8, 3, 8, 0);
            label.Foreground = MapBrush(RemoteScopeColor);
            var frame = new Border
            {
                Width = boxes.Max(x => x.X + x.Width) + 14 - left,
                Height = boxes.Max(x => x.Y + x.Height) + 14 - top,
                BorderBrush = MapBrush(RemoteScopeColor), BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8), IsHitTestVisible = false, Child = label
            };
            AutomationProperties.SetAutomationId(frame, "MapReplayDeviceFrame");
            AutomationProperties.SetName(frame, label.Text);
            AddAt(new Point(left, top), frame);
        }
    }
}
