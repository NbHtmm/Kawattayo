#if KAWATTAYO_SMOKE
using System.Net;
using System.Net.Sockets;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Controls.Shapes;
using Avalonia.Styling;
using Avalonia.Threading;

namespace ShareFileWatch;

internal sealed partial class CommunicationMapWindow
{
    /// @brief 実ループバックの未接続ポートを折りたたみ、接続が生じたらピンと線が現れることを確認する。
    internal async Task VerifyDensePinsForSmoke(int pid, DenseMapListeners listeners, string screenshot)
    {
        int[] listenerPorts = listeners.Ports;
        _timer.Stop();
        var graph = _graph ?? throw new InvalidOperationException("通信マップを描画できませんでした。");
        var node = graph.Nodes.Single(n => n.Process?.Pid == pid);
        await VerifySelfSummaryForSmoke(node);
        VerifyLiveCounts(node, listenerPorts.Length, listeners.UdpCount);
        using var client = new TcpClient();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await client.ConnectAsync(IPAddress.Loopback, listenerPorts[0], stop.Token);
        using var peer = await listeners.FirstTcp.AcceptTcpClientAsync(stop.Token);
        await client.GetStream().WriteAsync(new byte[] { 42 }, stop.Token);
        byte[] data = new byte[1];
        await peer.GetStream().ReadExactlyAsync(data, stop.Token);
        await Refresh();
        node = _graph!.Nodes.Single(n => n.Process?.Pid == pid);
        VerifyLiveCounts(node, listenerPorts.Length - 1, listeners.UdpCount);
        await VerifyProcessPeerForSmoke(pid, listeners, stop.Token);
        string connected = CommunicationMap.PinKey("TCP", new(IPAddress.Loopback, listenerPorts[0]));
        if (_lastDrawing!.Boxes[node.Key].Pins.ContainsKey(connected) ||
            !MapPortPresentation.Create(_graph!, _bundles).SelfOnly(node.Key).Any(pin => pin.Key == connected))
        {
            throw new InvalidOperationException("自己接続したTCP待受が「自己通信のみ」に移動しません。");
        }

        void VerifyLiveCounts(MapNode owner, int tcp, int udp)
        {
            var idle = MapPortPresentation.Create(_graph!, _bundles).Inactive(owner.Key).ToArray();
            if (idle.Count(pin => pin.Protocol == "TCP" && listenerPorts.Contains(pin.Endpoint.Port)) != tcp ||
                idle.Count(pin => pin.Protocol == "UDP" && listeners.UdpPorts.Contains(pin.Endpoint.Port)) != udp ||
                idle.Any(pin => _lastDrawing!.Boxes[owner.Key].Pins.ContainsKey(pin.Key)))
                throw new InvalidOperationException("実ソケットのTCP/UDP集計とピン表示が一致しません。");
        }


        // 保存する画面は架空のプロセスと予約済みアドレスだけで描画する。
        _timer.Stop();
        RequestedThemeVariant = ThemeVariant.Dark;
        _preferences.Display = _preferences.Display with { PreferStraightLinks = false };
        MapProcess[] demo = [
            new(4100, "DataServer.exe", @"C:\Demo\DataServer.exe", 1),
            new(4200, "Controller.exe", @"C:\Demo\Controller.exe", 2),
            new(4300, "Dashboard.exe", @"C:\Demo\Dashboard.exe", 3),
            new(4400, "LogViewer.exe", @"C:\Demo\LogViewer.exe", 4)];
        var local = IPAddress.Loopback;
        var outside = IPAddress.Parse("192.0.2.25");
        MapSocket[] sockets = [
            .. Enumerable.Range(7400, 34).Select(port => new MapSocket(4100, "TCP", new(local, port), null, 2)),
            .. Enumerable.Range(8000, 48).Select(port => new MapSocket(4100, "UDP", new(IPAddress.Any, port), null, 0)),
            new(4200, "UDP", new(local, 8900), null, 0),
            new(4100, "TCP", new(local, 7400), new(local, 7800), 5),
            new(4200, "TCP", new(local, 7800), new(local, 7400), 5),
            new(4100, "TCP", new(local, 7408), new(local, 7900), 5),
            new(4300, "TCP", new(local, 7900), new(local, 7408), 5),
            new(4200, "TCP", new(local, 7810), new(outside, 443), 5),
            new(4200, "TCP", new(local, 7811), new(outside, 80), 5),
            new(4400, "TCP", new(local, 7901), null, 2)];
        _snapshot = new(DateTimeOffset.Now, sockets, demo.ToDictionary(process => process.Pid), [], false)
        {
            LocalAddresses = new HashSet<IPAddress> { local, IPAddress.Parse("192.0.2.10") }
        };
        const string group = "可変ボックスの例";
        _preferences.Groups[group] = demo.Select(process => process.Path!).ToArray();
        ReloadGroups(group);
        FillProcesses();
        Render(true, reset: true);
        Select(demo[0].Key);
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
        FitMap();
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
        var content = (Control)Content!;
        using var image = new RenderTargetBitmap(new PixelSize((int)Math.Ceiling(content.Bounds.Width),
            (int)Math.Ceiling(content.Bounds.Height)));
        image.Render(content);
        image.Save(screenshot, PngBitmapEncoderOptions.Default);
        await VerifyPinAndProcessCaptureForSmoke(demo[0], new(local, 7400));
        await VerifyUdpActivationForSmoke(demo[0], demo[1], local,
            System.IO.Path.Combine(System.IO.Path.GetDirectoryName(screenshot)!, "communication-map-udp-active.png"));
        SetZoom(1);
        await VerifySetLayoutForSmoke(demo, group, System.IO.Path.Combine(System.IO.Path.GetDirectoryName(screenshot)!, "map-set-layout.png"));
        VerifySameExecutableSlotsForSmoke(demo[1], group);
        await VerifyMovableMapPeersForSmoke(demo[0], group);
        await VerifyCrossingForSmoke(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(screenshot)!, "map-wire-crossing.png"));
        await VerifyRoutingMatrixForSmoke(System.IO.Path.GetDirectoryName(screenshot)!);
        await VerifyCaptureReplayEntryPointsForSmoke(System.IO.Path.GetDirectoryName(screenshot)!);


        // メニューのフォーカスが他の描画・入力試験に影響しないよう、最後に検証する。
        await VerifyBoxGroupMenuForSmoke(demo[0], demo[1]);
        await VerifyMockWorkflowForSmoke(System.IO.Path.GetDirectoryName(screenshot)!);
        await VerifyLiveBoxGroupDragForSmoke();
    }

    private async Task VerifyProcessPeerForSmoke(int pid, DenseMapListeners listeners, CancellationToken stop)
    {
        var ports = new[] { listeners.Ports[1], listeners.Ports[2], listeners.UdpPorts[0] };
        var start = new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!)
            { UseShellExecute = false, CreateNoWindow = true };
        start.ArgumentList.Add("--map-smoke-peer");
        foreach (int port in ports) start.ArgumentList.Add(port.ToString(System.Globalization.CultureInfo.InvariantCulture));
        using var process = System.Diagnostics.Process.Start(start) ?? throw new InvalidOperationException("試験の別プロセスを起動できません。");
        try
        {
            using var first = await listeners.AcceptTcp(1, stop);
            using var second = await listeners.AcceptTcp(2, stop);
            var udp = await listeners.ReceiveUdp(stop);
            byte[] bytes = new byte[1];
            foreach (var connection in new[] { first, second })
            {
                await connection.GetStream().ReadExactlyAsync(bytes, stop);
                if (bytes[0] != 42) throw new InvalidOperationException("別プロセスからのTCPデータが異なります。");
            }
            if (!udp.Buffer.SequenceEqual(new byte[] { 43 }))
                throw new InvalidOperationException("別プロセスからのUDPデータが異なります。");
            await Refresh();
            var owner = _graph!.Nodes.Single(n => n.Process?.Pid == pid);
            var other = _graph.Nodes.Single(n => n.Process?.Pid == process.Id);
            if (_graph.Edges.Count(e => e.Protocol == "TCP" &&
                (e.LeftNode == owner.Key && e.RightNode == other.Key ||
                 e.RightNode == owner.Key && e.LeftNode == other.Key)) != 2)
                throw new InvalidOperationException("別プロセスとの2本の実TCP接続が描画されません。");
            await first.GetStream().WriteAsync(new byte[] { 44 }, stop);
            await process.WaitForExitAsync(stop);
            if (process.ExitCode != 0) throw new InvalidOperationException("試験の別プロセスがTCP応答を確認できません。");
        }
        finally
        {
            if (!process.HasExited) process.Kill();
        }
    }

    private async Task VerifyUdpActivationForSmoke(MapProcess server, MapProcess client, IPAddress ip, string screenshot)
    {
        var target = new IPEndPoint(ip, 8000);
        var source = new IPEndPoint(ip, 8900);
        var time = DateTimeOffset.UtcNow;
        var tick = new MapTraffic(time, client.Pid, "UDP", source, target, true, 1);
        var reply = new MapTraffic(time, server.Pid, "UDP", target, source, true, 1);
        var key = CommunicationMap.PinKey("UDP", target);
        var previous = _recentTraffic.ToArray();
        try
        {
            _recentTraffic.AddRange([tick, reply]);
            Render();
            var graph = _graph!;
            var edge = graph.Edges.Single(e => e.Protocol == "UDP");
            if (edge.Data != (MapDataDirection.ToLeft | MapDataDirection.ToRight) ||
                !_lastDrawing!.Boxes[server.Key].Pins.ContainsKey(key) || !_displayRoutes.ContainsKey(edge.Key) ||
                MapPortPresentation.Create(graph, _bundles).Inactive(server.Key).Count(p => p.Protocol == "UDP") != 47)
                throw new InvalidOperationException("UDP観測後の双方向線と件数が一致しません。");
            Select(edge.Key);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
            var content = (Control)Content!;
            using var image = new RenderTargetBitmap(new PixelSize((int)Math.Ceiling(content.Bounds.Width),
                (int)Math.Ceiling(content.Bounds.Height)));
            image.Render(content);
            image.Save(screenshot, PngBitmapEncoderOptions.Default);
        }
        finally
        {
            _recentTraffic.Clear(); _recentTraffic.AddRange(previous);
            if (SelectedGroup is { } group) _linkHistory.ClearScopes(SetHistoryKey(group));
            Render(true);
        }
    }

    private async Task VerifyBoxGroupMenuForSmoke(MapProcess peer, MapProcess focus)
    {
        const string group = "右クリック追加の試験";
        var local = IPAddress.Loopback;
        var remote = IPAddress.Parse("192.0.2.25");
        MapSocket[] sockets = [
            new(focus.Pid, "TCP", new(local, 7800), new(local, 7400), 5),
            new(peer.Pid, "TCP", new(local, 7400), new(local, 7800), 5),
            new(focus.Pid, "TCP", new(local, 7810), new(remote, 443), 5)];
        _preferences.Groups[group] = [focus.Path!];
        _snapshot = new(DateTimeOffset.Now, sockets, new Dictionary<int, MapProcess>
        {
            [peer.Pid] = peer, [focus.Pid] = focus
        }, [], false);
        _externalToggle.IsChecked = true;
        ReloadGroups(group);
        FillProcesses();
        Render(true, reset: true);
        var host = _graph!.Nodes.Single(IsExternal);

        await VerifyAdd(NodeDisplayName(host), host.Key);
        await VerifyAdd($"{peer.Name} / PID {peer.Pid}", peer.Path!);

        async Task VerifyAdd(string name, string key)
        {
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
            var menu = OpenMenu(name);
            var add = menu.Items.OfType<MenuItem>().Single(item => AutomationProperties.GetAutomationId(item) == "MapContextDisplaySet");
            if (add is not { IsEnabled: true, Header: "表示セットに追加" })
                throw new InvalidOperationException("ボックスの右クリックメニューから追加できません。");
            Render(true);
            if (!menu.IsOpen)
                throw new InvalidOperationException("通信マップ更新で右クリックメニューが閉じられました。");
            add.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            menu.Close();
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
            if (!CommunicationMapSettings.Load(OrganizationPath).Groups[group].Contains(key))
                throw new InvalidOperationException("右クリックで追加したボックスが保存されません。");
            var registered = OpenMenu(name);
            if (!registered.Items.OfType<MenuItem>().Any(item =>
                AutomationProperties.GetAutomationId(item) == "MapContextDisplaySet" &&
                item is { IsEnabled: true, Header: "表示セットから外す" }))
                throw new InvalidOperationException("登録済みボックスにセットから外す操作が表示されません。");
            registered.Close();
        }

        ContextMenu OpenMenu(string name)
        {
            var box = _canvas.Children.OfType<Button>().Single(b => AutomationProperties.GetName(b) == name);
            box.RaiseEvent(new ContextRequestedEventArgs { RoutedEvent = Control.ContextRequestedEvent });
            return _nodeGroupMenu is { IsOpen: true } menu ? menu
                : throw new InvalidOperationException("ボックスの右クリックメニューが開きません。");
        }
    }

    private async Task VerifySelfSummaryForSmoke(MapNode node)
    {
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
        var ports = MapPortPresentation.Create(_graph!, _bundles).SelfOnly(node.Key).ToArray();
        if (ports.Length == 0 || ports.Any(pin => _lastDrawing!.Boxes[node.Key].Pins.ContainsKey(pin.Key)))
        {
            throw new InvalidOperationException("自己通信専用ポートが箱の外にピンとして残っています。");
        }
        var box = _canvas.Children.OfType<Button>().Single(b => AutomationProperties.GetName(b) == $"{node.Name} / PID {node.Process!.Pid}");
        if (box.Content is not StackPanel stack || !stack.Children.OfType<TextBlock>()
                .Any(text => AutomationProperties.GetAutomationId(text) == "MapSelfPortSummary"))
        {
            throw new InvalidOperationException("箱に自己通信ポート数が表示されません。");
        }
        Select(node.Key);
        var group = _details.Children.OfType<Expander>().Single(e => Equals(e.Header, $"自己通信のみ ({ports.Length})"));
        group.IsExpanded = true;
        var pin = ((StackPanel)group.Content!).Children.OfType<Button>().First();
        pin.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        if (!_details.Children.OfType<Button>().Any(b => Equals(AutomationProperties.GetAutomationId(b), "MapCaptureSelectedPin")) ||
            _selected != PinSelection(node, ports.OrderBy(p => p.Protocol).ThenBy(p => p.Endpoint.Port).First()))
        {
            throw new InvalidOperationException("集約された端点の詳細を確認できません。");
        }
    }

    /// @brief 保存操作の中核を実画面で呼び、セット切替・未検出・配線集約・ズームをまとめて確認する。
    private async Task VerifySetLayoutForSmoke(MapProcess[] demo, string group, string screenshot)
    {
        var snapshot = _snapshot!;
        var controller = demo[1];
        var moved = new MapPoint(210, 175);
        var original = _lastDrawing!.Boxes[controller.Key];
        var node = _canvas.Children.OfType<Button>().Single(b => AutomationProperties.GetName(b) == "Controller.exe / PID 4200");
        DragForSmoke(node, new(original.X + 20, original.Y + 20), new(moved.X + 20, moved.Y + 20));
        var beforeBoundary = _lastDrawing!;
        int boundary = beforeBoundary.ExternalZoneStart;
        var grip = _boundaryGrip!;
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
        if (grip.Bounds.Height < 150)
            throw new InvalidOperationException("境界線にドラッグ領域がありません。");
        var hitPoint = new Point(grip.Bounds.Width / 2, 160);
        for (int attempt = 0; attempt < 30; attempt++)
        {
            var pointer = this.PointToClient(grip.PointToScreen(hitPoint));
            if (ReferenceEquals(this.InputHitTest(pointer), grip)) break;
            if (attempt == 29) throw new InvalidOperationException("図中の境界線がポインター入力を受け取りません。");
            await Task.Delay(35);
        }
        // ヘッダーではなく図の中央の境界からドラッグする。
        int targetBoundary = boundary + 80;
        await VerifyBoundaryPreviewForSmoke(grip, beforeBoundary, targetBoundary);
        var afterBoundary = _lastDrawing!;
        var beforeResize = afterBoundary.Boxes[controller.Key];
        var initial = beforeBoundary.Boxes[controller.Key];
        string external = beforeBoundary.Boxes.Keys.Single(k => k.StartsWith("remote:", StringComparison.Ordinal));
        int shift = (int)Math.Round((targetBoundary - boundary) / 2.0);
        if (afterBoundary.ExternalZoneStart != targetBoundary || beforeResize.X - initial.X != shift || beforeResize.Y != initial.Y ||
            afterBoundary.Boxes[external].X - beforeBoundary.Boxes[external].X != targetBoundary - boundary ||
            beforeBoundary.Boxes.Where(pair => pair.Key != external).Any(pair =>
                afterBoundary.Boxes[pair.Key].X - pair.Value.X != shift || afterBoundary.Boxes[pair.Key].Y != pair.Value.Y))
            throw new InvalidOperationException("境界線の中央のドラッグに内外の箱が追従しません。");
        var resizeGrip = _canvas.Children.OfType<Border>().Single(b => AutomationProperties.GetName(b) == "箱のサイズ変更: Controller.exe");
        var corner = new Point(beforeResize.X + beforeResize.Width - 10, beforeResize.Y + beforeResize.Height - 10);
        DragForSmoke(resizeGrip, corner, corner + new Vector(36, 24));
        _preferences = CommunicationMapSettings.Load(OrganizationPath);

        ReloadGroups(null);
        ReloadGroups(group);
        _snapshot = snapshot with { Processes = snapshot.Processes.Where(p => p.Key != demo[3].Pid).ToDictionary(),
            Sockets = snapshot.Sockets.Where(s => s.Pid != demo[3].Pid).ToArray() };
        FillProcesses();
        _preferences.Display = _preferences.Display with { BundleByAddress = true };
        Render(true, reset: true);
        var drawing = _lastDrawing!;
        var box = drawing.Boxes[controller.Key];
        if (box.X != beforeResize.X || box.Y != beforeResize.Y || drawing.ExternalZoneStart != targetBoundary)
            throw new InvalidOperationException("保存したセットの座標または境界が復元されません。");
        if (box.Width != beforeResize.Width + 36 || box.Height != beforeResize.Height + 24)
            throw new InvalidOperationException("箱のサイズがドラッグ後に保存・復元されません。");
        if (!_graph!.Nodes.Any(n => n.MissingPath == demo[3].Path) ||
            !_canvas.Children.OfType<Button>().Any(b => AutomationProperties.GetName(b)?.Contains("未検出") == true))
            throw new InvalidOperationException("未検出の登録済みEXEが表示されません。");
        var bundle = _graph.Edges.Single(e => _bundles.Members(e).Count == 2);
        if (!drawing.Routes.TryGetValue(bundle.Key, out var route) || route[0] != box.Pins[bundle.LeftPin].Point)
            throw new InvalidOperationException("集約した通信線が移動後のピンに接続されません。");
        Select(bundle.Key);
        await VerifyCaptureDialogForSmoke(bundle.Key);
        var wheelTarget = _canvas.Children.OfType<Button>().Single(b => AutomationProperties.GetName(b) == "Controller.exe / PID 4200");
        VerifyWheelZoomForSmoke(wheelTarget);
        await VerifyMapHitTargetsForSmoke();
        SetZoom(.8);
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
        if (_zoomLabel.Text != "80%" || _zoomLayer.LayoutTransform is not Avalonia.Media.ScaleTransform { ScaleX: .8 })
            throw new InvalidOperationException("拡大縮小が図に反映されません。");
        var content = (Control)Content!;
        using var image = new RenderTargetBitmap(new PixelSize((int)Math.Ceiling(content.Bounds.Width),
            (int)Math.Ceiling(content.Bounds.Height)));
        image.Render(content);
        image.Save(screenshot, PngBitmapEncoderOptions.Default);
        SetZoom(1);
        _preferences.Display = _preferences.Display with { StraightOnly = true };
        Render(true);
        if (_displayRoutes.Values.Any(points => points.Length != 2))
            throw new InvalidOperationException("直線モードで配線が折れ曲がっています。");
        _preferences.Display = _preferences.Display with { StraightOnly = false };
    }

    private async Task VerifyPinAndProcessCaptureForSmoke(MapProcess process, IPEndPoint pinEndpoint)
    {
        Select(process.Key);
        var picker = _details.Children.OfType<ComboBox>().Single(c =>
            AutomationProperties.GetAutomationId(c) == "MapCaptureProcessAddress");
        if (!picker.Items.Cast<string>().ToHashSet().SetEquals(["127.0.0.1", "192.0.2.10"]))
            throw new InvalidOperationException("EXEのインスペクターに具体的なIPの選択肢が表示されません。");
        var capture = CaptureButton("MapCaptureSelectedProcess");
        if (capture.IsEnabled) throw new InvalidOperationException("IPを選択せずに取得できてしまいます。");
        picker.SelectedItem = "192.0.2.10";
        Render(true);
        capture = CaptureButton("MapCaptureSelectedProcess");
        if (!capture.IsEnabled) throw new InvalidOperationException("図の再描画で取得IPの選択が失われます。");
        await CheckDialog(capture, 48, "192.0.2.10:");

        var node = _graph!.Nodes.Single(n => n.Key == process.Key);
        var pin = node.Pins.Single(p => p.Endpoint.Equals(pinEndpoint) && p.Protocol == "TCP");
        Select(PinSelection(node, pin));
        await CheckDialog(CaptureButton("MapCaptureSelectedPin"), 1, "127.0.0.1:7400");

        Button CaptureButton(string id) => _details.Children.OfType<Button>().Single(button =>
            AutomationProperties.GetAutomationId(button) == id);

        async Task CheckDialog(Button button, int count, string expected)
        {
            button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            var desktop = Application.Current!.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime;
            var dialog = desktop!.Windows.Single(window => AutomationProperties.GetAutomationId(window) == "MapPacketCaptureWindow");
            try
            {
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
                var form = (StackPanel)((DockPanel)dialog.Content!).Children.OfType<ScrollViewer>().Single().Content!;
                var targets = (StackPanel)form.Children.OfType<ScrollViewer>().Single().Content!;
                var choices = targets.Children.OfType<CheckBox>().ToArray();
                if (choices.Length != count || choices.Any(box => !(box.Content?.ToString()?.Contains(expected, StringComparison.Ordinal) ?? false)))
                    throw new InvalidOperationException("選択したIP・ポート以外の取得対象が含まれています。");
                if (form.Children.OfType<Expander>().Any())
                    throw new InvalidOperationException("ピンまたはEXEで厳密な対象を指定したときに参考取得が表示されます。");
            }
            finally { dialog.Close(); }
        }
    }

    /// @brief Ctrl＋クリックで複数線を選び、集約内訳も含めた取得画面を確かめる。
    private async Task VerifyCaptureDialogForSmoke(string bundled)
    {
        var extra = _graph!.Edges.First(e => e.Key != bundled).Key;
        CtrlClick(extra);
        if (!_selectedLines.SetEquals([bundled, extra]))
            throw new InvalidOperationException("Ctrl＋クリックで通信線を追加できません。");
        CtrlClick(extra);
        if (_selected != bundled || _selectedLines.Contains(extra))
            throw new InvalidOperationException("Ctrl＋クリックで通信線を解除できません。");
        CtrlClick(extra);
        Render(true);
        if (!_selectedLines.SetEquals([bundled, extra]))
            throw new InvalidOperationException("再描画で選択した線が失われます。");
        var button = _details.Children.OfType<Button>().Single(b => AutomationProperties.GetAutomationId(b) == "MapCaptureSelectedLine");
        button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        var desktop = Application.Current!.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime;
        var dialog = desktop!.Windows.Single(w => AutomationProperties.GetAutomationId(w) == "MapPacketCaptureWindow");
        try
        {
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
            var form = (StackPanel)((DockPanel)dialog.Content!).Children.OfType<ScrollViewer>().Single().Content!;
            var targets = (StackPanel)form.Children.OfType<ScrollViewer>().Single().Content!;
            var choices = targets.Children.OfType<CheckBox>().ToArray();
            var values = choices.Select(c => c.Content?.ToString() ?? "").ToArray();
            if (values.Length != 3 || choices.Any(c => c.IsChecked != true) ||
                !values.Any(value => value.EndsWith(":443", StringComparison.Ordinal)) ||
                !values.Any(value => value.EndsWith(":80", StringComparison.Ordinal)))
                throw new InvalidOperationException("複数線と集約内訳をまとめて取得対象にできません。");
            foreach (var choice in choices) choice.IsChecked = false;
            if (form.Children.OfType<Button>().Single(b => Equals(b.Content, "Wiresharkでライブ取得を設定")).IsEnabled)
                throw new InvalidOperationException("取得対象なしでWiresharkを開始できてしまいます。");
        }
        finally { dialog.Close(); }
        Select(bundled);
        if (_selectedLines.Count != 0 || _selected != bundled)
            throw new InvalidOperationException("通常選択で複数選択が解除されません。");

        void CtrlClick(string key)
        {
            var hit = _edgeHits.First(pair => pair.Value == key).Key;
            var pointer = new Pointer(46, PointerType.Mouse, true);
            var pressed = new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed);
            hit.RaiseEvent(new PointerPressedEventArgs(hit, pointer, this, new Point(10, 10), 0, pressed, KeyModifiers.Control));
        }
    }

    /// @brief IP名をダイアログで保存し、同じIPの所有者不明ノードからも参照できることを確認する。
    private async Task VerifyIpNameForSmoke(string hostKey)
    {
        var rename = _details.Children.OfType<Button>().Single(b => AutomationProperties.GetAutomationId(b) == "MapRenameHost");
        rename.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
        var desktop = (Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)Application.Current!.ApplicationLifetime!;
        var dialog = desktop.Windows.Single(w => w.Title == "IP の表示名");
        var form = (StackPanel)dialog.Content!;
        form.Children.OfType<TextBox>().Single().Text = "試験用ホスト";
        ((StackPanel)form.Children[^1]).Children.OfType<Button>().Single(b => Equals(b.Content, "保存"))
            .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        var saved = CommunicationMapSettings.Load(OrganizationPath);
        string ip = hostKey["remote:".Length..];
        var unknown = new MapNode("unknown:" + ip, "所有者不明", null, []);
        if (saved.HostNames.GetValueOrDefault(hostKey) != "試験用ホスト" || NodeDisplayName(unknown) != "試験用ホスト")
        {
            throw new InvalidOperationException("IPの表示名が保存されないか、所有者不明の箱に反映されません。");
        }
    }

    private async Task VerifyMovableMapPeersForSmoke(MapProcess peer, string group)
    {
        var snapshot = _snapshot!;
        string host = _graph!.Nodes.Single(IsExternal).Key;
        Select(host);
        if (!_details.Children.OfType<Button>().Any(b => AutomationProperties.GetAutomationId(b) == "MapRenameHost"))
            throw new InvalidOperationException("外部ホストの名前を編集するボタンがありません。");
        await VerifyIpNameForSmoke(host);
        _preferences.Groups[group] = _preferences.Groups[group].Where(path => path != peer.Path).ToArray();
        Render(true, reset: true);
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);

        var outside = _lastDrawing!.Boxes[host];
        var hostButton = _canvas.Children.OfType<Button>().Single(b => AutomationProperties.GetName(b) == "試験用ホスト");
        var hostStart = new Point(outside.X + 20, outside.Y + 20);
        DragForSmoke(hostButton, hostStart, hostStart + new Vector(70, 230));
        var movedHost = _lastDrawing!.Boxes[host];
        if (movedHost.X != outside.X + 70 || movedHost.Y != outside.Y + 230)
            throw new InvalidOperationException("外部ホストがドロップした位置に移動しません。");

        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
        var box = _lastDrawing.Boxes[peer.Key];
        var button = _canvas.Children.OfType<Button>().Single(b => AutomationProperties.GetName(b) == $"{peer.Name} / PID {peer.Pid}");
        var start = new Point(box.X + 20, box.Y + 20);
        DragForSmoke(button, start, start + new Vector(0, 390));
        var movedPeer = _lastDrawing!.Boxes[peer.Key];
        if (movedPeer.Y < box.Y + 390)
            throw new InvalidOperationException("セット未登録の通信相手をドラッグできません。");

        Select(host);
        var add = _details.Children.OfType<Button>().Single(b => Equals(b.Content, "表示セットに追加"));
        add.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        _preferences = CommunicationMapSettings.Load(OrganizationPath);
        if (!_preferences.Groups[group].Contains(host) ||
            _preferences.SetLayouts[group].Positions.ContainsKey(MapSetLayout.Key(peer.Path!, 0)))
            throw new InvalidOperationException("セット外の配置が保存されたか、外部ホストの登録が保存されません。");
        ReloadGroups(null);
        ReloadGroups(group);
        Render(true, reset: true);
        if (_preferences.HostNames[host] != "試験用ホスト" ||
            _lastDrawing!.Boxes[host].X != movedHost.X || _lastDrawing.Boxes[host].Y != movedHost.Y ||
            _lastDrawing.Boxes[peer.Key].Y == movedPeer.Y)
            throw new InvalidOperationException("登録したホストの配置だけを復元できません。");

        _snapshot = snapshot with { Sockets = [], Processes = new Dictionary<int, MapProcess>() };
        FillProcesses();
        Render(true);
        if (_graph!.Nodes.Single(n => n.Key == host).MissingPath != host)
            throw new InvalidOperationException("通信がない登録済み外部ホストが未検出表示になりません。");
        Select(host);
        var remove = _details.Children.OfType<Button>().Single(b => Equals(b.Content, "表示セットから外す"));
        remove.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        if (_graph!.Nodes.Any(n => n.Key == host) || _preferences.SetLayouts[group].Positions.ContainsKey(host))
            throw new InvalidOperationException("登録を外した外部ホストまたは保存済みの配置が残っています。");
        _snapshot = snapshot;
        FillProcesses();
        Render(true, reset: true);
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);

        var baseDrawing = _lastDrawing!;
        var baseBox = baseDrawing.Boxes[peer.Key];
        var resize = _canvas.Children.OfType<Border>().Single(b => AutomationProperties.GetName(b) == $"箱のサイズ変更: {peer.Name}");
        if (Canvas.GetLeft(resize) + resize.Width > baseBox.X + baseBox.Width - 6 ||
            Canvas.GetTop(resize) + resize.Height > baseBox.Y + baseBox.Height - 6)
            throw new InvalidOperationException("箱のサイズ変更つまみがピンに重なっています。");
        var gripPoint = new Point(Canvas.GetLeft(resize) + 10, Canvas.GetTop(resize) + 10);
        int extraWidth = baseDrawing.ExternalZoneStart - baseBox.X - baseBox.Width + 80;
        var savedBoundary = CurrentSetLayout!.Boundary;
        DragForSmoke(resize, gripPoint, gripPoint + new Vector(extraWidth, 0));
        var expanded = _lastDrawing!.Boxes[peer.Key];
        if (expanded.X != baseBox.X || expanded.Width != baseBox.Width + extraWidth ||
            _lastDrawing.ExternalZoneStart <= baseDrawing.ExternalZoneStart || CurrentSetLayout!.Boundary != savedBoundary)
            throw new InvalidOperationException("未登録箱の拡大で箱の左端が動くか、境界幅を保存してしまいます。");
        Render(true, reset: true);
        if (_lastDrawing!.Boxes[peer.Key].Width != baseBox.Width)
            throw new InvalidOperationException("表示を切り替えても一時的な箱のサイズが残ります。");
    }

    private void VerifySameExecutableSlotsForSmoke(MapProcess first, string group)
    {
        var snapshot = _snapshot!;
        var originalLayout = _preferences.SetLayouts[group];
        var second = first with { Pid = first.Pid + 1, Started = first.Started + 1 };
        var firstSlot = MapSetLayout.Key(first.Path!, 0);
        var secondSlot = MapSetLayout.Key(first.Path!, 1);
        _preferences.SetLayouts[group] = new()
        {
            Boundary = 900,
            Positions = new(StringComparer.OrdinalIgnoreCase) { [firstSlot] = new(45, 500), [secondSlot] = new(390, 500) },
            Sizes = new(StringComparer.OrdinalIgnoreCase) { [firstSlot] = new(190, 65), [secondSlot] = new(240, 85) }
        };
        var processes = snapshot.Processes.ToDictionary();
        processes.Add(second.Pid, second);
        _snapshot = snapshot with { Processes = processes };
        Render(true, reset: true);
        var before = _lastDrawing!.Boxes[second.Key];

        ReloadGroups(null);
        processes = processes.Where(p => p.Key != first.Pid).ToDictionary();
        _snapshot = snapshot with { Processes = processes, Sockets = snapshot.Sockets.Where(s => s.Pid != first.Pid).ToArray() };
        Render(true);
        ReloadGroups(group);
        Render(true, reset: true);
        var after = _lastDrawing!.Boxes[second.Key];
        if ((before.X, before.Y, before.Width, before.Height) != (390, 500, 240, 85) ||
            (after.X, after.Y, after.Width, after.Height) != (before.X, before.Y, before.Width, before.Height))
            throw new InvalidOperationException("同じ EXE の先発が終了すると後発の配置またはサイズが変わります。");

        _preferences.SetLayouts[group] = originalLayout;
        _snapshot = snapshot;
        Render(true, reset: true);
    }

    /// @brief 描画済みの座標から、ウィンドウの実際のヒットテストを通して箱とハンドルを確認する。
    private async Task VerifyMapHitTargetsForSmoke()
    {
        var oldWidth = Width;
        var oldHeight = Height;
        const string name = "Controller.exe / PID 4200";
        var node = _canvas.Children.OfType<Button>().Single(b => AutomationProperties.GetName(b) == name);
        var grip = _canvas.Children.OfType<Border>().Single(b => AutomationProperties.GetName(b) == "箱のサイズ変更: Controller.exe");
        try
        {
            foreach (var (width, height, zoom) in new[] { (1300, 710, .55), (900, 565, 1.0), (900, 565, 1.65), (1310, 725, 2.2) })
            {
                Width = width;
                Height = height;
                SetZoom(zoom);
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
                node.BringIntoView();
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
                await VerifyTarget(node, new Point(20, 19));
                grip.BringIntoView();
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
                await VerifyTarget(grip, new Point(9, 9));
            }
        }
        finally
        {
            Width = oldWidth;
            Height = oldHeight;
            SetZoom(1);
            if (_mapViewport is { } view) view.Offset = default;
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
        }

        async Task VerifyTarget(Control control, Point inner)
        {
            // レンダラーへサイズ変更が届くのは、UI側のレイアウト更新より後になることがある。
            for (int attempt = 0; attempt < 30; attempt++)
            {
                var client = this.PointToClient(control.PointToScreen(inner));
                var actual = this.InputHitTest(client);
                var hit = actual as Visual;
                while (hit is not null && !ReferenceEquals(hit, control))
                    hit = Avalonia.VisualTree.VisualExtensions.GetVisualParent(hit);
                if (hit is not null) return;
                if (attempt == 29)
                    throw new InvalidOperationException(
                        $"ヒットテスト不一致: {AutomationProperties.GetName(control)}、{Width}×{Height}、{_zoom:P0}。" +
                        $"座標: {client}、ヒット先: {actual?.GetType().Name}、スクロール位置: {_mapViewport?.Offset}。");
                await Task.Delay(35);
            }
        }
    }
    /// @brief 図の背景や箱の上で Ctrl＋ホイールが効き、通常ホイールでは拡縮しないことを確認する。
    private void VerifyWheelZoomForSmoke(Control node)
    {
        SetZoom(1);
        var pointer = new Pointer(39, PointerType.Mouse, true);
        RaiseWheel(_canvas, KeyModifiers.None, 1);
        CheckZoom(1);
        RaiseWheel(node, KeyModifiers.Control, 1);
        CheckZoom(1.15);
        RaiseWheel(_canvas, KeyModifiers.Control, -1);
        CheckZoom(1);

        void RaiseWheel(Control target, KeyModifiers modifiers, int delta) =>
            target.RaiseEvent(new PointerWheelEventArgs(target, pointer, _canvas, new Point(50, 50), 0,
                new PointerPointProperties(), modifiers, new Vector(0, delta)));

        void CheckZoom(double scale)
        {
            if (_zoom != scale || _zoomLabel.Text != $"{scale:P0}" ||
                _zoomLayer.LayoutTransform is not Avalonia.Media.ScaleTransform transform || transform.ScaleX != scale)
                throw new InvalidOperationException("Ctrl＋ホイールの拡縮が通信マップに反映されません。");
        }
    }

    /// @brief 押したまま二度動かし、その間は図だけが更新されることを確かめる。
    private async Task VerifyBoundaryPreviewForSmoke(Border grip, MapDrawing before, int target)
    {
        int initial = before.ExternalZoneStart;
        int halfway = (initial + target) / 2;
        var start = _canvas.TranslatePoint(new Point(initial, 140), this)!.Value;
        var middle = _canvas.TranslatePoint(new Point(halfway, 140), this)!.Value;
        var finish = _canvas.TranslatePoint(new Point(target, 140), this)!.Value;
        var pointer = new Pointer(71, PointerType.Mouse, true);
        var pressed = new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed);
        string settingsPath = OrganizationPath ?? throw new InvalidOperationException("配置の試験設定がありません。");
        string originalSettings = File.ReadAllText(settingsPath);
        grip.RaiseEvent(new PointerPressedEventArgs(grip, pointer, this, start, 0, pressed, KeyModifiers.None));
        _canvas.RaiseEvent(new PointerEventArgs(PointerMovedEvent, _canvas, pointer, this, middle, 1, pressed, KeyModifiers.None));
        CheckBoundaryPreviewForSmoke(before, halfway, settingsPath, originalSettings);

        pointer.Capture(null);
        CheckCaptureSmoke(_lastDrawing?.ExternalZoneStart == initial && File.ReadAllText(settingsPath) == originalSettings,
            "境界のドラッグを中断しても元の配置に戻りません。");

        grip.RaiseEvent(new PointerPressedEventArgs(grip, pointer, this, start, 0, pressed, KeyModifiers.None));
        _canvas.RaiseEvent(new PointerEventArgs(PointerMovedEvent, _canvas, pointer, this, middle, 1, pressed, KeyModifiers.None));
        CheckBoundaryPreviewForSmoke(before, halfway, settingsPath, originalSettings);
        _canvas.RaiseEvent(new PointerEventArgs(PointerMovedEvent, _canvas, pointer, this, finish, 2, pressed, KeyModifiers.None));
        for (int attempt = 0; attempt < 50 && _lastDrawing?.ExternalZoneStart != target; attempt++)
        {
            await Task.Delay(20);
        }
        CheckBoundaryPreviewForSmoke(before, target, settingsPath, originalSettings);
        _canvas.RaiseEvent(new PointerReleasedEventArgs(_canvas, pointer, this, finish, 3,
            new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased), KeyModifiers.None, MouseButton.Left));
        CheckCaptureSmoke(pointer.Captured is null && CurrentSetLayout?.Boundary == target,
            "ドラッグ終了後に境界が確定しません。");
    }

    private void CheckBoundaryPreviewForSmoke(MapDrawing original, int boundary, string settingsPath, string originalSettings)
    {
        var showing = _lastDrawing!;
        int delta = boundary - original.ExternalZoneStart;
        CheckCaptureSmoke(showing.ExternalZoneStart == boundary && original.Boxes.All(pair =>
        {
            var box = showing.Boxes[pair.Key];
            return box.Y == pair.Value.Y && box.X - pair.Value.X ==
                (IsExternalKey(pair.Key) ? delta : (int)Math.Round(delta / 2.0));
        }), "マウスを押している間に、箱が元の相対位置を保って境界に追従しません。");
        CheckCaptureSmoke(original.Routes.Any(pair =>
            showing.Routes.TryGetValue(pair.Key, out var route) && !route.SequenceEqual(pair.Value)),
            "ドラッグ中の箱とピンに合わせて配線が更新されません。");
        CheckCaptureSmoke(File.ReadAllText(settingsPath) == originalSettings,
            "マウスを離す前に配置設定が書き換わりました。");
    }

    /// @brief ポインターイベントは通常と同じ経路に流し、OSのマウスポインターを操作しない。
    private void DragForSmoke(Control control, Point start, Point end, string? expectedEdge = null)
    {
        var pointer = new Pointer(38, PointerType.Mouse, true);
        var pressed = new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed);
        var rootStart = _canvas.TranslatePoint(start, this)!.Value;
        var rootEnd = _canvas.TranslatePoint(end, this)!.Value;
        control.RaiseEvent(new PointerPressedEventArgs(control, pointer, this, rootStart, 0, pressed, KeyModifiers.None));
        if (pointer.Captured != _canvas) throw new InvalidOperationException("ドラッグを開始できません。");
        if (expectedEdge is not null && _mapDrag?.BoundaryEdge != expectedEdge)
            throw new InvalidOperationException($"押下の線が不一致。開始座標: {_mapDrag?.Start}、線: {_mapDrag?.BoundaryEdge}。");
        _canvas.RaiseEvent(new PointerEventArgs(PointerMovedEvent, _canvas, pointer, this, rootEnd, 1, pressed, KeyModifiers.None));
        _canvas.RaiseEvent(new PointerReleasedEventArgs(_canvas, pointer, this, rootEnd, 2,
            new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased), KeyModifiers.None, MouseButton.Left));
        if (pointer.Captured is not null) throw new InvalidOperationException("ドラッグの終了でポインターが解放されません。");
    }

    /// @brief 自動配置とは独立した交差を実画面に描画し、表示と詳細用の経路を照合する。
    private async Task VerifyCrossingForSmoke(string screenshot)
    {
        MapNode[] nodes = [
            Node(4100, "Controller.exe", "TCP"),
            Node(4200, "DataServer.exe", "TCP"),
            Node(4300, "Telemetry.exe", "UDP"),
            Node(4400, "Logger.exe", "UDP")];
        MapEdge[] edges = [
            new("tcp-cross", nodes[0].Key, "port", nodes[1].Key, "port", MapServer.Unknown),
            new("udp-cross", nodes[2].Key, "port", nodes[3].Key, "port", MapServer.Unknown, "UDP") { IsIdle = true, IsHistorical = true }];
        _snapshot = new(DateTimeOffset.Now, [], nodes.Select(node => node.Process!).ToDictionary(process => process.Pid), [], false);
        ReloadGroups(null);
        FillProcesses();
        _graph = new(nodes, edges, 0);
        _selected = null;
        _details.Children.Clear();
        _mapCount.Text = "4 プロセス · 2 接続";
        var origin = new MapPoint(306, 166);
        var drawing = new MapDrawing(new Dictionary<string, MapBox>
        {
            [nodes[0].Key] = Box(25, 136, new(163, 166), MapPinSide.Right),
            [nodes[1].Key] = Box(444, 136, new(444, 166), MapPinSide.Left),
            [nodes[2].Key] = Box(237, 18, new(306, 78), MapPinSide.Bottom),
            [nodes[3].Key] = Box(237, 247, new(306, 247), MapPinSide.Top)
        }, new Dictionary<string, MapPoint[]>
        {
            [edges[0].Key] = [new(163, 166), new(444, 166)],
            [edges[1].Key] = [new(306, 78), new(306, 247)]
        }, 875, 350, 620);
        DrawMapDrawing(_graph, drawing);
        var idlePath = ToCanvasPoints(drawing.Routes[edges[1].Key]);
        if (!_canvas.Children.OfType<Polyline>().Any(line => !line.IsHitTestVisible &&
                line.Points.SequenceEqual(idlePath) && line.Stroke is Avalonia.Media.ISolidColorBrush gray &&
                MapBrush(Muted) is Avalonia.Media.ISolidColorBrush expected && gray.Color == expected.Color) ||
            _canvas.Children.OfType<Border>().Any(b => b.Child is TextBlock { Text: "TCP" or "UDP" }))
            throw new InvalidOperationException("休止中の線がラベルなしの灰色で表示されません。");
        var apex = new MapPoint(origin.X, origin.Y - 7);
        if (!_displayRoutes[edges[0].Key].Contains(apex) || _displayRoutes[edges[1].Key].Length != 2 ||
            !_canvas.Children.OfType<Polyline>().Any(line => line.StrokeThickness == 8 &&
                line.Points.Contains(new Point(apex.X, apex.Y))))
            throw new InvalidOperationException("交差のアーチが表示と詳細用の経路に反映されません。");

        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
        var content = (Control)Content!;
        using var image = new RenderTargetBitmap(new PixelSize((int)Math.Ceiling(content.Bounds.Width),
            (int)Math.Ceiling(content.Bounds.Height)));
        image.Render(content);
        image.Save(screenshot, PngBitmapEncoderOptions.Default);

        // TCP の水平線に境界線を重ね、クリック先が線になることを確かめる。
        int crossingX = 365;
        DrawMapDrawing(_graph, drawing with { ExternalZoneStart = crossingX });
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
        var grip = _boundaryGrip!;
        var crossing = new Point(crossingX + .5, origin.Y);
        for (int attempt = 0; ; attempt++)
        {
            var pointer = this.PointToClient(_canvas.PointToScreen(crossing));
            if (ReferenceEquals(this.InputHitTest(pointer), grip)) break;
            if (attempt == 29) throw new InvalidOperationException("交差する線の上に境界のドラッグ領域がありません。");
            await Task.Delay(35);
        }
        var previousBoundary = _preferences.MapBoundary;
        DragForSmoke(grip, crossing, crossing, edges[0].Key);
        if (_selected != edges[0].Key || _preferences.MapBoundary != previousBoundary)
            throw new InvalidOperationException($"境界上のクリックが不一致。選択: {_selected ?? "なし"}、境界: {_preferences.MapBoundary}。");

        static MapNode Node(int pid, string name, string protocol)
        {
            var process = new MapProcess(pid, name, null, 1);
            return new(process.Key, name, process, [new("port", new(IPAddress.Loopback, pid), protocol, "接続中")]);
        }

        static MapBox Box(int x, int y, MapPoint pin, MapPinSide side) =>
            new(x, y, 138, 60, new Dictionary<string, MapPinPlacement> { ["port"] = new(pin, side) });
    }
}

internal sealed class DenseMapListeners : IDisposable
{
    private readonly List<TcpListener> _listeners = [];
    private readonly List<UdpClient> _udp = [];
    internal TcpListener FirstTcp => _listeners[0];
    internal int UdpCount => _udp.Count;
    internal ValueTask<TcpClient> AcceptTcp(int i, CancellationToken stop) => _listeners[i].AcceptTcpClientAsync(stop);
    internal ValueTask<UdpReceiveResult> ReceiveUdp(CancellationToken stop) => _udp[0].ReceiveAsync(stop);

    internal static async Task<int> RunPeer(int firstPort, int secondPort, int udpPort)
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var first = new TcpClient();
        using var second = new TcpClient();
        using var udp = new UdpClient(AddressFamily.InterNetwork);
        await first.ConnectAsync(IPAddress.Loopback, firstPort, stop.Token);
        await second.ConnectAsync(IPAddress.Loopback, secondPort, stop.Token);
        foreach (var connection in new[] { first, second })
            await connection.GetStream().WriteAsync(new byte[] { 42 }, stop.Token);
        await udp.SendAsync(new byte[] { 43 }, new IPEndPoint(IPAddress.Loopback, udpPort), stop.Token);
        byte[] response = new byte[1];
        await first.GetStream().ReadExactlyAsync(response, stop.Token);
        return response[0] == 44 ? 0 : 1;
    }
    internal int[] UdpPorts => _udp.Select(client => ((IPEndPoint)client.Client.LocalEndPoint!).Port).ToArray();

    internal DenseMapListeners()
    {
        try
        {
            for (int i = 0; i < 32; i++)
            {
                var listener = new TcpListener(IPAddress.Loopback, 0);
                _listeners.Add(listener);
                listener.Start();
            }
            for (int i = 0; i < 48; i++) _udp.Add(new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)));
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    internal int[] Ports => _listeners.Select(listener => ((IPEndPoint)listener.LocalEndpoint).Port).ToArray();

    public void Dispose()
    {
        foreach (var listener in _listeners)
            listener.Dispose();
        foreach (var client in _udp)
            client.Dispose();
    }
}
#endif
