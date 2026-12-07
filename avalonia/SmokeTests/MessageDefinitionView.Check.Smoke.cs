#if KAWATTAYO_SMOKE
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using TrafficLab;

namespace ShareFileWatch;

internal sealed partial class MessageDefinitionView
{
    /// @brief 「検査」タブ：エラー・警告・情報の一覧、項目と定義へ移る操作、検査する項目の設定、保存時の案内、別ウィンドウでの表示を確かめる。
    private static async Task VerifyCheckForSmoke(string fixture)
    {
        string folder = Directory.CreateDirectory(Path.Combine(fixture, "message-definitions-check")).FullName;
        string[] savedOff = [];
        int saves = 0;
        var view = new MessageDefinitionView(folder)
        {
            DesignChecksOff = () => savedOff,
            SaveDesignChecksOff = off =>
            {
                savedOff = off;
                saves++;
            }
        };
        var host = new MessageDefinitionWindow(view, ToolWindowCommands.None) { Width = 1180, Height = 780 };
        host.Show();
        try
        {
            await view.Ready;
            await Settle();
            Click(view, "MessageDefinitionAddStructure");
            await Settle();
            Click(view, "MessageDefinitionAddMessage");
            await Settle();
            string Header() => ((TextBlock)view._checkTab.Header!).Text!;
            string[] Codes() => [.. view.Findings.Select(finding => finding.Code)];
            Button[] Jumps() => [.. view._checkList.GetLogicalDescendants().OfType<Button>()];
            var message = view.Definition("message1");
            var type = message.Fields[0];
            var data = message.Fields[1];

            // 追加した直後（1 バイトの数値＋4 バイトのバイト列）は、全体が 4 バイトの倍数でないことだけを提案する。
            Require(Codes().SequenceEqual(["MD202"]) && Header() == "検査（情報 1）", $"タブの見出しに、開いている定義の指摘の数を出す（{Header()}）");
            view._tabs.SelectedItem = view._checkTab;
            await Settle();
            Require(view._checkSummary.Text == "「message1」：情報 1" && view._checkList.Children.Count == 1 && Jumps().Length == 0 &&
                view._checkOthersTitle.IsVisible && view._checkOthers.Children.OfType<Button>().Single().Content is "common1：情報 1",
                "開いている定義の指摘と、ほかの定義の件数を並べる");

            // 先頭の数値を 4 ビットにすると、保存できない誤り（エラー）と、バイト列がバイトの途中から始まること（警告）を知らせる。
            view._tabs.SelectedItem = view._fieldsTab;
            await Settle();
            view.Row(type).Size.Text = "4";
            await Settle();
            Require(Codes().SequenceEqual(["MD001", "MD101"]) && Header() == "検査（エラー 1・警告 1）" && view._problem.IsVisible &&
                view.Findings[1] is { Field: "data", Level: DesignLevel.Warning } && view.Findings[1].Text.Contains("4 ビット目"),
                "保存できない誤りと、予備の入れ忘れを分けて知らせる");
            view._tabs.SelectedItem = view._checkTab;
            await Settle();
            Require(view._checkList.Children.Count == 2 && Jumps().Length == 1 && view._checkSummary.Text == "「message1」：エラー 1・警告 1",
                "指摘を重い順に並べ、項目に結び付く指摘には移るボタンを付ける");
            SaveDiagramScreenshot(host, fixture, "message-check.png");
            var headerText = (TextBlock)view._checkTab.Header!;
            Require(headerText.Bounds.Width >= headerText.DesiredSize.Width - 0.5 && view._checkTab.Bounds.Width >= view._checkTab.DesiredSize.Width - 0.5,
                "見出しが長くなっても、タブの文字を切らずに出す");
            Jumps()[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Settle();
            Require(ReferenceEquals(view._tabs.SelectedItem, view._fieldsTab) && ReferenceEquals(view._diagramSelected, data), "指摘から、その項目の行へ移る");

            // 末尾に予備を入れると保存できるようになり、警告だけが残る。保存の案内に、警告の数を添える。
            view.SelectFromTable(type);
            Click(view, "MessageDefinitionAddPadding");
            await Settle();
            Require(Codes().SequenceEqual(["MD101", "MD202"]) && !view._problem.IsVisible && Header() == "検査（警告 1・情報 1）",
                "エラーを直しても、バイト境界のずれは警告として残す");
            Require(await view.Save() && view._status.Text!.Contains("設計の警告が 1 件あります"), "警告があっても保存でき、保存の案内で警告の数を知らせる");

            // 検査する項目：外せるのは警告と情報だけで、既定はすべて調べる。外した項目は、すべての定義で調べない。
            var (_, boxes) = BuildCheckSettings(new HashSet<string>(["MD101"]));
            Require(boxes.Count == MessageDesignCheck.Rules.Count - 1 && boxes.All(item => item.Code != "MD001") &&
                boxes.Single(item => item.Code == "MD101").Box.IsChecked == false && boxes.Count(item => item.Box.IsChecked == true) == boxes.Count - 1,
                "検査する項目を、警告・情報ごとのチェックボックスで選べるようにする");
            view._tabs.SelectedItem = view._checkTab;
            await Settle();
            view.ApplyChecksOff(["MD101", "MD208", "MD001", "unknown"]);
            await Settle();
            Require(Codes().SequenceEqual(["MD202"]) && savedOff.SequenceEqual(["MD101", "MD208"]) && saves == 1 && Header() == "検査（情報 1）" &&
                !view._checkOthersTitle.IsVisible && view._checkOthers.Children.Count == 0 && view._status.Text!.Contains("検査する項目を変えました"),
                "外した検査を保存し、開いている定義とほかの定義の指摘から除く（エラーは外せない）");
            view.ApplyChecksOff([]);
            await Settle();
            Require(Codes().SequenceEqual(["MD101", "MD202"]) && savedOff.Length == 0 && view._checkOthers.Children.Count == 1, "検査を戻すと、指摘も戻る");

            // ほかの定義の行から、その定義を開く。
            view._checkOthers.Children.OfType<Button>().Single().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Settle();
            Require(view._current is { Name: "common1" } && Codes().SequenceEqual(["MD208"]) && view._checkSummary.Text == "「common1」：情報 1" &&
                view._checkOthers.Children.OfType<Button>().Single().Content is "message1：警告 1・情報 1", "ほかの定義の指摘から、その定義を開く");

            // 別ウィンドウでも同じ検査を使い、設定の変更は元の画面と共有する。ほかの定義の一覧は、元の画面だけに出す。
            var detached = view.OpenDetached(message)!;
            await Settle();
            detached._tabs.SelectedItem = detached._checkTab;
            await Settle();
            Require(detached.Findings.Select(finding => finding.Code).SequenceEqual(["MD101", "MD202"]) && detached._checkList.Children.Count == 2 &&
                !detached._checkOthersTitle.IsVisible, "別ウィンドウでも、その定義の指摘を出す");
            detached.ApplyChecksOff(["MD202"]);
            await Settle();
            Require(detached.Findings.Count == 1 && savedOff.SequenceEqual(["MD202"]) &&
                view._checkOthers.Children.OfType<Button>().Single().Content is "message1：警告 1", "別ウィンドウで変えた検査の設定を、元の画面にも使う");
            host._closeConfirmed = true;
            host.Close();
            await Settle();

            // 外した検査は settings.json に保存し、すべて検査する既定の状態では項目を書かない。
            string settingsFolder = Directory.CreateDirectory(Path.Combine(fixture, "message-check-settings")).FullName;
            string settingsFile = Path.Combine(settingsFolder, "settings.json");
            var store = StateStore.BesideExecutable(settingsFolder);
            var state = store.Load().State;
            Require(state.MessageDesignChecksOff is null, "検査の設定がないときは、すべて検査する");
            state.MessageDesignChecksOff = savedOff;
            store.Save(state);
            Require(File.ReadAllText(settingsFile).Contains("\"MessageDesignChecksOff\"", StringComparison.Ordinal) &&
                StateStore.BesideExecutable(settingsFolder).Load().State.MessageDesignChecksOff is ["MD202"], "外した検査を設定に保存して読み戻す");
            state.MessageDesignChecksOff = null;
            store.Save(state);
            Require(!File.ReadAllText(settingsFile).Contains("MessageDesignChecksOff", StringComparison.Ordinal), "すべて検査する設定は、設定ファイルに書かない");
        }
        finally
        {
            host._closeConfirmed = true;
            host.Close();
        }
    }
}
#endif
