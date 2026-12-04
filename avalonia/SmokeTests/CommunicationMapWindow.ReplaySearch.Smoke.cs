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
    /// @brief 検索の入口・絞り込み・移動が、同じ記録と同じ検索パネルを使う。
    private async Task VerifyReplaySearchForSmoke(string directory, ListBox list)
    {
        RaiseEvent(new KeyEventArgs { RoutedEvent = KeyDownEvent, Key = Key.F, KeyModifiers = KeyModifiers.Control });
        await WaitForReplayDockVisual("MapReplayFindQuery");
        var query = FindReplayControl<TextBox>("MapReplayFindQuery");
        for (int attempt = 0; attempt < 60 && !query.IsFocused; attempt++)
        {
            await Task.Delay(25);
        }
        CheckCaptureSmoke(query.IsFocused && _packetReplay.PaneDock.IsShown("Search"),
            "Ctrl+Fで検索パネルが開くか、検索欄にフォーカスが移りません。");
        query.Text = "温度上昇";
        FindReplayControl<Button>("MapReplayFindSubmit").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitForFindStatusForSmoke(" / 2 件");
        CheckCaptureSmoke(list.ItemCount == 7 && _packetReplay.PacketIndex is 0 or 6 &&
            FindReplayControl<MapReplaySearchMarks>("MapReplaySearchMarks").IsHitTestVisible,
            "全件表示のまま一致パケットへ移動し、シークバーに印を表示できません。");

        var only = FindReplayControl<CheckBox>("MapReplayFindOnly");
        only.IsChecked = true;
        var slider = FindReplayControl<Slider>("MapReplaySeek");
        CheckCaptureSmoke(list.ItemCount == 2 && slider.Maximum == 6,
            "一致だけを一覧に表示しても、再生軸は元の7パケットを維持する必要があります。");
        list.SelectedIndex = 0;
        CheckCaptureSmoke(_packetReplay.PacketIndex == 0, "絞り込み後の最初の行が再生位置に対応しません。");
        FindReplayControl<Button>("MapReplayFindPrevious").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        CheckCaptureSmoke(_packetReplay.PacketIndex == 6 && list.SelectedIndex == 1,
            "前の一致で末尾に巡回するか、一覧の選択が同期しません。");
        JumpFromFirstSearchMarkForSmoke();

        var current = _packetReplay.PacketIndex;
        await WaitForReplayDockVisual("MapReplayPaneDockCloseSearch");
        await InvokeNativeCloseForSmoke(FindReplayControl<Button>("MapReplayPaneDockCloseSearch"));
        _replayFindButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitForReplayDockVisual("MapReplayFindQuery");
        CheckCaptureSmoke(ReferenceEquals(query, FindReplayControl<TextBox>("MapReplayFindQuery")) &&
            _packetReplay.PacketIndex == current && list.ItemCount == 2,
            "上部の検索は同じパネルを開き、条件と再生位置を維持する必要があります。");
        await VerifySearchScopesForSmoke(list, query);
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
        SaveReplayScreenshot((Control)Content!, directory, "communication-map-packet-search.png");
        await VerifySearchDockTabForSmoke(query);
        FindReplayControl<Button>("MapReplayFindClear").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        only.IsChecked = false;
        _packetReplay.PaneDock.SetShown("Search", false);
        await WaitForReplayDockVisual("MapReplayDecoded");
        CheckCaptureSmoke(list.ItemCount == 7, "検索をクリアしても全件に戻りません。");
    }

    /// @brief 別パネルの裏にドックした検索も、上部コマンドから同じタブを選択する。
    private async Task VerifySearchDockTabForSmoke(TextBox query)
    {
        var surface = FindReplayControl<global::Dock.Avalonia.Controls.DockControl>("MapReplayPaneDock");
        var searchDock = FindDockToolOwner(surface.Layout!, "Search");
        var detailDock = FindDockToolOwner(surface.Layout!, "Details");
        var search = searchDock.VisibleDockables!.Single();
        var detail = detailDock.VisibleDockables!.Single();
        surface.Factory!.MoveDockable(searchDock, detailDock, search, detail);
        detailDock.ActiveDockable = detail;
        CheckCaptureSmoke(HasDockTabs(_packetReplay.PaneDock.Snapshot(), "Search", "Details"), "検索を詳細と同じタブにできません。");
        _replayFindButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitForReplayDockVisual("MapReplayFindQuery");
        CheckCaptureSmoke(detailDock.ActiveDockable == search &&
            ReferenceEquals(query, FindReplayControl<TextBox>("MapReplayFindQuery")), "タブの裏にある検索を上部操作で選択できません。");
    }

    private async Task VerifySearchScopesForSmoke(ListBox list, TextBox query)
    {
        var scope = FindReplayControl<ComboBox>("MapReplayScope");
        scope.SelectedItem = scope.Items.Single(item => item?.ToString()?.Contains("Relay.exe", StringComparison.Ordinal) == true);
        await WaitForFindStatusForSmoke("1 件");
        CheckCaptureSmoke(list.ItemCount == 1 && ((MapReplayRow)list.Items[0]!).SourceOwner?.Name == "Relay.exe",
            "検索条件がEXEの再生対象と組み合わせられていません。");
        scope.SelectedIndex = 0;
        query.Text = "受信確認";
        FindReplayControl<Button>("MapReplayFindSubmit").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitForFindStatusForSmoke(" / 2 件");
        CheckCaptureSmoke(list.ItemCount == 2, "登録済みのメッセージ名で検索できません。");
        query.Text = "一致しない検索語";
        FindReplayControl<Button>("MapReplayFindSubmit").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitForFindStatusForSmoke("一致するパケットはありません。");
        CheckCaptureSmoke(list.ItemCount == 0 && _packetReplay.PacketIndex >= 0 &&
            !FindReplayControl<MapReplaySearchMarks>("MapReplaySearchMarks").IsHitTestVisible,
            "0件のときに一覧・目印の古い結果が残るか、時系列が失われました。");
        query.Text = "温度上昇";
        FindReplayControl<Button>("MapReplayFindSubmit").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitForFindStatusForSmoke(" / 2 件");
    }

    private void JumpFromFirstSearchMarkForSmoke()
    {
        var marks = FindReplayControl<MapReplaySearchMarks>("MapReplaySearchMarks");
        var pointer = new Pointer(63, PointerType.Mouse, true);
        var rootPoint = marks.TranslatePoint(new Point(10, 4), this)!.Value;
        marks.RaiseEvent(new PointerPressedEventArgs(marks, pointer, this, rootPoint, 0,
            new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed), KeyModifiers.None));
        CheckCaptureSmoke(_packetReplay.PacketIndex == 0, "シークバーの印から一致した位置に移動できません。");
    }

    private async Task WaitForFindStatusForSmoke(string expected)
    {
        var status = FindReplayControl<TextBlock>("MapReplayFindStatus");
        for (int attempt = 0; attempt < 100 && status.Text?.Contains(expected, StringComparison.Ordinal) != true; attempt++)
        {
            await Task.Delay(25);
        }
        CheckCaptureSmoke(status.Text?.Contains(expected, StringComparison.Ordinal) == true,
            $"検索状態が不一致です。期待: {expected}、実際: {status.Text}");
    }
}
#endif
