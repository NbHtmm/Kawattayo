#if KAWATTAYO_SMOKE
using Avalonia.Controls;
using Avalonia.Automation;
using Avalonia.Interactivity;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using System.Net;
using System.Net.Sockets;

namespace ShareFileWatch;

internal sealed partial class CommunicationMapWindow
{
    /// @brief 記録を開く→箱を選ぶ→受信例からルール作成→実通信→マップで識別→停止。
    private async Task VerifyMockWorkflowForSmoke(string directory)
    {
        string root = Directory.CreateDirectory(Path.Combine(directory, "mock-fixtures")).FullName;
        byte[] request = Convert.FromHexString("283412420007A34D4880800000000001400CE6B8A9E5BAA6E4B88AE69887");
        byte[] reply = Convert.FromHexString("24351243000700804D4880");
        WriteReplayFixture(Path.Combine(root, "device-A.pcapng"), reverseSecond: true, payloads: [request, reply]);
        WriteReplayFixture(Path.Combine(root, "device-B.pcapng"), payloads: [request], packetTimeMicros: [3000],
            sourceHost: 3, destinationPort: 5679);
        string definitions = Directory.CreateDirectory(Path.Combine(root, "definitions")).FullName;
        File.WriteAllText(Path.Combine(definitions, "equipment.tlcapture.json"), EquipmentMessageDefinitions);
        CheckCaptureSmoke(await _packetReplay.OpenSupport(MapReplaySupportImport.Discover([root])), "模擬用の pcapng を開けません。");
        await _packetReplay.ReloadMessages(definitions);
        _packetReplay.Pause();
        SetReplayVisible(true);
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
        var liveSnapshot = _snapshot;
        string? search = _search.Text;
        try
        {
            var boxes = _canvas.Children.OfType<Button>().ToArray();
            var box = boxes.SingleOrDefault(button => AutomationProperties.GetName(button) == "192.0.2.2")
                ?? throw new InvalidOperationException("模擬に使う再生の宛先が表示されません: " +
                    string.Join(", ", boxes.Select(AutomationProperties.GetName)));
            box.RaiseEvent(new ContextRequestedEventArgs { RoutedEvent = Control.ContextRequestedEvent });
            var menu = _nodeGroupMenu ?? throw new InvalidOperationException("記録の箱の右クリックメニューが開きません。");
            var create = menu.Items.OfType<MenuItem>().Single(item =>
                AutomationProperties.GetAutomationId(item) == "MapContextCreateMock");
            CheckCaptureSmoke(create.IsEnabled, "記録の宛先の箱から模擬を作成できません。");
            menu.Close();
            create.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await WaitForReplayDockVisual("MapMockIncoming");
            CheckCaptureSmoke(_packetReplay.PaneDock.IsShown(MockPane) &&
                _packetReplay.PaneDock.IsShown("Graph") && _graphPane.IsEffectivelyVisible,
                "模擬パネルを開くと再生の通信図が隠れます。");
            var examples = FindMockControl<ListBox>("MapMockIncoming");
            CheckCaptureSmoke(examples.Items.Count == 2 && FindMockControl<SelectableTextBlock>("MapMockPreview").Text!
                .Contains("設備状態レポート", StringComparison.Ordinal), "同じ名前の2受信例がまとまりません。");
            await MockScreenshot(directory, "01-mock-observed.png");

            int first = UnusedMockPort("UDP", IPAddress.Loopback);
            var secondAddress = IPAddress.IPv6Loopback;
            int second = UnusedMockPort("UDP", secondAddress);
            int tcp = UnusedMockPort("TCP", IPAddress.Loopback);
            FindMockControl<TextBox>("MapMockName").Text = "設備コントローラ";
            FindMockControl<TextBox>("MapMockPort0").Text = first.ToString();
            _packetReplay.PaneDock.SetShown(MockPane, false);
            CheckCaptureSmoke(_graphPane.IsEffectivelyVisible, "模擬パネルを閉じると通信図が隠れます。");
            OpenMockPane();
            await WaitForReplayDockVisual("MapMockPort0");
            CheckCaptureSmoke(FindMockControl<TextBox>("MapMockPort0").Text == first.ToString(),
                "閉じて開き直すと編集中の模擬ポートが失われます。");
            FindMockControl<TextBox>("MapMockAddress1").Text = secondAddress.ToString();
            FindMockControl<TextBox>("MapMockPort1").Text = second.ToString();
            ClickMock("MapMockAddTcp");
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
            FindMockControl<TextBox>("MapMockPort2").Text = tcp.ToString();
            FindMockControl<TextBox>("MapMockFrame2").Text = request.Length.ToString();
            ClickMock("MapMockUseRequest");
            var candidates = FindMockControl<ComboBox>("MapMockReplies");
            CheckCaptureSmoke(candidates.Items.Count == 1, "逆方向の返信候補を取得できません。");
            candidates.SelectedIndex = 0;
            CheckCaptureSmoke(string.IsNullOrEmpty(FindMockControl<TextBox>("MapMockReply").Text),
                "候補を表示しただけで応答欄が変更されました。");
            ClickMock("MapMockUseReply");
            FindMockControl<TextBox>("MapMockNextState").Text = "2回目";
            ClickMock("MapMockAddRule");
            FindMockControl<TextBox>("MapMockState").Text = "2回目";
            FindMockControl<TextBox>("MapMockReply").Text = "EE";
            ClickMock("MapMockAddRule");
            CheckCaptureSmoke(FindMockControl<ListBox>("MapMockRules").Items.Count == 2, "状態遷移を作成できません。");

            await MockScreenshot(directory, "02-mock-rules.png");
            using var b = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            FindMockControl<ComboBox>("MapMockScope").SelectedIndex = 3;
            FindMockControl<ComboBox>("MapMockRulePort").SelectedIndex = 0;
            FindMockControl<TextBox>("MapMockPeerAddress").Text = "127.0.0.1";
            FindMockControl<TextBox>("MapMockPeerPort").Text = ((IPEndPoint)b.Client.LocalEndPoint!).Port.ToString();
            FindMockControl<TextBox>("MapMockState").Text = MapMockRules.Initial;
            FindMockControl<TextBox>("MapMockReply").Text = "CD";
            ClickMock("MapMockAddRule");
            CheckCaptureSmoke(FindMockControl<ListBox>("MapMockRules").Items.Count == 3, "相手別の優先ルールを登録できません。");
            await MockScreenshot(directory, "03-mock-peer-rule.png");
            ClickMock("MapMockStart");
            await WaitMockCondition(() => _mockEditor!.Pid is not null, "模擬を起動できません。");
            int pid = _mockEditor!.Pid!.Value;

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));
            using var a = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            using var c = new UdpClient(new IPEndPoint(secondAddress, 0));
            var firstTarget = new IPEndPoint(IPAddress.Loopback, first);
            await VerifyMockUdp(a, firstTarget, request, reply, timeout.Token);
            await VerifyMockUdp(a, firstTarget, request, [0xEE], timeout.Token);
            await VerifyMockUdp(b, firstTarget, request, [0xCD], timeout.Token);
            using var d = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            await VerifyMockUdp(d, firstTarget, request, reply, timeout.Token);
            await VerifyMockUdp(c, new(secondAddress, second), request, reply, timeout.Token);
            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, tcp, timeout.Token);
            var stream = client.GetStream();
            await stream.WriteAsync(request.AsMemory(0, 2), timeout.Token);
            await stream.WriteAsync(request.AsMemory(2), timeout.Token);
            var received = new byte[reply.Length];
            await stream.ReadExactlyAsync(received, timeout.Token);
            CheckCaptureSmoke(received.SequenceEqual(reply), "TCP 分割送信を受信した接続に返信しません。");

            _packetReplay.PaneDock.SetShown(MockPane, false);
            CheckCaptureSmoke(_mockEditor.Pid == pid, "模擬パネルを閉じると稼働中の模擬が止まります。");
            SetReplayVisible(false);
            _groups.SelectedIndex = 0;
            await Refresh();
            await WaitMockCondition(() => _graph?.Nodes.Any(node => node.Process?.Pid == pid) == true,
                "実 OS 観測の図に模擬プロセスが表示されません。");
            CheckCaptureSmoke(_canvas.Children.OfType<Button>().Any(button =>
                (AutomationProperties.GetName(button) ?? "").Contains($"PID {pid} / 模擬", StringComparison.Ordinal)),
                "PIDと開始時刻が一致した模擬の箱を区別できません。");
            // 証跡に他の利用中のプロセスやゲートウェイを含めない。
            _search.Text = pid.ToString();
            _gateways.Text = "";
            FitMap();
            await MockScreenshot(directory, "04-mock-live.png");
            OpenMockPane();
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
            CheckCaptureSmoke(_livePaneDock.IsShown(MockPane) && _graphPane.IsEffectivelyVisible &&
                FindMockControl<TextBox>("MapMockPort0").Text == first.ToString(),
                "ライブと再生で同じ通信模擬を引き継げません。");
            ClickMock("MapMockStop");
            CheckCaptureSmoke(_mockEditor.Pid is null, "模擬の停止が反映されません。");
            using var probe = new UdpClient(firstTarget);
        }
        finally
        {
            SetReplayVisible(false);
            _livePaneDock.SetShown(MockPane, false);
            _packetReplay.PaneDock.SetShown(MockPane, false);
            // Dock の分割が閉じた後は、ライブの通信図が再びウィンドウに載ってから座標を使う。
            for (int attempt = 0; attempt < 60 && TopLevel.GetTopLevel(_canvas) != this; attempt++)
            {
                await Task.Delay(25);
            }
            CheckCaptureSmoke(TopLevel.GetTopLevel(_canvas) == this && _canvas.IsEffectivelyVisible,
                "模擬パネルを閉じた後にライブの図が復元されません。");
            _snapshot = liveSnapshot;
            _search.Text = search;
            FillProcesses();
            Render(true, reset: true);
        }
    }

    private static int UnusedMockPort(string protocol, IPAddress address)
    {
        using var socket = new Socket(address.AddressFamily, protocol == "TCP" ? SocketType.Stream : SocketType.Dgram,
            protocol == "TCP" ? ProtocolType.Tcp : ProtocolType.Udp);
        socket.Bind(new IPEndPoint(address, 0));
        return ((IPEndPoint)socket.LocalEndPoint!).Port;
    }

    private static async Task VerifyMockUdp(UdpClient client, IPEndPoint target, byte[] request, byte[] expected, CancellationToken token)
    {
        await client.SendAsync(request, target, token);
        var response = await client.ReceiveAsync(token);
        CheckCaptureSmoke(response.RemoteEndPoint.Equals(target) && response.Buffer.SequenceEqual(expected),
            "同一要求に対する送信元・受信口別の UDP 応答が一致しません。");
    }

    private async Task WaitMockCondition(Func<bool> condition, string error)
    {
        for (int i = 0; i < 100 && !condition(); i++)
        {
            await Task.Delay(100);
        }
        CheckCaptureSmoke(condition(), error + " " + FindMockControl<TextBlock>("MapMockStatus").Text);
    }

    private T FindMockControl<T>(string id) where T : Control =>
        _mockEditor!.Body.GetVisualDescendants().OfType<T>().Single(c => AutomationProperties.GetAutomationId(c) == id);

    private void ClickMock(string id) => ClickMockControl(FindMockControl<Button>(id));
    private static void ClickMockControl(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private async Task MockScreenshot(string directory, string name)
    {
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
        SaveReplayScreenshot((Control)Content!, directory, name);
    }
}
#endif
