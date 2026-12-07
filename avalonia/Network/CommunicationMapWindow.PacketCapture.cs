using System.ComponentModel;
using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;

namespace ShareFileWatch;

internal sealed partial class CommunicationMapWindow
{
    private void AddPacketCaptureAction(MapGraph graph, MapEdge[] edges)
    {
        var nodes = graph.Nodes.ToDictionary(n => n.Key);
        var candidates = edges.SelectMany(_bundles.Members).Select(e =>
        {
            var left = nodes[e.LeftNode].Pins.FirstOrDefault(p => p.Key == e.LeftPin);
            var right = nodes[e.RightNode].Pins.FirstOrDefault(p => p.Key == e.RightPin);
            return left is null || right is null ? null : PacketCaptureFlow.Create(left.Endpoint, right.Endpoint, e.Protocol);
        }).ToArray();
        var flows = candidates.OfType<PacketCaptureFlow>().DistinctBy(f => f.Key).ToArray();
        if (flows.Length == 0)
        {
            _details.Children.Add(Hint("通信の両端を特定できないため、パケット取得はできません。"));
            return;
        }
        var button = new Button { Content = edges.Length == 1 ? "この線のパケット取得…" : $"選択した{edges.Length}本を取得…" };
        AutomationProperties.SetAutomationId(button, "MapCaptureSelectedLine");
        button.Click += async (_, _) => await CreatePacketCaptureWindow(flows, allowApproximate: true).ShowDialog(this);
        _details.Children.Add(button);
        int unknown = candidates.Count(flow => flow is null);
        if (unknown > 0) _details.Children.Add(Hint($"両端を特定できない通信 {unknown} 件は取得対象外です。"));
    }

    private void AddPinCaptureAction(MapPin pin)
    {
        if (PacketCaptureFlow.CreateEndpoint(pin.Endpoint, pin.Protocol) is not { } target)
        {
            _details.Children.Add(Hint("IPが未指定のピンは限定取得できません。EXEの箱から具体的なIPを選んでください。"));
            return;
        }
        var button = new Button { Content = "このピンのパケット取得…" };
        AutomationProperties.SetAutomationId(button, "MapCaptureSelectedPin");
        button.Click += async (_, _) => await CreatePacketCaptureWindow([target]).ShowDialog(this);
        _details.Children.Add(button);
    }

    private string? _captureExecutable;
    private string? _captureAddress;

    private void AddProcessCaptureAction(MapProcess process)
    {
        if (_snapshot is not { } snapshot || process.Path is not { Length: > 0 } executable)
        {
            _details.Children.Add(Hint("EXEの取得対象を特定できません。"));
            return;
        }
        bool sameExecutable = string.Equals(_captureExecutable, executable, StringComparison.OrdinalIgnoreCase);
        var targets = PacketCaptureFlow.ProcessEndpoints(snapshot, executable);
        var addresses = targets.Select(flow => flow.LeftAddress).Distinct(StringComparer.Ordinal).ToArray();
        _details.Children.Add(SectionTitle("EXEのパケット取得"));
        var picker = new ComboBox { ItemsSource = addresses, PlaceholderText = "取得するIPを選択",
            SelectedItem = sameExecutable ? addresses.FirstOrDefault(address => address == _captureAddress) : null,
            IsEnabled = addresses.Length != 0 };
        AutomationProperties.SetAutomationId(picker, "MapCaptureProcessAddress");
        var button = new Button { Content = "選択したIPで取得…", IsEnabled = picker.SelectedItem is string };
        AutomationProperties.SetAutomationId(button, "MapCaptureSelectedProcess");
        var notice = Hint(snapshot.Incomplete ? "ソケット情報が一部未取得のため、EXEを限定できません。" :
            addresses.Length == 0 ? "重複せずに特定できるソケットがありません。" :
            "同じEXEパスのソケットから、選択IPの送受信を取得します。共有の可能性がある口は除外します。");
        _details.Children.Add(picker);
        _details.Children.Add(button);
        _details.Children.Add(notice);
        picker.SelectionChanged += (_, _) =>
        {
            if (picker.SelectedItem is not string address) return;
            _captureExecutable = executable;
            _captureAddress = address;
            button.IsEnabled = true;
        };
        button.Click += async (_, _) =>
        {
            if (picker.SelectedItem is not string address || _snapshot is not { } current) return;
            var selected = PacketCaptureFlow.ProcessEndpoints(current, executable)
                .Where(flow => flow.LeftAddress == address).ToArray();
            if (selected.Length == 0)
            {
                notice.Text = "対象が変わりました。通信マップを更新してIPを選び直してください。";
                return;
            }
            await CreatePacketCaptureWindow(selected, processScope: true).ShowDialog(this);
        };
    }

    // 選択した時点の接続だけを対象にする。以後の地図更新で取得対象を変えない。
    private static Window CreatePacketCaptureWindow(PacketCaptureFlow[] flows, bool allowApproximate = false, bool processScope = false)
    {
        var dialog = new Window
        {
            Title = "選択した通信のパケット取得", Width = 620, MaxHeight = 700,
            SizeToContent = SizeToContent.Height, WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        AutomationProperties.SetAutomationId(dialog, "MapPacketCaptureWindow");
        var targets = new StackPanel { Spacing = 4 };
        AutomationProperties.SetAutomationId(targets, "MapPacketCaptureFlow");
        var checks = flows.Select(f => new CheckBox { Content = f.ToString(), IsChecked = true }).ToArray();
        foreach (var check in checks) targets.Children.Add(check);
        var targetList = new ScrollViewer { Content = targets, MaxHeight = 150 };
        var targetCount = Label("");
        var minutes = new TextBox { Text = "15", Width = 90, HorizontalAlignment = HorizontalAlignment.Left };
        var size = new TextBox { Text = "512", Width = 90, HorizontalAlignment = HorizontalAlignment.Left };
        var status = new SelectableTextBlock { TextWrapping = TextWrapping.Wrap };
        var files = new ComboBox { IsEnabled = false, IsVisible = false };
        var wireshark = new TextBox { Text = FindWireshark(), PlaceholderText = "Wireshark.exe の場所" };
        var choose = new Button { Content = "参照…" };
        var approximate = new CheckBox { Content = "対象外のパケットを含む可能性を了解して取得" };
        var start = new Button { Content = "Pktmonで参考取得を開始" };
        var stop = new Button { Content = "停止して保存", IsEnabled = false };
        var live = new Button { Content = "Wiresharkでライブ取得を設定" };
        var open = new Button { Content = "Wiresharkで結果を開く", IsEnabled = false, IsVisible = false };
        var folder = new Button { Content = "保存先を開く", IsEnabled = false };
        string[] results = [];
        string? savedTo = null;
        string? savedFilter = null;
        TrialPacketCapture? active = null;
        bool busy = false;

        choose.Click += async (_, _) =>
        {
            try
            {
                var picked = await dialog.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
                {
                    Title = "Wireshark.exe を選択",
                    FileTypeFilter = [new FilePickerFileType("Wireshark.exe") { Patterns = ["Wireshark.exe"] }]
                });
                if (picked.Count != 0 && picked[0].TryGetLocalPath() is { } path) wireshark.Text = path;
            }
            catch (Exception e) when (IsCaptureError(e)) { status.Text = e.Message; }
        };
        live.Click += (_, _) =>
        {
            var selected = CheckedFlows();
            if (selected.Length == 0) return;
            // インターフェースを推測しない。WiresharkでNICまたはループバックを選んでから開始する。
            LaunchWireshark(["-n", "-f", PacketCaptureFlow.Combine(selected, live: true)],
                "Wiresharkを開きました。対象インターフェースと取得フィルターを確認してから開始してください。");
        };
        open.Click += (_, _) =>
        {
            if (savedFilter is not { } filter || files.SelectedIndex < 0) return;
            LaunchWireshark(["-n", "-r", results[files.SelectedIndex], "-Y", filter],
                "選択した通信の表示フィルターでWiresharkを開きました。");
        };
        folder.Click += (_, _) =>
        {
            if (savedTo is null) return;
            try { using var process = Process.Start(new ProcessStartInfo(savedTo) { UseShellExecute = true }); }
            catch (Exception e) when (IsCaptureError(e)) { status.Text = e.Message; }
        };
        start.Click += async (_, _) =>
        {
            var selected = CheckedFlows();
            if (!allowApproximate || approximate.IsChecked != true || busy ||
                selected.Length is 0 or > TrialPacketCapture.MaxFlowFilters) return;
            PacketCaptureOptions options;
            try { options = PacketCaptureOptions.Parse(minutes.Text ?? "", size.Text ?? "", "", "", ""); }
            catch (ArgumentException e) { status.Text = e.Message; return; }

            busy = true;
            targetList.IsEnabled = minutes.IsEnabled = size.IsEnabled = approximate.IsEnabled = false;
            UpdateTargetButtons();
            open.IsEnabled = folder.IsEnabled = files.IsEnabled = false;
            open.IsVisible = files.IsVisible = false;
            status.Text = "取得を開始しています…";
            string root = Path.Combine(AppContext.BaseDirectory, "captures");
            string id = DateTime.Now.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N")[..12];
            var (finalFolder, temporary) = MapCaptureSelection.CaptureFolders(root, id);
            try
            {
                if (new DriveInfo(Path.GetPathRoot(root)!).AvailableFreeSpace < options.RequiredFreeSpace)
                    throw new IOException("キャプチャ用の空き容量が不足しています。");
                active = await TrialPacketCapture.Start(WindowsCommandRunner.Shared, temporary, CancellationToken.None, options, selected);
                stop.IsEnabled = true;
                status.Text = "取得中。終了するには「停止して保存」を押してください。";
                await active.Completion;
                stop.IsEnabled = false;
                status.Text = "ETLを保存し、PCAPNGへ変換しています…";
                savedTo = finalFolder;
                var artifacts = await active.Save(savedTo);
                results = artifacts.Where(a => a.Status == "収集済み" && a.Relative.EndsWith(".pcapng", StringComparison.OrdinalIgnoreCase) &&
                        File.Exists(Path.Combine(savedTo, a.Relative)))
                    .Select(a => Path.Combine(savedTo, a.Relative)).ToArray();
                savedFilter = PacketCaptureFlow.Combine(selected, live: false);
                files.ItemsSource = results.Select(Path.GetFileName).ToArray();
                files.SelectedIndex = results.Length == 0 ? -1 : 0;
                files.IsVisible = open.IsVisible = files.IsEnabled = open.IsEnabled = results.Length != 0;
                folder.IsEnabled = true;
                status.Text = (artifacts.Any(a => a.Status == "収集失敗") ? "一部を保存・変換できませんでした。保存先を確認してください。" : "保存しました。") +
                    Environment.NewLine + savedTo;
            }
            catch (Exception e) when (IsCaptureError(e))
            {
                AppLog.Warning("map.packet_capture.failed", e);
                status.Text = e.Message;
                if (Directory.Exists(temporary))
                {
                    status.Text += Environment.NewLine + "記録途中のファイル: " + temporary;
                    savedTo = temporary;
                    folder.IsEnabled = true;
                }
            }
            finally
            {
                active = null;
                busy = false;
                targetList.IsEnabled = minutes.IsEnabled = size.IsEnabled = approximate.IsEnabled = true;
                UpdateTargetButtons();
                stop.IsEnabled = false;
            }
        };
        stop.Click += (_, _) =>
        {
            active?.RequestStop();
            stop.IsEnabled = false;
            status.Text = "取得を停止しています…";
        };
        dialog.Closing += (_, e) =>
        {
            if (!busy) return;
            e.Cancel = true;
            if (active is not null && stop.IsEnabled)
            {
                active.RequestStop();
                stop.IsEnabled = false;
                status.Text = "取得を停止しています。保存が終わってから閉じてください。";
            }
        };
        var body = new StackPanel { Margin = new Thickness(20), Spacing = 9, Children =
        {
            SectionTitle("取得する通信"), targetList, targetCount,
            Label("パケットには本文が含まれます。許可された環境で使用してください。"),
            new Separator(), SectionTitle("Wiresharkで選択した通信だけ取得"),
            new DockPanel { LastChildFill = true, Children = { choose, wireshark } },
            Label("ライブ取得の開始・停止と保存はWireshark側で操作します。"),
            live, files, open, status
        } };
        // EXEから開いたときは口の変化、集約線から開いたときは内訳の選択方法を案内する。
        if (processScope)
        {
            body.Children.Insert(3, Hint("一覧取得時点のソケットで絞ります。取得開始後の新規ソケットは追従せず、同じ口が別のEXEに再利用された場合は区別できません。"));
        }
        else if (allowApproximate && flows.Length > 1)
        {
            body.Children.Insert(3, Hint("集約線や複数線のうち、取得する通信を選べます。"));
        }
        if (allowApproximate)
        {
            body.Children.Add(new Separator());
            body.Children.Add(new Expander { Header = "Pktmonで参考取得（要管理者権限）",
                Content = new StackPanel { Spacing = 8, Children =
                {
                    Hint("両端のIPとポートの組み合わせまでは限定できないため、ファイルに別の通信が入る場合があります。Wiresharkで開くと選択した線だけを表示します。"),
                    approximate, Label("上限（空欄で指定なし）"),
                    new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8,
                        Children = { minutes, Label("分"), size, Label("MiB（目安）") } },
                    new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { start, stop, folder } }
                } }
            });
        }
        DockPanel.SetDock(choose, PanelDock.Right);
        var close = ActionButton("閉じる", dialog.Close);
        close.IsCancel = true;
        close.HorizontalAlignment = HorizontalAlignment.Right;
        close.Margin = new Thickness(20, 0, 20, 14);
        DockPanel.SetDock(close, PanelDock.Bottom);
        dialog.Content = new DockPanel { Children = { close, new ScrollViewer { Content = body } } };
        foreach (var check in checks) check.IsCheckedChanged += (_, _) => UpdateTargetButtons();
        approximate.IsCheckedChanged += (_, _) => UpdateTargetButtons();
        UpdateTargetButtons();
        return dialog;

        PacketCaptureFlow[] CheckedFlows() => flows.Where((_, index) => checks[index].IsChecked == true).ToArray();

        void UpdateTargetButtons()
        {
            int count = CheckedFlows().Length;
            targetCount.Text = $"対象: {count} / {flows.Length} 件" +
                (allowApproximate && count > TrialPacketCapture.MaxFlowFilters ? $"（Pktmonは最大{TrialPacketCapture.MaxFlowFilters}件）" : "");
            start.IsEnabled = allowApproximate && approximate.IsChecked == true && !busy &&
                count is > 0 and <= TrialPacketCapture.MaxFlowFilters;
            live.IsEnabled = !busy && count > 0;
        }

        void LaunchWireshark(string[] arguments, string message)
        {
            try
            {
                // Windowsのコマンドライン長を超える場合は対象を減らし、条件なしで起動しない。
                if (arguments.Sum(a => a.Length) > 27000)
                    throw new IOException("Wiresharkに渡すフィルターが長すぎます。取得対象を減らしてください。");
                string? executable = wireshark.Text?.Trim();
                if (string.IsNullOrEmpty(executable) || !Path.IsPathFullyQualified(executable) ||
                    !string.Equals(Path.GetFileName(executable), "Wireshark.exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(executable))
                    throw new IOException("Wireshark.exe が見つかりません。「参照…」から指定してください。");
                WindowsCommandRunner.Shared.Launch(new ProcessCommand(executable, arguments, Path.GetDirectoryName(executable)!));
                status.Text = message;
            }
            catch (Exception e) when (IsCaptureError(e)) { status.Text = e.Message; }
        }
    }

    private static bool IsCaptureError(Exception e) => e is IOException or UnauthorizedAccessException or Win32Exception or
        TimeoutException or InvalidOperationException or ArgumentException or NotSupportedException;

    private static string? FindWireshark() =>
        new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 }
            .Select(Environment.GetFolderPath).Where(path => path.Length != 0)
            .Select(path => Path.Combine(path, "Wireshark", "Wireshark.exe")).FirstOrDefault(File.Exists);
}
