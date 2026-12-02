using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace ShareFileWatch;

internal sealed partial class CommunicationMapWindow
{
    private MapMockEditor? _mockEditor;
    private Control? _mapBody;
    private Button? _mapTab;
    private Button? _mockTab;
    private Button? _createMock;
    private string? _mockSelection;

    /// @brief 同じ窓でライブ・再生と模擬の編集を切り替える。模擬プロセスは維持する。
    private Control BuildMockShell(Control map)
    {
        _mockEditor = new MapMockEditor(MockRuntimeChanged);
        _mapBody = map;
        _mapTab = ActionButton("通信マップ", () => ShowMock(false));
        _mockTab = ActionButton("模擬構成", () => ShowMock(true));
        _createMock = ActionButton("この箱から模擬を作る", CreateMockFromSelection);
        _createMock.IsEnabled = false;
        _mapTab.Classes.Add("map-mock-action");
        _mockTab.Classes.Add("map-mock-action");
        _createMock.Classes.Add("map-mock-action");
        ToolTip.SetTip(_createMock, "ライブまたは記録表示で、模擬に使う箱をクリックしてください。");
        AutomationProperties.SetAutomationId(_mapTab, "MapLiveTab");
        AutomationProperties.SetAutomationId(_mockTab, "MapMockTab");
        AutomationProperties.SetAutomationId(_createMock, "MapMockFromNode");
        var buttons = new WrapPanel { Margin = new Thickness(8, 4, 8, 2), ItemSpacing = 6,
            Children = { _mapTab, _mockTab, _createMock } };
        var dock = new DockPanel();
        DockPanel.SetDock(buttons, Dock.Top);
        dock.Children.Add(buttons);
        dock.Children.Add(new Grid { Children = { map, _mockEditor.Body } });
        ShowMock(false);
        return dock;
    }

    private void ShowMock(bool mock)
    {
        if (_mockEditor is not { } editor || _mapBody is null)
        {
            return;
        }
        if (mock)
        {
            _packetReplay.Pause();
        }
        _mapBody.IsVisible = !mock;
        editor.Body.IsVisible = mock;
        _mapTab!.Classes.Set("map-accent", !mock);
        _mockTab!.Classes.Set("map-accent", mock);
        _createMock!.IsVisible = !mock;
        UpdateMockAction();
    }

    private MapNode? MockSourceNode =>
        (_showingReplay ? _replayNodes : _graph?.Nodes)?.FirstOrDefault(node => node.Key == _mockSelection);

    private void UpdateMockAction()
    {
        if (_createMock is not null && _mockEditor is { } editor)
        {
            _createMock.IsEnabled = !editor.Busy && MockSourceNode is { Pins.Length: > 0 } node &&
                node.Pins.Any(pin => pin.Protocol is "TCP" or "UDP") &&
                (node.Process is not { } process || editor.MockName(process) is null);
        }
    }

    private void SelectMockSource(MapNode node)
    {
        _mockSelection = node.Key;
        UpdateMockAction();
    }

    private void CreateMockFromSelection()
    {
        if (_mockEditor is not { Busy: false } editor || MockSourceNode is not { } node)
        {
            return;
        }
        // 作業中の構成は別のノードを選んだだけでは消えない。置換は別操作にする。
        if (editor.HasDraft)
        {
            ShowMock(true);
            editor.ConfirmReplacement(() => OpenMockDraft(editor, node));
            return;
        }
        OpenMockDraft(editor, node);
    }

    private void OpenMockDraft(MapMockEditor editor, MapNode node)
    {
        var rows = _showingReplay ? _packetReplay.MockRows : [];
        // 再生の現在位置より後で現れる受信口も含める。採取時の機器識別を維持する。
        if (_showingReplay)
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
        editor.Open(node, rows, _packetReplay.MockCatalog);
        ShowMock(true);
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
        if (_showingReplay || node.Process is not { } process || _mockEditor?.MockName(process) is null)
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
