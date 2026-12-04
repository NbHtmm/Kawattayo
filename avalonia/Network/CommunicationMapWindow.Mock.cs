using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using TrafficLab;


namespace ShareFileWatch;

internal sealed partial class CommunicationMapWindow
{
    internal const string MockPane = "Mock";
    internal const string MockPaneTitle = "通信模擬";
    private readonly MapMockEditor _mockEditor;
    private readonly Border _liveMockHost = new();
    private readonly Border _replayMockHost = new();
    private Button? _createMock;
    private string? _mockSelection;

    /// @brief 図を隠さず、作業中の画面に同じ模擬エディターを開く。
    private Button BuildMockCommand()
    {
        var button = ActionButton(MockPaneTitle, OpenMockPane);
        AutomationProperties.SetAutomationId(button, "MapMockTab");
        ToolTip.SetTip(button, "通信マップに通信模擬パネルを表示");
        return button;
    }

    private void OpenMockPane()
    {
        bool replay = _showingReplay;
        var dock = replay ? _packetReplay.PaneDock : _livePaneDock;
        dock.ShowAndActivate(MockPane);
        SaveWorkspace(replay);
    }

    /// @brief モード別に配置だけを持ち、下書き・起動中のプロセスを引き継ぐ。
    private void AttachMockEditor(bool replay)
    {
        Border source = replay ? _liveMockHost : _replayMockHost;
        Border target = replay ? _replayMockHost : _liveMockHost;
        // 状態の表示更新だけならエディター内のフォーカス・スクロールを維持する。
        if (!ReferenceEquals(target.Child, _mockEditor.Body))
        {
            source.Child = null;
            target.Child = _mockEditor.Body;
        }
    }

    private MapNode? MockSourceNode =>
        (_showingReplay ? _replayNodes : _graph?.Nodes)?.FirstOrDefault(node => node.Key == _mockSelection);

    private void UpdateMockAction()
    {
        if (_createMock is not { } action)
        {
            return;
        }
        bool available = MockSourceNode is { Pins.Length: > 0 } node &&
            node.Pins.Any(pin => pin.Protocol is "TCP" or "UDP") &&
            (node.Process is not { } process || _mockEditor.MockName(process) is null);
        action.IsVisible = available;
        action.IsEnabled = available && !_mockEditor.Busy;
    }

    private void SelectMockSource(MapNode node)
    {
        _mockSelection = node.Key;
        UpdateMockAction();
    }

    private void CreateMockFromSelection()
    {
        if (_mockEditor.Busy || MockSourceNode is not { } node)
        {
            return;
        }
        // 確認中にライブ／再生を切り替えても、作成元の通信記録を取り違えない。
        bool replay = _showingReplay;
        var rows = replay ? _packetReplay.MockRows : [];
        var catalog = _packetReplay.MockCatalog;
        Action openDraft = () => OpenMockDraft(node, replay, rows, catalog);
        // 作業中の構成は別のノードを選んだだけでは消えない。置換は別操作にする。
        if (_mockEditor.HasDraft)
        {
            OpenMockPane();
            _mockEditor.ConfirmReplacement(openDraft);
            return;
        }
        openDraft();
    }

    private void OpenMockDraft(MapNode node, bool replay, MapReplayRow[] rows, CaptureMessageCatalog? catalog)
    {
        // 再生の現在位置より後で現れる受信口も含める。採取時の機器識別を維持する。
        if (replay)
        {
            string key = node.Key["replay:".Length..];
            var observed = rows.Where(row => row.DestinationKey == key && row.Packet.Destination is not null)
                .Select(row => new MapPin(CommunicationMap.PinKey(row.Packet.Protocol, row.Packet.Destination!),
                    row.Packet.Destination!, row.Packet.Protocol, "記録で観測"))
                .DistinctBy(pin => pin.Key).Take(MapMockRules.MaxPorts + 1).ToArray();
            if (observed.Length > 0)
            {
                node = node with { Pins = observed };
            }
        }
        else
        {
            node = node with { Name = NodeDisplayName(node) };
        }
        _mockEditor.Open(node, rows, catalog);
        OpenMockPane();
    }

    private void MockRuntimeChanged()
    {
        UpdateMockAction();
        if (_showingReplay)
        {
            return;
        }
        _ = Refresh();
    }

    private void ApplyMockAppearance(Button box, MapNode node, TextBlock label, ref string title)
    {
        if (_showingReplay || node.Process is not { } process || _mockEditor.MockName(process) is null)
        {
            return;
        }
        title += " / 模擬";
        var accent = MapBrush("Map.MockOutline");
        label.Foreground = accent;
        box.BorderBrush = accent;
        box.BorderThickness = new Thickness(3);
        box.CornerRadius = new CornerRadius(4);
    }
}
