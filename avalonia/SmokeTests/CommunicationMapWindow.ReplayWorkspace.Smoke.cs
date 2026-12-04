#if KAWATTAYO_SMOKE
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace ShareFileWatch;

internal sealed partial class CommunicationMapWindow
{
    /// @brief 複数機器の記録を読み込んだ実画面から、対象を限定した図を開く。
    private async Task VerifyReplayWorkspaceForSmoke(string directory)
    {
        await VerifyReplayParticipantsForSmoke();
        await VerifyReplayContextActionsForSmoke();
        string flow = _replaySelected ?? throw new InvalidOperationException("選択中の通信線がありません。");
        var selected = _edgeHits.First(pair => pair.Value == flow).Key;
        selected.RaiseEvent(new ContextRequestedEventArgs { RoutedEvent = Control.ContextRequestedEvent });
        var menu = _nodeGroupMenu ?? throw new InvalidOperationException("再生の通信線に右クリックメニューがありません。");
        var sequence = menu.Items.OfType<MenuItem>().Single(item =>
            AutomationProperties.GetAutomationId(item) == "MapContextSequence");
        CheckCaptureSmoke(_captureStage == CaptureStage.Idle, "右クリックメニューを開いただけで記録が始まりました。");
        sequence.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        menu.Close();
        var diagram = OwnedWindows.Single(window => AutomationProperties.GetAutomationId(window) == "MapReplaySequenceWindow");
        try
        {
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
            var content = (Control)diagram.Content!;
            var labels = content.GetVisualDescendants().OfType<TextBlock>().Select(text => text.Text).ToArray();
            CheckCaptureSmoke(labels.Any(label => label?.Contains("設備状態レポート", StringComparison.Ordinal) == true) &&
                !labels.Any(label => label?.Contains("受信確認", StringComparison.Ordinal) == true),
                "右クリックした線以外のメッセージが混ざるか、日本語のメッセージ名が表示されません。");
            CheckCaptureSmoke(content.GetVisualDescendants().OfType<Button>().Any(button =>
                AutomationProperties.GetAutomationId(button) == "MapReplaySequenceExport" && button.IsEnabled),
                "右クリックから開いた図を PlantUML で保存できません。");
            SaveReplayScreenshot(content, directory, "communication-map-sequence.png");
            var jump = content.GetVisualDescendants().OfType<Button>().Single(button =>
                AutomationProperties.GetAutomationId(button) == "MapReplaySequenceJump6");
            jump.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            CheckCaptureSmoke(_packetReplay.PacketIndex == 6, "図から元のパケットへ移動できません。");
        }
        finally
        {
            if (diagram.IsVisible)
            {
                diagram.Close();
            }
        }
        await VerifyReplaySetPlacementForSmoke();
    }

    /// @brief 再生中のピンとIP箱に操作が付き、診断の選択だけでは通信を送らない。
    private async Task VerifyReplayContextActionsForSmoke()
    {
        var pin = _canvas.Children.OfType<Button>().First(control => AutomationProperties.GetAutomationId(control) == "MapTopologyPin");
        pin.RaiseEvent(new ContextRequestedEventArgs { RoutedEvent = Control.ContextRequestedEvent });
        var pinMenu = _nodeGroupMenu ?? throw new InvalidOperationException("ピンのメニューが開きません。");
        string?[] commands = pinMenu.Items.OfType<MenuItem>().Select(item => AutomationProperties.GetAutomationId(item)).ToArray();
        CheckCaptureSmoke(commands.Contains("MapContextSequence") && commands.Contains("MapContextPing") &&
            commands.Contains("MapContextTrace") && commands.Contains("MapContextCapture"),
            "再生のピンに必要な操作がありません。");
        var ping = pinMenu.Items.OfType<MenuItem>().Single(item => AutomationProperties.GetAutomationId(item) == "MapContextPing");
        ping.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        pinMenu.Close();
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
        var probe = OwnedWindows.Single(window => window.Title?.StartsWith("Ping", StringComparison.Ordinal) == true);
        try
        {
            var confirm = ((Control)probe.Content!).GetVisualDescendants().OfType<Button>().Single(control =>
                AutomationProperties.GetAutomationId(control) == "MapContextProbeRun");
            CheckCaptureSmoke(confirm.IsEnabled && _captureStage == CaptureStage.Idle &&
                ((Control)probe.Content!).GetVisualDescendants().OfType<SelectableTextBlock>().Any(control =>
                    control.Text?.StartsWith("宛先：192.0.2.", StringComparison.Ordinal) == true),
                "明示的な実行の前に、ピンの宛先を確認できません。");
        }
        finally { probe.Close(); }

        var host = _canvas.Children.OfType<Button>().First(control =>
            AutomationProperties.GetAutomationId(control) == "MapTopologyNode" &&
            AutomationProperties.GetName(control)?.StartsWith("192.0.2.", StringComparison.Ordinal) == true);
        host.RaiseEvent(new ContextRequestedEventArgs { RoutedEvent = Control.ContextRequestedEvent });
        var hostMenu = _nodeGroupMenu ?? throw new InvalidOperationException("外部IPのメニューが開きません。");
        CheckCaptureSmoke(hostMenu.Items.OfType<MenuItem>().Any(item =>
            AutomationProperties.GetAutomationId(item) == "MapContextRenameIp"), "外部IPに表示名を設定できません。");
        hostMenu.Close();
    }

    private async Task VerifyReplayParticipantsForSmoke()
    {
        var slider = FindReplayControl<Slider>("MapReplaySeek");
        await ChangeSeekSliderForSmoke(slider, 0);
        var toggle = this.GetVisualDescendants().OfType<CheckBox>().Single(control =>
            AutomationProperties.GetAutomationId(control) == "MapReplayAllParticipants");
        CheckCaptureSmoke(CountReplayFrames() == 1, "再生位置までに登場した装置だけを描画できません。");
        toggle.IsChecked = true;
        var overview = _packetReplay.Topology.ObserveThrough(0, overview: true);
        VerifyReplayIpNearDeviceForSmoke(overview);
        CheckCaptureSmoke(CountReplayFrames() == 3 && _displayRoutes.Count == overview.Edges.Length &&
            _displayRoutes.Count > 1 && _canvas.Children.OfType<Button>().Count(pin =>
                AutomationProperties.GetAutomationId(pin) == "MapTopologyPin") > 2,
            "全体表示で、再生位置より後の箱・線・ピンが揃いません。");
        toggle.IsChecked = false;
        CheckCaptureSmoke(CountReplayFrames() == 1, "再生位置に応じた表示に戻せません。");
        await ChangeSeekSliderForSmoke(slider, 6);
        CheckCaptureSmoke(CountReplayFrames() == 3, "再生位置に応じて、残りの装置が表示されません。");
    }

    /// @brief 帰属不明の IP を、全装置の下ではなく、通信相手の高さ近くに置く。
    private void VerifyReplayIpNearDeviceForSmoke(MapGraph graph)
    {
        var pair = graph.Nodes.Where(node => node.Machine is null)
            .Select(node => (node.Key, Neighbor: _packetReplay.Topology.OwnedNeighbor(node.Key)))
            .First(node => node.Neighbor is not null);
        var boxes = _lastDrawing!.Boxes;
        MapBox peer = boxes[pair.Key];
        MapBox device = boxes[pair.Neighbor!];
        CheckCaptureSmoke(peer.X > device.X + device.Width && Math.Abs(peer.Y - device.Y) <= 150,
            "所属不明のIPが、直接通信する装置から離れています。");
    }

    private const string ReplaySetSmokeName = "再生時配置の試験セット";
    private const string ReplaySetSmokeExe = @"C:\Demo\Sensor.exe";

    private void PrepareReplaySetForSmoke()
    {
        const string auxiliary = @"C:\Demo\SensorAux.exe";
        _preferences.Groups[ReplaySetSmokeName] = [ReplaySetSmokeExe, auxiliary];
        _preferences.SetLayouts[ReplaySetSmokeName] = new MapSetLayout
        {
            Positions = new(StringComparer.OrdinalIgnoreCase)
            {
                [MapSetLayout.Key(ReplaySetSmokeExe, 0)] = new(150, 120),
                [MapSetLayout.Key(auxiliary, 0)] = new(430, 120)
            }
        };
    }

    /// @brief ライブの保存形式を開き直し、実際のドラッグ操作が同じセットに反映されることを確かめる。
    private async Task VerifyReplaySetPlacementForSmoke()
    {
        var filter = FindReplayControl<ComboBox>("MapReplayScope");
        filter.SelectedItem = filter.Items.Single(item => item?.ToString() == "セット: " + ReplaySetSmokeName);
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
        // 別画面を閉じた直後のスクロール位置ではなく、対象の箱が見える座標からドラッグする。
        _mapViewport!.Offset = default;
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
        var node = _replayNodes!.Single(node => node.Process?.Path == ReplaySetSmokeExe);
        var box = _lastDrawing!.Boxes[node.Key];
        CheckCaptureSmoke(box.X == 150 && box.Y == 120, "再生セットがライブの保存座標を引き継ぎません。");
        var control = _canvas.Children.OfType<Button>().Single(item =>
            AutomationProperties.GetAutomationId(item) == "MapTopologyNode" &&
            AutomationProperties.GetName(item)?.StartsWith("Sensor.exe", StringComparison.Ordinal) == true);
        DragForSmoke(control, new Point(box.X + 20, box.Y + 20), new Point(box.X + 65, box.Y + 48));
        var saved = CommunicationMapSettings.Load(OrganizationPath).SetLayouts[ReplaySetSmokeName];
        var savedPoint = saved.Positions[MapSetLayout.Key(ReplaySetSmokeExe, 0)];
        CheckCaptureSmoke(savedPoint == new MapPoint(195, 148),
            $"再生で移動した箱の位置が共通のセットに保存されません。実際: {savedPoint}");
        var seek = FindReplayControl<Slider>("MapReplaySeek");
        if (_packetReplay.PacketIndex != 2)
        {
            await ChangeSeekSliderForSmoke(seek, 2);
        }
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
        VerifyReplayBoxGroupDragForSmoke();
        filter.SelectedIndex = 0;
        _preferences.Groups.Remove(ReplaySetSmokeName);
        _preferences.SetLayouts.Remove(ReplaySetSmokeName);
        await ChangeSeekSliderForSmoke(FindReplayControl<Slider>("MapReplaySeek"), 6);
    }

    /// @brief 背景の範囲選択から移動し、セットの2箱が同じ距離で保存・再描画される。
    private void VerifyReplayBoxGroupDragForSmoke()
    {
        const string auxiliary = @"C:\Demo\SensorAux.exe";
        var first = _replayNodes!.Single(item => item.Process?.Path == ReplaySetSmokeExe);
        var second = _replayNodes!.Single(item => item.Process?.Path == auxiliary);
        var a = _lastDrawing!.Boxes[first.Key];
        var b = _lastDrawing.Boxes[second.Key];
        DragForSmoke(_canvas, new Point(a.X - 8, Math.Min(a.Y, b.Y) - 8),
            new Point(b.X + b.Width + 8, Math.Max(a.Y + a.Height, b.Y + b.Height) + 8));
        CheckCaptureSmoke(_selectedBoxes.SetEquals([first.Key, second.Key]), "範囲内の2箱だけを選べません。");
        var control = _canvas.Children.OfType<Button>().Single(item =>
            AutomationProperties.GetAutomationId(item) == "MapTopologyNode" &&
            AutomationProperties.GetName(item)?.StartsWith("Sensor.exe", StringComparison.Ordinal) == true);
        DragForSmoke(control, new Point(a.X + 20, a.Y + 20), new Point(a.X + 60, a.Y + 50));
        var movedA = _lastDrawing!.Boxes[first.Key];
        var movedB = _lastDrawing.Boxes[second.Key];
        var layout = CommunicationMapSettings.Load(OrganizationPath).SetLayouts[ReplaySetSmokeName];
        CheckCaptureSmoke(movedA.X - a.X == 40 && movedA.Y - a.Y == 30 &&
            movedB.X - b.X == 40 && movedB.Y - b.Y == 30 &&
            layout.Positions[MapSetLayout.Key(ReplaySetSmokeExe, 0)] == new MapPoint(movedA.X, movedA.Y) &&
            layout.Positions[MapSetLayout.Key(auxiliary, 0)] == new MapPoint(movedB.X, movedB.Y),
            "一括移動が描画、共通セットの両方に同じ移動量で保存されません。");
    }

    private int CountReplayFrames() => _canvas.Children.Count(child =>
        AutomationProperties.GetAutomationId(child) == "MapReplayDeviceFrame");

    private static MapReplayCaptureFolder AddReplayFixtureOwners(MapReplayCaptureFolder folder)
    {
        string device = Path.GetFileName(folder.Path);
        MapReplayOwnerEvent[] owners = device switch
        {
            "01-Sensor" => [
                ReplayFixtureOwner(1, 1, 2, 5678, 41, "Sensor.exe"),
                ReplayFixtureOwner(4, 1, 2, 5679, 42, "SensorAux.exe"),
                ReplayFixtureOwner(6, 1, 2, 5680, 41, "Sensor.exe")],
            "02-Controller" => [
                ReplayFixtureOwner(2, 2, 1, 5678, 41, "Controller.exe"),
                ReplayFixtureOwner(5, 2, 1, 5679, 41, "Controller.exe")],
            "03-Relay" => [
                ReplayFixtureOwner(3, 3, 2, 5678, 41, "Relay.exe"),
                ReplayFixtureOwner(7, 3, 2, 5679, 41, "Relay.exe")],
            _ => []
        };
        return folder with { Owners = owners };
    }

    private static MapReplayOwnerEvent ReplayFixtureOwner(int milliseconds, int source, int destination,
        int port, int pid, string exe) => new(DateTimeOffset.UnixEpoch.AddMilliseconds(milliseconds).UtcTicks, "UDP",
            $"192.0.2.{source}", 1234, $"192.0.2.{destination}", port, true, pid,
            DateTimeOffset.UnixEpoch.UtcTicks, exe, @"C:\Demo\" + exe);
}
#endif
