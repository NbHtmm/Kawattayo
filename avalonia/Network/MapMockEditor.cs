using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using TrafficLab;

namespace ShareFileWatch;

/// @brief 通信マップから複製した受信口を試験用に設定し、観測例からルールを明示登録する。
internal sealed class MapMockEditor
{
    private sealed record PortRow(MapPin Pin, CheckBox Use, TextBox Address, TextBox Port, TextBox Frame);
    private sealed record RuleRow(MapMockRule Rule, string Label)
    {
        public override string ToString() => Label;
    }

    private readonly TextBox _name = new() { MaxLength = 100, PlaceholderText = "模擬ノード名" };
    private readonly StackPanel _ports = new() { Spacing = 5 };
    private readonly ComboBox _messageGroups = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ListBox _incoming = new() { Height = 115 };
    private readonly ComboBox _replies = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly SelectableTextBlock _preview = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _status = Text("マップで通信相手の箱を選び、模擬構成を作成してください。");
    private readonly ComboBox _scope = new() { ItemsSource = new[] { "すべての受信口・相手", "この受信口だけ", "この送信元だけ（IP・ポート）", "この受信口と送信元" }, SelectedIndex = 0 };
    private readonly ComboBox _receivePort = new() { PlaceholderText = "対象の受信口" };
    private readonly TextBox _peerAddress = new() { PlaceholderText = "送信元 IP", MinWidth = 120, MaxLength = 64 };
    private readonly TextBox _peerPort = new() { PlaceholderText = "送信元ポート", MinWidth = 100, MaxLength = 5 };
    private readonly TextBox _pattern = new() { PlaceholderText = "例: 12 34 ??", MaxLength = MapMockRules.MaxFrame * 3 };
    private readonly TextBox _reply = new() { PlaceholderText = "16進の応答データ", MaxLength = MapMockRules.MaxFrame * 3 };
    private readonly TextBox _state = new() { Text = MapMockRules.Initial, MaxLength = 40 };
    private readonly TextBox _next = new() { Text = MapMockRules.Initial, MaxLength = 40 };
    private readonly ListBox _rules = new() { MinHeight = 82, MaxHeight = 145 };
    private readonly StackPanel _configuration = new();
    private readonly Grid _layout = new() { ColumnDefinitions = new("1.05*,6,1*"), IsVisible = false };
    private readonly StackPanel _replace = new() { IsVisible = false };
    private bool _stacked;
    private Action? _applyReplacement;
    private readonly Button _start;
    private readonly Button _stop;
    private readonly Button _add;
    private readonly Action _changed;
    private readonly List<PortRow> _portRows = [];
    private readonly List<RuleRow> _ruleRows = [];
    private MapReplayRow[] _records = [];
    private CaptureMessageCatalog? _catalog;
    private Process? _worker;
    private string? _runningName;
    private (int Pid, long Started) _identity;
    private string? _draftMessageName;
    private bool _starting;
    private bool _closed;
    internal Control Body { get; }
    internal bool HasDraft { get; private set; }
    internal bool Busy => _starting || _worker is not null;
    internal string? MockName(MapProcess process) =>
        _runningName is not null && process.Started != 0 && _identity == (process.Pid, process.Started) ? _runningName : null;
    internal int? Pid => _runningName is null ? null : _identity.Pid;

    internal MapMockEditor(Action changed)
    {
        _changed = changed;
        _start = ButtonOf("模擬を開始", "MapMockStart", () => _ = Start());
        _start.Classes.Add("map-accent");
        _stop = ButtonOf("停止", "MapMockStop", Stop);
        _add = ButtonOf("ルールを追加", "MapMockAddRule", AddRule);
        Id(_name, "MapMockName");
        Id(_status, "MapMockStatus");
        Id(_incoming, "MapMockIncoming");
        Id(_messageGroups, "MapMockGroups");
        Id(_preview, "MapMockPreview");
        Id(_pattern, "MapMockPattern");
        Id(_reply, "MapMockReply");
        Id(_rules, "MapMockRules");
        Id(_scope, "MapMockScope");
        Id(_receivePort, "MapMockRulePort");
        Id(_peerAddress, "MapMockPeerAddress");
        Id(_peerPort, "MapMockPeerPort");
        Id(_replies, "MapMockReplies");
        Id(_state, "MapMockState");
        Id(_next, "MapMockNextState");
        _messageGroups.SelectionChanged += (_, _) => ShowIncoming();
        _incoming.SelectionChanged += (_, _) => ShowExample();
        _scope.SelectionChanged += (_, _) => SetScopeFields();
        Body = BuildBody();
        SetScopeFields();
        RefreshControls();
    }

    private Control BuildBody()
    {
        var actions = new WrapPanel { ItemSpacing = 8, LineSpacing = 4, Children = { _start, _stop, _status } };
        var top = Panel(actions, Text("観測した IP・ポートは参照用です。模擬はこの PC 内だけで動きます。"), _replace);
        DockPanel.SetDock(top, PanelDock.Top);
        var examples = Panel(Heading("観測した受信"), Text("メッセージを選ぶと、受信先をまたいだ実例を確認できます。"),
            _messageGroups, _incoming, _preview,
            ButtonOf("この受信から要求を作る", "MapMockUseRequest", UseRequest),
            Labelled("返信候補（逆方向・2秒以内。確認してから使用）", _replies),
            ButtonOf("候補を応答欄へコピー", "MapMockUseReply", UseCandidate));
        var addPorts = new WrapPanel { ItemSpacing = 6, Children =
        {
            ButtonOf("TCP 口を追加", "MapMockAddTcp", () => AddManualPort("TCP")),
            ButtonOf("UDP 口を追加", "MapMockAddUdp", () => AddManualPort("UDP"))
        } };
        var editor = Panel(Heading("1. 受信口"), _name, _ports, addPorts,
            Heading("2. 応答ルール"), Labelled("適用範囲", _scope), _receivePort, new WrapPanel { ItemSpacing = 5, Children = { _peerAddress, _peerPort } },
            Labelled("要求（?? は任意の1バイト）", _pattern), Labelled("応答（16進）", _reply),
            StateFields(), _add, Heading("登録済みルール"), _rules,
            ButtonOf("選択したルールを削除", "MapMockRemoveRule", RemoveRule));
        _configuration.Children.Add(editor);
        var left = ScrollCard(examples, default);
        var right = ScrollCard(_configuration, default);
        var divider = new GridSplitter { ResizeDirection = GridResizeDirection.Columns,
            ResizeBehavior = GridResizeBehavior.PreviousAndNext, Background = Brushes.Transparent };
        ToolTip.SetTip(divider, "ドラッグして観測例と編集欄の幅を調整");
        Grid.SetColumn(divider, 1);
        Grid.SetColumn(right, 2);
        _layout.Children.Add(left);
        _layout.Children.Add(divider);
        _layout.Children.Add(right);
        var body = new DockPanel { Margin = new Thickness(9), Children = { top, _layout } };
        body.SizeChanged += (_, args) => AdaptDockWidth(args.NewSize.Width, right, divider);
        return body;
    }

    /// @brief 細いドックでは受信例と編集欄を上下に並べ、入力の幅を確保する。
    private void AdaptDockWidth(double width, Control editor, GridSplitter divider)
    {
        bool stacked = width < 640;
        // 境界を越えないサイズ変更では、仕切りの位置やスクロールを保つ。
        if (_stacked == stacked)
        {
            return;
        }
        _stacked = stacked;
        // コントロール自体は作り直さず、設定中の入力や選択を維持する。
        if (stacked)
        {
            _layout.ColumnDefinitions = new("*");
            _layout.RowDefinitions = new("0.85*,6,1.15*");
            PlaceMockSplit(divider, editor, stacked: true);
        }
        else
        {
            _layout.RowDefinitions = new("*");
            _layout.ColumnDefinitions = new("1.05*,6,1*");
            PlaceMockSplit(divider, editor, stacked: false);
        }
    }

    private static void PlaceMockSplit(GridSplitter divider, Control editor, bool stacked)
    {
        divider.ResizeDirection = stacked ? GridResizeDirection.Rows : GridResizeDirection.Columns;
        Grid.SetColumn(divider, stacked ? 0 : 1);
        Grid.SetColumn(editor, stacked ? 0 : 2);
        Grid.SetRow(divider, stacked ? 1 : 0);
        Grid.SetRow(editor, stacked ? 2 : 0);
        ToolTip.SetTip(divider, "ドラッグして観測例と編集欄の大きさを調整");
    }

    private Control StateFields()
    {
        var next = Labelled("次の状態", _next);
        Grid.SetColumn(next, 2);
        return new Grid { ColumnDefinitions = new ColumnDefinitions("*,8,*"),
            Children = { Labelled("現在の状態", _state), next } };
    }

    private static Border ScrollCard(Control content, Thickness margin)
    {
        var border = CommunicationMapWindow.Card(new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = content
        });
        border.Margin = margin;
        return border;
    }

    internal void ConfirmReplacement(Action apply)
    {
        _applyReplacement = apply;
        _replace.Children.Clear();
        _replace.Children.Add(new WrapPanel { ItemSpacing = 6, Children =
        {
            Text("新しい箱から作り直すと、現在の編集内容が消えます。"),
            ButtonOf("作り直す", "MapMockReplace", ApplyReplacement),
            ButtonOf("キャンセル", "MapMockCancelReplace", CancelReplacement)
        } });
        _replace.IsVisible = true;
    }

    private void ApplyReplacement()
    {
        var apply = _applyReplacement;
        CancelReplacement();
        apply?.Invoke();
    }

    private void CancelReplacement()
    {
        _replace.IsVisible = false;
        _applyReplacement = null;
    }

    internal void Open(MapNode node, MapReplayRow[] rows, CaptureMessageCatalog? catalog)
    {
        HasDraft = true;
        _layout.IsVisible = true;
        _records = rows;
        _catalog = catalog;
        _name.Text = node.Name;
        _ruleRows.Clear();
        UpdateRules();
        _portRows.Clear();
        _ports.Children.Clear();
        _pattern.Text = "";
        _reply.Text = "";
        _draftMessageName = null;
        _scope.SelectedIndex = 0;
        _state.Text = _next.Text = MapMockRules.Initial;
        var input = node.Pins.Where(pin => pin.Protocol is "TCP" or "UDP")
            .DistinctBy(pin => (pin.Protocol, pin.Endpoint)).ToArray();
        var mockNode = node with { Pins = input.Take(MapMockRules.MaxPorts).ToArray() };
        var groups = MapMockObservations.Group(mockNode, rows, catalog);
        foreach (var pin in mockNode.Pins)
        {
            AddPort(pin, groups);
        }
        _messageGroups.ItemsSource = groups;
        _messageGroups.SelectedIndex = groups.Length == 0 ? -1 : 0;
        ShowIncoming();
        _status.Text = input.Length > MapMockRules.MaxPorts ? "受信口は先頭16件です。" :
            "試験用の IP・ポートを確認し、応答を設定してから開始してください。";
        RefreshControls();
    }

    private void AddPort(MapPin pin, MapMockMessageGroup[] groups)
    {
        int index = _portRows.Count;
        var address = new TextBox { Text = MapMockObservations.TestAddress(pin.Endpoint), MinWidth = 90, MaxLength = 64 };
        // 空欄で始め、観測した実サービスの番号を明示操作なしに使用しない。
        var port = new TextBox { PlaceholderText = "試験ポート", MinWidth = 88, MaxLength = 5 };
        int size = groups.SelectMany(group => group.Records).FirstOrDefault(example =>
            example.Row.Packet.Protocol == pin.Protocol && Equals(example.Row.Packet.Destination, pin.Endpoint))?.Hex.Length / 2 ?? 0;
        var frame = new TextBox { PlaceholderText = "TCP 固定長", MinWidth = 90, MaxLength = 5, IsVisible = pin.Protocol == "TCP" };
        if (size > 0)
        {
            frame.Text = size.ToString(CultureInfo.InvariantCulture);
        }
        string label = pin.Endpoint.Port == 0 ? $"口 {index + 1}  {pin.Protocol}（追加）" :
            $"口 {index + 1}  {pin.Protocol}（観測先 {pin.Endpoint}）";
        var use = new CheckBox { IsChecked = true, Content = label };
        Id(address, $"MapMockAddress{index}");
        Id(port, $"MapMockPort{index}");
        Id(frame, $"MapMockFrame{index}");
        _portRows.Add(new(pin, use, address, port, frame));
        _receivePort.ItemsSource = _portRows.Select(row => row.Use.Content).ToArray();
        _receivePort.SelectedIndex = index;
        _ports.Children.Add(new StackPanel { Spacing = 2, Children =
        {
            use, new WrapPanel { ItemSpacing = 5, LineSpacing = 3, Children = { address, port, frame } }
        } });
    }

    private void AddManualPort(string protocol)
    {
        if (_portRows.Count >= MapMockRules.MaxPorts)
        {
            _status.Text = "受信口は16件までです。";
            return;
        }
        AddPort(new("", new(IPAddress.Loopback, 0), protocol, ""), []);
    }

    private void ShowIncoming()
    {
        var group = _messageGroups.SelectedItem as MapMockMessageGroup;
        _incoming.ItemsSource = group?.Records;
        _incoming.SelectedIndex = group is null ? -1 : 0;
        ShowExample();
    }

    private void ShowExample()
    {
        _replies.SelectedIndex = -1;
        if (_incoming.SelectedItem is not MapMockObservation sample)
        {
            _preview.Text = "完全な本文の記録がありません。要求と応答は手入力できます。";
            _replies.ItemsSource = null;
            return;
        }
        var fields = sample.Decoded?.Values.Take(18).Select(value => $"{value.JapaneseName ?? value.Field}: {value.Value}");
        _preview.Text = sample.Name + "\n" + (fields is null ? sample.Hex[..Math.Min(100, sample.Hex.Length)] : string.Join("  /  ", fields));
        _replies.ItemsSource = MapMockObservations.CandidateReplies(sample, _records, _catalog);
    }

    private void UseRequest()
    {
        // 実例を見比べても編集中の条件は変更しない。明示操作でのみコピーする。
        if (Busy || _incoming.SelectedItem is not MapMockObservation sample)
        {
            return;
        }
        _draftMessageName = sample.Name;
        _pattern.Text = sample.Hex;
        _receivePort.SelectedIndex = _portRows.FindIndex(row => row.Pin.Protocol == sample.Row.Packet.Protocol &&
            Equals(row.Pin.Endpoint, sample.Row.Packet.Destination));
        _peerAddress.Text = sample.Row.Packet.Source?.Address.ToString();
        _peerPort.Text = sample.Row.Packet.Source?.Port.ToString(CultureInfo.InvariantCulture);
    }

    private void UseCandidate()
    {
        // 候補の表示・選択だけでは設定に混ぜない。
        if (!Busy && _replies.SelectedItem is MapMockObservation candidate)
        {
            _reply.Text = candidate.Hex;
        }
    }

    private void SetScopeFields()
    {
        _peerAddress.IsVisible = _peerPort.IsVisible = _scope.SelectedIndex >= 2;
        _receivePort.IsVisible = _scope.SelectedIndex is 1 or 3;
    }

    private void AddRule()
    {
        try
        {
            int scope = _scope.SelectedIndex;
            int? index = null;
            if (scope is 1 or 3)
            {
                index = _receivePort.SelectedIndex;
                if (index < 0)
                {
                    throw new InvalidDataException("対象の受信口を選んでください。");
                }
            }
            string? peer = scope >= 2 ? _peerAddress.Text?.Trim() : null;
            int? port = scope >= 2 && !string.IsNullOrWhiteSpace(_peerPort.Text) ? ReadNumber(_peerPort.Text, "送信元ポート") : null;
            if (scope >= 2 && string.IsNullOrWhiteSpace(peer))
            {
                throw new InvalidDataException("送信元 IP を指定してください。ポートは空欄でも構いません。");
            }
            var spec = new MapMockRule(index, peer, port, _state.Text ?? "", _pattern.Text ?? "", _reply.Text ?? "", _next.Text ?? "");
            if (_ruleRows.Count >= MapMockRules.MaxRules || string.IsNullOrWhiteSpace(spec.Reply) || string.IsNullOrWhiteSpace(spec.Pattern))
            {
                throw new InvalidDataException("要求・応答を入力してください。最大64ルールです。");
            }
            string receive = index is { } i ? $"口{i + 1}" : "全受信口";
            string target = peer is null ? "全送信元" : $"{peer}:{port}";
            string kind = _draftMessageName ?? "手入力";
            _ruleRows.Add(new(spec, $"{kind}  /  {receive}・{target}  /  {spec.State} → {spec.Next}"));
            UpdateRules();
            _status.Text = "ルールを追加しました。";
        }
        catch (InvalidDataException error)
        {
            _status.Text = error.Message;
        }
    }

    private void RemoveRule()
    {
        if (!Busy && _rules.SelectedItem is RuleRow row)
        {
            _ruleRows.Remove(row);
            UpdateRules();
        }
    }

    private void UpdateRules() => _rules.ItemsSource = _ruleRows.ToArray();

    private MapMockPlan BuildPlan()
    {
        var ports = new List<MapMockPort>();
        var lookup = new Dictionary<int, int>();
        for (int i = 0; i < _portRows.Count; i++)
        {
            var row = _portRows[i];
            if (row.Use.IsChecked != true)
            {
                continue;
            }
            lookup.Add(i, ports.Count);
            int frame = row.Pin.Protocol == "TCP" ? ReadNumber(row.Frame.Text, "TCP 固定長") : 0;
            ports.Add(new(row.Pin.Protocol, row.Address.Text?.Trim() ?? "", ReadNumber(row.Port.Text, "試験ポート"), frame));
        }
        var rules = _ruleRows.Select(row => row.Rule)
            .Where(rule => rule.ReceivePort is null || lookup.ContainsKey(rule.ReceivePort.Value))
            .Select(rule => rule.ReceivePort is int i ? rule with { ReceivePort = lookup[i] } : rule).ToArray();
        return new(_name.Text?.Trim() ?? "", ports.ToArray(), rules);
    }

    private static int ReadNumber(string? text, string label) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int value) ? value :
            throw new InvalidDataException($"{label}に整数を入力してください。");

    private async Task Start()
    {
        _starting = true;
        RefreshControls();
        try
        {
            var plan = BuildPlan();
            _ = new MapMockRules(plan);
            var worker = _worker = MapMockWorker.StartProcess();
            worker.EnableRaisingEvents = true;
            worker.Exited += (_, _) => Dispatcher.UIThread.Post(() => EndIfCurrent(worker));
            await worker.StandardInput.WriteLineAsync(JsonSerializer.Serialize(plan, MapMockJson.Default.MapMockPlan));
            await worker.StandardInput.FlushAsync();
            string? ready = await worker.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(8));
            if (_closed)
            {
                return;
            }
            if (ready != "READY" || worker.HasExited)
            {
                throw new IOException(ready?.StartsWith("ERROR ", StringComparison.Ordinal) == true ?
                    ready[6..] : "模擬プロセスが起動前に終了しました。");
            }
            _identity = (worker.Id, worker.StartTime.ToUniversalTime().Ticks);
            _runningName = plan.Name;
            _status.Text = $"模擬中 · PID {_identity.Pid} · {plan.Ports.Length} 受信口";
            _changed();
        }
        catch (Exception error) when (error is IOException or InvalidDataException or System.ComponentModel.Win32Exception or
            InvalidOperationException or TimeoutException or ArgumentException)
        {
            Stop();
            _status.Text = "開始できません: " + error.Message;
        }
        finally
        {
            _starting = false;
            RefreshControls();
        }
    }

    internal void Close()
    {
        _closed = true;
        Stop();
    }

    private void Stop()
    {
        if (_worker is not { } worker)
        {
            return;
        }
        _worker = null;
        _runningName = null;
        try
        {
            worker.StandardInput.Close();
            if (!worker.WaitForExit(500))
            {
                worker.Kill();
            }
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            AppLog.Warning("map.mock.stop.failed", error);
        }
        finally
        {
            worker.Dispose();
            _status.Text = "停止しました。";
            RefreshControls();
            if (!_closed)
            {
                _changed();
            }
        }
    }

    private void EndIfCurrent(Process worker)
    {
        if (_starting || !ReferenceEquals(_worker, worker))
        {
            return;
        }
        Stop();
        _status.Text = "模擬プロセスが終了しました。";
    }

    private void RefreshControls()
    {
        _start.IsEnabled = HasDraft && !Busy;
        _stop.IsEnabled = _worker is not null && !_starting;
        _stop.IsVisible = _worker is not null;
        _start.IsVisible = _worker is null;
        _configuration.IsEnabled = HasDraft && !Busy;
        _rules.IsEnabled = HasDraft && !Busy;
    }

    private static Button ButtonOf(string label, string id, Action action)
    {
        var button = new Button { Content = label, Classes = { "map-mock-action" } };
        Id(button, id);
        button.Click += (_, _) => action();
        return button;
    }

    private static void Id(Control control, string id) => AutomationProperties.SetAutomationId(control, id);
    private static TextBlock Text(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };
    private static TextBlock Heading(string text) => new() { Text = text, FontWeight = FontWeight.SemiBold, FontSize = 16 };
    private static StackPanel Panel(params Control[] children)
    {
        var panel = new StackPanel { Margin = new Thickness(10), Spacing = 7 };
        foreach (var child in children)
        {
            panel.Children.Add(child);
        }
        return panel;
    }

    private static StackPanel Labelled(string title, Control control) => new() { Spacing = 3, Children = { Text(title), control } };
}
