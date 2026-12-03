using TrafficLab;
using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace ShareFileWatch;

/// @brief 保存された通信だけを再生し、パケットをネットワークへ再送信しない。
internal sealed partial class MapPacketReplayView
{
    private sealed record Scope(string Label, Func<MapReplayRow, bool> Include)
    {
        public override string ToString() => Label;
    }

    private static readonly FilePickerFileType Captures = new("パケット記録（ETL / PCAPNG / PCAP）") { Patterns = ["*.etl", "*.pcapng", "*.pcap"] };
    private static readonly FilePickerFileType NetshConverter = new("Microsoft etl2pcapng") { Patterns = ["etl2pcapng.exe"] };
    private string? _netshConverter;
    private CaptureMessageCatalog? _messageCatalog;
    private readonly StackPanel _decoded = new();
    private readonly ScrollViewer _decodeScroll = new();
    private readonly Button _reloadMessages = new() { Content = "定義を再読込" };
    private CancellationTokenSource? _inspect;
    private readonly Window _owner;
    private readonly Func<IReadOnlyList<MapReplaySet>> _getSets;
    private readonly Func<IReadOnlyDictionary<string, string>> _snapshotHostNames;
    internal Control Body { get; }
    internal WrapPanel Toolbar { get; }
    internal bool HasRecording => _recording is not null;
    internal string Status => _status.Text ?? "";
    private readonly ComboBox _filter = new() { Width = 180, MaxDropDownHeight = 350, IsEnabled = false };
    private readonly ListBox _packets = new() { Background = Brushes.Transparent };
    private MapReplayTopology _topology = new([]);
    internal event Action? TopologyChanged;
    internal MapReplayTopology Topology => _topology;
    internal int PacketIndex => _index;
    internal MapReplayRow[] MockRows => _filtered;
    internal CaptureMessageCatalog? MockCatalog => _messageCatalog;
    internal string? CurrentFlow => _topology.FlowAt(_index);
    private readonly TextBlock _status = new() { Text = "ETL・PCAPNG・PCAP の記録を開いてください。", TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _current = new() { Text = "未選択", Classes = { "map-muted" } };
    private readonly SelectableTextBlock _packetInfo = new() { TextWrapping = TextWrapping.Wrap };
    private readonly SelectableTextBlock _payload = new() { FontFamily = new FontFamily("Consolas"), TextWrapping = TextWrapping.NoWrap };
    private readonly Button _play = new() { Content = "▶ 再生", IsEnabled = false };
    private readonly Button _previous = new() { Content = "前のパケット", IsEnabled = false };
    private readonly Button _next = new() { Content = "次のパケット", IsEnabled = false };
    private readonly DispatcherTimer _timer = new();
    private CancellationTokenSource? _load;
    private MapReplayRecording? _recording;
    private MapReplayRow[] _filtered = [];
    private int _index = -1;
    private bool _playing;
    private bool _refresh;
    private bool _settingScopes;
    private bool _closed;
    private readonly ReplayPaneDock _paneDock;
    private readonly Func<MapReplayPaneLayout, bool> _savePanes;
    private MapReplayPaneLayout _savedPanes;

    internal MapPacketReplayView(Window owner, Func<IReadOnlyList<MapReplaySet>> getSets,
        Func<IReadOnlyDictionary<string, string>> snapshotHostNames, MapReplayPaneLayout layoutPreference,
        Func<MapReplayPaneLayout, bool> savePanes)
    {
        _owner = owner;
        _getSets = getSets;
        _snapshotHostNames = snapshotHostNames;
        _savePanes = savePanes;
        _savedPanes = layoutPreference;
        AutomationProperties.SetAutomationId(_packets, "MapReplayPacketList");
        AutomationProperties.SetAutomationId(_previous, "MapReplayPrevious");
        AutomationProperties.SetAutomationId(_next, "MapReplayNext");
        AutomationProperties.SetAutomationId(_play, "MapReplayPlay");
        AutomationProperties.SetAutomationId(_filter, "MapReplayScope");
        AutomationProperties.SetAutomationId(_machineFilter, "MapReplayMachines");
        ToolTip.SetTip(_machineFilter, "表示する採取元を複数選べます");
        AutomationProperties.SetAutomationId(_current, "MapReplayCurrent");
        AutomationProperties.SetAutomationId(_status, "MapReplayStatus");
        AutomationProperties.SetAutomationId(_packetInfo, "MapReplayPacketInfo");
        AutomationProperties.SetAutomationId(_payload, "MapReplayPayload");
        AutomationProperties.SetAutomationId(_decoded, "MapReplayDecoded");
        AutomationProperties.SetAutomationId(_reloadMessages, "MapReplayReloadMessages");
        ToolTip.SetTip(_reloadMessages, "通信模擬で登録したメッセージ定義を読み直す");
        _reloadMessages.Click += async (_, _) => await ReloadMessages(TrafficLabIntegration.RegistrationDirectory);

        _play.Click += (_, _) => TogglePlayback();
        _previous.Click += (_, _) => { StopPlayback(); Seek(_index - 1); };
        _next.Click += (_, _) => { StopPlayback(); Seek(_index + 1); };
        _timer.Tick += (_, _) => PlaybackTick();
        _filter.SelectionChanged += (_, _) => { if (!_settingScopes) ApplyFilter(); };
        ConfigurePacketList();
        _packets.SelectionChanged += (_, _) =>
        {
            if (_refresh || _packets.SelectedIndex < 0 || _packets.SelectedIndex == _index) return;
            StopPlayback();
            Seek(_packets.SelectedIndex, scroll: false);
        };

        var top = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 8, LineSpacing = 5 };
        Toolbar = top;
        var transport = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5,
            Children = { _previous, _play, _next } };
        top.Children.Add(transport);
        _play.Classes.Add("map-accent");
        AutomationProperties.SetName(_filter, "再生対象");
        var scopeLabel = new TextBlock { Text = "再生対象", VerticalAlignment = VerticalAlignment.Center,
            Classes = { "map-muted" } };
        top.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6,
            Children = { scopeLabel, _filter } });
        top.Children.Add(_machineFilter);
        top.Children.Add(BuildSequenceButton());

        var listHost = new DockPanel { LastChildFill = true, Margin = new Thickness(10, 8) };
        DockPanel.SetDock(_packetColumnHeader, PanelDock.Top);
        listHost.Children.Add(_packetColumnHeader);
        listHost.Children.Add(_packets);

        var detail = new DockPanel { LastChildFill = true, Margin = new Thickness(10, 8) };
        var heading = new StackPanel { Margin = new Thickness(0, 0, 0, 4) };
        heading.Children.Add(new TextBlock { Text = "選択したパケット · 送信元 → 宛先", FontWeight = FontWeight.SemiBold });
        heading.Children.Add(_packetDirection);

        DockPanel.SetDock(heading, PanelDock.Top);
        detail.Children.Add(heading);
        detail.Children.Add(new TabControl { SelectedIndex = 0, ItemsSource = new[]
        {
            new TabItem { Header = ReplayTabHeader("デコード"), Content = BuildDecodeTab() },
            new TabItem { Header = ReplayTabHeader("16進／ASCII"), Content = new ScrollViewer { Content = _payload,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto } },
            new TabItem { Header = ReplayTabHeader("パケット情報"), Content = new ScrollViewer { Content = _packetInfo } },
        } });
        ShowDecodeNotice("パケットを選択してください。");

        _paneDock = new ReplayPaneDock(CommunicationMapWindow.Card(listHost), CommunicationMapWindow.Card(detail), _savedPanes);
        var resetPanes = new Button { Content = "配置を初期化" };
        AutomationProperties.SetAutomationId(resetPanes, "MapReplayResetPanes");
        ToolTip.SetTip(resetPanes, "タイトルをドラッグすると、パケット一覧と詳細を分割・タブ表示できます。");
        resetPanes.Click += (_, _) => ResetPanes();
        top.Children.Add(resetPanes);

        var layout = new DockPanel { Margin = new Thickness(0, 0, 0, 3) };
        DockPanel.SetDock(_status, PanelDock.Bottom);
        _status.Margin = new Thickness(4, 5, 4, 0);
        _status.Classes.Add("map-muted");
        layout.Children.Add(_status);
        var seek = BuildSeekBar();
        DockPanel.SetDock(seek, PanelDock.Top);
        seek.Margin = new Thickness(0, 0, 0, 4);
        layout.Children.Add(seek);
        DockPanel.SetDock(top, PanelDock.Top);
        top.Margin = new Thickness(4, 1, 4, 4);
        layout.Children.Insert(1, top);
        layout.Children.Add(_paneDock.Control);
        Body = layout;
        _ = ReloadMessages(TrafficLabIntegration.RegistrationDirectory, showStatus: false);
        AutomationProperties.SetAutomationId(layout, "MapReplayBody");

    }

    private static TextBlock ReplayTabHeader(string text) => new()
    {
        Text = text, FontSize = 13, Classes = { "map-muted" }
    };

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

    /// @brief ウィンドウを閉じるかライブに戻る際、実際に変更された配置だけ保存する。
    internal void SavePanes()
    {
        if (_paneDock.Snapshot() is { } current)
        {
            SavePanes(current);
        }
    }

    private void ResetPanes()
    {
        var defaults = new MapReplayPaneLayout();
        _paneDock.Apply(defaults);
        SavePanes(defaults);
    }

    private void SavePanes(MapReplayPaneLayout layout)
    {
        // ドラッグしていない状態で設定ファイルを作ったり更新したりしない。
        if (layout == _savedPanes)
        {
            return;
        }
        if (_savePanes(layout))
        {
            _savedPanes = layout;
            return;
        }
        _status.Text = "再生パネルの配置を保存できません。";
    }

    internal void Close()
    {
        SavePanes();
        _closed = true;
        _inspect?.Cancel();
        Pause();
        _load?.Cancel();
    }

    internal void Pause()
    {
        StopPlayback();
        CancelQueuedSeek();
    }

    private async Task<bool> LoadRecording(Func<CancellationToken, Task<MapReplayRecording>> load)
    {
        Pause();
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
            ClearRecentDecode();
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
        SetCaptureMachines(recording.Rows);
        var owners = recording.Rows.SelectMany(row => new[] { row.SourceOwner, row.DestinationOwner })
            .OfType<MapReplayOwner>().DistinctBy(owner => owner.Key)
            .OrderBy(owner => owner.Name, StringComparer.OrdinalIgnoreCase).ThenBy(owner => owner.Pid);
        foreach (var owner in owners)
            scopes.Add(new(owner.Label, row => row.SourceOwner?.Key == owner.Key || row.DestinationOwner?.Key == owner.Key));
        foreach (var set in _getSets())
            scopes.Add(new("セット: " + set.Name, row => row.Matches(set)));
        _settingScopes = true;
        try
        {
            _filter.ItemsSource = scopes;
            _filter.IsEnabled = scopes.Count > 1;
            _filter.SelectedIndex = 0;
        }
        finally { _settingScopes = false; }
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        if (_recording is not { } recording || _filter.SelectedItem is not Scope scope) return;
        StopPlayback();
        MapReplayRow? selected = _packets.SelectedItem as MapReplayRow;
        _index = -1;
        _filtered = recording.Rows.Where(row => IncludesMachine(row.Machine) && scope.Include(row)).ToArray();
        _topology = new MapReplayTopology(_filtered);
        _refresh = true;
        try
        {
            _packets.ItemsSource = _filtered;
            _packets.SelectedIndex = -1;
        }
        finally { _refresh = false; }
        int current = selected is null ? -1 : Array.FindIndex(_filtered, row => ReferenceEquals(row, selected));
        int first = _filtered.Length == 0 ? -1 : 0;
        Seek(Math.Max(current, first));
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
        CancelQueuedSeek();
        _index = Math.Clamp(index, -1, _filtered.Length - 1);
        SyncSeekBar();
        _decodeScroll.Offset = Vector.Zero;
        _refresh = true;
        try
        {
            _packets.SelectedIndex = _index;
            if (_index >= 0 && scroll) _packets.ScrollIntoView(_index);
        }
        finally { _refresh = false; }
        if (_index < 0)
        {
            _current.Text = "未選択";
            _packetInfo.Text = "";
            ShowDirection(null);
            _payload.Text = "";
            ShowDecodeNotice("対象パケットがありません。");
        }
        else
        {
            var row = _filtered[_index];
            var packet = row.Packet;
            _current.Text = $"{_index + 1:N0} / {_filtered.Length:N0}";
            _packetInfo.Text = DescribePacket(row);
            ShowDirection(packet);
            _payload.Text = Hex(packet);
            ShowDecoded(packet);
        }
        _previous.IsEnabled = _index > 0;
        _next.IsEnabled = _index + 1 < _filtered.Length;
        _play.IsEnabled = _filtered.Length > 1;
        TopologyChanged?.Invoke();
    }

    internal async Task ReloadMessages(string directory, bool showStatus = true)
    {
        _reloadMessages.IsEnabled = false;
        try
        {
            var catalog = await Task.Run(() => CaptureMessageCatalog.Load(directory));
            if (_closed) return;
            _messageCatalog = catalog;
            ClearRecentDecode();
            RefreshPacketRows();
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

private const int RecentDecodeLimit = 256;
    private readonly Dictionary<MapReplayPacket, PacketMessage> _recentDecode = new(ReferenceEqualityComparer.Instance);
    private readonly Queue<MapReplayPacket> _recentDecodeOrder = new();

    private readonly record struct PacketMessage(string Label, string Notice, CaptureMessageMatch? Match = null);

    /// @brief 一覧と詳細で同じ照合結果を使う。現在の表示周辺だけを保持し、読込時の全件デコードはしない。
    private PacketMessage IdentifyPacket(MapReplayPacket packet)
    {
        // 本文がないか照合用の定義がないときはデコードしない。
        if (packet.CompleteMessagePayload is not { } payload || packet.Source is null || packet.Destination is null)
        {
            return new("—", "デコード対象の完全な TCP / UDP データがありません。");
        }
        if (_messageCatalog is null)
        {
            return new("—", "メッセージ定義が読み込まれていません。");
        }
        if (_recentDecode.TryGetValue(packet, out var recent))
        {
            return recent;
        }

        var match = _messageCatalog.Match(packet.Protocol, packet.Source.Port, packet.Destination.Port, payload, out bool ambiguous);
        PacketMessage result = new("未一致", "登録済みのメッセージに一致しません。");
        // 一意に確定した場合だけメッセージ名を出す。
        if (match is not null)
        {
            result = new(match.Name, "", match);
        }
        else if (ambiguous)
        {
            result = new("候補複数", "複数の定義に一致したため、メッセージを特定できません。");
        }
        // 古い結果を一つ捨てて、長い記録でも保持件数を増やさない。
        if (_recentDecode.Count == RecentDecodeLimit)
        {
            _recentDecode.Remove(_recentDecodeOrder.Dequeue());
        }
        _recentDecodeOrder.Enqueue(packet);
        _recentDecode.Add(packet, result);
        return result;
    }

    /// @brief 記録や定義の切替後は、以前の候補や値を引き継がない。
    private void ClearRecentDecode()
    {
        _recentDecode.Clear();
        _recentDecodeOrder.Clear();
    }

    /// @brief 選択中のパケットに対応するデコードの値または未表示の理由を出す。
    private void ShowDecoded(MapReplayPacket packet)
    {
        var decoded = IdentifyPacket(packet);
        // 未一致でも直前の値を残さない。
        if (decoded.Match is not { } match)
        {
            ShowDecodeNotice(decoded.Notice);
            return;
        }
        ShowDecodeFields(match.Name, match.Values);
    }

    internal void ShowNearestPacket(string key)
    {
        if (_topology.FindNearest(key, _index) is not int target) return;
        StopPlayback();
        Seek(target);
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
