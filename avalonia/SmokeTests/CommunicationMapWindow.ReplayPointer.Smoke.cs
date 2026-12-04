#if KAWATTAYO_SMOKE
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace ShareFileWatch;

internal sealed partial class CommunicationMapWindow
{
    private const string ReplayPointerFirstHost = "replay:address:192.0.2.11";
    private const string ReplayPointerSecondHost = "replay:address:192.0.2.12";
    private const string ReplayPointerThirdHost = "replay:address:192.0.2.13";

    /// @brief 装置枠のない3ホストの記録で、箱の押下と移動が再生位置・描画・他の箱の自動配置を乱さないことを確かめる。
    private async Task VerifyReplayBoxPointerForSmoke(string directory)
    {
        string root = Directory.CreateDirectory(Path.Combine(directory, "replay-box-pointer")).FullName;
        // 所有者を付けないので、端点はIPの箱になり、位置は自動配置だけで決まる。
        // 先に開いた記録と同じIPを使うと、その記録での並びを引き継ぐ。ここだけのIPで並びを一から作らせる。
        WriteReplayFixture(DemoCapture(root, "01-First"), payloads: [[0x41], [0x44]], packetTimeMicros: [1000, 4000],
            sourceHost: 11, destinationHost: 12);
        WriteReplayFixture(DemoCapture(root, "02-Second"), payloads: [[0x42]], packetTimeMicros: [2000],
            sourceHost: 12, destinationHost: 11);
        WriteReplayFixture(DemoCapture(root, "03-Third"), payloads: [[0x43]], packetTimeMicros: [3000],
            sourceHost: 13, destinationHost: 12);
        CheckCaptureSmoke(await _packetReplay.OpenSupport(MapReplaySupportImport.Discover([root])),
            "所有者のない3ホストの記録を開けません。");
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
        var slider = FindReplayControl<Slider>("MapReplaySeek");
        CheckCaptureSmoke(_packetReplay.PacketIndex == 0 && _replayNodes is { Length: 2 } && slider.Maximum == 3,
            "3ホストの記録の先頭で、最初の2ホストだけが表示されません。");

        // 押している間に端点が増えても、離したときに古い配置のまま描かない。
        var held = PressReplayBoxForSmoke(ReplayPointerFirstHost);
        await ChangeSeekSliderForSmoke(slider, 3);
        ReleaseReplayBoxForSmoke(held);
        CheckCaptureSmoke(_replayNodes is { Length: 3 } && _lastDrawing!.Boxes.ContainsKey(ReplayPointerThirdHost) &&
            _canvas.Children.OfType<Button>().Count(item => AutomationProperties.GetAutomationId(item) == "MapTopologyNode") == 3,
            "箱を押している間に現れた端点が、離したあとの図に描かれません。");

        await ChangeSeekSliderForSmoke(slider, 0);
        var play = FindReplayControl<Button>("MapReplayPlay");
        play.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        CheckCaptureSmoke(AutomationProperties.GetName(play) == "一時停止", "再生を開始できません。");
        held = PressReplayBoxForSmoke(ReplayPointerFirstHost);
        bool paused = AutomationProperties.GetName(play) == "再生";
        ReleaseReplayBoxForSmoke(held);
        // 失敗時も後続の確認へ自動再生を持ち越さない。
        if (!paused)
        {
            play.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        CheckCaptureSmoke(paused && _packetReplay.PacketIndex == 0, "再生中に箱を押しても再生が止まりません。");

        await ChangeSeekSliderForSmoke(slider, 3);
        VerifyReplaySingleDragKeepsOthersForSmoke();
    }

    /// @brief 順に現れて自動配置された箱が、描き直しや1箱だけの移動で並び直されないことを確かめる。
    private void VerifyReplaySingleDragKeepsOthersForSmoke()
    {
        string[] hosts = [ReplayPointerFirstHost, ReplayPointerSecondHost, ReplayPointerThirdHost];
        var before = hosts.ToDictionary(key => key, ReplayBoxPositionForSmoke);
        // 表示名や表示設定の変更と同じ描き直しでは、自動配置を最初から作り直さない。
        RefreshReplayTopology(force: true);
        CheckCaptureSmoke(hosts.All(key => ReplayBoxPositionForSmoke(key) == before[key]),
            "端点が変わらない描き直しで、自動配置の箱が並び直されました：" + DescribeReplayBoxesForSmoke(before));

        // ほかの箱とぶつからないよう、図の右側の空きへ動かす。再生では箱の上端を44より上へ置けない。
        var third = _lastDrawing!.Boxes[ReplayPointerThirdHost];
        var target = new MapPoint(_lastDrawing.Boxes.Values.Max(box => box.X + box.Width) + 60, Math.Max(44, third.Y));
        DragForSmoke(ReplayBoxControlForSmoke(ReplayPointerThirdHost), new Point(third.X + 20, third.Y + 20),
            new Point(target.X + 20, third.Y + 20));
        CheckCaptureSmoke(ReplayBoxPositionForSmoke(ReplayPointerThirdHost) == target,
            $"動かした箱が指定した位置（{target.X},{target.Y}）に描かれません：" + DescribeReplayBoxesForSmoke(before));
        CheckCaptureSmoke(ReplayBoxPositionForSmoke(ReplayPointerFirstHost) == before[ReplayPointerFirstHost] &&
            ReplayBoxPositionForSmoke(ReplayPointerSecondHost) == before[ReplayPointerSecondHost],
            "箱を1つ動かしただけで、動かしていない自動配置の箱が移動しました：" + DescribeReplayBoxesForSmoke(before));
    }

    private MapPoint ReplayBoxPositionForSmoke(string key)
    {
        var box = _lastDrawing!.Boxes[key];
        return new(box.X, box.Y);
    }

    /// @brief 失敗時に、操作前と現在の座標を箱ごとに並べる。
    private string DescribeReplayBoxesForSmoke(Dictionary<string, MapPoint> before) => string.Join("／",
        before.Select(pair => $"{pair.Key["replay:address:".Length..]} {pair.Value.X},{pair.Value.Y} → " +
            $"{ReplayBoxPositionForSmoke(pair.Key).X},{ReplayBoxPositionForSmoke(pair.Key).Y}"));

    private Button ReplayBoxControlForSmoke(string key)
    {
        var box = _lastDrawing!.Boxes[key];
        return _canvas.Children.OfType<Button>().Single(item =>
            AutomationProperties.GetAutomationId(item) == "MapTopologyNode" &&
            Canvas.GetLeft(item) == box.X && Canvas.GetTop(item) == box.Y);
    }

    /// @brief 箱の上でボタンを押したままにする。離す操作は呼び出し側が時点を選ぶ。
    private (Pointer Pointer, Point Root) PressReplayBoxForSmoke(string key)
    {
        var box = _lastDrawing!.Boxes[key];
        var control = ReplayBoxControlForSmoke(key);
        var pointer = new Pointer(39, PointerType.Mouse, true);
        var root = _canvas.TranslatePoint(new Point(box.X + 20, box.Y + 20), this)!.Value;
        control.RaiseEvent(new PointerPressedEventArgs(control, pointer, this, root, 0,
            new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed), KeyModifiers.None));
        if (pointer.Captured != _canvas)
        {
            throw new InvalidOperationException("再生の箱を押した操作を開始できません。");
        }
        return (pointer, root);
    }

    private void ReleaseReplayBoxForSmoke((Pointer Pointer, Point Root) held)
    {
        _canvas.RaiseEvent(new PointerReleasedEventArgs(_canvas, held.Pointer, this, held.Root, 1,
            new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased), KeyModifiers.None, MouseButton.Left));
        if (held.Pointer.Captured is not null)
        {
            throw new InvalidOperationException("箱を離してもポインターが解放されません。");
        }
    }
}
#endif
