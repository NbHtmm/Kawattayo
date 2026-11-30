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
    private readonly ListBox _processList = new() { MaxHeight = 420 };
    private readonly TextBox _search = new() { PlaceholderText = "プロセス名・PID", Width = 170 };
    private readonly TextBlock _status = Label("読み込み中…");
    private readonly Canvas _canvas = new() { Width = 855, Height = 410, Background = Brushes.Transparent };
    private readonly StackPanel _details = new() { Spacing = 7, Margin = new Thickness(10) };
    private readonly TextBlock _gateways = Label("");
    private readonly ListBox _timeline = new() { MaxHeight = 120 };
    private readonly CommunicationMapLayout _layout = new();
    private MapSnapshot? _snapshot;
    private MapGraph? _graph;
    private string? _selected;
    private string? _lastRender;
    private bool _loading, _paused, _closed, _updating;
    private bool _udp = true, _external = true;

    internal CommunicationMapWindow(Func<Button> tools, Func<Window, Button> commonSettings)
    {
        Title = "かわったよ | 通信マップ";
        AutomationProperties.SetAutomationId(this, "CommunicationMap");
        Width = 1310;
        Height = 790;
        MinWidth = 755;
        MinHeight = 500;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        LoadOrganization();
        Content = WindowCommandBar.Wrap(this, BuildBody(), "collector-caption.png", commonSettings(this), tools());
        _timer.Tick += async (_, _) => await Refresh();
        Opened += async (_, _) => { _timer.Start(); await Refresh(); };
        Closed += (_, _) => { _closed = true; _timer.Stop(); StopObservation(); };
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
            }
            else
            {
                await Refresh();
            }
        };
        var udp = new CheckBox { Content = "UDPポート", IsChecked = true };
        udp.IsCheckedChanged += (_, _) => { _udp = udp.IsChecked == true; Render(true); };
        var external = new CheckBox { Content = "外部", IsChecked = true };
        external.IsCheckedChanged += (_, _) => { _external = external.IsChecked == true; Render(true); };
        AutomationProperties.SetAutomationId(_search, "MapProcessSearch");
        var toolbar = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8) };
        foreach (var control in new Control[] { _search, _groups, _groupName, ActionButton("表示セット作成", NewGroup), pause,
                     ActionButton("再整列", () => Render(true, reset: true)), ObservationButton(), SaveRecordingButton(), external, udp, _status })
        {
            control.Margin = new Thickness(0, 0, 8, 4);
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

        var left = new DockPanel { Margin = new Thickness(8, 0, 8, 8) };
        var heading = Label("通信中・待ち受け中のプロセス");
        DockPanel.SetDock(heading, Dock.Top);
        left.Children.Add(heading);
        DockPanel.SetDock(_dropTarget, Dock.Bottom);
        left.Children.Add(_dropTarget);
        left.Children.Add(_processList);
        var graph = new ScrollViewer { Content = _canvas, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto };
        var split = new Grid { ColumnDefinitions = new("205,*,260") };
        AddColumn(split, left, 0);
        AddColumn(split, graph, 1);
        AddColumn(split, new ScrollViewer { Content = _details }, 2);
        var routes = new StackPanel { Margin = new Thickness(10, 4), Spacing = 4,
            Children = { _gateways, Label("青：TCP  ·  橙：UDP  ｜  矢印：観測したデータの向き  ｜  S / C：待ち受けから推定した役割") } };
        var history = new StackPanel { Margin = new Thickness(10, 4), Spacing = 3,
            Children = { Label("直近の送受信イベント（本文なし）"), _timeline } };
        var panel = new DockPanel();
        DockPanel.SetDock(toolbar, Dock.Top);
        DockPanel.SetDock(routes, Dock.Bottom);
        DockPanel.SetDock(history, Dock.Bottom);
        panel.Children.Add(toolbar);
        panel.Children.Add(routes);
        panel.Children.Add(history);
        panel.Children.Add(split);
        return panel;
    }

    private static void AddColumn(Grid grid, Control item, int column)
    {
        Grid.SetColumn(item, column);
        grid.Children.Add(item);
    }

    private async Task Refresh()
    {
        if (_loading || (_paused && _observer is null) || _closed)
        {
            return;
        }
        _loading = true;
        try
        {
            var data = await Task.Run(WindowsMapSnapshot.Read);
            if (_closed)
            {
                return;
            }
            CollectTraffic(data);
            if (_paused)
            {
                return;
            }
            _snapshot = data;
            FillProcesses();
            Render();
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
        var list = data.Processes.Values.Where(p => p.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            p.Pid.ToString().Contains(query, StringComparison.Ordinal))
            .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ThenBy(p => p.Pid)
            .Select(p => new MapProcessItem(p)).ToArray();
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
        if (_snapshot is not { } data)
        {
            return;
        }
        var paths = SelectedGroup is { } group ? _preferences.Groups[group] : [];
        var focus = data.Processes.Values.Where(p => p.Path is not null && paths.Contains(p.Path, StringComparer.OrdinalIgnoreCase))
            .Select(p => p.Pid).Take(30).ToHashSet();
        if ((_processList.SelectedItem as MapProcessItem)?.Process is { } selected)
        {
            focus.Add(selected.Pid);
        }
        var graph = CommunicationMap.Build(data, focus, 42, _recentTraffic);
        if (!_external)
        {
            graph = graph with { Nodes = graph.Nodes.Where(n => !n.Key.StartsWith("remote:", StringComparison.Ordinal)).ToArray(),
                Edges = graph.Edges.Where(e => !e.RightNode.StartsWith("remote:", StringComparison.Ordinal)).ToArray() };
        }
        if (!_udp)
        {
            graph = graph with { Nodes = graph.Nodes.Select(n => n with
                { Pins = n.Pins.Where(p => p.Protocol != "UDP").ToArray() }).ToArray(),
                Edges = graph.Edges.Where(e => e.Protocol != "UDP").ToArray() };
        }
        _status.Text = (data.Incomplete ? "一部取得不可" : $"更新 {data.Observed:HH:mm:ss}") +
            (graph.Omitted == 0 ? "" : $" · 省略 {graph.Omitted} 件") + _observationNotice + _preferencesNotice;
        _gateways.Text = data.Gateways.Length == 0 ? "OSのゲートウェイ：未取得" : "OSのゲートウェイ（経路の参考）: " + string.Join("  /  ", data.Gateways);
        string signature = string.Join("|", graph.Nodes.Select(n => n.Key + ":" + string.Join(',', n.Pins.Select(p => p.Key + p.Status)))) +
            ";" + string.Join("|", graph.Edges.Select(e => e.Key + ":" + e.Server + ":" + e.Data));
        _graph = graph;
        RefreshTimeline();
        if (force || signature != _lastRender)
        {
            _lastRender = signature;
            DrawGraph(graph, reset);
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
                    _canvas.Children.OfType<Avalonia.Controls.Shapes.Polyline>().Any();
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
            visible = visible.Where(m => edge.Protocol == m.Protocol &&
                (edge.LeftPin == CommunicationMap.PinKey(m.Protocol, m.Source) && edge.RightPin == CommunicationMap.PinKey(m.Protocol, m.Destination) ||
                 edge.RightPin == CommunicationMap.PinKey(m.Protocol, m.Source) && edge.LeftPin == CommunicationMap.PinKey(m.Protocol, m.Destination)));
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

    private sealed record MapProcessItem(MapProcess Process)
    {
        public override string ToString() => $"{Process.Name} · {Process.Pid}";
    }
}
