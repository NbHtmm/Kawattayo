#if KAWATTAYO_SMOKE
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;

namespace ShareFileWatch;

internal sealed partial class CommunicationMapWindow
{
    /// @brief 2 つの中心と共有の相手、離れた 1 組を含む記録で、つながる箱がまとまり、再生位置を変えても箱が動かないことを確かめる。
    private async Task VerifyReplayClustersForSmoke(string directory)
    {
        string root = Directory.CreateDirectory(Path.Combine(directory, "replay-clusters")).FullName;
        // 出現順は入り交ぜる。出現順に空きへ置く配置では、相手が中心から離れた行に散らばる。
        (byte From, byte To)[] flows = [(21, 31), (22, 41), (61, 62), (21, 50), (22, 50), (21, 32), (22, 42), (21, 33), (21, 34), (21, 35)];
        for (int i = 0; i < flows.Length; i++)
        {
            WriteReplayFixture(DemoCapture(root, $"{i + 1:D2}-Flow"), payloads: [[(byte)(0x41 + i)]],
                packetTimeMicros: [1000 * (i + 1)], sourceHost: flows[i].From, destinationHost: flows[i].To);
        }
        CheckCaptureSmoke(await _packetReplay.OpenSupport(MapReplaySupportImport.Discover([root])), "複数の相手を持つ記録を開けません。");
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
        var slider = FindReplayControl<Slider>("MapReplaySeek");
        static string Host(byte last) => "replay:address:192.0.2." + last;
        CheckCaptureSmoke(_replayNodes is { Length: 2 }, "記録の先頭で、最初の 2 端点だけが表示されません。");
        var first = new[] { Host(21), Host(31) }.ToDictionary(key => key, ReplayBoxPositionForSmoke);

        await ChangeSeekSliderForSmoke(slider, flows.Length - 1);
        var drawing = _lastDrawing!;
        CheckCaptureSmoke(_replayNodes is { Length: 12 } && drawing.Routes.Count == flows.Length,
            $"記録の末尾で、12 端点と {flows.Length} 本の線が描かれません（端点 {_replayNodes?.Length}、線 {drawing.Routes.Count}）。");
        CheckCaptureSmoke(first.All(pair => ReplayBoxPositionForSmoke(pair.Key) == pair.Value),
            "再生位置を進めると、先に出ていた箱が動きました：" + DescribeReplayBoxesForSmoke(first));

        // 相手は中心のすぐ隣の列で、中心の行の近くに置く。別の中心の相手とは行が混ざらない。
        bool Beside(byte host, byte hub, int rows)
        {
            var leaf = drawing.Boxes[Host(host)];
            var center = drawing.Boxes[Host(hub)];
            int across = Math.Abs(leaf.X - center.X);
            return across > 0 && across <= 340 && Math.Abs(leaf.Y - center.Y) <= rows * 120;
        }
        byte[] ofFirst = [31, 32, 33, 34, 35], ofSecond = [41, 42];
        CheckCaptureSmoke(ofFirst.All(host => Beside(host, 21, 3)) && ofSecond.All(host => Beside(host, 22, 1)) &&
            ofFirst.All(host => drawing.Boxes[Host(host)].Y != drawing.Boxes[Host(22)].Y),
            "相手の箱が、通信している中心の箱の横にまとまっていません：" + string.Join("／", drawing.Boxes
                .Select(pair => $"{pair.Key["replay:address:192.0.2.".Length..]} {pair.Value.X},{pair.Value.Y}")));
        int top = Math.Min(drawing.Boxes[Host(21)].Y, drawing.Boxes[Host(22)].Y);
        int bottom = Math.Max(drawing.Boxes[Host(21)].Y, drawing.Boxes[Host(22)].Y);
        CheckCaptureSmoke(drawing.Boxes[Host(50)].Y >= top && drawing.Boxes[Host(50)].Y <= bottom,
            "2 つの中心と通信する相手が、2 つの中心の間に置かれていません。");
        // この記録の中心は 1 つの通信口ですべての相手と通信する。相手を同じ側に置き、線が中心の箱を回り込まないようにする。
        var hubBox = drawing.Boxes[Host(21)];
        CheckCaptureSmoke(hubBox.Pins.Values.All(pin => pin.Side == MapPinSide.Right) &&
            ofFirst.Append((byte)50).All(host => drawing.Boxes[Host(host)].X > hubBox.X + hubBox.Width),
            "同じ通信口の相手が中心の箱の左右に分かれ、線が箱を回り込む配置になっています。");
        SaveReplayScreenshot((Control)Content!, directory, "communication-map-replay-clusters.png");
        await VerifyMapPanForSmoke(Host(21));
    }

    /// @brief 背景の右ドラッグで表示位置が動き、箱の上の右ボタンや動かさない右クリックでは動かないことを確かめる。
    private async Task VerifyMapPanForSmoke(string boxKey)
    {
        var view = _mapViewport!;
        double zoom = _zoom;
        // 図が表示領域より大きくなる倍率にして、縦横どちらにも動かせる状態を作る。
        SetZoom(2.5);
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
        view.Offset = default;
        var drawing = _lastDrawing!;
        CheckCaptureSmoke(view.Extent.Width > view.Viewport.Width + 80 && view.Extent.Height > view.Viewport.Height + 60,
            "拡大しても、図が表示領域より大きくなりません。");
        var right = new PointerPointProperties(RawInputModifiers.RightMouseButton, PointerUpdateKind.RightButtonPressed);
        var released = new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.RightButtonReleased);
        // 箱のない余白（図の右下の隅）を押す。
        var start = _canvas.TranslatePoint(new Point(drawing.Width - 4, drawing.Height - 4), this)!.Value;

        var pointer = new Pointer(41, PointerType.Mouse, true);
        _canvas.RaiseEvent(new PointerPressedEventArgs(_canvas, pointer, this, start, 0, right, KeyModifiers.None));
        CheckCaptureSmoke(pointer.Captured == view, "背景の右ボタンで、表示の移動を開始できません。");
        view.RaiseEvent(new PointerEventArgs(PointerMovedEvent, view, pointer, this, start + new Vector(-80, -60), 1, right, KeyModifiers.None));
        view.RaiseEvent(new PointerReleasedEventArgs(view, pointer, this, start + new Vector(-80, -60), 2, released, KeyModifiers.None, MouseButton.Right));
        CheckCaptureSmoke(pointer.Captured is null && view.Offset == new Vector(80, 60),
            $"背景の右ドラッグで、つかんだ分だけ表示が動きません（{view.Offset}）。");

        // 動かさない右クリックでは、表示位置を変えない。
        _canvas.RaiseEvent(new PointerPressedEventArgs(_canvas, pointer, this, start, 3, right, KeyModifiers.None));
        view.RaiseEvent(new PointerReleasedEventArgs(view, pointer, this, start, 4, released, KeyModifiers.None, MouseButton.Right));
        CheckCaptureSmoke(pointer.Captured is null && view.Offset == new Vector(80, 60), "動かさない右クリックで、表示位置が変わりました。");

        // 箱の上の右ボタンは、箱の右クリックメニューのために残す。
        var box = ReplayBoxControlForSmoke(boxKey);
        var onBox = _canvas.TranslatePoint(new Point(drawing.Boxes[boxKey].X + 20, drawing.Boxes[boxKey].Y + 20), this)!.Value;
        box.RaiseEvent(new PointerPressedEventArgs(box, pointer, this, onBox, 5, right, KeyModifiers.None));
        CheckCaptureSmoke(pointer.Captured != view && _mapPan is null, "箱の上の右ボタンで、表示の移動が始まりました。");
        pointer.Capture(null);
        view.Offset = default;
        SetZoom(zoom);
    }
}
#endif
