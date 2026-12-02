using TrafficLab;
using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace ShareFileWatch;

/// @brief 保存された通信だけを再生し、パケットをネットワークへ再送信しない。
internal sealed class MapPacketReplayView
{
    private sealed record Scope(string Label, Func<MapReplayRow, bool> Include)
    {
        public override string ToString() => Label;
    }

    private static readonly FilePickerFileType Captures = new("パケット記録（ETL / PCAPNG / PCAP）") { Patterns = ["*.etl", "*.pcapng", "*.pcap"] };
    private static readonly FilePickerFileType NetshConverter = new("Microsoft etl2pcapng") { Patterns = ["etl2pcapng.exe"] };
    private string? _netshConverter;
    private CaptureMessageCatalog? _messageCatalog;
    private readonly SelectableTextBlock _decoded = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button _reloadMessages = new() { Content = "メッセージ定義を再読込" };
    private CancellationTokenSource? _inspect;
    private readonly Window _owner;
    private readonly Func<IReadOnlyList<MapReplaySet>> _getSets;
    internal Control Body { get; }
    internal WrapPanel Toolbar { get; }
    internal bool HasRecording => _recording is not null;
    internal string Status => _status.Text ?? "";
    private readonly ComboBox _filter = new() { Width = 255, MaxDropDownHeight = 350, IsEnabled = false };
    private readonly ListBox _packets = new();
    private readonly MapReplayGraphView _graph = new();
    private readonly TextBlock _status = new() { Text = "PCAPNG を開いてください。", TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _diagramSummary = new() { Text = "通信図", TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _current = new() { Text = "パケットを選択してください。", TextWrapping = TextWrapping.Wrap };
    private readonly SelectableTextBlock _payload = new() { FontFamily = new FontFamily("Consolas"), TextWrapping = TextWrapping.NoWrap };
    private readonly Button _play = new() { Content = "▶ 再生", IsEnabled = false };
    private readonly Button _previous = new() { Content = "前のパケット", IsEnabled = false };
    private readonly Button _next = new() { Content = "次のパケット", IsEnabled = false };
    private readonly DispatcherTimer _timer = new();
    private Dictionary<string, int[]> _flowIndices = new(StringComparer.Ordinal);
    private CancellationTokenSource? _load;
    private MapReplayRecording? _recording;
    private MapReplayRow[] _filtered = [];
    private int _index = -1;
    private bool _playing;
    private bool _refresh;
    private bool _closed;

    internal MapPacketReplayView(Window owner, Func<IReadOnlyList<MapReplaySet>> getSets)
    {
        _owner = owner;
        _getSets = getSets;
        AutomationProperties.SetAutomationId(_packets, "MapReplayPacketList");
        AutomationProperties.SetAutomationId(_previous, "MapReplayPrevious");
        AutomationProperties.SetAutomationId(_next, "MapReplayNext");
        AutomationProperties.SetAutomationId(_play, "MapReplayPlay");
        AutomationProperties.SetAutomationId(_filter, "MapReplayScope");
        AutomationProperties.SetAutomationId(_current, "MapReplayCurrent");
        AutomationProperties.SetAutomationId(_payload, "MapReplayPayload");
        AutomationProperties.SetAutomationId(_decoded, "MapReplayDecoded");
        AutomationProperties.SetAutomationId(_reloadMessages, "MapReplayReloadMessages");
        _reloadMessages.Click += async (_, _) => await ReloadMessages(TrafficLabIntegration.RegistrationDirectory);

        _play.Click += (_, _) => TogglePlayback();
        _previous.Click += (_, _) => { StopPlayback(); Seek(_index - 1); };
        _next.Click += (_, _) => { StopPlayback(); Seek(_index + 1); };
        _timer.Tick += (_, _) => PlaybackTick();
        _filter.SelectionChanged += (_, _) => ApplyFilter();
        _packets.SelectionChanged += (_, _) =>
        {
            if (_refresh || _packets.SelectedIndex < 0 || _packets.SelectedIndex == _index) return;
            StopPlayback();
            Seek(_packets.SelectedIndex, scroll: false);
        };
        _graph.FlowClicked += ShowNearestPacket;

        var top = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 8, LineSpacing = 5 };
        Toolbar = top;
        top.Children.Add(_previous);
        top.Children.Add(_play);
        top.Children.Add(_next);
        top.Children.Add(_filter);
        top.Children.Add(_reloadMessages);

        var graphHost = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(_diagramSummary, Dock.Top);
        _diagramSummary.Margin = new Thickness(0, 0, 0, 6);
        graphHost.Children.Add(_diagramSummary);
        graphHost.Children.Add(new ScrollViewer { Content = _graph,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto });

        var listHost = new DockPanel { LastChildFill = true };
        var packetHeading = new TextBlock { Text = "パケット一覧", Margin = new Thickness(0, 0, 0, 6) };
        DockPanel.SetDock(packetHeading, Dock.Top);
        listHost.Children.Add(packetHeading);
        listHost.Children.Add(_packets);

        var detail = new DockPanel { LastChildFill = true };
        var heading = new StackPanel { Spacing = 6, Margin = new Thickness(0, 0, 0, 8) };
        heading.Children.Add(new TextBlock { Text = "現在のパケット", FontWeight = FontWeight.SemiBold });
        heading.Children.Add(_current);
        heading.Children.Add(new Separator());

        DockPanel.SetDock(heading, Dock.Top);
        detail.Children.Add(heading);
        detail.Children.Add(new TabControl { SelectedIndex = 0, ItemsSource = new[]
        {
            new TabItem { Header = "デコード", Content = new ScrollViewer { Content = _decoded } },
            new TabItem { Header = "16進／ASCII", Content = new ScrollViewer { Content = _payload,
                HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto } },
        } });
        _decoded.Text = "パケットを選択してください。";

        var grid = new Grid { RowDefinitions = new RowDefinitions("3*,5,2*"), ColumnDefinitions = new ColumnDefinitions("3*,5,2*") };
        Add(graphHost, 0, 0);
        Add(listHost, 2, 0);
        Add(new GridSplitter { ResizeDirection = GridResizeDirection.Rows }, 1, 0);
        var vertical = new GridSplitter { ResizeDirection = GridResizeDirection.Columns };
        Grid.SetRowSpan(vertical, 3);
        Add(vertical, 0, 1);
        Grid.SetRowSpan(detail, 3);
        Add(detail, 0, 2);

        var layout = new DockPanel { Margin = new Thickness(14) };
        DockPanel.SetDock(_status, Dock.Bottom);
        _status.Margin = new Thickness(0, 8, 0, 0);
        layout.Children.Add(_status);
        layout.Children.Add(grid);
        Body = layout;
        _ = ReloadMessages(TrafficLabIntegration.RegistrationDirectory, showStatus: false);
        AutomationProperties.SetAutomationId(layout, "MapReplayBody");

        void Add(Control item, int row, int column)
        {
            Grid.SetRow(item, row);
            Grid.SetColumn(item, column);
            grid.Children.Add(item);
        }
    }

    internal async Task<(bool Loaded, string? Error)> PickFiles(bool folders = false)
    {
        try
        {
            string[] locations = folders ? await PickFolders() : await PickPacketFiles();
            // キャンセルでライブ表示や読み込み済みの記録を切り替えない。
            if (locations.Length == 0)
            {
                return (false, null);
            }
            _inspect?.Cancel();
            using var inspect = new CancellationTokenSource();
            _inspect = inspect;
            MapReplayCaptureFolder[] groups;
            try
            {
                groups = await Task.Run(() => MapReplaySupportImport.Discover(locations, inspect.Token), inspect.Token);
            }
            finally
            {
                if (ReferenceEquals(_inspect, inspect)) _inspect = null;
            }
            if (_closed)
            {
                return (false, null);
            }
            if (MapReplaySupportImport.NeedsNetshConverter(groups) && !File.Exists(_netshConverter))
            {
                _netshConverter = await PickNetshConverter();
            }
            bool loaded = !_closed && await OpenSupport(groups, _netshConverter);
            return (loaded, loaded || _closed ? null : Status);
        }
        catch (OperationCanceledException)
        {
            return (false, null);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException)
        {
            return (false, "記録の選択に失敗しました: " + e.Message);
        }
    }

    private async Task<string[]> PickPacketFiles()
    {
        var selected = await _owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "通信記録を開く（ETL・PCAPNG・PCAP を複数選択）",
            AllowMultiple = true,
            FileTypeFilter = [Captures]
        });
        return selected.Select(item => item.TryGetLocalPath()).OfType<string>().ToArray();
    }

    private async Task<string[]> PickFolders()
    {
        var selected = await _owner.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "採取フォルダを開く（PCごとのフォルダまたはその親）",
            AllowMultiple = true
        });
        return selected.Select(item => item.TryGetLocalPath()).OfType<string>().ToArray();
    }

    private async Task<string?> PickNetshConverter()
    {
        var selected = await _owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "netsh の ETL を変換する Microsoft 製 etl2pcapng.exe を指定（不要ならキャンセル）",
            FileTypeFilter = [NetshConverter]
        });
        return selected.FirstOrDefault()?.TryGetLocalPath();
    }

    internal Task<bool> OpenSupport(MapReplayCaptureFolder[] folders, string? converter = null) =>
        LoadRecording(token => MapReplaySupportImport.Load(folders, converter, WindowsCommandRunner.Shared, token));

    internal Task<bool> OpenSaved(string path, ICommandRunner commands,
        Func<string, CancellationToken, MapReplayEtlOwners.Inspection>? inspect) =>
        LoadRecording(token => MapReplaySupportImport.Load(MapReplaySupportImport.Discover([path], token, inspect),
            null, commands, token));

    internal void Close()
    {
        _closed = true;
        _inspect?.Cancel();
        StopPlayback();
        _load?.Cancel();
    }

    internal void Pause() => StopPlayback();

    private async Task<bool> LoadRecording(Func<CancellationToken, Task<MapReplayRecording>> load)
    {
        StopPlayback();
        _load?.Cancel();
        using var cancellation = new CancellationTokenSource();
        _load = cancellation;
        _status.Text = "記録を読み込んでいます…";
        try
        {
            var recording = await Task.Run(() => load(cancellation.Token), cancellation.Token);
            // 閉じた画面へ古い読み込み結果を反映しない。
            if (_closed || cancellation.IsCancellationRequested)
            {
                return false;
            }
            _recording = recording;
            ResetScopes();
            return true;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            if (!_closed && !cancellation.IsCancellationRequested)
                _status.Text = "通信記録を読み込めません: " + e.Message;
            return false;
        }
        finally
        {
            if (ReferenceEquals(_load, cancellation)) _load = null;
        }
    }

    private void ResetScopes()
    {
        if (_recording is not { } recording) return;
        var scopes = new List<Scope> { new("すべての通信", _ => true) };
        foreach (var machine in recording.Rows.Where(row => row.Machine is not null).DistinctBy(row => row.Machine))
        {
            scopes.Add(new(machine.MachineLabel!, row => row.Machine == machine.Machine));
        }
        var owners = recording.Rows.SelectMany(row => new[] { row.SourceOwner, row.DestinationOwner })
            .OfType<MapReplayOwner>().DistinctBy(owner => owner.Key)
            .OrderBy(owner => owner.Name, StringComparer.OrdinalIgnoreCase).ThenBy(owner => owner.Pid);
        foreach (var owner in owners)
            scopes.Add(new(owner.Label, row => row.SourceOwner?.Key == owner.Key || row.DestinationOwner?.Key == owner.Key));
        foreach (var set in _getSets())
            scopes.Add(new("セット: " + set.Name, row => row.Matches(set)));
        _filter.ItemsSource = scopes;
        _filter.IsEnabled = scopes.Count > 1;
        var oldIndex = _filter.SelectedIndex;
        _filter.SelectedIndex = 0;
        if (oldIndex == 0) ApplyFilter();
    }

    private void ApplyFilter()
    {
        if (_recording is not { } recording || _filter.SelectedItem is not Scope scope) return;
        StopPlayback();
        _index = -1;
        _filtered = recording.Rows.Where(scope.Include).ToArray();
        _flowIndices = _filtered.Select((row, index) => (Key: row.FlowKey, Index: index))
            .Where(entry => entry.Key.Length != 0).GroupBy(entry => entry.Key)
            .ToDictionary(group => group.Key, group => group.Select(entry => entry.Index).ToArray(), StringComparer.Ordinal);
        _graph.SetRows(_filtered);
        _refresh = true;
        try
        {
            _packets.ItemsSource = _filtered.Select(PacketLabel).ToArray();
            _packets.SelectedIndex = -1;
        }
        finally { _refresh = false; }
        Seek(_filtered.Length == 0 ? -1 : 0);
        bool ownership = recording.Rows.Any(row => row.SourceOwner is not null || row.DestinationOwner is not null);
        _status.Text = $"表示 {_filtered.Length:N0} / {recording.Rows.Length:N0} パケット" +
            (ownership ? " · プロセスは記録したETWから推定" : " · プロセス情報なし（IPで表示）") +
            (recording.Limited ? " · 読み込み上限に達しました" : "") +
            (recording.OwnershipWarning ? " · 一部のプロセス記録を読めませんでした" : "") +
            (recording.ImportWarnings.Length == 0 ? "" : "\n" + string.Join(" / ", recording.ImportWarnings.Take(3)) +
                (recording.ImportWarnings.Length > 3 ? $" ほか {recording.ImportWarnings.Length - 3} 件" : ""));
    }

    private void Seek(int index, bool scroll = true)
    {
        _index = Math.Clamp(index, -1, _filtered.Length - 1);
        _refresh = true;
        try
        {
            _packets.SelectedIndex = _index;
            if (_index >= 0 && scroll) _packets.ScrollIntoView(_index);
        }
        finally { _refresh = false; }
        if (_index < 0)
        {
            _current.Text = _filtered.Length == 0 ? "対象パケットがありません。" : "パケットを選択してください。";
            _payload.Text = "";
            _decoded.Text = "パケットを選択してください。";
            _graph.ShowFlow(null);
        }
        else
        {
            var row = _filtered[_index];
            var packet = row.Packet;
            string machine = row.MachineLabel is null ? "" : row.MachineLabel + "\n";
            if (row.CrossMachineInferred)
            {
                machine += "両PCの記録から相手を推定" + Environment.NewLine;
            }
            _current.Text = machine + $"{_index + 1:N0} / {_filtered.Length:N0}  ·  {row.File} #{packet.Number}\n" +
                $"{Stamp(packet)}\n{packet.Protocol}   {packet.Source?.ToString() ?? "不明"} → {packet.Destination?.ToString() ?? "不明"}\n" +
                $"{row.SourceLabel} → {row.DestinationLabel}\n" +
                $"取得 {packet.CapturedLength} / 元 {packet.OriginalLength} byte";
            _payload.Text = Hex(packet);
            ShowDecoded(packet);
            _graph.ShowFlow(row.FlowKey);
        }
        _diagramSummary.Text = $"通信図 · 表示 {_graph.VisibleFlows:N0} / {_graph.TotalFlows:N0} 本" +
            (_graph.TotalFlows > _graph.VisibleFlows ? " · 現在のパケットの線は優先表示" : "") +
            " · 黄: 現在のパケット";
        _previous.IsEnabled = _index > 0;
        _next.IsEnabled = _index + 1 < _filtered.Length;
        _play.IsEnabled = _filtered.Length > 1;
    }

    internal async Task ReloadMessages(string directory, bool showStatus = true)
    {
        _reloadMessages.IsEnabled = false;
        try
        {
            var catalog = await Task.Run(() => CaptureMessageCatalog.Load(directory));
            if (_closed) return;
            _messageCatalog = catalog;
            if (showStatus)
                _status.Text = catalog.Warnings.Count == 0 ? "メッセージ定義を読み込みました。" : string.Join("\n", catalog.Warnings.Take(3));
            else if (catalog.Warnings.Count > 0)
                ToolTip.SetTip(_reloadMessages, string.Join("\n", catalog.Warnings.Take(3)));
            if (_index >= 0 && _index < _filtered.Length) ShowDecoded(_filtered[_index].Packet);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            if (showStatus && !_closed) _status.Text = "メッセージ定義の読込に失敗しました: " + e.Message;
            AppLog.Warning("map.replay.protocol_catalog_failed", e);
        }
        finally { _reloadMessages.IsEnabled = true; }
    }

    private void ShowDecoded(MapReplayPacket packet)
    {
        string fallback = "登録済みのメッセージに一致しません。";
        if (packet.CompleteMessagePayload is not { } payload || packet.Source is null || packet.Destination is null)
        {
            _decoded.Text = "デコード対象の完全な TCP / UDP データがありません。";
            return;
        }
        if (_messageCatalog is null)
        {
            _decoded.Text = "メッセージ定義が読み込まれていません。";
            return;
        }
        var decoded = _messageCatalog.Match(packet.Protocol, packet.Source.Port, packet.Destination.Port, payload, out bool ambiguous);
        if (decoded is null)
        {
            _decoded.Text = ambiguous ? "複数の定義に一致したため、メッセージを特定できません。" : fallback;
            return;
        }
        var result = new StringBuilder().Append("メッセージ：").AppendLine(decoded.Name);
        foreach (var field in decoded.Values)
            result.Append(field.Field).Append(" = ").AppendLine(field.Value.Replace("\r", "\\r", StringComparison.Ordinal)
                .Replace("\n", "\\n", StringComparison.Ordinal).Replace("\t", "\\t", StringComparison.Ordinal));
        _decoded.Text = result.ToString();
    }

    private void ShowNearestPacket(string key)
    {
        if (!_flowIndices.TryGetValue(key, out var indices)) return;
        StopPlayback();
        int at = Array.BinarySearch(indices, _index);
        if (at < 0) at = Math.Max(0, ~at - 1);
        Seek(indices[at]);
    }

    private void TogglePlayback()
    {
        if (_playing) { StopPlayback(); return; }
        if (_filtered.Length < 2) return;
        if (_index < 0 || _index == _filtered.Length - 1) Seek(0);
        _playing = true;
        _play.Content = "⏸ 一時停止";
        ScheduleNext();
    }

    private void PlaybackTick()
    {
        _timer.Stop();
        if (!_playing) return;
        Seek(_index + 1);
        ScheduleNext();
    }

    private void ScheduleNext()
    {
        if (_index + 1 >= _filtered.Length) { StopPlayback(); return; }
        var now = _filtered[_index].Packet.Time;
        var next = _filtered[_index + 1].Packet.Time;
        double ms = now.HasValue && next.HasValue ? (next.Value - now.Value).TotalMilliseconds : 100;
        // 人が追える速度を下限とし、長い無通信区間を短縮する。
        _timer.Interval = TimeSpan.FromMilliseconds(Math.Clamp(ms, 40, 2000));
        _timer.Start();
    }

    private void StopPlayback()
    {
        _timer.Stop();
        _playing = false;
        _play.Content = "▶ 再生";
    }

    private static string Stamp(MapReplayPacket packet) =>
        packet.Time?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss.ffffff", CultureInfo.InvariantCulture) ?? "時刻なし";

    private static string PacketLabel(MapReplayRow row)
    {
        var p = row.Packet;
        string machine = row.Machine is null ? "" : $"PC {row.Machine} · ";
        return machine + $"#{p.Number}  {p.Time?.ToLocalTime():HH:mm:ss.fff}   {p.Protocol}   " +
            $"{p.Source?.ToString() ?? "?"} → {p.Destination?.ToString() ?? "?"}    {p.OriginalLength} B";
    }

    private static string Hex(MapReplayPacket packet)
    {
        if (packet.PayloadPreview.Length == 0) return "表示するデータがありません。";
        var result = new StringBuilder();
        if (packet.Source is null) result.AppendLine("ペイロード未解析（取得データの一部）");
        if (packet.CapturedPayloadLength > packet.PayloadPreview.Length)
            result.AppendLine($"先頭 {packet.PayloadPreview.Length} / {packet.CapturedPayloadLength} byte");
        for (int i = 0; i < packet.PayloadPreview.Length; i += 16)
        {
            int count = Math.Min(16, packet.PayloadPreview.Length - i);
            result.Append(i.ToString("X4", CultureInfo.InvariantCulture)).Append("  ");
            for (int j = 0; j < 16; j++)
            {
                if (j < count) result.Append(packet.PayloadPreview[i + j].ToString("X2", CultureInfo.InvariantCulture));
                else result.Append("  ");
                result.Append(' ');
            }
            result.Append(" |");
            for (int j = 0; j < count; j++)
            {
                byte b = packet.PayloadPreview[i + j];
                result.Append(b is >= 32 and <= 126 ? (char)b : '.');
            }
            result.AppendLine("|");
        }
        return result.ToString();
    }
}
