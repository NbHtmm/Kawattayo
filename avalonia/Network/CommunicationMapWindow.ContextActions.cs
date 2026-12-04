using System.ComponentModel;
using System.Net;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Input.Platform;
using Avalonia.Media;

namespace ShareFileWatch;

internal sealed partial class CommunicationMapWindow
{
    private void OpenBoxActions(Control anchor, MapNode node, string? member)
    {
        var items = new List<MenuItem>();
        // 右クリックした箱を直接使い、先に左クリックで選択する必要はない。
        if (CanMockNode(node))
        {
            items.Add(MapMenuItem("この箱から模擬を作る…", "MapContextCreateMock",
                () => CreateMockFromNode(node), !_mockEditor.Busy));
        }
        if (_showingReplay)
        {
            items.Add(MapMenuItem("シーケンス図を表示", "MapContextSequence",
                () => _packetReplay.ShowSequenceDiagram(NodeDisplayName(node), nodeKey: node.Key)));
        }
        if (HostNameKey(node) is { } key && IPAddress.TryParse(key.AsSpan("remote:".Length), out var ip))
        {
            items.Add(MapMenuAction("IP の表示名を変更…", "MapContextRenameIp", () => EditHostName(key), !_preferencesBlocked));
            AddAddressActions(items, ip);
        }
        if (!_showingReplay && node.Process is { Path.Length: > 0 } process && !node.Historical)
        {
            items.Add(MapMenuAction("EXE の表示名を変更…", "MapContextRenameProcess",
                () => EditProcessName(process), !_preferencesBlocked));
            items.Add(MapMenuAction("このEXEのパケット取得…", "MapContextCapture", () => PickProcessCaptureAddress(process),
                _captureStage == CaptureStage.Idle));
        }
        if (member is not null)
        {
            AddGroupMenuItem(items, member);
        }
        OpenMapMenu(anchor, items);
    }

    private void OpenPinActions(Control anchor, MapNode node, MapPin pin)
    {
        var items = new List<MenuItem>();
        if (_showingReplay)
        {
            items.Add(MapMenuItem("シーケンス図を表示", "MapContextSequence",
                () => _packetReplay.ShowSequenceDiagram(PinText(node, pin), nodeKey: node.Key, pinKey: pin.Key)));
        }
        AddAddressActions(items, pin.Endpoint.Address);
        if (PacketCaptureFlow.CreateEndpoint(pin.Endpoint, pin.Protocol) is { } target)
        {
            AddContextCapture(items, [target]);
        }
        // 表示できる既存コントロールだけを追加する。未指定IPの取得にはフォールバックしない。
        OpenMapMenu(anchor, items);
    }

    private void OpenLineActions(Control anchor, MapGraph graph, MapEdge edge)
    {
        var items = new List<MenuItem>();
        if (_showingReplay)
        {
            items.Add(MapMenuItem("シーケンス図を表示", "MapContextSequence",
                () => _packetReplay.ShowSequenceDiagram(EdgeEndpoints(graph, edge), flowKey: edge.Key)));
            items.Add(MapMenuItem("この線のパケットへ移動", "MapContextNearest", () => _packetReplay.ShowNearestPacket(edge.Key)));
        }
        else
        {
            items.Add(MapMenuItem("この線を選択", "MapContextSelect", () => Select(edge.Key)));
        }
        var targets = ScopedLineTargets(graph, edge);
        if (targets.Length != 0)
        {
            AddContextCapture(items, targets);
        }
        OpenMapMenu(anchor, items);
    }

    /// @brief 集約線は両端とプロトコルを特定できる元の経路だけで構成する。
    private PacketCaptureFlow[] ScopedLineTargets(MapGraph graph, MapEdge edge)
    {
        var nodes = graph.Nodes.ToDictionary(node => node.Key);
        var members = _showingReplay ? [edge] : _bundles.Members(edge);
        return members.Select(member =>
        {
            var left = nodes[member.LeftNode].Pins.FirstOrDefault(pin => pin.Key == member.LeftPin);
            var right = nodes[member.RightNode].Pins.FirstOrDefault(pin => pin.Key == member.RightPin);
            return left is null || right is null ? null : PacketCaptureFlow.Create(left.Endpoint, right.Endpoint, member.Protocol);
        }).OfType<PacketCaptureFlow>().DistinctBy(flow => flow.Key).ToArray();
    }

    private void AddContextCapture(List<MenuItem> items, PacketCaptureFlow[] targets)
    {
        string title = _showingReplay ? "この通信を現在のPCでライブ取得…" : "この通信のパケット取得…";
        items.Add(MapMenuAction(title, "MapContextCapture",
            () => CreatePacketCaptureWindow(targets).ShowDialog(this), _captureStage == CaptureStage.Idle));
    }

    private void AddAddressActions(List<MenuItem> items, IPAddress address)
    {
        if (!WindowsMapManualProbe.CanProbe(address))
        {
            return;
        }
        items.Add(MapMenuAction("現在のPCから Ping…", "MapContextPing", () => OpenManualProbe(address, false)));
        items.Add(MapMenuAction("現在のPCから tracert…", "MapContextTrace", () => OpenManualProbe(address, true)));
        items.Add(MapMenuAction("IP アドレスをコピー", "MapContextCopyIp", async () =>
        {
            if (Clipboard is { } clipboard)
            {
                await clipboard.SetTextAsync(address.ToString());
            }
        }));
    }

    private void AddGroupMenuItem(List<MenuItem> items, string member)
    {
        string? group = SelectedGroup;
        bool registered = group is not null && _preferences.Groups[group].Contains(member, StringComparer.OrdinalIgnoreCase);
        string title = group is null ? "先に表示セットを選択してください" :
            registered ? "表示セットから外す" : "表示セットに追加";
        items.Add(MapMenuItem(title, "MapContextDisplaySet", () =>
        {
            if (group is not null && group == SelectedGroup)
            {
                UpdateGroup(member, remove: registered);
            }
        }, group is not null && !_preferencesBlocked));
    }

    private static MenuItem MapMenuItem(string title, string id, Action action, bool enabled = true)
    {
        var item = new MenuItem { Header = title, IsEnabled = enabled };
        AutomationProperties.SetAutomationId(item, id);
        item.Click += (_, _) => action();
        return item;
    }

    private static MenuItem MapMenuAction(string title, string id, Func<Task> run, bool enabled = true)
    {
        var item = new MenuItem { Header = title, IsEnabled = enabled };
        AutomationProperties.SetAutomationId(item, id);
        item.Click += async (_, _) => await run();
        return item;
    }

    private void OpenMapMenu(Control anchor, List<MenuItem> items)
    {
        if (items.Count == 0)
        {
            return;
        }
        var menu = new ContextMenu { ItemsSource = items };
        _nodeGroupMenu = menu;
        menu.Closed += (_, _) =>
        {
            if (_nodeGroupMenu != menu)
            {
                return;
            }
            _nodeGroupMenu = null;
            // ポップアップがクリックを確定するまで、アンカーを描画し直さない。
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (_showingReplay) RefreshReplayTopology();
                else Render(true);
            });
        };
        menu.Open(anchor);
    }

    private async Task PickProcessCaptureAddress(MapProcess process)
    {
        if (_snapshot is not { } snapshot || process.Path is not { Length: > 0 } executable)
        {
            return;
        }
        var targets = PacketCaptureFlow.ProcessEndpoints(snapshot, executable);
        var addresses = targets.Select(flow => flow.LeftAddress).Distinct(StringComparer.Ordinal).ToArray();
        var dialog = new Window
        {
            Title = "EXEのパケット取得先", Width = 460, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        var address = new ComboBox { ItemsSource = addresses, PlaceholderText = "取得するIPを選択" };
        var next = new Button { Content = "取得設定を開く…", IsEnabled = false };
        address.SelectionChanged += (_, _) => next.IsEnabled = address.SelectedItem is string;
        next.Click += (_, _) => dialog.Close(address.SelectedItem as string);
        var close = ActionButton("キャンセル", () => dialog.Close(null));
        dialog.Content = new StackPanel { Spacing = 8, Margin = new Thickness(18), Children =
        {
            Hint(addresses.Length == 0 ? "このEXEに限定できるIPはありません。" :
                "通信を確認できたIPから選びます。共有ソケットは除外します。"),
            address, new StackPanel { Spacing = 8, Orientation = Orientation.Horizontal, Children = { next, close } }
        } };
        string? selected = await dialog.ShowDialog<string?>(this);
        if (selected is not null && _snapshot is { } latest)
        {
            var scoped = PacketCaptureFlow.ProcessEndpoints(latest, executable).Where(flow => flow.LeftAddress == selected).ToArray();
            if (scoped.Length != 0)
            {
                await CreatePacketCaptureWindow(scoped, processScope: true).ShowDialog(this);
            }
        }
    }

    private async Task OpenManualProbe(IPAddress address, bool trace)
    {
        var caption = trace ? "tracert" : "Ping";
        var dialog = new Window
        {
            Title = caption + "：現在のPCから", Width = 600, MinHeight = 240,
            SizeToContent = SizeToContent.Height, WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        var run = new Button { Content = "実行" };
        AutomationProperties.SetAutomationId(run, "MapContextProbeRun");
        var result = new SelectableTextBlock { TextWrapping = TextWrapping.Wrap };
        using var cancel = new CancellationTokenSource();
        dialog.Closing += (_, _) => cancel.Cancel();
        run.Click += async (_, _) =>
        {
            // 再生中でも記録を再送する機能ではない。押下時に画面に示した1宛先だけ調べる。
            run.IsEnabled = false;
            result.Text = "調査中…";
            try
            {
                var response = await WindowsMapManualProbe.Run(address, trace, cancel.Token);
                result.Text = string.Join(Environment.NewLine, new[] { response.StandardOutput.Trim(),
                    response.StandardError.Trim(), $"終了コード：{response.ExitCode}" }.Where(text => text.Length != 0));
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
            catch (Exception error) when (error is Win32Exception or IOException or InvalidOperationException or TimeoutException)
            {
                result.Text = error.Message;
            }
            finally
            {
                if (!cancel.IsCancellationRequested)
                {
                    run.IsEnabled = true;
                }
            }
        };
        var close = ActionButton("閉じる", dialog.Close);
        dialog.Content = new StackPanel { Spacing = 8, Margin = new Thickness(18), Children =
        {
            new SelectableTextBlock { Text = $"宛先：{address}" },
            Hint("現在のPCから照会します。再生した通信は送信しません。許可されたネットワークで実行してください。"),
            new StackPanel { Spacing = 8, Orientation = Orientation.Horizontal, Children = { run, close } },
            new ScrollViewer { Content = result, MaxHeight = 350 }
        } };
        await dialog.ShowDialog(this);
    }
}
