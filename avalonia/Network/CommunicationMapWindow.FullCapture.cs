using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace ShareFileWatch;

internal sealed partial class CommunicationMapWindow
{
    private Button CaptureAllButton()
    {
        var button = new Button { Content = "PC全体を記録…" };
        AutomationProperties.SetAutomationId(button, "MapCaptureAll");
        button.Click += async (_, _) => await CreateFullCaptureWindow().ShowDialog(this);
        return button;
    }

    private Button ReplayCaptureButton()
    {
        var button = ActionButton("記録を再生…", () => ShowPacketReplay());
        AutomationProperties.SetAutomationId(button, "MapReplayCapture");
        return button;
    }

    private void ShowPacketReplay(string? path = null)
    {
        var sets = _preferences.Groups.Select(pair => new MapReplaySet(pair.Key,
            pair.Value.Where(member => !IsExternalKey(member)).ToArray(),
            pair.Value.Where(IsExternalKey).Select(member => member["remote:".Length..]).ToArray())).ToArray();
        new MapPacketReplayWindow(path, sets) { RequestedThemeVariant = ActualThemeVariant }.Show(this);
    }

    private Window CreateFullCaptureWindow()
    {
        var dialog = new Window
        {
            Title = "PC全体の通信を記録", Width = 560, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, RequestedThemeVariant = ActualThemeVariant
        };
        AutomationProperties.SetAutomationId(dialog, "MapFullCaptureWindow");
        var minutes = new TextBox { Text = "5", Width = 90 };
        var size = new TextBox { Text = "256", Width = 90 };
        var owners = new CheckBox { Content = "ETWも記録する（パケットとEXEを照合するため）" };
        AutomationProperties.SetAutomationId(owners, "MapFullCaptureOwners");
        var status = new SelectableTextBlock { TextWrapping = TextWrapping.Wrap };
        var start = new Button { Content = "記録開始" };
        var stop = new Button { Content = "停止して保存", IsEnabled = false };
        var replay = new Button { Content = "保存した記録を再生", IsEnabled = false };
        TrialPacketCapture? active = null;
        string? replayPath = null;
        bool busy = false;

        start.Click += async (_, _) =>
        {
            if (busy) return;
            PacketCaptureOptions options;
            try { options = PacketCaptureOptions.Parse(minutes.Text ?? "", size.Text ?? "", "", "", ""); }
            catch (ArgumentException e) { status.Text = e.Message; return; }
            bool recordOwners = owners.IsChecked == true;
            SetBusy(true);
            replayPath = null;
            replay.IsEnabled = false;
            var root = Path.Combine(AppContext.BaseDirectory, "captures");
            string id = DateTime.Now.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture)
                + "-" + Guid.NewGuid().ToString("N")[..12];
            string pending = Path.Combine(root, ".pending-" + id);
            string saved = Path.Combine(root, id);
            Task<string>? ownership = null;
            try
            {
                status.Text = "記録を開始しています…";
                if (new DriveInfo(Path.GetPathRoot(root)!).AvailableFreeSpace < options.RequiredFreeSpace)
                    throw new IOException("記録用の空き容量が不足しています。");
                active = await TrialPacketCapture.Start(WindowsCommandRunner.Shared, pending, CancellationToken.None, options);
                if (recordOwners) ownership = MapPacketOwnership.Record(pending, active.Completion);
                stop.IsEnabled = true;
                status.Text = "記録中。終了するときは「停止して保存」を押してください。";
                await active.Completion;
                stop.IsEnabled = false;
                status.Text = "ETLを保存してPCAPNGに変換しています…";
                string metadata = ownership is null ? "EXE情報は記録していません。" : await ownership;
                var artifacts = await active.Save(saved);
                string ownerFile = Path.Combine(pending, MapPacketOwnership.FileName);
                if (File.Exists(ownerFile))
                {
                    try
                    {
                        File.Move(ownerFile, Path.Combine(saved, MapPacketOwnership.FileName), overwrite: false);
                        if (!Directory.EnumerateFileSystemEntries(pending).Any()) Directory.Delete(pending, recursive: false);
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                        AppLog.Warning("map.full_capture.owner_archive_failed", e);
                        metadata += Environment.NewLine + "EXE情報の一時保存先：" + ownerFile;
                    }
                }
                bool hasPcap = artifacts.Any(a => a.Status == "収集済み" &&
                    a.Relative.EndsWith(".pcapng", StringComparison.OrdinalIgnoreCase) && File.Exists(Path.Combine(saved, a.Relative)));
                if (hasPcap) replayPath = saved;
                status.Text = (artifacts.Any(a => a.Status == "収集失敗")
                    ? "一部を保存・変換できませんでした。" : "保存しました。") +
                    Environment.NewLine + saved + Environment.NewLine + metadata;
            }
            catch (Exception e) when (IsCaptureError(e))
            {
                AppLog.Warning("map.full_capture.failed", e);
                if (ownership is not null) await ownership;
                status.Text = e.Message + (Directory.Exists(pending) ? Environment.NewLine + "一時保存先：" + pending : "");
            }
            finally
            {
                active = null;
                stop.IsEnabled = false;
                SetBusy(false);
            }
        };
        stop.Click += (_, _) => Stop();
        replay.Click += (_, _) =>
        {
            if (replayPath is not { } path) return;
            dialog.Close();
            ShowPacketReplay(path);
        };
        dialog.Closing += (_, e) =>
        {
            if (!busy) return;
            e.Cancel = true;
            if (stop.IsEnabled) Stop();
        };
        dialog.Content = new StackPanel { Margin = new Thickness(20), Spacing = 10, Children =
        {
            SectionTitle("PC全体の通信をキャプチャ"),
            Hint("管理者権限が必要です。Pktmonで、このPC上の観測可能な通信を記録します。記録には本文や機密情報が含まれる場合があります。"),
            Hint("ETWを併用するとEXEで絞れます。照合できなかったパケットは所有者不明として扱います。"),
            new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8,
                Children = { Label("上限"), minutes, Label("分"), size, Label("MiB（空欄で上限なし）") } },
            owners,
            new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { start, stop, replay } },
            status
        } };
        return dialog;

        void SetBusy(bool value)
        {
            busy = value;
            start.IsEnabled = minutes.IsEnabled = size.IsEnabled = owners.IsEnabled = !value;
            replay.IsEnabled = !value && replayPath is not null;
        }

        void Stop()
        {
            active?.RequestStop();
            stop.IsEnabled = false;
            status.Text = "停止しています。保存が終わるまでお待ちください。";
        }
    }
}