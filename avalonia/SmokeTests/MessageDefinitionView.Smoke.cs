#if KAWATTAYO_SMOKE
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TrafficLab;

namespace ShareFileWatch;

internal sealed partial class MessageDefinitionView
{
    private static async Task VerifySaveMarkersForSmoke(string fixture)
    {
        string folder = Directory.CreateDirectory(Path.Combine(fixture, "message-definitions-save-markers")).FullName;
        var host = new MessageDefinitionWindow(folder)
        {
            Width = 1120, Height = 740, RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark
        };
        var view = host.View;
        host.Show();
        try
        {
            await view.Ready;
            await Settle();
            for (int i = 0; i < 3; i++) Click(view, "MessageDefinitionAddMessage");
            Require(await view.Save(), "不正な編集を試す前の定義を保存する");
            byte[] before = await File.ReadAllBytesAsync(MessageLibrary.PathIn(folder));

            view.SelectDefinition("message1");
            view._rows[1].Size.Text = "abc";
            await Settle();
            view.SelectDefinition("message2");
            view._rows[1].Size.Text = "abc";
            await Settle();
            view.SelectDefinition("message3");
            await Settle();
            Require(view.ListedLabels.SequenceEqual(["※ message1", "※ message2", "message3"]) &&
                view._problem.Text!.Contains("「message1」") && view._problem.Text.Contains("「message2」") &&
                !await view.Save() && (await File.ReadAllBytesAsync(MessageLibrary.PathIn(folder))).SequenceEqual(before),
                "別の定義を開いていても原因の定義をすべて案内し、保存済みファイルは変えない");
            SaveDiagramScreenshot(host, fixture, "message-definition-save-errors.png");

            view.SelectDefinition("message1");
            view._rows[1].Size.Text = "4";
            await Settle();
            Require(view.ListedLabels.SequenceEqual(["message1", "※ message2", "message3"]) && !view._save.IsEnabled,
                "直した定義だけから印が外れる");
            view.SelectDefinition("message2");
            view._rows[1].Size.Text = "4";
            await Settle();
            Require(!view._problem.IsVisible && view._save.IsEnabled && await view.Save(),
                "すべて直すと保存できる");
        }
        finally
        {
            host._closeConfirmed = true;
            host.Close();
        }
    }

    /// @brief 試験用フォルダーだけを使い、作成・編集・保存・取り込み・未保存の確認と、通信マップでの照合までを確かめる。
    internal static async Task VerifyForSmoke(string fixture)
    {
        string folder = Directory.CreateDirectory(Path.Combine(fixture, "message-definitions")).FullName;
        var host = new MessageDefinitionWindow(folder) { Width = 900, Height = 640 };
        var window = host.View;
        host.Show();
        try
        {
            await window.Ready;
            await Settle();
            Require(window._definitions.Count == 0 && window._status.Text?.Contains("まだ定義がありません") == true, "空の定義フォルダーを案内付きで開く");
            await WaitForDefinitionControl(window, "MessageDefinitionAddStructure");
            Click(window, "MessageDefinitionAddStructure");
            Click(window, "MessageDefinitionAddMessage");
            Require(window._current is { Name: "message1", IsStructure: false } && window._rows.Count == 2, "メッセージと共通型を追加して選択する");
            window._japanese.Text = "状態要求";
            await Settle();
            Require(window.ListedLabels.Any(label => label == "message1（状態要求）"), "和名を一覧に反映する");

            // 先頭項目を共通型の埋め込みに変えると、参照先に唯一の共通型を選ぶ。
            window._rows[0].Kind.SelectedItem = Kinds.Single(kind => kind.Value == "Struct");
            await Settle();
            Require(window._current!.Fields[0] is { Kind: "Struct", Structure: "common1" } && window._rows[0].Structure.IsVisible &&
                !window._rows[0].Size.IsVisible, "種類に合わせて入力欄を切り替える");
            window._rows[0].Name.Text = "header";
            await Settle();
            window.CommitFieldName(window._rows[0]);
            Require(window.HexText() == "0000  00 00 00 00 00 ", "初期値で組み立てた5バイトを表示する");
            Require(window._legend.Children.Count == 3, "展開した項目ごとの色見本を表示する");

            // 旧登録は、識別タブを廃止しても同じ規則で読み書きできる。
            await Settle();
            window._definitions.Single(item => item.Name == "common1").Fields[0].IsHeader = true;
            window._rules.Add(RuleDraft.From(new CaptureMessageRule("message1", null, 5000, null,
                [new CaptureFieldMatch("header.kind", "1")])));
            window.MarkChanged();
            await Settle();


            await Settle();
            Require(window._save.IsEnabled && !window._problem.IsVisible, "識別条件を入力すると保存できる");

            // 数字でない大きさは保存させず、理由を画面に出す。
            var data = window._rows[1];
            data.Size.Text = "abc";
            await Settle();
            Require(!window._save.IsEnabled && window._problem.IsVisible, "誤った大きさでは保存を止める");
            data.Size.Text = "4";
            await Settle();
            Require(await window.Save() && File.Exists(MessageLibrary.PathIn(folder)) && !window.IsDirty, "共有の定義として保存する");
            Require(Match(folder, [1, 0xAA, 0xBB, 0xCC, 0xDD]) == "状態要求" && Match(folder, [2, 0, 0, 0, 0]) is null,
                "保存した識別条件で通信マップが照合する");

            // 名前を変えると、埋め込み先と識別条件が新しい名前に追従する。
            window.SelectDefinition("common1");
            await Settle();
            Require(!window.IsDirty && host.Title == "かわったよ | メッセージ定義", "定義を選び直しただけでは未保存にしない");
            window.SelectDefinition("message1");
            await Settle();
            Require(!window.IsDirty, "識別条件のあるメッセージを表示しただけでは未保存にしない");
            window.SelectDefinition("common1");
            window._name.Text = "hdr";
            window.CommitDefinitionName();
            window.SelectDefinition("message1");
            window._name.Text = "status";
            window.CommitDefinitionName();
            Require(window._current?.Fields[0].Structure == "hdr" && window._rules.Single().Message == "status" && window._save.IsEnabled,
                "改名を参照元へ追従させる");
            Require(await window.Save() && Match(folder, [1, 0, 0, 0, 0]) == "状態要求", "改名後も照合できる");

            // 同名で内容が違う定義は、選んだものだけ上書きする。
            string proto = Path.Combine(fixture, "import.tlproto");
            File.WriteAllText(proto, ProtocolDocument.Write([
                new MessageFormat { Name = "status", Fields = [new() { Name = "code", Bits = 16 }] },
                new MessageFormat { Name = "extra", Fields = [new() { Name = "value", Bits = 8 }] }]));
            Require(await window.ImportFile(proto, conflicts =>
                    Task.FromResult<IReadOnlySet<string>?>(conflicts.Select(item => item.Name).ToHashSet())) &&
                window._definitions.Single(item => item.Name == "status").Fields.Single().Name == "code" &&
                window._definitions.Any(item => item.Name == "extra"), "通信模擬の定義を取り込み、選んだ同名定義を上書きする");
            Require(!window._save.IsEnabled && window._problem.Text?.Contains("ヘッダ") == true,
                "上書きで識別条件が合わなくなったことを保存前に知らせる");
            ChoiceDialog.AnswerForSmoke = _ => 0;
            await window.Reload();
            Require(!window.IsDirty && window._definitions.All(item => item.Name != "extra"), "変更を破棄して保存済みの定義を読み込み直す");

            // 定義フォルダーにある通信マップの登録ファイルは、取り込んで保存すると照合の対象から外す。
            string capture = Path.Combine(folder, "old.tlcapture.json");
            var legacy = new MessageFormat { Name = "legacy", Names = ProtocolNames.Create("旧形式", null, null, null), Fields = [new() { Name = "kind", Bits = 8, IsHeader = true }] };
            File.WriteAllBytes(capture, CaptureMessageCatalog.Write([legacy], [new CaptureMessageRule("legacy", "TCP", 7000, "07")]));
            Require(await window.ImportFile(capture) && await window.Save(), "通信マップの登録ファイルを取り込んで保存する");
            Require(!File.Exists(capture) && File.Exists(capture + ".imported") && Match(folder, [7], "TCP", 7000) == "旧形式",
                "取り込んだ登録ファイルを重複照合させずに残す");

            // 未保存の変更があるときは、閉じる前に確認する。
            window._japanese.Text = "未保存";
            await Settle();
            ChoiceDialog.AnswerForSmoke = _ => 2;
            Require(host.Title?.EndsWith(" ＊", StringComparison.Ordinal) == true, "未保存の印をタイトルに付ける");
            host.Close();
            await Settle();
            Require(host.IsVisible && window.IsDirty, "未保存のまま閉じようとするとキャンセルできる");
            ChoiceDialog.AnswerForSmoke = _ => 1;
            host.Close();
            await Settle();
            Require(!host.IsVisible, "保存せずに閉じるを選ぶと閉じる");

            // 壊れた保存ファイルは空として扱わず、上書きもさせない。
            File.WriteAllText(MessageLibrary.PathIn(folder), "{\"format\":\"other\",\"version\":1}");
            var brokenHost = new MessageDefinitionWindow(folder);
            var broken = brokenHost.View;
            brokenHost.Show();
            await broken.Ready;
            await Settle();
            Click(broken, "MessageDefinitionAddMessage");
            Require(!broken._save.IsEnabled && !await broken.Save() && broken._status.Text?.Contains("読み込めませんでした") == true &&
                File.ReadAllText(MessageLibrary.PathIn(folder)).Contains("other"), "壊れた定義を上書きしない");
            brokenHost.Close();
            await Settle();
            await VerifyEditorFeaturesForSmoke(fixture);
            await VerifyDiagramForSmoke(fixture);
            await VerifyLargeDefinitionForSmoke(fixture);
            await VerifyDiagramClipboardForSmoke(fixture);
            await VerifyReferenceWorkspaceForSmoke(fixture);
            await VerifyFieldToolsForSmoke(fixture);
            await VerifyDetachedForSmoke(fixture);
            await VerifyCheckForSmoke(fixture);
            await VerifySaveMarkersForSmoke(fixture);
            await VerifyMergeDefinitionsForSmoke(fixture);
            await VerifyEnumsForSmoke(fixture);
            await VerifyIdentificationForSmoke(fixture);
            await VerifyInheritedRangesForSmoke(fixture);
        }
        finally
        {
            host._closeConfirmed = true;
            host.Close();
            ChoiceDialog.AnswerForSmoke = null;
        }
    }

    /// @brief 範囲の表示・途中への挿入・初期値・必須の色・分岐・繰り返しのお試し入力・グループ・先頭の共通型・翻訳・Ctrl+S を確かめる。
    private static async Task VerifyEditorFeaturesForSmoke(string fixture)
    {
        string folder = Directory.CreateDirectory(Path.Combine(fixture, "message-definitions-editor")).FullName;
        var requested = new List<string>();
        var view = new MessageDefinitionView(folder)
        {
            TranslationOptions = () => new NameTranslationOptions { BaseUrl = "https://translation.invalid/v1", Model = "test" },
            Translate = (_, names, toEnglish, _) =>
            {
                requested.AddRange(names);
                return Task.FromResult(names.Select(name => (toEnglish ? "EN " : "和 ") + name).ToArray());
            }
        };
        var host = new MessageDefinitionWindow(view, new ToolWindowCommands(_ => new Button { Content = "共通設定…" })) { Width = 1000, Height = 700 };
        var window = view;
        host.Show();
        try
        {
            await window.Ready;
            await Settle();
            // タイトルバーに、この画面の表示・設定と、置き場所から渡した共通設定を並べる。
            var titleButtons = host.GetVisualDescendants().OfType<Button>().ToList();
            Require(titleButtons.Any(button => AutomationProperties.GetAutomationId(button) == "MessageDefinitionDisplayMenu") &&
                titleButtons.Any(button => AutomationProperties.GetAutomationId(button) == "MessageDefinitionSettingsMenu") &&
                titleButtons.Any(button => Equals(button.Content, "共通設定…")), "タイトルバーに表示・設定・共通設定を置く");
            ClickMenu(host, "MessageDefinitionDisplayMenu", "MessageDefinitionShowList");
            await Settle();
            Require(!window.PaneShown(ListPaneId), "表示メニューで一覧を隠す");
            ClickMenu(host, "MessageDefinitionDisplayMenu", "MessageDefinitionShowList");
            await Settle();
            Require(window.PaneShown(ListPaneId), "表示メニューで一覧を戻す");
            await WaitForDefinitionControl(window, "MessageDefinitionAddMessage");
            Click(window, "MessageDefinitionAddMessage");
            await Settle();
            // 項目の英名の列は既定で隠し、表示メニューで出せる。
            Require(window._rows.Count > 0 && window._rows.All(row => !row.English.IsVisible) && !window._tabs.Items.Contains(window._rulesTab), "英名の列を既定で隠す");
            ClickMenu(host, "MessageDefinitionDisplayMenu", "MessageDefinitionShowEnglish");
            await Settle();
            Require(window._rows.All(row => row.English.IsVisible), "表示メニューで項目の英名の列を出す");
            Require(window._rows.All(row => !row.MinByteCount.IsVisible && !row.MaxByteCount.IsVisible),
                "最小・最大の列は既定で隠す");
            ClickMenu(host, "MessageDefinitionDisplayMenu", "MessageDefinitionShowNumericRanges");
            await Settle();
            var ranged = window._rows[0];
            var settings = (Grid)((StackPanel)ranged.Frame!.Child!).Children[0];
            Require(ranged.MinByteCount.IsVisible && ranged.MaxByteCount.IsVisible && !window._rows[1].MaxByteCount.IsVisible &&
                Grid.GetColumn(ranged.MinByteCount) < Grid.GetColumn(ranged.MaxByteCount) &&
                Grid.GetRow(ranged.RangeCell) == Grid.GetRow(ranged.Name) && ReferenceEquals(ranged.RangeCell.Parent, settings),
                "値域の列に最小・最大を横に並べ、項目名と同じ行に出す");
            ranged.MinByteCount.Text = "0";
            await Settle();
            ClickMenu(host, "MessageDefinitionDisplayMenu", "MessageDefinitionShowNumericRanges");
            await Settle();
            Require(!window._rows[0].MinByteCount.IsVisible && window._rows[0].Field.MinValue == "0",
                "列を折りたたんでも編集した値を失わない");
            var type = window._rows[0];
            type.MinByteCount.Text = "";
            Require(type.Unit.Text == "ビット（0～255）" && window._rows[1].Unit.Text == "バイト（16進 8 桁）", "大きさから表せる値の範囲を示す");
            type.Size.Text = "16";
            await Settle();
            Require(type.Unit.Text == "ビット（0～65,535）", "大きさを変えると範囲の表示も変わる");
            type.Size.Text = "8";
            type.Default.Text = "7";
            await Settle();
            Require(window.HexText().StartsWith("0000  07 ", StringComparison.Ordinal) && window._current!.Fields[0].Default == "7", "初期値でプレビューを組み立てる");

            // 行の「＋」で、その項目のすぐ下に挿入する。
            RowMenuItem(window, window._current!.Fields[0].Name, "この下に項目を挿入").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            await Settle();
            Require(window._current.Fields.Count == 3 && window._current.Fields[1].Name == "field1", "途中に項目を挿入する");
            var inserted = window._rows[1];
            Require(!ReferenceEquals(inserted.Name.Background, MissingBrush), "入力済みの必須欄は通常の色にする");
            inserted.Name.Text = "";
            await Settle();
            Require(inserted.Name.Background == MissingBrush && !window._save.IsEnabled, "未入力の必須欄を赤で示し、保存を止める");
            inserted.Name.Text = "count";
            await Settle();

            // 数値項目の分岐は「type が 0 の場合」の枠で示し、お試しの値で入力欄が変わる。
            window.AddBranch(window._current.Fields[0]);
            await Settle();
            var branch = window._current.Fields.Single(field => field.WhenField == "type");
            Require(branch.WhenEquals == "0" && window._fieldRows.Children.OfType<Border>().Any(), "分岐を枠で表示する");
            window._trialBoxes["type"].Text = "0";
            await Settle();
            Require(window._trialBoxes.ContainsKey(branch.Name), "分岐の値に一致すると入力欄を出す");
            window._trialBoxes["type"].Text = "7";
            await Settle();
            Require(!window._trialBoxes.ContainsKey(branch.Name), "分岐の値が違うと入力欄を消す");

            // 繰り返しは回数の値に合わせて入力欄が増える。
            var repeat = window._rows.Single(row => row.Field.Name == "data");
            repeat.Kind.SelectedItem = Kinds.Single(kind => kind.Value == "Repeat");
            await Settle();
            repeat = window._rows.Single(row => row.Field.Name == "data");
            repeat.CountMode.SelectedItem = repeat.CountMode.Items.OfType<Choice>().Single(choice => choice.Value == "count");
            await Settle();
            repeat.Count.Text = "3";
            await Settle();
            Require(window._current.Fields.Single(field => field.Name == "data") is { Kind: "Repeat", CountFrom: "count", MaxCount: 3 } &&
                window._trialBoxes.ContainsKey("data[0]") && !window._trialBoxes.ContainsKey("data[1]"), "繰り返しの回数（初期値 1）だけ入力欄を出す");
            window._trialBoxes["count"].Text = "3";
            await Settle();
            Require(window._trialBoxes.ContainsKey("data[2]") && window.HexText().StartsWith("0000  07 03 00 00 00 ", StringComparison.Ordinal),
                "回数を増やすと入力欄とバイト列が増える");

            // 和名だけの名前は、翻訳AIで英名を補う。
            window._japanese.Text = "状態";
            inserted.Japanese.Text = "件数";
            await Settle();
            await window.TranslateMissing(explicitRequest: true);
            await Settle();
            Require(window._english.Text == "EN 状態" && window._current.Fields.Single(field => field.Name == "count").Names?.English == "EN 件数" && requested.Count == 2,
                "片方だけの名前を翻訳で補う");

            // Ctrl+S で保存する。
            window.RaiseEvent(new KeyEventArgs { RoutedEvent = KeyDownEvent, Key = Key.S, KeyModifiers = KeyModifiers.Control });
            await Settle();
            for (int i = 0; i < 50 && window.IsDirty; i++)
            {
                await Task.Delay(20);
                await Settle();
            }
            Require(!window.IsDirty && File.Exists(MessageLibrary.PathIn(folder)), "Ctrl+S で保存する");

            // 共通のヘッダは、利用者がメッセージの先頭の項目に共通型を選んで作る（アプリが自動では付けない）。
            Click(window, "MessageDefinitionAddStructure");
            await Settle();
            var message = window._definitions.Single(item => item.Name == "message1");
            Click(window, "MessageDefinitionAddMessage");
            await Settle();
            Require(window._current is { Name: "message2" } && window._current.Fields.All(field => field.Kind != "Struct") &&
                window._rows.Count == window._current.Fields.Count, "新しいメッセージに共通型を自動では付けない");
            window._rows[0].Kind.SelectedItem = Kinds.Single(kind => kind.Value == "Struct");
            await Settle();
            Require(window._current!.Fields[0] is { Kind: "Struct", Structure: "common1" } && window._rows[0].Structure.IsVisible,
                "先頭の項目に共通型を選べ、他の項目と同じ行で編集できる");
            RowMenuItem(window, window._current.Fields[0].Name, "参照している共通型を開く").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            await Settle();
            Require(window._current is { Name: "common1", IsStructure: true }, "項目のメニューから参照先の共通型を開く");

            // グループで分類し、並べ替えた結果を保存して読み直す。
            window.SelectDefinition("message2");
            await Settle();
            window.AddGroup();
            await Settle();
            window.RenameGroup("グループ1", "受信");
            window.MoveTo(message, "受信", before: null);
            window.SelectDefinition("message1");
            window.MoveSelected(-1);
            await Settle();
            Require(await window.Save(), "グループと並びを保存する");
            var saved = MessageLibrary.Load(folder);
            Require(saved.Groups.Single().Name == "受信" && saved.Find("message2").Fields[0].Structure == "common1" &&
                saved.Groups.Single().Items.SequenceEqual(["message1", "message2"]), "グループの所属と並びを保存する");
            await window.Reload();
            Require(window._groups.SequenceEqual(["受信"]) && window._definitions.Select(item => item.Name).SequenceEqual(saved.Definitions.Select(item => item.Name)) &&
                window.ListedLabels.First() == "message1（状態）", "読み直してもグループと並びを保つ");
        }
        finally
        {
            ChoiceDialog.AnswerForSmoke = null;
            host._closeConfirmed = true;
            host.Close();
        }
    }

    private string HexText() => string.Concat(_hex.Inlines?.OfType<Avalonia.Controls.Documents.Run>().Select(run => run.Text) ?? []);

    private static string? Match(string folder, byte[] payload, string protocol = "UDP", int port = 5000)
    {
        var catalog = CaptureMessageCatalog.Load(folder);
        Require(catalog.Warnings.Count == 0, "照合用の定義を警告なしで読み込む：" + string.Join(" / ", catalog.Warnings));
        var match = catalog.Match(protocol, 40000, port, payload, out bool ambiguous);
        Require(!ambiguous, "識別候補が1件に決まる");
        return match?.Name;
    }

    private static void Click(Control window, string id)
    {
        var button = window.GetVisualDescendants().OfType<Button>().Single(item => AutomationProperties.GetAutomationId(item) == id);
        button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
    }

    /// @brief タイトルバーのドロップダウンから、指定したメニュー項目を選ぶ。
    private static void ClickMenu(Window host, string menuId, string itemId)
    {
        var menu = host.GetVisualDescendants().OfType<Button>().Single(item => AutomationProperties.GetAutomationId(item) == menuId);
        var entry = ((MenuFlyout)menu.Flyout!).Items.OfType<MenuItem>().Single(item => AutomationProperties.GetAutomationId(item) == itemId);
        entry.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
    }

    /// @brief 項目の行の「⋯」メニューから、見出しで項目を選ぶ。
    private static MenuItem RowMenuItem(MessageDefinitionView view, string field, string header)
    {
        var more = view._fieldRows.GetVisualDescendants().OfType<Button>().Single(item => AutomationProperties.GetName(item) == field + " の操作");
        return ((MenuFlyout)more.Flyout!).Items.OfType<MenuItem>().Single(item => Equals(item.Header, header));
    }

    private static void SetText(Control window, string name, string text)
    {
        var box = window.GetVisualDescendants().OfType<TextBox>().Single(item => AutomationProperties.GetName(item) == name);
        box.Text = text;
    }

    private static async Task WaitForDefinitionControl(Control host, string id)
    {
        for (int attempt = 0; attempt < 40; attempt++)
        {
            if (host.GetVisualDescendants().OfType<Control>().Any(c => AutomationProperties.GetAutomationId(c) == id)) return;
            await Settle();
        }
        throw new InvalidOperationException("ドックの表示が完了しませんでした：" + id);
    }

    private static async Task Settle()
    {
        await Task.Delay(30);
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
    }

    private static void Require(bool condition, string scenario)
    {
        // 条件を満たさないときは、どの確認で失敗したかを示して試験を止める。
        if (!condition)
        {
            throw new InvalidOperationException("メッセージ定義：" + scenario);
        }
    }
}
#endif
