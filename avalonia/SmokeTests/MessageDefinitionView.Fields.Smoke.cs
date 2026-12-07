#if KAWATTAYO_SMOKE
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using TrafficLab;

namespace ShareFileWatch;

internal sealed partial class MessageDefinitionView
{
    /// @brief ヘッダ用の項目（プロトコルID・メッセージID・メッセージサイズ）、共通型の中のメッセージごとの値、
    /// 元に戻す・やり直す、つながっている項目の色分け、予備の追加、図の「中身」を確かめる。
    private static async Task VerifyFieldToolsForSmoke(string fixture)
    {
        string folder = Directory.CreateDirectory(Path.Combine(fixture, "message-definitions-fields")).FullName;
        var host = new MessageDefinitionWindow(folder) { Width = 1280, Height = 820 };
        var view = host.View;
        host.Show();
        try
        {
            await view.Ready;
            await Settle();
            Require(!view._undoButton.IsEnabled && !view._redoButton.IsEnabled, "読み込み直後は元に戻す先がない");

            // 共通型に、ヘッダ用の部品（プロトコルID・メッセージID・メッセージサイズ）を入れる。
            Click(view, "MessageDefinitionAddStructure");
            await Settle();
            view._tabs.SelectedItem = view._diagramTab;
            await Settle();
            foreach (string id in new[] { "protocolid", "messageid", "size" })
            {
                view.PartButton(id)!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                await Settle();
                view.PressKey(view._inline!, Key.Escape);
                await Settle();
            }
            view.RemoveField(view._current!.Fields[0]);
            await Settle();
            var common = view._current.Fields;
            Require(common.Count == 3 && common[0] is { Name: "protocol_id", Role: "ProtocolId", Bits: 8 } && common[1] is { Name: "message_id", Role: "MessageId", Bits: 16 } &&
                common[2] is { Name: "message_size", Role: "Size", Bits: 16 } && view._diagramTotal.Text == "合計 5 バイト", "ヘッダ用の部品を共通型に入れる");

            // 表では、役割を種類として示し、メッセージサイズは数える範囲と単位を選ぶ（初期値は持たない）。
            view._tabs.SelectedItem = view._fieldsTab;
            await Settle();
            var size = view._rows[2];
            Require(Equals((size.Kind.SelectedItem as Choice)?.Value, "UInt:Size") && size.ScopeLine.IsVisible && size.Auto.IsVisible && !size.Default.IsVisible &&
                size.Header.IsChecked == true && !size.Header.IsEnabled && !view._rows[0].ScopeLine.IsVisible && view._rows[0].Default.IsVisible,
                "メッセージサイズの行に数え方を出し、初期値の代わりに自動と示す");
            size.SizeScope.SelectedItem = size.SizeScope.Items.OfType<Choice>().Single(choice => choice.Value == "body");
            size.SizeUnit.SelectedItem = SizeUnits.Single(choice => choice.Value == "2");
            view._rows[0].Default.Text = "1";
            await Settle();
            Require(common[2] is { SizeBody: true, SizeUnit: 2 } && common[0].Default == "1", "数える範囲と単位を選ぶ");
            SaveDiagramScreenshot(host, fixture, "message-fields-common.png");

            // メッセージに共通型を埋め込み、形は共通のまま、メッセージIDの値だけをこのメッセージで決める。
            Click(view, "MessageDefinitionAddMessage");
            await Settle();
            view._rows[0].Kind.SelectedItem = Kinds.Single(kind => kind.Value == "Struct");
            await Settle();
            view._rows[0].NameBeforeEdit = "type";
            view._rows[0].Name.Text = "header";
            await Settle();
            view.CommitFieldName(view._rows[0]);
            await Settle();
            var embedded = view._rows[0];
            Require(embedded.Field is { Kind: "Struct", Structure: "common1", Name: "header" } && embedded.Inner.IsVisible && !embedded.InnerHost.IsVisible &&
                Equals(embedded.Inner.Content, "▶") && Grid.GetColumn(embedded.Inner) == 0,
                "共通型の行の左端を閉じた三角で示す");
            embedded.Inner.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            await Settle();
            Require(embedded.InnerHost.IsVisible && view.FindBox("header の中の値 message_id") is not null && view.FindBox("header の中の値 message_size") is null,
                "中の項目を並べ、自動で入るメッセージサイズには入力欄を出さない");
            Require(view.FindBox("header の中の値 protocol_id")!.PlaceholderText == "1（共通型の値）", "空欄のときに使う共通型の値を示す");
            view.FindBox("header の中の値 message_id")!.Text = "0x21";
            await Settle();
            var message = view._current!;
            Require(message.Fields[0].Values is { Count: 1 } values && values["message_id"] == "0x21" && Equals(embedded.Inner.Content, "▼") &&
                !view._problem.IsVisible, "メッセージごとの値を定義に入れる");
            Require(view.HexText().StartsWith("0000  01 00 21 00 02 00 00 00 00", StringComparison.Ordinal) &&
                view._trialBoxes["header.message_size"] is { IsReadOnly: true, Text: "2" },
                "共通型の値・メッセージごとの値・自動のメッセージサイズ（ヘッダより後ろ・2 バイト単位）で組み立てる");

            // 複製したメッセージで値を変えても、元のメッセージの値は変わらない。識別条件には ID の値を引き継ぐ。
            view.Duplicate();
            await Settle();
            var duplicated = view._rows[0];
            Require(!duplicated.InnerHost.IsVisible && duplicated.Field.Values is { Count: 1 } && Equals(duplicated.Inner.Content, "▶"),
                "値が設定済みの共通型を開いても最初は閉じている");
            duplicated.Inner.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            await Settle();
            view.FindBox("header の中の値 message_id")!.Text = "0x22";
            await Settle();
            Require(view._current!.Fields[0].Values!["message_id"] == "0x22" && message.Fields[0].Values!["message_id"] == "0x21",
                "メッセージごとに別の値を持つ");
            view.AddRule();
            await Settle();
            var rule = view._rules.Single();
            Require(rule.Fields["header.protocol_id"] == "1" && rule.Fields["header.message_id"] == "0x22", "識別条件に ID の値を引き継ぐ");

            // 共通型の項目名を変えると、埋め込み先で決めた値と識別条件も追従する。Ctrl+Z・Ctrl+Y で行き来できる。
            view.SelectDefinition("common1");
            await Settle();
            var renamed = view._rows[1];
            renamed.NameBeforeEdit = "message_id";
            renamed.Name.Text = "msg_id";
            await Settle();
            view.CommitFieldName(renamed);
            await Settle();
            Require(view.Definition("message1").Fields[0].Values!.Keys.Single() == "msg_id" && view._rules.Single().Fields.ContainsKey("header.msg_id") &&
                !view._problem.IsVisible, "共通型の項目名の変更を、メッセージごとの値と識別条件に追従させる");
            view.PressShortcut(Key.Z);
            await Settle();
            Require(view._current is { Name: "common1" } && view._current.Fields[1].Name == "message_id" &&
                view.Definition("message1").Fields[0].Values!.Keys.Single() == "message_id" && view._rules.Single().Fields.ContainsKey("header.message_id") &&
                view._redoButton.IsEnabled && view._status.Text == "元に戻しました。", "Ctrl+Z で直前の編集を元に戻す");
            view.PressShortcut(Key.Y);
            await Settle();
            Require(view._current!.Fields[1].Name == "msg_id" && view.Definition("message1").Fields[0].Values!.Keys.Single() == "msg_id" &&
                !view._redoButton.IsEnabled && view._rows[1].Name.Text == "msg_id", "Ctrl+Y でやり直す");

            // 保存した時点まで戻すと、未保存の印が消える。
            Require(await view.Save() && !view.IsDirty, "役割と値を持つ定義を保存する");
            view.AddField();
            await Settle();
            Require(view.IsDirty && view._current.Fields.Count == 4, "保存後の編集を未保存にする");
            view.PressShortcut(Key.Z);
            await Settle();
            Require(!view.IsDirty && view._current!.Fields.Count == 3 && view._undoButton.IsEnabled, "保存した内容まで戻すと未保存の印を消す");
            view.PressShortcut(Key.Z, KeyModifiers.Control | KeyModifiers.Shift);
            await Settle();
            Require(view.IsDirty && view._current!.Fields.Count == 4, "Ctrl+Shift+Z でもやり直す");
            Click(view, "MessageDefinitionUndo");
            await Settle();
            Require(!view.IsDirty && view._current!.Fields.Count == 3, "ボタンでも元に戻す");

            // 回数の項目を選ぶと繰り返しの項目を、繰り返しを選ぶと回数の項目を、橙色で示す。
            view.SelectDefinition("message1");
            await Settle();
            view._tabs.SelectedItem = view._diagramTab;
            await Settle();
            view.PartButton("countrepeat")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            await Settle();
            view.PressKey(view._inline!, Key.Escape);
            await Settle();
            var fields = view._current!.Fields;
            var count = fields.Single(field => field.Name == "items_count");
            var items = fields.Single(field => field.Name == "items");
            view.PressBlock(host, view.DiagramBlock("items_count")!);
            await Settle();
            Require(ReferenceEquals(view._diagramBlocks[items][0].BorderBrush, RelatedBrush) && ReferenceEquals(view._diagramBlocks[count][0].BorderBrush, DiagramSelectedBrush) &&
                ReferenceEquals(view.Row(items).Frame!.Background, RelatedRowBrush) && ReferenceEquals(view.Row(count).Frame!.Background, SelectedRowBrush) &&
                view._stripInfo.Text!.Contains("「items」の回数を決めます") && view._linkInfo.Text!.Contains("「items」の回数を決めます"),
                "回数の項目を選ぶと、繰り返しの項目を図と表で色分けする");
            view.PressBlock(host, view.DiagramBlock("items")!);
            await Settle();
            Require(ReferenceEquals(view._diagramBlocks[count][0].BorderBrush, RelatedBrush) && ReferenceEquals(view.Row(count).Frame!.Background, RelatedRowBrush) &&
                view._stripInfo.Text!.Contains("回数は「items_count」の値で決まります"), "繰り返しの項目を選ぶと、回数の項目を色分けする");
            SaveDiagramScreenshot(host, fixture, "message-diagram-links.png");

            // ビットの項目のあとに、バイトの区切りまでの予備を入れる。そろっていれば入れない。
            foreach (int _ in Enumerable.Range(0, 3))
            {
                view.PartButton("bit")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                await Settle();
                view.PressKey(view._inline!, Key.Escape);
                await Settle();
            }
            view.PartButton("pad8")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            await Settle();
            Require(fields[^1] is { Name: "reserved", Kind: "UInt", Bits: 5, Names.Japanese: "予備" } && fields[^2].Name == "flag3" && view._inline is null &&
                ReferenceEquals(view._diagramSelected, fields[^1]) && view._status.Text!.Contains("5 ビットの予備") && !view._problem.IsVisible,
                "予備の部品で、バイトの区切りまでの残りを埋める");
            int before = fields.Count;
            view.PartButton("pad8")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            await Settle();
            Require(fields.Count == before && view._status.Text == "すでにバイトの区切りにそろっています。", "そろっているときは予備を入れない");
            view.RemoveField(fields[^1]);
            view._tabs.SelectedItem = view._fieldsTab;
            await Settle();
            Click(view, "MessageDefinitionAddPadding");
            await Settle();
            Require(fields[^1] is { Name: "reserved", Bits: 5 } && view._rows.Count == fields.Count, "表のボタンからも予備を入れる");
            SaveDiagramScreenshot(host, fixture, "message-fields.png");

            // 共通型のダブルクリックは定義の別ウィンドウ、Enter は埋め込み側の設定を開く。
            view._tabs.SelectedItem = view._diagramTab;
            await Settle();
            view.DoubleClickBlock(host, view.DiagramBlock("header")!);
            await Settle();
            var reference = view.DetachedViews.Single(open => open._current?.Name == "common1");
            Require(ReferenceEquals(reference._tabs.SelectedItem, reference._diagramTab) && !view._detailLayer.IsVisible,
                "ダブルクリックした参照先を別ウィンドウの図で開く");
            ((Window)TopLevel.GetTopLevel(reference)!).Close();
            view.PressBlock(host, view.DiagramBlock("header")!);
            view.PressKey(view._diagram, Key.Enter);
            await Settle();
            Require(view._detailRow is { } opened && ReferenceEquals(opened.Field, fields[0]) && view._detailLayer.IsVisible && view._inline is null &&
                opened.InnerHost.IsVisible && opened.Info!.Text!.StartsWith("共通型 common1・5 バイト・値 1 件", StringComparison.Ordinal),
                "Enter で中身を開き、共通型の中の項目を出す");
            view.FindBox("header の中の値 protocol_id", view._detailCard)!.Text = "5";
            await Settle();
            Require(fields[0].Values!["protocol_id"] == "5" && AutomationProperties.GetName(view.Row(fields[0]).Inner)?.Contains("指定済み 2 件") == true &&
                view._trialProblem.IsVisible && view._trialProblem.Text!.Contains("2 バイト単位") && view._trialProblem.Text.Contains("予備の項目"), "中身で変えた値を定義と表に反映する");
            SaveDiagramScreenshot(host, fixture, "message-diagram-detail.png");
            view.PressKey(view._detailCard, Key.Escape);
            await Settle();
            Require(view._detailRow is null && !view._detailLayer.IsVisible, "Esc で中身を閉じる");

            // Enter でも開き、種類や大きさを変えると図と表に反映する。元に戻すと、同じ項目の中身を開き直す。
            var flag = fields.Single(field => field.Name == "flag1");
            view.PressBlock(host, view.DiagramBlock("flag1")!);
            view.PressKey(view._diagram, Key.Enter);
            await Settle();
            Require(view._detailRow is { } number && ReferenceEquals(number.Field, flag) && number.Size.IsVisible && !number.InnerHost.IsVisible, "Enter で数値の項目の中身を開く");
            view._detailRow!.Size.Text = "2";
            await Settle();
            Require(flag.Bits == 2 && view.Row(flag).Size.Text == "2" && view._diagramBlocks[flag][0].Width == 2 * view._cell - 1 && view._detailRow is not null,
                "中身で変えた大きさを図と表に反映する");
            view.PressShortcut(Key.Z);
            await Settle();
            flag = view._current!.Fields.Single(field => field.Name == "flag1");
            Require(flag.Bits == 1 && view._detailRow is { } reopened && ReferenceEquals(reopened.Field, flag) && reopened.Size.Text == "1",
                "元に戻したあと、同じ項目の中身を開き直す");
            Click(view, "MessageDiagramDetailClose");
            await Settle();
            Require(view._detailRow is null, "閉じるボタンで中身を閉じる");
            view.DiagramMenuItem("flag1", "名前を変える（F2）").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            await Settle();
            Require(view._inline is not null && view._detailRow is null, "名前だけを変える操作はメニューと F2 に残す");
            view.PressKey(view._inline!, Key.Escape);

            // 種類の選択で役割を付け外しできる。役割を外すと数え方も消える。
            view.SelectDefinition("common1");
            view._tabs.SelectedItem = view._fieldsTab;
            await Settle();
            view._rows[2].Kind.SelectedItem = Kinds.Single(kind => kind.Value == "UInt");
            await Settle();
            Require(view._current!.Fields[2] is { Role: null, SizeBody: false, SizeUnit: 0, Kind: "UInt" } && !view._rows[2].ScopeLine.IsVisible && view._rows[2].Header.IsEnabled,
                "種類を数値に戻すと、役割と数え方を外す");
            view.PressShortcut(Key.Z);
            await Settle();
            Require(view._current!.Fields[2] is { Role: "Size", SizeBody: true, SizeUnit: 2 }, "種類の変更も元に戻せる");

            // 保存して読み直しても、役割・数え方・メッセージごとの値が残る。
            Require(await view.Save() && !view.IsDirty, "予備と値を足した定義を保存する");
            var library = MessageLibrary.Load(folder);
            var saved = library.Find("message1");
            Require(saved.Fields[0].Values is { Count: 2 } kept && kept["msg_id"] == "0x21" && kept["protocol_id"] == "5" &&
                saved.Fields[^1] is { Name: "reserved", Bits: 5 }, "保存した定義にメッセージごとの値と予備が入っている");
            await view.Reload();
            await view.Ready;
            await Settle();
            await Settle();
            Require(!view._undoButton.IsEnabled && view.Definition("common1").Fields[2] is { Role: "Size", SizeBody: true, SizeUnit: 2 },
                "読み直すと役割と数え方を復元し、元に戻す先を空にする");
        }
        finally
        {
            host._closeConfirmed = true;
            host.Close();
        }
    }

    private MessageFormat Definition(string name) => _definitions.Single(item => item.Name == name);

    private FieldRow Row(MessageField field) => _rows.Single(row => ReferenceEquals(row.Field, field));

    private TextBox? FindBox(string name, Control? within = null) =>
        (within ?? this).GetVisualDescendants().OfType<TextBox>().FirstOrDefault(item => AutomationProperties.GetName(item) == name);

    private void PressShortcut(Key key, KeyModifiers modifiers = KeyModifiers.Control) =>
        RaiseEvent(new KeyEventArgs { RoutedEvent = KeyDownEvent, Key = key, KeyModifiers = modifiers });

    /// @brief ブロックをダブルクリックする（2 回目の押下として届ける）。
    private void DoubleClickBlock(Window host, Control block)
    {
        var pointer = new Pointer(73, PointerType.Mouse, true);
        var point = block.TranslatePoint(new Point(block.Bounds.Width / 2, block.Bounds.Height / 2), host)!.Value;
        block.RaiseEvent(new PointerPressedEventArgs(block, pointer, host, point, 0, DiagramLeftDown, KeyModifiers.None, 2));
        _diagramRoot.RaiseEvent(new PointerReleasedEventArgs(_diagramRoot, pointer, host, point, 1, DiagramLeftUp, KeyModifiers.None, MouseButton.Left));
    }
}
#endif
