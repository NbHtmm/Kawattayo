#if KAWATTAYO_SMOKE
using Avalonia.Controls;
using Avalonia.Automation;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace ShareFileWatch;

internal sealed partial class CommunicationMapWindow
{
    /// @brief 共有ヘッダを持つ2種類を同じ記録で開き、一覧・定義再読込・詳細の連動を確認する。
    private async Task VerifyComplexReplayForSmoke(string directory, ListBox list, TabControl tabs)
    {
        string root = Directory.CreateDirectory(Path.Combine(directory, "equipment-example")).FullName;
        byte[] status = Convert.FromHexString("283412420007A34D4880800000000001400CE6B8A9E5BAA6E4B88AE69887");
        byte[] ack = Convert.FromHexString("24351243000700804D4880");
        byte[] standby = Convert.FromHexString("203612420007404D488000000000000040");
        byte[] other = Convert.FromHexString("203712FF0007000000");
        WriteReplayFixture(DemoCapture(root, "01-Sensor"), payloads: [status, other, standby],
            packetTimeMicros: [1000, 4000, 6000]);
        WriteReplayFixture(DemoCapture(root, "02-Controller"), payloads: [ack, ack],
            packetTimeMicros: [2000, 5000], sourceHost: 2, destinationHost: 1);
        WriteReplayFixture(DemoCapture(root, "03-Relay"), payloads: [standby, status],
            packetTimeMicros: [3000, 7000], sourceHost: 3);
        PrepareReplaySetForSmoke();
        CheckCaptureSmoke(await _packetReplay.OpenSupport(MapReplaySupportImport.Discover([root]).Select(AddReplayFixtureOwners).ToArray()),
            "複雑な設備サンプルの採取記録を開けません。");
        VerifyManyMachineFilter(list);

        var definitions = Directory.CreateDirectory(Path.Combine(directory, "definition-fixture"));
        File.WriteAllText(Path.Combine(definitions.FullName, "equipment.tlcapture.json"), EquipmentMessageDefinitions);
        tabs.SelectedIndex = 0;
        await _packetReplay.ReloadMessages(definitions.FullName);
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);

        var decoded = FindReplayControl<StackPanel>("MapReplayDecoded");
        string?[] fields = decoded.GetVisualDescendants().OfType<SelectableTextBlock>()
            .Select(control => control.Text).ToArray();
        var title = FindReplayControl<SelectableTextBlock>("MapReplayDecodedTitle");
        CheckCaptureSmoke(fields.Length > 22 && title.Text == "設備状態レポート" &&
            fields.Contains("通番") && fields.Contains("4660") && fields.Contains("header.reserved") &&
            fields.Contains("分") && fields.Contains("42") &&
            fields.Contains("562949953421317") && fields.Contains("温度上昇"),
            "入れ子・リトルエンディアン・50bit・条件付きUTF-8が詳細に表示されません。");
        string[] listCells = ReplayListText(list);
        CheckCaptureSmoke(list.SelectedIndex == 0 && ContainsMessage(listCells, "設備状態レポート") &&
            ContainsMessage(listCells, "受信確認") && ContainsMessage(listCells, "未一致") &&
            listCells.Contains("192.0.2.1:1234") && listCells.Contains("192.0.2.2:5678") && listCells.Contains("72"),
            "定義を再読込すると一覧のメッセージ名・送信元・宛先・サイズが表示されません。");

        tabs.SelectedIndex = 2;
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
        var info = FindReplayControl<SelectableTextBlock>("MapReplayPacketInfo");
        CheckCaptureSmoke(info.Text?.Contains("宛先: 192.0.2.2:5678", StringComparison.Ordinal) == true &&
            info.Text.Contains("capture.pcapng #1", StringComparison.Ordinal),
            "パケット情報タブで宛先と記録ファイル名を確認できません。");
        tabs.SelectedIndex = 0;
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
        await VerifyReplaySeekForSmoke(list);
        await VerifyReplayWorkspaceForSmoke(directory);
        await VerifyReplayPaneDockForSmoke();
        await VerifyFixedReplayTransportForSmoke();
        await VerifyReplaySearchForSmoke(directory, list);
    }

    /// @brief 離す操作を挟まず二度シークし、一覧・図・方向・デコードの追従を確認する。
    private async Task VerifyReplaySeekForSmoke(ListBox list)
    {
        var slider = FindReplayControl<Slider>("MapReplaySeek");
        var direction = FindReplayControl<SelectableTextBlock>("MapReplayDirection");
        var title = FindReplayControl<SelectableTextBlock>("MapReplayDecodedTitle");
        CheckCaptureSmoke(slider.IsEnabled && slider.Maximum == 6 && slider.Value == 0,
            "シークバーの範囲がパケット件数に合いません。");

        await ChangeSeekSliderForSmoke(slider, 1);
        CheckCaptureSmoke(list.SelectedIndex == 1 && title.Text == "受信確認" &&
            direction.Text == "UDP  192.0.2.2:1234 → 192.0.2.1:5678" &&
            _replaySelected is { } ack && SharedCanvasShowsReplay(ack),
            "シーク途中に受信確認と逆方向の通信を表示できません。");

        await ChangeSeekSliderForSmoke(slider, 6);
        CheckCaptureSmoke(list.SelectedIndex == 6 && title.Text == "設備状態レポート" &&
            direction.Text == "UDP  192.0.2.3:1234 → 192.0.2.2:5679" &&
            _replaySelected is { } status && SharedCanvasShowsReplay(status),
            "シーク中の次の移動にパケット一覧や通信図が追従しません。");
    }

    /// @brief スライダーの変更がUIに反映される通知を待つ。マウス解放は送らない。
    private async Task ChangeSeekSliderForSmoke(Slider slider, int index)
    {
        var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Action updated = () => changed.TrySetResult();
        _packetReplay.TopologyChanged += updated;
        try
        {
            slider.Value = index;
            await changed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            _packetReplay.TopologyChanged -= updated;
        }
    }

    /// @brief 全機器の時系列を一つにし、二つを選んで三つ目だけ取り除けることを確認する。
    private void VerifyManyMachineFilter(ListBox list)
    {
        var rows = list.Items.Cast<MapReplayRow>().ToArray();
        var orderedTimes = rows.Select(row => row.Packet.Time).ToArray();
        CheckCaptureSmoke(rows.Length == 7 && rows.Select(row => row.Machine).Distinct().Count() == 3 &&
            orderedTimes.SequenceEqual(orderedTimes.Order()),
            "3機器の記録が初期状態で時刻順に同時再生されません。");

        var button = FindReplayControl<Button>("MapReplayMachines");
        var flyout = (Flyout)button.Flyout!;
        var content = (StackPanel)flyout.Content!;
        var choices = (StackPanel)content.Children.OfType<ScrollViewer>().Single().Content!;
        var actions = content.Children.OfType<StackPanel>().Single();
        var apply = actions.Children.OfType<Button>().Single(control =>
            AutomationProperties.GetAutomationId(control) == "MapReplayApplyMachines");
        var controller = choices.Children.OfType<CheckBox>().Single(control =>
            control.Content?.ToString()?.EndsWith("02-Controller", StringComparison.Ordinal) == true);
        flyout.ShowAt(button);
        controller.IsChecked = false;
        apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        var filtered = list.Items.Cast<MapReplayRow>().ToArray();
        CheckCaptureSmoke(filtered.Length == 5 && filtered.Select(row => row.Machine).Distinct().Count() == 2 &&
            filtered.All(row => row.MachineLabel?.EndsWith("02-Controller", StringComparison.Ordinal) == false) &&
            ReferenceEquals(list.SelectedItem, rows[0]),
            "選択した2機器のパケットを併せて再生できないか、パケット選択が消えました。");
        flyout.ShowAt(button);
        controller.IsChecked = true;
        apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        CheckCaptureSmoke(list.ItemCount == 7, "採取元の選択を解除して全機器に戻れません。");
    }

    /// @brief 機器ごとに一つの採取ファイルを用意する。
    private static string DemoCapture(string root, string machine) =>
        Path.Combine(Directory.CreateDirectory(Path.Combine(root, machine)).FullName, "capture.pcapng");

    /// @brief 幅に応じた列と2段表示のどちらでも名前を探せるようにする。
    private static bool ContainsMessage(string[] texts, string name) =>
        texts.Contains(name) || texts.Contains("メッセージ: " + name);

    /// @brief 現在画面にある一覧のセルだけを調べる。
    private static string[] ReplayListText(ListBox list) =>
        list.GetVisualDescendants().OfType<TextBlock>().Select(cell => cell.Text).OfType<string>().ToArray();

    // 共通ヘッダのメッセージIDだけで照合する。変動するシーケンス番号や稼働状態は照合に使わない。
    private const string EquipmentMessageDefinitions = """
        {"format":"trafficlab-capture-registration","version":2,
         "definition":{"format":"trafficlab-protocol","version":3,
           "types":[
             {"name":"Header","fields":[
               {"name":"version","names":{"japanese":"ヘッダ版"},"kind":"uint","bits":4},
               {"name":"urgent","names":{"japanese":"緊急フラグ"},"kind":"uint","bits":1},
               {"name":"reserved","kind":"uint","bits":3},
               {"name":"sequence","names":{"japanese":"通番"},"kind":"uint","bits":16,"byteOrder":"little"},
               {"name":"messageId","names":{"japanese":"メッセージID"},"kind":"uint","bits":8},
               {"name":"sourceId","names":{"japanese":"機器ID"},"kind":"uint","bits":16}]},
             {"name":"Clock","fields":[
               {"name":"hour","names":{"japanese":"時"},"kind":"uint","bits":5},
               {"name":"minute","names":{"japanese":"分"},"kind":"uint","bits":6},
               {"name":"second","names":{"japanese":"秒"},"kind":"uint","bits":6},
               {"name":"reserved","kind":"uint","bits":7}]},
             {"name":"Diagnostic","fields":[
               {"name":"size","names":{"japanese":"診断文サイズ"},"kind":"uint","bits":8},
               {"name":"text","names":{"japanese":"診断メッセージ"},"kind":"text","lengthFrom":"size"}]},
             {"name":"EquipmentStatus","fields":[
               {"name":"mode","names":{"japanese":"運転モード"},"kind":"uint","bits":3},
               {"name":"alarmFlags","names":{"japanese":"アラームフラグ"},"kind":"uint","bits":5},
               {"name":"clock","kind":"struct","type":"Clock"},
               {"name":"sampleCounter","names":{"japanese":"サンプルカウンタ"},"kind":"uint","bits":50},
               {"name":"reserved","kind":"uint","bits":6},
               {"name":"diagnostic","kind":"struct","type":"Diagnostic","when":{"field":"mode","equals":"5"}}]}],
           "messages":[
             {"name":"StatusReport","names":{"japanese":"設備状態レポート"},"fields":[
               {"name":"header","kind":"struct","type":"Header","isHeader":true},
               {"name":"body","kind":"struct","type":"EquipmentStatus"}]},
             {"name":"Acknowledge","names":{"japanese":"受信確認"},"fields":[
               {"name":"header","kind":"struct","type":"Header","isHeader":true},
               {"name":"result","names":{"japanese":"応答コード"},"kind":"uint","bits":8},
               {"name":"busy","names":{"japanese":"処理中フラグ"},"kind":"uint","bits":1},
               {"name":"reserved","kind":"uint","bits":7},
               {"name":"processedAt","kind":"struct","type":"Clock"}]}]},
         "rules":[
           {"message":"StatusReport","protocol":"UDP","fields":[{"field":"header.messageId","value":"0x42"}]},
           {"message":"Acknowledge","protocol":"UDP","fields":[{"field":"header.messageId","value":"0x43"}]}]}
        """;
}
#endif
