#if KAWATTAYO_SMOKE
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace ShareFileWatch;

internal sealed partial class CommunicationMapWindow
{
    /// @brief OSをキャプチャせず、開始から実画面のコマ送りまでを通す。
    private async Task VerifyCaptureReplayEntryPointsForSmoke(string directory)
    {
        SetCaptureState(CaptureStage.Idle);
        CheckCaptureSmoke(_liveToolbar!.IsVisible && !_packetReplay.Body.IsVisible &&
            _captureStart.IsEnabled && _captureStart.IsVisible && !_captureStop.IsEnabled && !_captureStop.IsVisible &&
            !_packetReplay.Toolbar.IsEnabled && !_packetReplay.Toolbar.IsVisible &&
            _captureOwners.IsChecked != true, "初期状態がライブではないか、記録前の操作が有効です。");

        string root = Path.Combine(directory, "synthetic-map-capture");
        var fake = new SyntheticCaptureRunner();
        double liveZoom = _zoom;
        const string testExe = @"C:\Demo\Sampler.exe";
        const string replaySet = "再生試験セット";
        _preferences.Groups.Add(replaySet, [testExe]);
        _captureOwners.IsChecked = true;
        var record = StartFullCapture(fake, root, (_, _) =>
        {
            var stamp = DateTimeOffset.UnixEpoch.AddMilliseconds(1);
            var traffic = new MapTraffic(stamp, 42, "UDP",
                new(System.Net.IPAddress.Parse("192.0.2.1"), 1234),
                new(System.Net.IPAddress.Parse("192.0.2.2"), 5678), true, 1);
            return new(MapReplayEtlOwners.PacketKind.Pktmon, [traffic],
                [new(42, stamp.UtcTicks - 1, null, "Sampler.exe", testExe)], false);
        });
        try
        {
            CheckCaptureSmoke(_captureStage == CaptureStage.Recording && _captureStop.IsEnabled && _captureStop.IsVisible &&
                !_captureStart.IsEnabled && !_captureOpen.IsEnabled && !_packetReplay.Toolbar.IsEnabled &&
                _liveToolbar.IsVisible, "キャプチャ中の操作状態が正しくありません。");

            _captureStop.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await fake.ConversionStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            CheckCaptureSmoke(_captureStage == CaptureStage.Finalizing && !_captureStop.IsEnabled &&
                !_packetReplay.Toolbar.IsEnabled && _liveToolbar.IsVisible, "保存中に再生が有効です。");
            fake.AllowConversion.TrySetResult();
            await record.WaitAsync(TimeSpan.FromSeconds(10));
            string saved = Directory.EnumerateDirectories(root).Single();
            CheckCaptureSmoke(Directory.EnumerateFiles(saved, "*.etl").Count() == 1 &&
                !Directory.EnumerateFiles(saved, "*.pcapng").Any() &&
                !Directory.EnumerateFiles(saved, "*.jsonl").Any() &&
                File.Exists(Path.Combine(saved, MapReplayProcessSnapshot.FileName)) &&
                Directory.EnumerateFiles(Path.Combine(saved, MapReplayCaptureCache.FolderName), "*.pcapng").Count() == 1,
                "ETL原本・開始時一覧と再生成可能なキャッシュに分かれていません。");

            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
            var list = FindReplayControl<ListBox>("MapReplayPacketList");
            var play = FindReplayControl<Button>("MapReplayPlay");
            var next = FindReplayControl<Button>("MapReplayNext");
            var previous = FindReplayControl<Button>("MapReplayPrevious");
            var tabs = _packetReplay.Body.GetVisualDescendants().OfType<TabControl>().Single();
            tabs.SelectedIndex = 1;
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
            var payload = FindReplayControl<SelectableTextBlock>("MapReplayPayload");
            var filter = FindReplayControl<ComboBox>("MapReplayScope");
            var first = _replaySelected;
            CheckCaptureSmoke(first is not null && SharedCanvasShowsReplay(first) && _displayRoutes.Count == 1,
                "記録の先頭だけが共通トポロジーに表示されません。");
            CheckCaptureSmoke(_captureStage == CaptureStage.Idle && _packetReplay.Body.IsVisible &&
                !_liveToolbar.IsVisible && _packetReplay.Toolbar.IsEnabled && _packetReplay.Toolbar.IsVisible &&
                !_captureStart.IsVisible && !_captureOptions.IsVisible && play.IsEnabled &&
                next.IsEnabled && !previous.IsEnabled && list.SelectedIndex == 0 &&
                payload.Text?.Contains("41", StringComparison.Ordinal) == true,
                "停止・保存後に同じ画面で再生やコマ送りができません。");
            next.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            CheckCaptureSmoke(list.SelectedIndex == 1 && payload.Text?.Contains("42", StringComparison.Ordinal) == true &&
                _replaySelected is { } second && first != second && SharedCanvasShowsReplay(second) && _displayRoutes.Count == 2,
                "コマ送りで一覧・本文・共通トポロジーが同期しません。");
            previous.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            CheckCaptureSmoke(list.SelectedIndex == 0 && first == _replaySelected && _displayRoutes.Count == 1,
                "前のパケットと通信線に戻れません。");
            filter.SelectedItem = filter.Items.Single(item => item?.ToString() == "セット: " + replaySet);
            CheckCaptureSmoke(list.ItemCount == 1 && list.SelectedIndex == 0 && !next.IsEnabled,
                "表示セットで記録済みのEXEに絞れません。");

            var replayLayout = (Grid)_packetReplay.Body.GetVisualParent()!;
            replayLayout.RowDefinitions[3].Height = new Avalonia.Controls.GridLength(1.35, Avalonia.Controls.GridUnitType.Star);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
            SetZoom(1.18);
            _captureSwitch.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            CheckCaptureSmoke(_zoom == liveZoom && _liveToolbar.IsVisible && !_packetReplay.Body.IsVisible &&
                !_packetReplay.Toolbar.IsEnabled && !_packetReplay.Toolbar.IsVisible && _captureStart.IsVisible,
                "同じ画面のライブ表示へ戻れません。");
            _captureSwitch.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            CheckCaptureSmoke(_zoom == 1.18 && _packetReplay.Body.IsVisible && list.ItemCount == 1 && list.SelectedIndex == 0,
                "記録の選択を保持して再表示できません。");
            CheckCaptureSmoke(Math.Abs(replayLayout.RowDefinitions[3].Height.Value - 1.35) < 0.02,
                "上下の表示サイズがライブから再生へ戻ったときに復元されません。");
            await VerifyMultipleCaptureFoldersForSmoke(directory, list, filter);
            var definitions = Directory.CreateDirectory(Path.Combine(directory, "definition-fixture"));
            File.WriteAllText(Path.Combine(definitions.FullName, "test.tlcapture.json"),
                """
                {"format":"trafficlab-capture-registration","version":2,
                 "definition":{"format":"trafficlab-protocol","version":3,"messages":[
                   {"name":"StatusResponse","fields":[
                     {"name":"messageKind","kind":"uint","bits":2,"isHeader":true},
                     {"name":"responseRequested","kind":"uint","bits":1,"isHeader":true},
                     {"name":"sequenceNumber","kind":"uint","bits":5,"isHeader":true}]}
                 ]},
                 "rules":[{"message":"StatusResponse","protocol":"UDP","fields":[
                   {"field":"messageKind","value":"1"},
                   {"field":"sequenceNumber","value":"1"}]}]}
                """);
            tabs.SelectedIndex = 0;
            await _packetReplay.ReloadMessages(definitions.FullName);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
            var decoded = FindReplayControl<StackPanel>("MapReplayDecoded");
            var fields = decoded.GetVisualDescendants().OfType<SelectableTextBlock>()
                .Select(control => control.Text).ToArray();
            CheckCaptureSmoke(fields.SequenceEqual(
                ["StatusResponse", "messageKind", "1", "responseRequested", "0", "sequenceNumber", "1"]),
                "登録したメッセージ名と各フィールドが別セルに表示されません。");
            var listCells = list.GetVisualDescendants().OfType<TextBlock>().Select(cell => cell.Text).ToArray();
            var selectedRow = (MapReplayRow)list.SelectedItem!;
            CheckCaptureSmoke(listCells.Contains($"{selectedRow.Machine}:{selectedRow.Packet.Number}") &&
                listCells.Contains("192.0.2.1:1234") &&
                listCells.Contains("192.0.2.2:5678") && listCells.Contains("43"),
                "パケット番号・送信元・宛先・サイズが別の列に表示されません。");
            tabs.SelectedIndex = 2;
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
            var info = FindReplayControl<SelectableTextBlock>("MapReplayPacketInfo");
            CheckCaptureSmoke(info.Text?.Contains("宛先: 192.0.2.2:5678", StringComparison.Ordinal) == true &&
                info.Text.Contains("capture.pcapng #1", StringComparison.Ordinal),
                "パケット情報タブで宛先と記録ファイル名を確認できません。");
            tabs.SelectedIndex = 0;
            SetCaptureStatus("");
            FitMap();
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
            var content = (Control)Content!;
            SaveReplayScreenshot(content, directory, "communication-map-replay-topology.png");
            double originalWidth = Width;
            Width = 815;
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
            CheckCaptureSmoke(_packetReplay.Toolbar.Children.Where(control => control.IsVisible)
                .All(control => control.Bounds.Right <= _packetReplay.Toolbar.Bounds.Width + 1),
                "狭い画面で再生操作がはみ出しています。");
            SaveReplayScreenshot(content, directory, "communication-map-replay-narrow.png");
            Width = originalWidth;
            next.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            CheckCaptureSmoke(decoded.Children.OfType<TextBlock>().SingleOrDefault()?.Text?
                .Contains("一致しません", StringComparison.Ordinal) == true,
                "一致しないパケットにもデコード結果が表示されています。");
            string opposite = Path.Combine(directory, "flow-direction.pcapng");
            WriteReplayFixture(opposite, reverseSecond: true);
            CheckCaptureSmoke(await _packetReplay.OpenSupport(MapReplaySupportImport.Discover([opposite])),
                "同じ線の逆方向の記録を開けません。");
            var hitArea = _edgeHits.Keys.Single();
            var arrow = _replayHighlight.Children.OfType<Avalonia.Controls.Shapes.Polygon>().Single();
            next.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var reversed = _replayHighlight.Children.OfType<Avalonia.Controls.Shapes.Polygon>().Single();
            CheckCaptureSmoke(_edgeHits.ContainsKey(hitArea) && !arrow.Points.SequenceEqual(reversed.Points),
                "同じ配線を維持したまま矢印だけが反転していません。");
        }
        finally
        {
            RequestCaptureStop();
            fake.AllowConversion.TrySetResult();
            await record;
            SetReplayVisible(false);
            _captureOwners.IsChecked = false;
            _preferences.Groups.Remove(replaySet);
        }
    }

    private static void SaveReplayScreenshot(Control content, string directory, string fileName)
    {
        using var image = new Avalonia.Media.Imaging.RenderTargetBitmap(
            new Avalonia.PixelSize((int)Math.Ceiling(content.Bounds.Width), (int)Math.Ceiling(content.Bounds.Height)));
        image.Render(content);
        image.Save(Path.Combine(directory, fileName), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
    }

    private async Task VerifyMultipleCaptureFoldersForSmoke(string directory, ListBox list, ComboBox filter)
    {
        // 2つの採取元が同名ファイルを渡した場合でも、観測元を画面で切り替えられる。
        string parent = Path.Combine(directory, "multi-pc-fixture");
        foreach (string name in new[] { "Demo-A", "Demo-B" })
        {
            string folder = Directory.CreateDirectory(Path.Combine(parent, name)).FullName;
            WriteReplayFixture(Path.Combine(folder, "capture.pcapng"));
        }
        bool loaded = await _packetReplay.OpenSupport(MapReplaySupportImport.Discover([parent]));
        CheckCaptureSmoke(loaded && list.ItemCount == 4, "2台のパケットを同じ画面で表示できません。");
        filter.SelectedItem = filter.Items.Single(item => item?.ToString()?.EndsWith("Demo-B", StringComparison.Ordinal) == true);
        CheckCaptureSmoke(list.ItemCount == 2 && list.Items.Cast<MapReplayRow>().All(row => row.MachineLabel?.EndsWith("Demo-B", StringComparison.Ordinal) == true),
            "観測元PCでパケットを絞れません。");
    }

    private T FindReplayControl<T>(string id) where T : Control
    {
        var replayControls = _packetReplay.Body.GetVisualDescendants()
            .Concat(_packetReplay.Toolbar.GetVisualDescendants());
        return replayControls.OfType<T>().Single(control => AutomationProperties.GetAutomationId(control) == id);
    }

    private static void CheckCaptureSmoke(bool condition, string reason)
    {
        if (!condition)
        {
            throw new InvalidOperationException(reason);
        }
    }

    private bool SharedCanvasShowsReplay(string key) =>
        this.GetVisualDescendants().Contains(_canvas) && _edgeHits.ContainsValue(key) &&
        _replayHighlight.Children.OfType<Avalonia.Controls.Shapes.Polyline>().Any(line => line.StrokeThickness == 4);

    private sealed class SyntheticCaptureRunner : ICommandRunner
    {
        private string? _etl;
        internal TaskCompletionSource ConversionStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource AllowConversion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<CommandResult> RunAsync(ProcessCommand command, TimeSpan timeout, CancellationToken stop,
            bool captureOutput, int maxOutputCharacters, bool stopProcessOnCancellation)
        {
            string message = "";
            // Pktmonの応答と生成ファイルだけを模擬する。実際の通信には触れない。
            switch (command.Arguments[0])
            {
                case "status":
                    message = _etl is null ? "Packet Monitor is not running." : "Log file: " + _etl;
                    break;
                case "filter":
                    message = "No packet filters are specified.";
                    break;
                case "start":
                    CheckCaptureSmoke(command.Arguments.Contains("--trace") &&
                        command.Arguments.Contains("Microsoft-Windows-Kernel-Network") &&
                        command.Arguments.Contains("Microsoft-Windows-Kernel-Process"),
                        "プロセス照合用の ETW をパケットと同じ ETL に採取していません。");
                    _etl = command.Arguments[7];
                    File.WriteAllBytes(_etl, [1]);
                    break;
                case "stop":
                    _etl = null;
                    break;
                case "etl2pcap":
                    ConversionStarted.TrySetResult();
                    await AllowConversion.Task.WaitAsync(timeout, stop);
                    string file = command.Arguments[3];
                    WriteReplayFixture(file);
                    break;
                default:
                    throw new InvalidOperationException("予期しないコマンドです。");
            }
            return new CommandResult(0, message, "");
        }

        public void Launch(ProcessCommand command) => throw new NotSupportedException();
    }

    private static void WriteReplayFixture(string path, bool reverseSecond = false)
    {
        using var output = new BinaryWriter(File.Create(path));
        output.Write(Convert.FromHexString("0A0D0D0A1C0000004D3C2B1A01000000FFFFFFFFFFFFFFFF1C000000"));
        output.Write(Convert.FromHexString("010000001400000001000000FFFF000014000000"));
        // Ethernet + IPv4 + UDP。異なる宛先ポートと1バイトの本文を持たせる。
        byte[] frame = Convert.FromHexString("00000000000000000000000008004500001D0000000040110000C0000201C000020204D2162E0009000041");
        for (int index = 0; index < 2; index++)
        {
            int padding = (4 - frame.Length % 4) % 4;
            int blockSize = 32 + frame.Length + padding;
            output.Write(6);
            output.Write(blockSize);
            output.Write(0);
            output.Write(0);
            output.Write(1000 + index * 1000);
            output.Write(frame.Length);
            output.Write(frame.Length);
            output.Write(frame);
            output.Write(new byte[padding]);
            output.Write(blockSize);
            if (reverseSecond)
            {
                for (int i = 0; i < 4; i++) (frame[26 + i], frame[30 + i]) = (frame[30 + i], frame[26 + i]);
                for (int i = 0; i < 2; i++) (frame[34 + i], frame[36 + i]) = (frame[36 + i], frame[34 + i]);
            }
            else frame[37]++;
            frame[^1]++;
        }
    }
}
#endif
