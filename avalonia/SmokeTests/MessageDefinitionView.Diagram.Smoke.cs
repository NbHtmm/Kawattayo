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
    private static readonly PointerPointProperties DiagramLeftDown = new(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed);
    private static readonly PointerPointProperties DiagramLeftUp = new(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased);

    /// @brief 「図で編集」のタブで、部品の追加・並べ替え・大きさの変更・名前の変更・分岐ができ、表と同じ定義が変わることを確かめる。
    private static async Task VerifyDiagramForSmoke(string fixture)
    {
        string folder = Directory.CreateDirectory(Path.Combine(fixture, "message-definitions-diagram")).FullName;
        var host = new MessageDefinitionWindow(folder) { Width = 1180, Height = 780 };
        var view = host.View;
        host.Show();
        try
        {
            await view.Ready;
            await Settle();
            await WaitForDefinitionControl(view, "MessageDefinitionAddStructure");
            Click(view, "MessageDefinitionAddStructure");
            Click(view, "MessageDefinitionAddMessage");
            view._tabs.SelectedItem = view._diagramTab;
            await Settle();
            var fields = view._current!.Fields;
            Require(view.DiagramBlock("type") is not null && view.DiagramBlock("data") is not null && view._diagramTotal.Text == "合計 5 バイト",
                "表で作った項目を図に並べ、合計の大きさを示す");
            Require(view.PartButton("struct:common1") is not null && view.PartButton("uint16") is not null, "基本の部品と共通型を部品として並べる");

            // 部品をクリックすると末尾に入り、そのまま名前を付けられる。表の行も同じ内容になる。
            view.PartButton("uint16")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            await Settle();
            Require(view._inline is not null && fields.Count == 3 && fields[2] is { Kind: "UInt", Bits: 16 }, "部品のクリックで項目を追加し、名前の入力を始める");
            view._inline!.Text = "seq";
            view.PressKey(view._inline, Key.Enter);
            await Settle();
            Require(view._inline is null && fields[2].Name == "seq" && view._rows.Count == 3 && view._rows[2].Name.Text == "seq" &&
                view._rows[2].Size.Text == "16" && view.IsDirty, "図で付けた名前と大きさを表に反映する");

            // ブロックをドラッグして並べ替える。
            var seq = fields[2];
            var data = fields[1];
            view.DragInDiagram(host, view.DiagramBlock("seq")!, view.BlockStart("data"));
            await Settle();
            Require(fields.Select(field => field.Name).SequenceEqual(["type", "seq", "data"]) && ReferenceEquals(view._diagramSelected, seq) &&
                view._rows.Select(row => row.Field.Name).SequenceEqual(["type", "seq", "data"]) && view._diagramDrag is null,
                "ブロックのドラッグで並べ替え、表の行の順も変える");

            // 右端のつまみをドラッグして大きさを変える。Esc で取り消すと元に戻る。
            var grip = view.DiagramGrip("seq")!;
            var gripCenter = grip.TranslatePoint(new Point(Math.Min(4, grip.Bounds.Width / 2), 10), view._diagram)!.Value;
            view.DragInDiagram(host, grip, gripCenter + new Vector(8 * view._cell, 0));
            await Settle();
            Require(seq.Bits == 24 && view._rows[1].Size.Text == "24" && view._diagramBlocks[seq][0].Width == 24 * view._cell - 1,
                "右端のドラッグで大きさを変え、表にも反映する");
            grip = view.DiagramGrip("seq")!;
            gripCenter = grip.TranslatePoint(new Point(Math.Min(4, grip.Bounds.Width / 2), 10), view._diagram)!.Value;
            view.DragInDiagram(host, grip, gripCenter + new Vector(-12 * view._cell, 0), release: false);
            Require(seq.Bits == 12, "ドラッグの途中の大きさを図に見せる");
            view.PressKey(view._diagramRoot, Key.Escape);
            await Settle();
            Require(seq.Bits == 24 && view._diagramDrag is null && view._rows[1].Size.Text == "24", "Esc で大きさの変更を取り消す");

            // 部品を図へドラッグして入れる。長さ付きの部品は、長さの数値と本体を続けて入れる。
            var end = view._diagramLayout!.End;
            view.DragInDiagram(host, view.PartButton("lenhex")!,
                new Point(DiagramGutter + end.Bit * view._cell + 2, view._diagramTops[end.Row] + DiagramRowHeight / 2));
            await Settle();
            Require(fields.Count == 5 && fields[3] is { Name: "data2_len", Bits: 16 } && fields[4] is { Name: "data2", Kind: "Hex", LengthFrom: "data2_len" } &&
                view._inline is not null, $"部品のドラッグで長さ付きのバイト列を追加する（{string.Join(", ", fields.Select(f => f.Name + ":" + f.LengthFrom))}／図の挿入位置 {end.Index}／編集中 {view._inline is not null}）");
            view.PressKey(view._inline!, Key.Escape);
            await Settle();
            var variable = view._diagramLayout!.Pieces.Where(piece => piece.Field == 4).ToArray();
            Require(variable is [_, { Variable.OmittedBits: > 0 }, _] &&
                variable[0].Variable?.Extent?.MaxBits == ushort.MaxValue * 8L &&
                ((Panel)view._diagramBlocks[fields[4]][0].Child!).Children.OfType<DiagramHatch>().Any(),
                "長さを指定した項目は上限を斜線で描き、広い途中を省略する");
            Require(view._inline is null && fields[4].Name == "data2" && view._diagramTotal.Text!.StartsWith("先頭の固定部分 10 バイト", StringComparison.Ordinal),
                "名前の入力を取り消しても項目は残し、可変長を含む大きさを示す");

            // 同じ名前は受け付けず、参照されている名前を変えると参照元も追従する。
            view.BeginDiagramRename(data);
            view._inline!.Text = "type";
            view.PressKey(view._inline, Key.Enter);
            await Settle();
            Require(data.Name == "data" && view._status.Text?.Contains("すでに使われています") == true, "重複する項目名を受け付けない");
            view.BeginDiagramRename(fields[3]);
            view._inline!.Text = "len";
            view.PressKey(view._inline, Key.Enter);
            await Settle();
            Require(fields[3].Name == "len" && fields[4].LengthFrom == "len" && !view._problem.IsVisible, "図での改名を長さの参照に追従させる");

            // 図の下の欄で和名と大きさを変える。数字でない大きさは反映しない。
            view.PressBlock(host, view.DiagramBlock("type")!);
            Require(ReferenceEquals(view._diagramSelected, fields[0]) && view._stripPanel.IsVisible && view._stripName.Text == "type" &&
                view._stripInfo.Text!.Contains("8 ビット") && !view._stripInfo.Text.Contains("・ヘッダ"), "選んだブロックの内容を図の下に表示する");
            view._stripJapanese.Text = "種別";
            view.PressKey(view._stripJapanese, Key.Enter);
            view._stripSize.Text = "abc";
            view.PressKey(view._stripSize, Key.Enter);
            await Settle();
            Require(fields[0].Names?.Japanese == "種別" && view._rows[0].Japanese.Text == "種別" && fields[0].Bits == 8 && view._stripSize.Text == "8",
                "図の下の欄から和名を変え、数字でない大きさは元に戻す");

            // 表で変えた内容は、図に反映する。
            view._rows[0].Size.Text = "16";
            await Settle();
            Require(fields[0].Bits == 16 && view._diagramBlocks[fields[0]][0].Width == 16 * view._cell - 1 && view._stripSize.Text == "16",
                "表で変えた大きさを図に反映する");

            // 右クリックのメニューから分岐を作り、ブロックを分岐へ入れ、分岐ごと動かす。
            view.DiagramMenuItem("type", "この値で分岐する（値ごとに送る項目を変える）").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            await Settle();
            var header = view.DiagramBranchHeader("type", "0");
            Require(fields.Count == 6 && fields[1] is { WhenField: "type", WhenEquals: "0" } && header is not null, "図のメニューから分岐を作る");
            var first = fields[1];
            view.DragInDiagram(host, view.DiagramBlock("seq")!, header!.TranslatePoint(new Point(3, 10), view._diagram)!.Value);
            await Settle();
            Require(ReferenceEquals(fields[1], seq) && seq is { WhenField: "type", WhenEquals: "0" } && ReferenceEquals(fields[2], first),
                "ブロックを分岐の見出しへ入れると、その場合だけ送る項目にする");
            // 末尾が表示領域の外にあるときは、見える位置まで送ってから入れる。
            view._diagramScroll.Offset = new Vector(0, view._diagramScroll.Extent.Height);
            await Settle();
            end = view._diagramLayout!.End;
            view.DragInDiagram(host, view.DiagramBranchHeader("type", "0")!,
                new Point(DiagramGutter + end.Bit * view._cell + 2, view._diagramTops[end.Row] + DiagramRowHeight / 2));
            await Settle();
            Require(fields.Select(field => field.Name).SequenceEqual(["type", "data", "len", "data2", "seq", first.Name]) &&
                seq.WhenEquals == "0" && first.WhenEquals == "0" && data.WhenField is null && !view._problem.IsVisible,
                "分岐の見出しのドラッグで、分岐ごと動かす");
            view.BeginBranchValueEdit(view._diagramLayout!.Branches.Single());
            view._inline!.Text = "7";
            view.PressKey(view._inline, Key.Enter);
            await Settle();
            Require(seq.WhenEquals == "7" && first.WhenEquals == "7" && view.DiagramBranchHeader("type", "7") is not null, "分岐の値を図で変える");

            // キーボードでも選択・大きさ・削除・名前の変更ができる。
            view.PressBlock(host, view.DiagramBlock("data")!);
            view.PressKey(view._diagram, Key.Right, KeyModifiers.Shift);
            Require(data.Bytes == 5, "Shift+→ で 1 バイト大きくする");
            view.PressKey(view._diagram, Key.Left, KeyModifiers.Shift);
            view.PressKey(view._diagram, Key.Right);
            Require(data.Bytes == 4 && ReferenceEquals(view._diagramSelected, fields[2]), "矢印キーで隣の項目を選ぶ");
            view.PressKey(view._diagram, Key.F2);
            Require(view._inline is not null, "F2 で名前の入力を始める");
            view.PressKey(view._inline!, Key.Escape);
            view.PressBlock(host, view.DiagramBlock(first.Name)!);
            view.PressKey(view._diagram, Key.Delete);
            await Settle();
            Require(fields.Count == 5 && !fields.Contains(first) && view._rows.Count == 5 && ReferenceEquals(view._diagramSelected, seq),
                "Delete で項目を削除し、隣の項目を選ぶ");

            // 共通型の部品は、選んでいる項目の後ろに入る。
            view.PressBlock(host, view.DiagramBlock("type")!);
            view.PartButton("struct:common1")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            await Settle();
            view.PressKey(view._inline!, Key.Escape);
            Require(fields[1] is { Name: "common1", Kind: "Struct", Structure: "common1" } &&
                MessageDiagramLayout.Describe(fields[1], 8) == "共通型 common1・1 バイト", "共通型の部品を選んだ項目の後ろに埋め込む");

            // 表と図を行き来する。
            Click(view, "MessageDiagramOpenTable");
            await Settle();
            Require(ReferenceEquals(view._tabs.SelectedItem, view._fieldsTab), "図の項目を表で開く");
            RowMenuItem(view, "data", "図で見る").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            await Settle();
            Require(ReferenceEquals(view._tabs.SelectedItem, view._diagramTab) && ReferenceEquals(view._diagramSelected, data), "表の行から図の同じ項目を選ぶ");
            await Settle();
            SaveDiagramScreenshot(host, fixture, "message-diagram.png");

            // 狭いウィンドウでは升目を細くし、それでも入らない分は横スクロールで見せる。
            host.Width = 760;
            await Settle();
            await Settle();
            Require(view._cell == MinCell && view.DiagramBlock("data") is not null && view._diagram.Width > view._diagramScroll.Viewport.Width,
                "狭いウィンドウでは升目を細くして横スクロールで見せる");
            var lastBit = view._diagramScale.Children.OfType<TextBlock>().Single(label => label.Text == "31");
            Point scaleOrigin = lastBit.TranslatePoint(default, host)!.Value;
            view._diagramScroll.Offset = new Vector(24, view._diagramScroll.Offset.Y);
            await Settle();
            Point scaleMoved = lastBit.TranslatePoint(default, host)!.Value;
            Require(Math.Abs(scaleOrigin.X - scaleMoved.X - view._diagramScroll.Offset.X) < 1 && Math.Abs(scaleOrigin.Y - scaleMoved.Y) < 1,
                "ビット目盛りは横方向だけ図と同じ量だけ動く");
            view._diagramScroll.Offset = default;
            await Settle();
            SaveDiagramScreenshot(host, fixture, "message-diagram-narrow.png");
            // 高さが足りないときは、ドラッグ中に表示領域の下端で図を自動で送る。
            host.Height = 560;
            await Settle();
            await Settle();
            view._diagramScroll.Offset = default;
            await Settle();
            Require(view._diagramScroll.Extent.Height > view._diagramScroll.Viewport.Height + 20, "低いウィンドウでは図を縦スクロールで見せる");
            var bottom = view._diagramScroll.TranslatePoint(new Point(120, view._diagramScroll.Viewport.Height - 3), view._diagram)!.Value;
            view.DragInDiagram(host, view.DiagramBlock("type")!, bottom, release: false);
            for (int i = 0; i < 40 && view._diagramScroll.Offset.Y < 20; i++)
            {
                await Task.Delay(25);
                await Settle();
            }
            Require(view._diagramScroll.Offset.Y >= 20 && view._diagramDrag is { Active: true }, "ドラッグ中に下端で図を自動で送る");
            var scaleBefore = view._diagramScale.TranslatePoint(default, host)!.Value;
            view._diagramScroll.Offset = default;
            await Settle();
            var scaleAfter = view._diagramScale.TranslatePoint(default, host)!.Value;
            Require(Math.Abs(scaleBefore.Y - scaleAfter.Y) < 1, "縦にスクロールしてもビット目盛りは上端から動かない");
            view.PressKey(view._diagramRoot, Key.Escape);
            Require(view._diagramDrag is null && fields[0].Name == "type", "自動で送ったあとも Esc で取り消せる");
            host.Width = 1180;
            host.Height = 780;
            await Settle();

            // 図で作った定義を保存し、読み直しても同じ形になる。
            Require(await view.Save() && !view.IsDirty, "図で作った定義を保存する");
            var saved = MessageLibrary.Load(folder).Find("message1");
            Require(saved.Fields.Select(field => field.Name).SequenceEqual(["type", "common1", "data", "len", "data2", "seq"]) &&
                saved.Fields[5] is { WhenField: "type", WhenEquals: "7", Bits: 24 } && saved.Fields[4].LengthFrom == "len", "保存した定義に図の編集が入っている");

            // 繰り返しの内側には 1 回分ずつ描く。サイズ変更は従来どおり外枠からできる。
            view.SelectDiagramField(null);
            view.PartButton("repeat")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            await Settle();
            view.PressKey(view._inline!, Key.Escape);
            var repeat = fields[^1];
            Require(repeat is { Kind: "Repeat", Count: 2 } && RepeatTiles(view._diagramBlocks[repeat][0]).SequenceEqual(["[1] 数値 8 bit", "[2] 数値 8 bit"]),
                "固定回数の繰り返しは外枠の中に 2 つの数値を見せる");
            var repeatBlock = view._diagramBlocks[repeat][0];
            view.PressBlock(host, repeatBlock);
            view.PressKey(view._diagram, Key.Right, KeyModifiers.Shift);
            await Settle();
            Require(repeat.Count == 3 && RepeatTiles(view._diagramBlocks[repeat][0]).Count() == 3,
                "繰り返しの回数を変えると内側の要素も増える");
            view.EditDiagram(() => repeat.Bits = 20);
            await Settle();
            Require(view._diagramBlocks[repeat].Count == 2 &&
                RepeatTiles(view._diagramBlocks[repeat][1]).SequenceEqual(["… [2] 数値 20 bit", "[3] 数値 20 bit"]),
                "行をまたぐ要素は次の行でも同じ番号で続く");
            view.SelectDiagramField(null);
            view.PartButton("countrepeat")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            await Settle();
            view.PressKey(view._inline!, Key.Escape);
            Require(fields[^1].CountFrom == fields[^2].Name &&
                RepeatTiles(view._diagramBlocks[fields[^1]][0]).SequenceEqual(["要素: 数値 8 bit …"]),
                "可変回数は要素の型だけを示し、固定個数に見せない");
            view.EditDiagram(() => { repeat.Bits = 8; repeat.Count = 2; });
            host.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
            view.SelectDiagramField(null);
            await Settle();
            view._diagramScroll.Offset = new Vector(0, view._diagramScroll.Extent.Height);
            await Settle();
            SaveDiagramScreenshot(host, fixture, "message-diagram-repeat.png");

            // 設定欄を通して入力する。モデルを直接書き換える試験では 3 桁で切れる問題を検出できない。
            view._tabs.SelectedItem = view._fieldsTab;
            await Settle();
            void EnterRepeatCount(MessageField target)
            {
                var count = view._rows.Single(row => ReferenceEquals(row.Field, target)).Count;
                count.Focus();
                count.SelectAll();
                count.RaiseEvent(new TextInputEventArgs { RoutedEvent = TextInputEvent, Text = "1201" });
                Require(count.Text == "1201", $"回数欄へ4桁の1201を入力できる（実際：{count.Text}）");
            }
            EnterRepeatCount(repeat);
            var counted = fields[^1];
            // 1201 を通信に載せられるよう、回数を伝えるフィールドも 16 ビットにする。
            view._rows.Single(row => row.Field.Name == counted.CountFrom).Size.Text = "16";
            EnterRepeatCount(counted);
            await Settle();
            Require(repeat.Count == 1201 && counted.MaxCount == 1201,
                "固定回数と可変回数の最大値をどちらも1201と設定できる");
            view._tabs.SelectedItem = view._diagramTab;
            view.SelectDiagramField(null);
            view.PartButton("uint16")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            await Settle();
            view._inline!.Text = "tail";
            view.PressKey(view._inline, Key.Enter);
            await Settle();
            Require(view._diagramBlocks[repeat].Count <= 3 && view._diagramBlocks[repeat].SelectMany(block =>
                DiagramTextContent(block).Children.OfType<Grid>().SelectMany(grid => grid.Children))
                .Any(tile => AutomationProperties.GetName(tile) == "[1201] 数値 8 bit"),
                "長い繰り返しは途中をたたみ、最後の要素番号を表示する");
            Require(await view.Save(), "1201回の繰り返しと後続項目を画面から保存できる");
            var reopened = MessageLibrary.Load(folder).Find("message1");
            Require(reopened.Fields.Single(f => f.Name == repeat.Name).Count == 1201 &&
                reopened.Fields.Single(f => f.Name == counted.Name).MaxCount == 1201 &&
                reopened.Fields.Single(f => f.Name == counted.CountFrom).Bits == 16 &&
                reopened.Fields[^1] is { Name: "tail", Bits: 16 },
                "固定・可変の繰り返しと後続項目を全て保存し、読み直せる");
            view._diagramScroll.Offset = new Vector(0, view._diagramScroll.Extent.Height);
            await Settle();
            SaveDiagramScreenshot(host, fixture, "message-diagram-repeat-folded.png");
            view.DiagramMenuItem(repeat.Name, "省略した要素をお試し入力で見る")
                .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            Require(ReferenceEquals(view._tabs.SelectedItem, view._trialTab),
                "図のメニューから折りたたんだ要素を入力する画面に切り替える");
            for (int i = 0; i < 12; i++) view.ChangeTrialPage(1);
            await Settle();
            Require(view._trialPaging.IsVisible && view._trialBoxes.ContainsKey(repeat.Name + "[1200]") && view._trialBoxes.Count <= TrialPageSize,
                "1201個目もお試し入力で選べ、一度に全入力欄を描かない");
        }
        finally
        {
            host._closeConfirmed = true;
            host.Close();
        }
    }

    private static StackPanel DiagramTextContent(Border block) =>
        block.Child as StackPanel ?? ((Panel)block.Child!).Children.OfType<StackPanel>().Single();

    private static IEnumerable<string?> RepeatTiles(Border block) =>
        DiagramTextContent(block).Children.OfType<Grid>().Single().Children.Select(AutomationProperties.GetName);

    private Border? DiagramBlock(string name) =>
        _diagram.Children.OfType<Border>().FirstOrDefault(item => AutomationProperties.GetName(item) == "図の項目 " + name);

    private Border? DiagramGrip(string name) =>
        _diagram.Children.OfType<Border>().FirstOrDefault(item => AutomationProperties.GetName(item) == "図の項目 " + name + " の大きさ");

    private Border? DiagramBranchHeader(string selector, string value) =>
        _diagram.Children.OfType<Border>().FirstOrDefault(item => AutomationProperties.GetName(item) == $"図の分岐 {selector}={value}");

    private Button? PartButton(string id) =>
        _palette.Children.OfType<Button>().FirstOrDefault(item => AutomationProperties.GetAutomationId(item) == "MessageDiagramPart_" + id);

    private MenuItem DiagramMenuItem(string field, string header) =>
        ((MenuFlyout)DiagramBlock(field)!.ContextFlyout!).Items.OfType<MenuItem>().Single(item => Equals(item.Header, header));

    /// @brief 項目の先頭のブロックの左端（その項目の手前に入れる場所）を、図の中の位置で返す。
    private Point BlockStart(string name)
    {
        var block = DiagramBlock(name)!;
        return new Point(Canvas.GetLeft(block) + 2, Canvas.GetTop(block) + block.Height / 2);
    }

    private void PressKey(Control target, Key key, KeyModifiers modifiers = KeyModifiers.None) =>
        target.RaiseEvent(new KeyEventArgs { RoutedEvent = KeyDownEvent, Key = key, KeyModifiers = modifiers, Source = target });

    /// @brief ブロックを動かさずに押して離す（選択する）。
    private void PressBlock(Window host, Control block)
    {
        var pointer = new Pointer(71, PointerType.Mouse, true);
        var point = block.TranslatePoint(new Point(block.Bounds.Width / 2, block.Bounds.Height / 2), host)!.Value;
        block.RaiseEvent(new PointerPressedEventArgs(block, pointer, host, point, 0, DiagramLeftDown, KeyModifiers.None));
        _diagramRoot.RaiseEvent(new PointerReleasedEventArgs(_diagramRoot, pointer, host, point, 1, DiagramLeftUp, KeyModifiers.None, MouseButton.Left));
    }

    /// @brief 部品・ブロック・つまみを押し、図の中の指定の位置まで動かして離す。release が false なら押したままにする。
    private void DragInDiagram(Window host, Control from, Point toInDiagram, bool release = true)
    {
        var pointer = new Pointer(72, PointerType.Mouse, true);
        var start = from.TranslatePoint(new Point(Math.Min(4, from.Bounds.Width / 2), from.Bounds.Height / 2), host)!.Value;
        var end = _diagram.TranslatePoint(toInDiagram, host)!.Value;
        from.RaiseEvent(new PointerPressedEventArgs(from, pointer, host, start, 0, DiagramLeftDown, KeyModifiers.None));
        _diagramRoot.RaiseEvent(new PointerEventArgs(PointerMovedEvent, _diagramRoot, pointer, host, start + new Vector(2, 0), 1, DiagramLeftDown, KeyModifiers.None));
        Require(_diagramDrag is { Active: false }, "少し動かしただけではドラッグを始めない");
        _diagramRoot.RaiseEvent(new PointerEventArgs(PointerMovedEvent, _diagramRoot, pointer, host, end, 2, DiagramLeftDown, KeyModifiers.None));
        Require(_diagramDrag is { Active: true } && ReferenceEquals(pointer.Captured, _diagramRoot), "しきい値を超えるとドラッグを始める");
        // 押したままにする指定のときは、途中の状態を確かめられるように離さない。
        if (release)
        {
            _diagramRoot.RaiseEvent(new PointerReleasedEventArgs(_diagramRoot, pointer, host, end, 3, DiagramLeftUp, KeyModifiers.None, MouseButton.Left));
            Require(_diagramDrag is null && pointer.Captured is null, "離すとドラッグを終える");
        }
    }

    private static void SaveDiagramScreenshot(Window host, string directory, string fileName)
    {
        var content = (Control)host.Content!;
        // 小さい文字まで読めるように、2 倍の解像度で描く。
        using var image = new Avalonia.Media.Imaging.RenderTargetBitmap(
            new PixelSize((int)Math.Ceiling(content.Bounds.Width * 2), (int)Math.Ceiling(content.Bounds.Height * 2)), new Vector(192, 192));
        // 背景のない部品は黒く写って文字が読めないため、写す間だけテーマに合う下地を敷く。
        var fill = content.ActualThemeVariant == Avalonia.Styling.ThemeVariant.Dark ? Avalonia.Media.Brushes.Black : Avalonia.Media.Brushes.White;
        var panel = content as Panel;
        var templated = content as Avalonia.Controls.Primitives.TemplatedControl;
        var before = panel?.Background ?? templated?.Background;
        // 下地を持たない部品だけ、一時的に塗る。
        if (before is null && panel is not null)
        {
            panel.Background = fill;
        }
        else if (before is null && templated is not null)
        {
            templated.Background = fill;
        }
        image.Render(content);
        // 写し終えたら、元の下地（なし）に戻す。
        if (before is null && panel is not null)
        {
            panel.Background = null;
        }
        else if (before is null && templated is not null)
        {
            templated.Background = null;
        }
        image.Save(Path.Combine(directory, fileName), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
    }
}
#endif
