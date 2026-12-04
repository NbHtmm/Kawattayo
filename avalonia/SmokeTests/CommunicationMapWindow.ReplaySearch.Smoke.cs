#if KAWATTAYO_SMOKE
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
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
        FindReplayControl<TextBox>("MapReplayFindData").Text = "温度上昇";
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
        CheckCaptureSmoke(list.ItemCount == 7 && _packetReplay.PacketIndex == current &&
            !FindReplayControl<MapReplaySearchMarks>("MapReplaySearchMarks").IsHitTestVisible,
            "検索を閉じても絞り込みと印が消えないか、再生位置が変わりました。");
        _replayFindButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitForReplayDockVisual("MapReplayFindQuery");
        var data = FindReplayControl<TextBox>("MapReplayFindData");
        CheckCaptureSmoke(ReferenceEquals(query, FindReplayControl<TextBox>("MapReplayFindQuery")) &&
            string.IsNullOrEmpty(data.Text) && _packetReplay.PacketIndex == current,
            "開き直したときに検索条件が空欄にならないか、再生位置が変わりました。");
        data.Text = "温度上昇";
        FindReplayControl<Button>("MapReplayFindSubmit").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitForFindStatusForSmoke(" / 2 件");
        await VerifySearchScopesForSmoke(list);
        await VerifyReplayRangeForSmoke(list, directory);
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

    private async Task VerifySearchScopesForSmoke(ListBox list)
    {
        var scope = FindReplayControl<ComboBox>("MapReplayScope");
        scope.SelectedItem = scope.Items.Single(item => item?.ToString()?.Contains("Relay.exe", StringComparison.Ordinal) == true);
        await WaitForFindStatusForSmoke("1 件");
        CheckCaptureSmoke(list.ItemCount == 1 && ((MapReplayRow)list.Items[0]!).SourceOwner?.Name == "Relay.exe",
            "検索条件がEXEの再生対象と組み合わせられていません。");
        scope.SelectedIndex = 0;
        var data = FindReplayControl<TextBox>("MapReplayFindData");
        var message = FindReplayControl<TextBox>("MapReplayFindMessage");
        data.Text = "";
        message.Text = "受信確認";
        FindReplayControl<Button>("MapReplayFindSubmit").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitForFindStatusForSmoke(" / 2 件");
        CheckCaptureSmoke(list.ItemCount == 2, "登録済みのメッセージ名で検索できません。");
        message.Text = "一致しない検索語";
        FindReplayControl<Button>("MapReplayFindSubmit").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitForFindStatusForSmoke("一致するパケットはありません。");
        CheckCaptureSmoke(list.ItemCount == 0 && _packetReplay.PacketIndex >= 0 &&
            !FindReplayControl<MapReplaySearchMarks>("MapReplaySearchMarks").IsHitTestVisible,
            "0件のときに一覧・目印の古い結果が残るか、時系列が失われました。");
        message.Text = "";
        data.Text = "温度上昇";
        FindReplayControl<Button>("MapReplayFindSubmit").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitForFindStatusForSmoke(" / 2 件");
    }

    /// @brief 範囲のつまみと再生位置を同じレールに重ね、一覧・検索・シークに同じ範囲を使う。
    private async Task VerifyReplayRangeForSmoke(ListBox list, string directory)
    {
        var range = FindReplayControl<MapReplayRangeBar>("MapReplayRange");
        var seek = FindReplayControl<Slider>("MapReplaySeek");
        await ChangeSeekSliderForSmoke(seek, 0);
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
        var thumb = seek.GetVisualDescendants().OfType<Thumb>().First();
        var thumbOrigin = thumb.TranslatePoint(default, seek)!.Value;
        CheckCaptureSmoke(thumbOrigin.Y >= -1 && thumbOrigin.Y + thumb.Bounds.Height <= seek.Bounds.Height + 1,
            $"現在位置のつまみがシークバーからはみ出しています。位置: {thumbOrigin}、サイズ: {thumb.Bounds.Size}、レール: {seek.Bounds.Size}");
        var center = thumb.TranslatePoint(new Point(thumb.Bounds.Width / 2, thumb.Bounds.Height / 2), this)!.Value;
        var inRange = this.TranslatePoint(center, range)!.Value;
        CheckCaptureSmoke(Math.Abs(inRange.Y - range.Bounds.Height / 2) < 5,
            "表示範囲のつまみがシークと同じレールに重なっていません。");
        var priority = new Pointer(65, PointerType.Mouse, true);
        thumb.RaiseEvent(new PointerPressedEventArgs(thumb, priority, this, center, 0,
            new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed), KeyModifiers.None));
        // 合成したルーティングイベントでは OS のドラッグ認識器は発火しない。
        // 範囲側が捕捉しないことと、通常のシークの結果を分けて検証する。
        CheckCaptureSmoke(priority.Captured != range && !range.IsFocused,
            "範囲の端と重なる位置を範囲側が捕捉してしまいます。");
        await ChangeSeekSliderForSmoke(seek, 1);

        var pointer = new Pointer(64, PointerType.Mouse, true);
        const double inset = MapReplayRangeBar.Inset;
        var start = range.TranslatePoint(new Point(inset + 2, 6), this)!.Value;
        var end = range.TranslatePoint(new Point(inset + 2 + (range.Bounds.Width - 2 * inset) / 6, 6), this)!.Value;
        seek.RaiseEvent(new PointerPressedEventArgs(seek, pointer, this, start, 0,
            new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed), KeyModifiers.None));
        range.RaiseEvent(new PointerReleasedEventArgs(range, pointer, this, end, 1,
            new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased),
            KeyModifiers.None, MouseButton.Left));
        await WaitForFindStatusForSmoke("1 件");
        CheckCaptureSmoke(list.ItemCount == 1 && _packetReplay.MockRows.Length == 6 && seek.Maximum == 6,
            "範囲変更後に一覧・トポロジーの時系列・検索が揃っていません。");
        seek.Value = 0;
        CheckCaptureSmoke(seek.Value == 1, "範囲外へシークできてしまいます。");
        await ChangeSeekSliderForSmoke(seek, 3);
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
        SaveReplayScreenshot((Control)Content!, directory, "communication-map-replay-range-colors.png");
        range.RaiseEvent(new KeyEventArgs { RoutedEvent = KeyDownEvent, Key = Key.Home });
        await WaitForFindStatusForSmoke("2 件");
        CheckCaptureSmoke(list.ItemCount == 2 && _packetReplay.MockRows.Length == 7,
            "全範囲に戻しても、除外されていた検索結果を復元できません。");
    }

    private void JumpFromFirstSearchMarkForSmoke()
    {
        var marks = FindReplayControl<MapReplaySearchMarks>("MapReplaySearchMarks");
        var pointer = new Pointer(63, PointerType.Mouse, true);
        var rootPoint = marks.TranslatePoint(new Point(MapReplayRangeBar.Inset, 3), this)!.Value;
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
