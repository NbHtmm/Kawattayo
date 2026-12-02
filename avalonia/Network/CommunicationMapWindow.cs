using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace ShareFileWatch;

/// @brief OSの接続状態を読み取り、選択したプロセスの周辺だけを表示する。
internal sealed partial class CommunicationMapWindow : Window
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(3) };
    private readonly ListBox _processList = new();
    private readonly TextBox _search = new() { PlaceholderText = "名前・EXE・PID", Width = 170 };
    private readonly TextBlock _status = Label("読み込み中…");
    private readonly Canvas _canvas = new() { Width = 855, Height = 410, Background = Brushes.Transparent };
    private readonly StackPanel _details = new() { Spacing = 7, Margin = new Thickness(10) };
    private readonly TextBlock _gateways = Label("");
    private readonly ListBox _timeline = new() { MaxHeight = 120 };
    private readonly CommunicationMapLayout _layout = new();
    private MapSnapshot? _snapshot;
    private readonly MapLinkHistory _linkHistory = new();
    private string? _lastProcessHistoryScope;
    private MapGraph? _graph;
    private string? _selected;
    private string? _lastRender;
    private bool _loading, _paused, _closed, _updating;
    private readonly CheckBox _udpToggle = new() { Content = "UDP", IsChecked = true };
    private readonly CheckBox _externalToggle = new() { Content = "別ホスト", IsChecked = true };
    private Border? _historyPane;

    internal CommunicationMapWindow(Func<Button>? tools = null, Func<Window, Button>? commonSettings = null,
        MapObservationLaunch? observationLaunch = null)
    {
        _observationLaunch = observationLaunch;
        _elevatedMap = observationLaunch is not null;
        Title = _elevatedMap ? "かわったよ | 通信マップ（管理者）" : "かわったよ | 通信マップ";
        AutomationProperties.SetAutomationId(this, "CommunicationMap");
        Width = 1440;
        Height = 790;
        MinWidth = 755;
        MinHeight = 500;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        InstallMapAppearance();
        LoadOrganization();
        if (observationLaunch is not null)
        {
            _preferences.Display = _preferences.Display with { AlwaysObserve = observationLaunch.Automatic };
        }
        _packetReplay = new MapPacketReplayView(this, GetReplaySets);
        _packetReplay.TopologyChanged += () => RefreshReplayTopology();
        var commands = new List<Button> { MapSettingsButton() };
        if (commonSettings is not null) commands.Add(commonSettings(this));
        if (tools is not null) commands.Add(tools());
        Content = WindowCommandBar.Wrap(this, BuildMockShell(BuildBody()), "collector-caption.png", commands.ToArray());
        SetReplayVisible(false);
        ApplyDisplayPreferences();
        UpdateObservationStatus();
        _timer.Tick += async (_, _) => await Refresh();
        _trafficTimer.Tick += (_, _) => ObserveTrafficTick();
        _canvas.PointerPressed += (_, args) =>
        {
            // 図の背景だけで選択を解除する。ピンや線に対する操作とは分ける。
            if (ReferenceEquals(args.Source, _canvas) && args.GetCurrentPoint(_canvas).Properties.IsLeftButtonPressed)
            {
                Select(null);
                _mockSelection = null;
                UpdateMockAction();
            }
        };
        _mapViewport?.AddHandler(KeyDownEvent, (_, args) =>
        {
            if (args.Key != Key.Escape || (_selected is null && _selectedLines.Count == 0)) return;
            Select(null);
            args.Handled = true;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        Opened += async (_, _) => { _timer.Start(); await Refresh(); };
        Closing += ProtectCaptureOnClose;
        Closed += (_, _) =>
        {
            _closed = true;
            _timer.Stop();
            StopObservation();
            _traceWork?.Cancel();
            _packetReplay.Close();
            _mockEditor?.Close();
        };
    }

    private Control BuildBody()
    {
        var pause = ActionButton("表示を一時停止", () => { });
        pause.Click += async (_, _) =>
        {
            _paused = !_paused;
            pause.Content = _paused ? "表示を再開" : "表示を一時停止";
            if (_paused)
            {
                _status.Text = "表示を一時停止中";
                _traceWork?.Cancel();
            }
            else
            {
                await Refresh();
            }
        };
        _udpToggle.IsCheckedChanged += (_, _) => Render(true);
        _externalToggle.IsCheckedChanged += (_, _) =>
        {
            if (_externalToggle.IsChecked != true)
            {
                _traceWork?.Cancel();
            }
            Render(true);
        };
        AutomationProperties.SetAutomationId(_search, "MapProcessSearch");
        var toolbar = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 6, 4, 3) };
        var observe = ObservationButton();
        observe.Classes.Add("map-accent");
        foreach (var control in new Control[] { _observationBadge, observe, pause,
                     ActionButton("再整列", ResetMapArrangement), _externalToggle, _udpToggle,
                     ActionButton("−", () => SetZoom(_zoom / 1.15)), _zoomLabel,
                     ActionButton("＋", () => SetZoom(_zoom * 1.15)), ActionButton("等倍", () => SetZoom(1)),
                     ActionButton("全体表示", FitMap),
                     _groups, _groupName, ActionButton("表示セット作成", NewGroup) })
        {
            control.Margin = new Thickness(0, 0, 6, 4);
            toolbar.Children.Add(control);
        }
        _search.TextChanged += (_, _) => FillProcesses();
        _processList.SelectionChanged += (_, _) =>
        {
            if (!_updating)
            {
                Render(true);
            }
        };
        AutomationProperties.SetAutomationId(_processList, "MapProcesses");
        AutomationProperties.SetAutomationId(_status, "MapStatus");

        var split = new Grid { ColumnDefinitions = new("182,8,*,8,236") };
        var processes = ProcessPane();
        var details = DetailPane();
        AddColumn(split, processes, 0);
        AddColumn(split, GraphPane(), 2);
        AddColumn(split, details, 4);

        _timeline.Background = Brushes.Transparent;
        _timeline.FontFamily = new FontFamily("Consolas, Yu Gothic UI");
        var events = SectionTitle("送受信イベント（本文なし）");
        events.Margin = new Thickness(10, 6, 10, 0);
        _historyPane = Card(new StackPanel { Spacing = 2, Children = { events, _timeline } });
        _historyPane.Margin = new Thickness(0, 7, 0, 0);
        _gateways.Classes.Add("map-muted");
        _gateways.Margin = new Thickness(2, 4, 0, 0);
        _status.Classes.Add("map-muted");
        _status.Margin = new Thickness(2, 2, 0, 5);
        var panel = new Grid { RowDefinitions = new("Auto,Auto,*,Auto,Auto") };
        _liveToolbar = Card(toolbar);
        SetRow(panel, _liveToolbar, 0);
        SetRow(panel, _status, 1);
        SetRow(panel, split, 2);
        SetRow(panel, _historyPane, 3);
        SetRow(panel, _gateways, 4);
        var shell = new Grid { RowDefinitions = new("Auto,*,0,0"), Margin = new Thickness(8, 5, 8, 5) };
        SetRow(shell, BuildCaptureCommands(), 0);
        SetRow(shell, panel, 1);
        var replaySplitter = new GridSplitter { ResizeDirection = GridResizeDirection.Rows,
            ResizeBehavior = GridResizeBehavior.PreviousAndNext, IsVisible = false };
        replaySplitter.Bind(BackgroundProperty, DesktopAppearance.Resource(Divider));
        ToolTip.SetTip(replaySplitter, "ドラッグして通信図とパケット一覧の高さを調整");
        SetRow(shell, replaySplitter, 2);
        SetRow(shell, _packetReplay.Body, 3);

        double replayRatio = 0.8;
        bool replayPanelsShown = false;
        _setReplayPanelLayout = replay =>
        {
            _liveToolbar.IsVisible = _status.IsVisible = _gateways.IsVisible =
                processes.IsVisible = details.IsVisible = !replay;
            _historyPane.IsVisible = !replay && _preferences.Display.ShowTimeline;
            int[] widths = replay ? [0, 0, 0, 0] : [182, 8, 8, 236];
            int[] columns = [0, 1, 3, 4];
            for (int i = 0; i < columns.Length; i++)
                split.ColumnDefinitions[columns[i]].Width = new GridLength(widths[i]);
            // 再生中に調整した上下比率は再生へ戻ると復元し、ライブには持ち込まない。
            if (replayPanelsShown && !replay && shell.RowDefinitions[1].ActualHeight > 0 && shell.RowDefinitions[3].ActualHeight > 0)
                replayRatio = Math.Clamp(shell.RowDefinitions[3].ActualHeight / shell.RowDefinitions[1].ActualHeight, 0.25, 4);
            if (replay != replayPanelsShown)
            {
                shell.RowDefinitions[1].Height = new GridLength(1, GridUnitType.Star);
                shell.RowDefinitions[2].Height = new GridLength(replay ? 6 : 0);
                shell.RowDefinitions[3].Height = replay ? new GridLength(replayRatio, GridUnitType.Star) : new GridLength(0);
                replayPanelsShown = replay;
            }
            replaySplitter.IsVisible = replay;
            _updateScopeHeadings?.Invoke();
        };
        return shell;
    }

    private static void AddColumn(Grid grid, Control item, int column)
    {
        Grid.SetColumn(item, column);
        grid.Children.Add(item);
    }

    private async Task Refresh()
    {
        if (_loading || (_paused && _observer is null && !_preferences.Display.AlwaysObserve) || _closed)
        {
            return;
        }
        _loading = true;
        try
        {
            // 表示セットを切り替えても、通信口を持たない登録済みプロセスの配置番号を維持する。
            var registered = _preferences.Groups.Values.SelectMany(members => members)
                .Where(member => !IsExternalKey(member)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var data = await Task.Run(() => WindowsMapSnapshot.Read(registered));
            if (_closed)
            {
                return;
            }
            CollectTraffic(data, refreshScope: true);
            await EnsureAutomaticObservation(data);
            // 非同期の開始処理中に閉じられた場合はGUIを更新しない。
            if (_closed)
            {
                return;
            }
            if (_paused)
            {
                return;
            }
            _snapshot = data;
            FillProcesses();
            await ApplyElevatedSelection();
            if (_closed) return;
            Render();
            _ = QueueTrace();
        }
        catch (Exception e)
        {
            if (!_closed)
            {
                _status.Text = "接続情報を取得できません。";
                AppLog.Warning("map.snapshot.failed", e);
            }
        }
        finally
        {
            _loading = false;
        }
    }

    private void FillProcesses()
    {
        if (_snapshot is not { } data)
        {
            return;
        }
        string? previous = (_processList.SelectedItem as MapProcessItem)?.Process.Key;
        string query = _search.Text?.Trim() ?? "";
        var socketOwners = data.Sockets.Select(s => s.Pid).ToHashSet();
        string[] registered = SelectedGroup is { } group ? _preferences.Groups[group] : [];
        var list = data.Processes.Values.Where(p => socketOwners.Contains(p.Pid) ||
                p.Path is { } path && registered.Contains(path, StringComparer.OrdinalIgnoreCase))
            .Select(p => new MapProcessItem(p, _preferences.ProcessDisplayName(p)))
            .Where(item => item.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                item.Process.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                item.Process.Pid.ToString().Contains(query, StringComparison.Ordinal))
            .OrderBy(item => item.DisplayName, StringComparer.OrdinalIgnoreCase).ThenBy(item => item.Process.Pid).ToArray();
        if (_processList.ItemsSource is MapProcessItem[] current && list.SequenceEqual(current))
        {
            return;
        }
        _updating = true;
        _processList.ItemsSource = list;
        _processList.SelectedItem = list.FirstOrDefault(p => p.Process.Key == previous);
        _updating = false;
    }

    private void Render(bool force = false, bool reset = false)
    {
        if (_showingReplay || _snapshot is not { } data || _mapDrag is not null || _nodeGroupMenu?.IsOpen == true)
        {
            return;
        }
        var paths = SelectedGroup is { } group ? _preferences.Groups[group] : [];
        var focus = data.Processes.Values.Where(p => p.Path is not null && paths.Contains(p.Path, StringComparer.OrdinalIgnoreCase))
            .Select(p => p.Pid).ToHashSet();
        if ((_processList.SelectedItem as MapProcessItem)?.Process is { } selected)
        {
            focus.Add(selected.Pid);
            _lastProcessHistoryScope = selected.Key;
        }
        // 模擬を起動したら、表示セットの構成を変えずにその PID を図に加える。
        if (_mockEditor?.Pid is int mockPid && data.Processes.TryGetValue(mockPid, out var mock) &&
            _mockEditor.MockName(mock) is not null)
        {
            focus.Add(mockPid);
        }
        var externalMembers = _externalToggle.IsChecked == true
            ? paths.Where(IsExternalKey).ToHashSet(StringComparer.OrdinalIgnoreCase) : null;
        var graph = CommunicationMap.Build(data, focus, 42, _recentTraffic, externalMembers);
        var active = (_processList.SelectedItem as MapProcessItem)?.Process;
        bool outsideSet = active is not null && (active.Path is null || !paths.Contains(active.Path, StringComparer.OrdinalIgnoreCase));
        string? historyScope = SelectedGroup is { } groupName
            ? SetHistoryKey(groupName) + (outsideSet ? active!.Key : "")
            : _lastProcessHistoryScope;
        graph = _linkHistory.Apply(historyScope, graph, _recentTraffic, DateTimeOffset.UtcNow, _observer is not null);
        if (_externalToggle.IsChecked != true)
        {
            graph = graph with { Nodes = graph.Nodes.Where(n => !n.Key.StartsWith("remote:", StringComparison.Ordinal)).ToArray(),
                Edges = graph.Edges.Where(e => !e.RightNode.StartsWith("remote:", StringComparison.Ordinal)).ToArray() };
        }
        if (_udpToggle.IsChecked != true)
        {
            graph = graph with { Nodes = graph.Nodes.Select(n => n with
                { Pins = n.Pins.Where(p => p.Protocol != "UDP").ToArray() }).ToArray(),
                Edges = graph.Edges.Where(e => e.Protocol != "UDP").ToArray() };
        }
        graph = IncludeSetMembers(graph, data, paths);
        if (_preferences.Display.BundleByAddress) graph = _bundles.Apply(graph);
        else _bundles.Clear();
        _status.Text = (data.Incomplete ? "一部取得不可" : $"更新 {data.Observed:HH:mm:ss}") +
            (graph.Omitted == 0 ? "" : $" · 省略 {graph.Omitted} 件") + _preferencesNotice;
        _gateways.Text = data.Gateways.Length == 0 ? "OSのゲートウェイ：未取得" : "OSのゲートウェイ（経路の参考）: " + string.Join("  /  ", data.Gateways);
        string signature = string.Join("|", graph.Nodes.OrderBy(n => n.Key, StringComparer.Ordinal).Select(n =>
                n.Key + ":" + n.Historical + ":" + n.MissingPath + ":" + string.Join(',',
                    n.Pins.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Key + p.Status)))) +
            ";" + string.Join("|", graph.Edges.OrderBy(e => e.Key, StringComparer.Ordinal).Select(e =>
                e.Key + ":" + (e.LeftNode == e.RightNode ? "" : $"{e.Server}:{e.Data}:{e.IsIdle}:{e.IsHistorical}:") +
                string.Join(',', _bundles.Members(e).Select(m => m.Key))));
        var previousGraph = _graph;
        _graph = graph;
        UpdateMockAction();
        if (_selectedLines.Count != 0)
        {
            var keys = graph.Edges.Select(e => e.Key).ToHashSet(StringComparer.Ordinal);
            _selectedLines.IntersectWith(keys);
            if (_selected is not null && !keys.Contains(_selected)) _selected = _selectedLines.LastOrDefault();
        }
        _mapCount.Text = graph.Nodes.Length == 0 ? "プロセス未選択" :
            $"プロセス {graph.Nodes.Count(n => n.Process is not null && !n.Historical)}   /   通信線 {graph.Edges.Length}";
        RefreshTimeline();
        if (force || signature != _lastRender)
        {
            _lastRender = signature;
            DrawGraph(graph, reset);
            ShowSelection();
        }
        else
        {
            RefreshSelfWireActivity(graph);
            var selectedSelf = graph.Edges.FirstOrDefault(e => e.Key == _selected && e.LeftNode == e.RightNode);
            if (selectedSelf is not null && selectedSelf != previousGraph?.Edges.FirstOrDefault(e => e.Key == _selected))
                ShowSelection();
        }
    }

#if KAWATTAYO_SMOKE
    internal async Task<bool> VerifyLoopbackForSmoke(int pid, CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            var item = (_processList.ItemsSource as MapProcessItem[])?.FirstOrDefault(i => i.Process.Pid == pid);
            if (item is not null)
            {
                _processList.SelectedItem = item;
                return _graph?.Edges.Any(e => e.Server != MapServer.Unknown &&
                    e.LeftNode == e.RightNode && e.LeftPin.Contains("127.0.0.1", StringComparison.Ordinal)) == true &&
                    _selfPins.Count > 0 && _selfOverlay.Children.Count == 0;
            }
            await Task.Delay(100);
        }
        throw new IOException($"TCP試験のPID {pid} が一覧にありません。状態: {_status.Text}; " +
            $"所有者数: {_snapshot?.Processes.Count}; ソケット数: {_snapshot?.Sockets.Length}; 対象ソケット数: " +
            $"{_snapshot?.Sockets.Count(s => s.Pid == pid)}");
    }
#endif

    private void RefreshTimeline()
    {
        var edge = _graph?.Edges.FirstOrDefault(e => e.Key == _selected);
        var node = _graph?.Nodes.FirstOrDefault(n => n.Key == _selected ||
            _selected?.StartsWith(n.Key + "/", StringComparison.Ordinal) == true);
        var visible = _recentTraffic.Where(m => _graph?.Nodes.Any(n => n.Process?.Pid == m.Pid) == true);
        if (edge is not null)
        {
            var matches = _bundles.Members(edge).SelectMany(e => new[] { MapFlowMotion.Forward(e), MapFlowMotion.Backward(e) }).ToHashSet();
            visible = visible.Where(m => matches.Contains(MapFlowMotion.EventKey(m)));
        }
        else if (node?.Process is { } process)
        {
            visible = visible.Where(m => m.Pid == process.Pid);
        }
        var labels = visible.OrderByDescending(m => m.Time).Take(20)
            .Select(m => $"{m.Time.ToLocalTime():HH:mm:ss.fff}   {m.Protocol}   {m.Source} → {m.Destination}   {(m.Send ? "送信" : "受信")}  ·  {m.Bytes} B")
            .ToArray();
        if (_timeline.ItemsSource is not string[] old || !labels.SequenceEqual(old))
        {
            _timeline.ItemsSource = labels;
        }
    }

    private static TextBlock Label(string label) => new() { Text = label, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };

    private static Button ActionButton(string text, Action action)
    {
        var button = new Button { Content = text };
        button.Click += (_, _) => action();
        return button;
    }

    private sealed record MapProcessItem(MapProcess Process, string DisplayName)
    {
        public override string ToString() => $"{DisplayName} · {Process.Pid}";
    }
}
