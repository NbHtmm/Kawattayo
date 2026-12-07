#if KAWATTAYO_SMOKE
using Avalonia;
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
            ReadCapturePlan().Owners == MapOwnerCapture.None, "初期状態がライブではないか、記録前の操作が有効です。");

        string root = Path.Combine(directory, "synthetic-map-capture");
        var fake = new SyntheticCaptureRunner();
        double liveZoom = _zoom;
        const string testExe = @"C:\Demo\Sampler.exe";
        const string replaySet = "再生試験セット";
        _preferences.Groups.Add(replaySet, [testExe]);
        VerifyCaptureMethodsForSmoke();
        var record = StartFullCapture(new(MapCaptureMethod.Pktmon, MapOwnerCapture.Logman), fake, root, (path, _) =>
        {
            var stamp = DateTimeOffset.UnixEpoch.AddMilliseconds(1);
            var traffic = new MapTraffic(stamp, 42, "UDP",
                new(System.Net.IPAddress.Parse("192.0.2.1"), 1234),
                new(System.Net.IPAddress.Parse("192.0.2.2"), 5678), true, 1);
            return path.EndsWith("process-trace.etl", StringComparison.OrdinalIgnoreCase)
                ? new(MapReplayEtlOwners.PacketKind.None, [traffic], [new(42, stamp.UtcTicks - 1, null, "Sampler.exe", testExe)], false)
                : new(MapReplayEtlOwners.PacketKind.Pktmon, [], [], false);
        });
        try
        {
            // プロバイダーファイルの保存が終わり、UI が記録中に移るまで待つ。
            var until = DateTime.UtcNow.AddSeconds(5);
            while (_captureStage == CaptureStage.Starting && DateTime.UtcNow < until)
            {
                await Task.Delay(20);
            }
            CheckCaptureSmoke(_captureStage == CaptureStage.Recording && _captureStop.IsEnabled && _captureStop.IsVisible &&
                !_captureStart.IsEnabled && !_captureOpen.IsEnabled && !_packetReplay.Toolbar.IsEnabled &&
                _liveToolbar.IsVisible, "キャプチャ中の操作状態が正しくありません。");

            _captureStop.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await fake.ConversionStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            CheckCaptureSmoke(_captureStage == CaptureStage.Finalizing && !_captureStop.IsEnabled &&
                !_packetReplay.Toolbar.IsEnabled && _liveToolbar.IsVisible, "保存中に再生が有効です。");
            fake.AllowConversion.TrySetResult();
            await record.WaitAsync(TimeSpan.FromSeconds(10));
            CheckCaptureSmoke(fake.NetshQueries == 0, "Pktmonを選んだときにnetshへ問い合わせています。");
            string saved = Directory.EnumerateDirectories(root).Single();
            CheckCaptureSmoke(Directory.EnumerateFiles(saved, "*.etl").Count() == 2 &&
                !Directory.EnumerateFiles(saved, "*.pcapng").Any() &&
                !Directory.EnumerateFiles(saved, "*.jsonl").Any() &&
                File.Exists(Path.Combine(saved, MapReplayProcessSnapshot.FileName)) &&
                Directory.EnumerateFiles(Path.Combine(saved, MapReplayCaptureCache.FolderName), "*.pcapng").Count() == 1,
                "ETL原本・開始時一覧と再生成可能なキャッシュに分かれていません。");

            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
            await WaitForReplayDockVisual("MapReplayPacketList");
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

            var replaySurface = FindReplayControl<global::Dock.Avalonia.Controls.DockControl>("MapReplayPaneDock");
            var replayLayout = (global::Dock.Model.Core.IDock)replaySurface.Layout!.VisibleDockables!.Single();
            var graphicPane = replayLayout.VisibleDockables!.OfType<global::Dock.Model.Core.IDock>().First();
            graphicPane.Proportion = 0.40;
            replayLayout.VisibleDockables!.OfType<global::Dock.Model.Core.IDock>().Last().Proportion = 0.60;
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
            SetZoom(1.18);
            _captureSwitch.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            CheckCaptureSmoke(_zoom == liveZoom && _liveToolbar.IsVisible && !_packetReplay.Body.IsVisible &&
                !_packetReplay.Toolbar.IsEnabled && !_packetReplay.Toolbar.IsVisible && _captureStart.IsVisible,
                "同じ画面のライブ表示へ戻れません。");
            _captureSwitch.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            CheckCaptureSmoke(_zoom == 1.18 && _packetReplay.Body.IsVisible && list.ItemCount == 1 && list.SelectedIndex == 0,
                "記録の選択を保持して再表示できません。");
            CheckCaptureSmoke(Math.Abs(_packetReplay.PaneDock.Snapshot().Children[0].Weight - 0.40) < 0.02,
                "上下の表示サイズがライブから再生へ戻ったときに復元されません。");
            await VerifyComplexReplayForSmoke(directory, list, tabs);
            var decoded = FindReplayControl<StackPanel>("MapReplayDecoded");
            list.SelectedIndex = list.ItemCount - 1;
            SetCaptureStatus("");
            FitMap();
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
            VerifyReplayTransportLayoutForSmoke(singleRow: true);
            var content = (Control)Content!;
            SaveReplayScreenshot(content, directory, "communication-map-replay-topology.png");
            var decodeScroll = decoded.GetVisualAncestors().OfType<ScrollViewer>().First();
            decodeScroll.ScrollToEnd();
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
            SaveReplayScreenshot(content, directory, "communication-map-replay-fields.png");
            decodeScroll.ScrollToHome();
            double originalWidth = Width;
            Width = 815;
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
            VerifyReplayTransportLayoutForSmoke(singleRow: false);
            CheckCaptureSmoke(_packetReplay.Toolbar.Children.Where(control => control.IsVisible)
                .All(control => control.Bounds.Right <= _packetReplay.Toolbar.Bounds.Width + 1),
                "狭い画面で再生操作がはみ出しています。");
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
            var selectedContainer = list.ContainerFromIndex(list.SelectedIndex);
            var singleRow = selectedContainer?.GetVisualDescendants().OfType<Grid>()
                .FirstOrDefault(grid => grid.ColumnDefinitions.Count == 7);
            CheckCaptureSmoke(singleRow is { Children.Count: 7, RowDefinitions.Count: 0 } &&
                singleRow.Children.OfType<TextBlock>().Any(cell => cell.Text == "設備状態レポート"),
                "狭い一覧でも、メッセージ名を含む7列が同じ1行に並ぶ必要があります。");
            var selectedPosition = selectedContainer?.TranslatePoint(default, list);
            CheckCaptureSmoke(selectedPosition is { } point && point.Y >= 0 &&
                point.Y + selectedContainer!.Bounds.Height <= list.Bounds.Height + 1,
                "狭い表示に切り替えたときに選択行が表示範囲に残りません。");
            SaveReplayScreenshot(content, directory, "communication-map-replay-narrow.png");
            Width = originalWidth;
            list.SelectedIndex = 3;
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
            await VerifyReplayBoxPointerForSmoke(directory);
            await VerifyReplayExternalForSmoke(directory);
            await VerifyReplayClustersForSmoke(directory);
        }
        finally
        {
            RequestCaptureStop();
            fake.AllowConversion.TrySetResult();
            await record.WaitAsync(TimeSpan.FromSeconds(10));
            SetReplayVisible(false);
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

    private T FindReplayControl<T>(string id) where T : Control
    {
        var replayControls = this.GetVisualDescendants();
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

    /// @brief ライブの開始メニューに方式が表示されることを確認する。
    private void VerifyCaptureMethodsForSmoke()
    {
        var menu = (Flyout)_captureStart.Flyout!;
        var controls = ((StackPanel)menu.Content!).Children.OfType<ComboBox>().ToArray();
        CheckCaptureSmoke(controls.Length == 2 && ReferenceEquals(controls[0], _packetMethod) &&
            ReferenceEquals(controls[1], _ownerMethod) && _packetMethod.ItemCount == 5 && _ownerMethod.ItemCount == 3,
            "パケットとEXE照合方式を独立して選べません。");
        // 既定値は Npcap の有無で変わるため、この確認では PC 内の同時記録を外してから比べる。
        _captureLoopback.IsChecked = false;
        _ownerMethod.SelectedIndex = (int)MapOwnerCapture.Netsh;
        CheckCaptureSmoke(ReadCapturePlan().UsesSharedNetsh, "両方で選んだnetshを1つにまとめていません。");
        _packetMethod.SelectedIndex = (int)MapCaptureMethod.Pktmon;
        CheckCaptureSmoke(ReadCapturePlan() == new MapCapturePlan(MapCaptureMethod.Pktmon, MapOwnerCapture.Netsh),
            "パケット方式の変更によってEXE照合方式が変わりました。");
        _packetMethod.SelectedIndex = (int)MapCaptureMethod.None;
        _ownerMethod.SelectedIndex = (int)MapOwnerCapture.None;
        var start = ((StackPanel)menu.Content!).Children.OfType<Button>().Single(button => button is not CheckBox);
        CheckCaptureSmoke(!start.IsEnabled, "両方を取得しない場合にも開始できてしまいます。");
        _packetMethod.SelectedIndex = (int)MapCaptureMethod.Netsh;
        VerifyCaptureSizeDefaultForSmoke();
        VerifyLoopbackChoiceForSmoke();
        VerifyUnavailableWfpForSmoke(menu, start);
    }

    /// @brief 外部向けの方式と PC 内の同時記録を組み合わせられ、localhost 専用の方式では選べないことを確認する。
    private void VerifyLoopbackChoiceForSmoke()
    {
        _packetMethod.SelectedIndex = (int)MapCaptureMethod.Pktmon;
        _captureLoopback.IsChecked = true;
        CheckCaptureSmoke(_captureLoopback.IsEnabled && ReadCapturePlan() == new MapCapturePlan(MapCaptureMethod.Pktmon, MapOwnerCapture.None, Loopback: true),
            "外部向けの方式と PC 内の通信を同時に記録する指定ができません。");
        _packetMethod.SelectedIndex = (int)MapCaptureMethod.Npcap;
        CheckCaptureSmoke(!_captureLoopback.IsEnabled && !ReadCapturePlan().Loopback,
            "localhost 専用の方式にも PC 内の同時記録を重ねて指定できてしまいます。");
        _packetMethod.SelectedIndex = (int)MapCaptureMethod.Netsh;
        _captureLoopback.IsChecked = false;
    }

    /// @brief Pktmon を選んだときだけ容量上限の既定値が大きくなり、入力済みの値は変わらないことを確認する。
    private void VerifyCaptureSizeDefaultForSmoke()
    {
        _packetMethod.SelectedIndex = (int)MapCaptureMethod.Pktmon;
        CheckCaptureSmoke(_captureSize.Text == "1024", $"Pktmon の容量上限の既定値が 1024 MiB ではありません: {_captureSize.Text}");
        _packetMethod.SelectedIndex = (int)MapCaptureMethod.Netsh;
        CheckCaptureSmoke(_captureSize.Text == "256", $"Pktmon 以外の容量上限の既定値が戻りません: {_captureSize.Text}");
        _captureSize.Text = "300";
        _packetMethod.SelectedIndex = (int)MapCaptureMethod.Pktmon;
        CheckCaptureSmoke(_captureSize.Text == "300", "入力済みの容量上限を方式の切り替えで書き換えました。");
        _packetMethod.SelectedIndex = (int)MapCaptureMethod.Netsh;
        _captureSize.Text = "256";
    }

    /// @brief WFP の部品がない Windows では、開始前に理由を表示して開始できないことを確認する。
    private void VerifyUnavailableWfpForSmoke(Flyout menu, Button start)
    {
        var notice = ((StackPanel)menu.Content!).Children.OfType<TextBlock>()
            .Single(text => AutomationProperties.GetAutomationId(text) == "MapCaptureNotice");
        var detect = _wfpUnavailable;
        try
        {
            _wfpUnavailable = () => "試験用：WFP は使えません。";
            _packetMethod.SelectedIndex = (int)MapCaptureMethod.Wfp;
            CheckCaptureSmoke(!start.IsEnabled && notice.Text == "試験用：WFP は使えません。",
                $"使えない WFP を選んでも開始でき、または理由を表示していません: {notice.Text}");
            _packetMethod.SelectedIndex = (int)MapCaptureMethod.Netsh;
            CheckCaptureSmoke(start.IsEnabled && notice.Text?.Contains("容量 256 MiB", StringComparison.Ordinal) == true,
                $"別の方式へ戻しても開始できず、または上限を表示していません: {notice.Text}");
            CheckCaptureSmoke(notice.Text?.Contains("localhost）の通信だけ", StringComparison.Ordinal) == false,
                $"外部の通信も記録する方式に localhost 専用の注意を出しました: {notice.Text}");
            _wfpUnavailable = () => null;
            _packetMethod.SelectedIndex = (int)MapCaptureMethod.Wfp;
            CheckCaptureSmoke(start.IsEnabled, "WFP を使える環境でも開始できません。");
            // localhost 専用の方式では、ブラウザーなど外部の通信が入らないことを開始前に示す。
            _packetMethod.SelectedIndex = (int)MapCaptureMethod.Npcap;
            CheckCaptureSmoke(notice.Text?.Contains("PC内（localhost）の通信だけ", StringComparison.Ordinal) == true,
                $"Npcap（localhost）を選んでも、外部の通信が記録されないことを示していません: {notice.Text}");
        }
        finally
        {
            _wfpUnavailable = detect;
            _packetMethod.SelectedIndex = (int)MapCaptureMethod.Netsh;
        }
    }

    private sealed class SyntheticCaptureRunner : ICommandRunner
    {
        private string? _etl;
        internal int NetshQueries { get; private set; }
        internal TaskCompletionSource ConversionStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource AllowConversion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<CommandResult> RunAsync(ProcessCommand command, TimeSpan timeout, CancellationToken stop,
            bool captureOutput, int maxOutputCharacters, bool stopProcessOnCancellation)
        {
            if (Path.GetFileName(command.Executable) == "netsh.exe")
            {
                CheckCaptureSmoke(command.Arguments.SequenceEqual(["trace", "show", "status"]),
                    "既存のnetshセッションを変更しようとしました。");
                NetshQueries++;
                return new(0, @"Trace File: C:\fixture\foreign.etl", "");
            }
            if (Path.GetFileName(command.Executable) == "logman.exe")
            {
                if (command.Arguments[0] == "create")
                {
                    var args = command.Arguments.ToArray();
                    File.WriteAllBytes(args[Array.IndexOf(args, "-o") + 1], [1]);
                }
                return new(0, "", "");
            }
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
                    CheckCaptureSmoke(command.Arguments.Contains("--capture") && !command.Arguments.Contains("--trace") &&
                        !command.Arguments.Contains("Microsoft-Windows-Kernel-Network") &&
                        !command.Arguments.Contains("Microsoft-Windows-Kernel-Process"),
                        "Logmanを選択しても、PktmonがEXE照合を重複取得しています。");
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

    private static void WriteReplayFixture(string path, bool reverseSecond = false, byte[][]? payloads = null,
        int[]? packetTimeMicros = null, byte sourceHost = 1, byte destinationHost = 2, ushort destinationPort = 5678)
    {
        using var output = new BinaryWriter(File.Create(path));
        output.Write(Convert.FromHexString("0A0D0D0A1C0000004D3C2B1A01000000FFFFFFFFFFFFFFFF1C000000"));
        output.Write(Convert.FromHexString("010000001400000001000000FFFF000014000000"));
        // Ethernet + IPv4 + UDP。テストに応じて本文長とUDP長を合わせ、ポートを切り替える。
        byte[] header = Convert.FromHexString("00000000000000000000000008004500001C0000000040110000C0000201C000020204D2162E00080000");
        header[29] = sourceHost;
        header[33] = destinationHost;
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(36), destinationPort);
        payloads ??= [[0x41], [0x42]];
        for (int index = 0; index < payloads.Length; index++)
        {
            byte[] payload = payloads[index];
            byte[] frame = [.. header, .. payload];
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(16), (ushort)(28 + payload.Length));
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(38), (ushort)(8 + payload.Length));
            int padding = (4 - frame.Length % 4) % 4;
            int blockSize = 32 + frame.Length + padding;
            output.Write(6);
            output.Write(blockSize);
            output.Write(0);
            output.Write(0);
            output.Write(packetTimeMicros?[index] ?? (1000 + index * 1000));
            output.Write(frame.Length);
            output.Write(frame.Length);
            output.Write(frame);
            output.Write(new byte[padding]);
            output.Write(blockSize);
            if (reverseSecond)
            {
                for (int i = 0; i < 4; i++) (header[26 + i], header[30 + i]) = (header[30 + i], header[26 + i]);
                for (int i = 0; i < 2; i++) (header[34 + i], header[36 + i]) = (header[36 + i], header[34 + i]);
            }
            else header[37]++;
        }
    }
}
#endif
