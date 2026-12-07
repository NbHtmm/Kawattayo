#if KAWATTAYO_SMOKE
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using TrafficLab;

namespace ShareFileWatch;

internal sealed partial class MessageDefinitionView
{
    /// @brief 条件分岐の部品、バイトの途中から始まる可変長（ビット詰め）、定義ごとの別ウィンドウ（開く・相互の反映・元に戻す・保存・閉じる）を確かめる。
    private static async Task VerifyDetachedForSmoke(string fixture)
    {
        string folder = Directory.CreateDirectory(Path.Combine(fixture, "message-definitions-detached")).FullName;
        var host = new MessageDefinitionWindow(folder) { Width = 1180, Height = 780 };
        var view = host.View;
        var answer = ChoiceDialog.AnswerForSmoke;
        host.Show();
        try
        {
            await view.Ready;
            await Settle();
            await WaitForDefinitionControl(view, "MessageDefinitionAddStructure");
            Click(view, "MessageDefinitionAddStructure");
            await Settle();
            Click(view, "MessageDefinitionAddMessage");
            await Settle();
            view._tabs.SelectedItem = view._diagramTab;
            await Settle();
            string[] Names() => [.. view.Definition("message1").Fields.Select(field => field.Name)];
            async Task AddPart(string id)
            {
                view.PartButton(id)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Settle();
                view.PressKey(view._inline!, Key.Escape);
                await Settle();
            }

            // 条件分岐の部品：種別と、値が 1・2 のときだけ送る項目が入る。
            Require(view.PartButton("branch") is not null, "条件分岐の部品を部品の一覧に出す");
            view.SelectDiagramField(null);
            view.PartButton("branch")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Settle();
            var fields = view.Definition("message1").Fields;
            Require(Names().SequenceEqual(["type", "data", "kind", "case1", "case2"]) && view._inline is not null && ReferenceEquals(view._diagramSelected, fields[2]) &&
                fields[2].WhenField is null && fields[3] is { WhenField: "kind", WhenEquals: "1" } && fields[4] is { WhenField: "kind", WhenEquals: "2" },
                "条件分岐の部品で種別と場合ごとの項目を入れ、種別に名前を付けられるようにする");
            view.PressKey(view._inline!, Key.Escape);
            await Settle();
            Require(view._diagramLayout!.Branches.Count == 2 && view.DiagramBranchHeader("kind", "1") is not null && view.DiagramBranchHeader("kind", "2") is not null &&
                !view._problem.IsVisible && view._status.Text!.Contains("この値で分岐する"), "入れた分岐を図の枠で示し、そのまま保存できる形にする");
            // 分岐の中を選んでいても、条件分岐の部品は分岐の外（続いている分岐の後ろ）へ入る。
            view.SelectDiagramField(fields[3]);
            await AddPart("branch");
            fields = view.Definition("message1").Fields;
            Require(Names().SequenceEqual(["type", "data", "kind", "case1", "case2", "kind2", "case3", "case4"]) && fields[5].WhenField is null &&
                fields[6] is { WhenField: "kind2", WhenEquals: "1" } && !view._problem.IsVisible, "分岐の中に別の分岐を作らず、分岐の後ろへ入れる");
            view.Undo();
            await Settle();
            Require(Names().Length == 5 && view._diagramLayout!.Branches.Count == 2, "条件分岐の部品の追加を 1 回で元に戻す");

            // ビット詰め：長さを 12 ビットにすると、文字列はバイトの途中（4 ビット目）から続けて送る。
            view.SelectDiagramField(null);
            await AddPart("lentext");
            view._tabs.SelectedItem = view._fieldsTab;
            await Settle();
            var message = view.Definition("message1");
            var length = message.Fields.Single(field => field.Name == "text_len");
            var text = message.Fields.Single(field => field.Name == "text");
            view.Row(length).MaxByteCount.Text = "4095";
            view.Row(length).Size.Text = "12";
            await Settle();
            Require(length.Bits == 12 && view._problem.IsVisible && view._problem.Text!.Contains("バイトの区切りで終わっていません（あと 4 ビット）"),
                "バイトの途中から始まる文字列を受け付け、末尾の足りないビットだけを知らせる");
            // 長さの行を選んだまま予備を入れても、文字列との間ではなく末尾へ、バイトの中の位置を引き継いだ残りの 4 ビットを入れる。
            view.SelectFromTable(length);
            Click(view, "MessageDefinitionAddPadding");
            await Settle();
            Require(message.Fields[^1] is { Name: "reserved", Bits: 4 } && !view._problem.IsVisible && view._status.Text!.Contains("4 ビットの予備"),
                "詰めた文字列の手前では区切らず、末尾へ、バイトの中の位置に合わせた大きさの予備を入れる");
            view.Row(text).Default.Text = "AB";
            await Settle();
            // type(00) data(00000000) kind(00) | 長さ 2（12 ビット）＋ "AB" ＋ 予備 4 ビット = 00 24 14 20
            Require(view.HexText().Contains("00 24 14 20", StringComparison.Ordinal) && !view._trialProblem.IsVisible,
                "長さの直後から文字列をビット単位で詰めて組み立てる");
            view._tabs.SelectedItem = view._diagramTab;
            await Settle();
            var band = view._diagramLayout!.Pieces.Single(piece => piece.Field == message.Fields.IndexOf(text) && piece.First);
            Require(band.Start == 12 && band.Bits == MessageDiagramLayout.RowBits - 12 && ((string)ToolTip.GetTip(view.DiagramBlock("text")!)!).Contains("バイトの途中から"),
                "バイトの途中から始まる可変長の項目を、長さのすぐ後ろ（同じ行）から間を空けずに描く");
            SaveDiagramScreenshot(host, fixture, "message-diagram-packed.png");

            // 別ウィンドウ：共通型を、その定義だけのウィンドウに開く。
            view.SelectDiagramField(null);
            view.InsertPart(MessageDiagramParts.For(view._definitions, view._current).Single(part => part.Structure == "common1"), 0, null, null);
            await Settle();
            view.PressKey(view._inline!, Key.Escape);
            await Settle();
            string total = view._diagramTotal.Text!;
            Click(view, "MessageDefinitionPopOut");
            await Settle();
            var messageView = view.DetachedViews.Single();
            var messageWindow = (MessageDefinitionWindow)TopLevel.GetTopLevel(messageView)!;
            Require(messageView.IsDetached && messageWindow.IsVisible && ReferenceEquals(messageView._current, view._current),
                "開いている定義を、その定義だけの別ウィンドウに出す");
            Require(messageWindow.Title == "message1 | メッセージ定義 ＊" && host.Title!.EndsWith("＊", StringComparison.Ordinal),
                $"別ウィンドウのタイトルに定義の名前と未保存の印を出す（{messageWindow.Title}）");
            Require(!messageView._leftPane.IsVisible && !messageView._popOut.IsVisible && !messageView._reload.IsVisible && !messageView._import.IsVisible,
                "別ウィンドウには、一覧・読み込み直し・取り込み・別ウィンドウのボタンを出さない");
            Require(messageView._undoButton.IsEnabled, "別ウィンドウでも、これまでの編集を元に戻せる");
            // 一覧の右クリックと、ダブルクリックでも開く。同じ定義は二重に開かない。
            var common = view.Definition("common1");
            var listRow = view._listRows.Single(row => ReferenceEquals(row.Item, common)).Row;
            listRow.ContextMenu!.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "別ウィンドウで開く")).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await Settle();
            Require(view.DetachedViews.Count == 2 && ReferenceEquals(view._current, view.Definition("message1")), "一覧のメニューから、選択を変えずに別ウィンドウを開く");
            var commonView = view.DetachedViews[1];
            var commonWindow = (MessageDefinitionWindow)TopLevel.GetTopLevel(commonView)!;
            var pointer = new Pointer(74, PointerType.Mouse, true);
            listRow.RaiseEvent(new TappedEventArgs(DoubleTappedEvent,
                new PointerPressedEventArgs(listRow, pointer, host, new Point(4, 4), 0, DiagramLeftDown, KeyModifiers.None, 2)));
            await Settle();
            Require(view.DetachedViews.Count == 2 && ReferenceEquals(view.OpenDetached(common), commonView) &&
                commonWindow.Title == "［共通型］ common1 | メッセージ定義 ＊", "同じ定義のウィンドウを二重に開かない");

            // 共通型のウィンドウで項目を足すと、埋め込んでいるメッセージ（親の画面と別ウィンドウ）に反映する。
            commonView._tabs.SelectedItem = commonView._fieldsTab;
            await Settle();
            int messageRows = messageView._rows.Count;
            Click(commonView, "MessageDefinitionAddField");
            await Settle();
            Require(common.Fields.Count == 2 && view._diagramTotal.Text != total && messageView._diagramTotal.Text == view._diagramTotal.Text &&
                messageView._rows.Count == messageRows && commonView._rows.Count == 2, "共通型の変更を、埋め込んでいるメッセージの画面に反映する");
            // 共通型の名前を別ウィンドウで変えると、一覧・タイトル・参照元が追従する。
            commonView._name.Text = "hdr";
            commonView.CommitDefinitionName();
            await Settle();
            Require(view.ListedLabels.Contains("［共通型］ hdr") && commonWindow.Title == "［共通型］ hdr | メッセージ定義 ＊" &&
                view.Definition("message1").Fields[0].Structure == "hdr" && messageView.Row(messageView._current!.Fields[0]).Structure.SelectedItem is Choice { Value: "hdr" },
                "別ウィンドウでの改名を、一覧・タイトル・参照元に反映する");
            // 親の画面での編集は、同じ定義の別ウィンドウに反映する。
            view.RemoveField(view._current!.Fields[^1]);
            await Settle();
            Require(messageView._rows.Count == messageRows - 1 && view._problem.IsVisible && messageView._problem.Text == view._problem.Text,
                "親の画面での編集と、保存できない理由を、別ウィンドウにも出す");

            // 別ウィンドウで元に戻す・やり直す：履歴は 1 つで、どの画面からでも同じ順に戻る。
            messageView.PressShortcut(Key.Z);
            await Settle();
            Require(ReferenceEquals(messageView._current, view.Definition("message1")) && ReferenceEquals(view._current, messageView._current) &&
                messageView._rows.Count == messageRows && !view._problem.IsVisible && messageView._status.Text == "元に戻しました。" &&
                ReferenceEquals(commonView._current, view.Definition("hdr")), "別ウィンドウの Ctrl+Z で直前の編集を戻し、どの画面も同じ定義を出し続ける");
            messageView.Undo();
            await Settle();
            Require(ReferenceEquals(commonView._current, view.Definition("common1")) && commonWindow.Title == "［共通型］ common1 | メッセージ定義 ＊" &&
                view.DetachedViews.Count == 2, "改名を戻しても、別ウィンドウは同じ定義を出し続ける");
            commonView.PressShortcut(Key.Y);
            await Settle();
            Require(ReferenceEquals(commonView._current, view.Definition("hdr")) && commonView._redoButton.IsEnabled == view._redoButton.IsEnabled &&
                commonView._status.Text == "やり直しました。", "別ウィンドウでやり直す");
            SaveDiagramScreenshot(messageWindow, fixture, "message-detached.png");

            // 別ウィンドウからの保存は、全体を保存する。
            Require(await messageView.Save() && !view.IsDirty && File.Exists(MessageLibrary.PathIn(folder)) && messageWindow.Title == "message1 | メッセージ定義" &&
                host.Title == "かわったよ | メッセージ定義" && !messageView._save.IsEnabled && messageView._status.Text!.Contains("保存しました"),
                "別ウィンドウの保存で全体を保存し、未保存の印を消す");

            // 別ウィンドウを閉じても、親の画面と定義は残る。
            messageWindow.Close();
            await Settle();
            Require(view.DetachedViews.Count == 1 && host.IsVisible && view._current is { Name: "message1" }, "別ウィンドウを閉じても親の画面は残る");
            // 定義を消すと、その定義の別ウィンドウも閉じる。元に戻しても、閉じたウィンドウは開き直さない。
            ChoiceDialog.AnswerForSmoke = _ => 0;
            view.SelectDefinition("hdr");
            await Settle();
            await view.DeleteCurrent();
            await Settle();
            Require(view.DetachedViews.Count == 0 && !commonWindow.IsVisible && view._definitions.All(item => item.Name != "hdr"), "消した定義の別ウィンドウを閉じる");
            view.Undo();
            await Settle();
            Require(view.Definition("hdr").Fields.Count == 2 && view.DetachedViews.Count == 0, "削除を元に戻す");

            // 読み込み直すと、別ウィンドウは同じ名前の定義を開き直す。親の画面を閉じると、別ウィンドウも閉じる。
            var reopened = view.OpenDetached(view.Definition("hdr"))!;
            var reopenedWindow = (MessageDefinitionWindow)TopLevel.GetTopLevel(reopened)!;
            reopened._tabs.SelectedItem = reopened._fieldsTab;
            await Settle();
            Click(reopened, "MessageDefinitionAddField");
            await Settle();
            Require(view.IsDirty && view.Definition("hdr").Fields.Count == 3, "別ウィンドウの編集で未保存にする");
            await view.Reload();
            await Settle();
            Require(!view.IsDirty && view.Definition("hdr").Fields.Count == 2 && ReferenceEquals(reopened._current, view.Definition("hdr")) &&
                reopened._rows.Count == 2 && reopenedWindow.IsVisible && !reopened._undoButton.IsEnabled, "読み込み直したあとも、別ウィンドウは同じ名前の定義を出す");
            host._closeConfirmed = true;
            host.Close();
            await Settle();
            Require(view.DetachedViews.Count == 0 && !reopenedWindow.IsVisible, "親の画面を閉じると別ウィンドウも閉じる");
        }
        finally
        {
            ChoiceDialog.AnswerForSmoke = answer;
            host._closeConfirmed = true;
            host.Close();
        }
    }
}
#endif
