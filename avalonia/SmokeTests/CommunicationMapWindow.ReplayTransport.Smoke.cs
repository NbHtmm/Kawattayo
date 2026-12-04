#if KAWATTAYO_SMOKE
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace ShareFileWatch;

internal sealed partial class CommunicationMapWindow
{
    /// @brief 一覧を閉じても、図から離れずにアイコン・キーボードで操作できる。
    private async Task VerifyFixedReplayTransportForSmoke()
    {
        await WaitForReplayDockVisual("MapReplayPaneDockClosePackets");
        await InvokeNativeCloseForSmoke(FindReplayControl<Button>("MapReplayPaneDockClosePackets"));
        var play = FindReplayControl<Button>("MapReplayPlay");
        var previous = FindReplayControl<Button>("MapReplayPrevious");
        var next = FindReplayControl<Button>("MapReplayNext");
        var slider = FindReplayControl<Slider>("MapReplaySeek");

        CheckCaptureSmoke(!_packetReplay.PaneDock.IsShown("Packets") && slider.IsEffectivelyVisible &&
            AutomationProperties.GetName(play) == "再生" && play.Content is PathIcon &&
            previous.Content is PathIcon && next.Content is PathIcon,
            "一覧を閉じた状態で再生操作の図形が表示されません。");

        previous.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        int before = _packetReplay.PacketIndex;
        CheckCaptureSmoke(slider.Focus(), "シークバーにキーボードフォーカスを移せません。");
        slider.RaiseEvent(new KeyEventArgs { RoutedEvent = KeyDownEvent, Key = Key.Right });
        CheckCaptureSmoke(slider.Value == before + 1, "右矢印キーで1パケット進めません。");
        await WaitForReplayPositionForSmoke(before + 1);
        CheckCaptureSmoke(_packetReplay.CurrentFlow is { } flow && SharedCanvasShowsReplay(flow),
            "一覧を閉じた状態でキーボードから通信図を移動できません。");

        var icon = (PathIcon)play.Content!;
        var initial = icon.Data;
        play.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        CheckCaptureSmoke(AutomationProperties.GetName(play) == "一時停止" && !ReferenceEquals(icon.Data, initial),
            "再生を開始してもアイコンと読み上げ名が一時停止に変わりません。");
        play.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        CheckCaptureSmoke(AutomationProperties.GetName(play) == "再生" && ReferenceEquals(icon.Data, initial),
            "一時停止しても再生アイコンに戻りません。");

        OpenPaneForSmoke(FindReplayControl<Button>("MapReplayShowPanes"), "MapReplayShowPanePackets");
        FindReplayControl<Button>("MapReplayResetPanes").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitForReplayDockVisual("MapReplayPacketList");
    }

    private async Task WaitForReplayPositionForSmoke(int target)
    {
        for (int attempt = 0; attempt < 60 && _packetReplay.PacketIndex != target; attempt++)
        {
            await Task.Delay(25);
        }
        CheckCaptureSmoke(_packetReplay.PacketIndex == target, "シーク位置の変更が反映されません。");
    }

    /// @brief 通常幅で専用行を増やさず、狭い幅でも位置とつまみを同じ段に保つ。
    private void VerifyReplayTransportLayoutForSmoke(bool singleRow)
    {
        var bar = FindReplayControl<StackPanel>("MapReplayTransport");
        var seek = FindReplayControl<Slider>("MapReplaySeek");
        var current = FindReplayControl<TextBlock>("MapReplayCurrent");
        var dock = FindReplayControl<global::Dock.Avalonia.Controls.DockControl>("MapReplayPaneDock");
        var toolbar = _packetReplay.Toolbar;
        var dockTop = dock.TranslatePoint(default, _packetReplay.Body);
        var toolbarTop = toolbar.TranslatePoint(default, _packetReplay.Body);
        CheckCaptureSmoke(dockTop.HasValue && toolbarTop.HasValue &&
            dockTop.Value.Y - toolbarTop.Value.Y - toolbar.Bounds.Height <= 5,
            "ツールバーとドックの間にシーク専用の段が残っています。");
        CheckCaptureSmoke(!singleRow ||
            toolbar.Bounds.Height <= toolbar.Children.Max(child => child.Bounds.Height) + 2,
            "通常幅でツールバーが2段になっています。");
        CheckCaptureSmoke(seek.Bounds.Width >= 120 && current.Bounds.Right <= bar.Bounds.Width + 1 &&
            Math.Abs(seek.Bounds.Center.Y - current.Bounds.Center.Y) <= 1,
            "シークバーと現在位置が同じ段に収まりません。");

        var longBar = new MapReplayTransport(() => { }, _ => { }, _ => { });
        longBar.ShowPosition(0, 654321);
        longBar.Control.Measure(Size.Infinity);
        double firstWidth = longBar.Control.DesiredSize.Width;
        longBar.ShowPosition(123455, 654321);
        longBar.Control.Measure(Size.Infinity);
        var size = longBar.Control.DesiredSize;
        longBar.Control.Arrange(new Rect(size));
        var longLabel = ((StackPanel)longBar.Control).Children.OfType<TextBlock>().Single();
        CheckCaptureSmoke(longLabel.Text == $"{123456:N0} / {654321:N0}" && firstWidth == size.Width &&
            longLabel.Bounds.Width >= longLabel.DesiredSize.Width && size.Width < 450,
            "桁数の多い再生位置を省略せず表示できません。");
    }
}
#endif
