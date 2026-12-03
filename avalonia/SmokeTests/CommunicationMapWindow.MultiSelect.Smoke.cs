#if KAWATTAYO_SMOKE
using System.Net;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;

namespace ShareFileWatch;

internal sealed partial class CommunicationMapWindow
{
    /// @brief ライブの箱をズーム状態で一括移動し、登録済み位置だけを共通セットへ保存する。
    private async Task VerifyLiveBoxGroupDragForSmoke()
    {
        const string set = "ライブ複数選択試験";
        const string firstPath = @"C:\Demo\GroupA.exe";
        var first = new MapProcess(52991, "GroupA.exe", firstPath, 1);
        var second = new MapProcess(52992, "GroupB.exe", @"C:\Demo\GroupB.exe", 1);
        var a = new IPEndPoint(IPAddress.Loopback, 43210);
        var b = new IPEndPoint(IPAddress.Loopback, 43211);
        _preferences.Groups[set] = [firstPath];
        _preferences.SetLayouts[set] = new MapSetLayout
        {
            Boundary = 970,
            Positions = new(StringComparer.OrdinalIgnoreCase) { [MapSetLayout.Key(firstPath, 0)] = new(150, 140) }
        };
        _snapshot = new(DateTimeOffset.UtcNow,
            [new(first.Pid, "TCP", a, b, 5), new(second.Pid, "TCP", b, a, 5)],
            new Dictionary<int, MapProcess> { [first.Pid] = first, [second.Pid] = second }, [], false);
        ReloadGroups(set);
        FillProcesses();
        Render(force: true, reset: true);
        _temporaryPositions[second.Key] = new(430, 140);
        Render(force: true);
        SetZoom(.75);
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);

        var drawing = _lastDrawing!;
        var beforeA = drawing.Boxes[first.Key];
        var beforeB = drawing.Boxes[second.Key];
        DragForSmoke(_canvas, new Point(beforeB.X + beforeB.Width + 10, beforeB.Y + beforeB.Height + 10),
            new Point(beforeA.X - 10, beforeA.Y - 10));
        CheckCaptureSmoke(_selectedBoxes.SetEquals([first.Key, second.Key]), "縮小時の逆方向の範囲選択がずれています。");
        var target = _canvas.Children.OfType<Button>().Single(button => AutomationProperties.GetName(button)?.StartsWith("GroupA.exe", StringComparison.Ordinal) == true);
        DragForSmoke(target, new Point(beforeA.X + 20, beforeA.Y + 20), new Point(beforeA.X + 56, beforeA.Y + 52));
        var afterA = _lastDrawing!.Boxes[first.Key];
        var afterB = _lastDrawing.Boxes[second.Key];
        // 実際の画面座標はピクセルへ丸められる。選択した箱同士は同じ量だけ動く。
        CheckCaptureSmoke(Math.Abs(afterA.X - beforeA.X - 36) <= 1 && Math.Abs(afterA.Y - beforeA.Y - 32) <= 1 &&
            afterA.X - beforeA.X == afterB.X - beforeB.X && afterA.Y - beforeA.Y == afterB.Y - beforeB.Y,
            "ライブの一括移動で相対位置を維持できません。");
        var saved = CommunicationMapSettings.Load(OrganizationPath).SetLayouts[set].Positions;
        CheckCaptureSmoke(saved.Count == 1 && saved[MapSetLayout.Key(firstPath, 0)] == new MapPoint(afterA.X, afterA.Y),
            "表示セット登録済みの箱だけを保存できません。");
        _canvas.RaiseEvent(new KeyEventArgs { RoutedEvent = KeyDownEvent, Key = Key.Escape });
        CheckCaptureSmoke(_selectedBoxes.Count == 0, "Escで箱の選択を解除できません。");
        SetZoom(1);
        _preferences.Groups.Remove(set);
        _preferences.SetLayouts.Remove(set);
    }
}
#endif
