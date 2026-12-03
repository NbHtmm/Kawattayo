using System.Text;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;

namespace ShareFileWatch;

internal sealed partial class TestWorkspaceWindow
{
    private Button _eventLog = null!;

    /// @brief イベントビューアーを起動せず、表示中の試験の時間帯を確認する。
    private async Task ShowEventLog()
    {
        if (_busy || _evidenceRun is not { } run)
        {
            return;
        }
        DateTimeOffset from = run.Started, to = run.Completed ?? DateTimeOffset.UtcNow;
        var dialog = Dialog("試験のWindowsイベントログ", 790, 585);
        var channel = new ComboBox { ItemsSource = new[] { "Application", "System" }, SelectedIndex = 0, MinWidth = 145 };
        AutomationProperties.SetName(channel, "イベントログの種類");
        var hint = Label("");
        var time = Label("");
        var details = Document();
        AutomationProperties.SetName(details, "イベントの詳細");
        var rows = new ListBox { MaxHeight = 181 };
        AutomationProperties.SetName(rows, "Windowsイベントの一覧");
        TrialEventLog.Entry[] entries = [];
        bool loading = false;
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        dialog.Closed += (_, _) => lifetime.Cancel();
        var attach = Button("表示分をエビデンスに保存", () => { dialog.Close(true); return Task.CompletedTask; });
        attach.IsEnabled = false;
        attach.IsVisible = Active == run;
        var reload = new Button { Content = "再読込" };
        async Task LoadEvents()
        {
            if (loading) return;
            loading = true;
            channel.IsEnabled = reload.IsEnabled = attach.IsEnabled = false;
            hint.Text = "Windowsイベントログを読み込み中…";
            rows.ItemsSource = null;
            details.Text = "";
            entries = [];
            try
            {
                to = run.Completed ?? DateTimeOffset.UtcNow;
                time.Text = $"第{run.Number}回 · {from.ToLocalTime():yyyy/MM/dd HH:mm:ss} ～ {to.ToLocalTime():yyyy/MM/dd HH:mm:ss}";
                var name = channel.SelectedItem as string ?? "Application";
                entries = await TrialEventLog.Read(name, from, to, lifetime.Token);
                if (!dialog.IsVisible) return;
                rows.ItemsSource = entries;
                rows.SelectedIndex = entries.Length > 0 ? 0 : -1;
                hint.Text = entries.Length == 0 ? "試験時間内に重大・エラー・警告は見つかりませんでした。" :
                    $"重大・エラー・警告：{entries.Length}件{(entries.Length == TrialEventLog.Limit ? "（新しい順で上限）" : "")}";
            }
            catch (OperationCanceledException) { }
            catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or System.Xml.XmlException)
            {
                hint.Text = $"読み込めません：{e.Message}";
            }
            finally
            {
                loading = false;
                channel.IsEnabled = reload.IsEnabled = true;
                attach.IsEnabled = entries.Length > 0 && Active == run;
            }
        }
        rows.SelectionChanged += (_, _) =>
        {
            details.Text = rows.SelectedItem is TrialEventLog.Entry entry ? $"{entry}\n\n{entry.Message}" : "";
        };
        reload.Click += async (_, _) => await LoadEvents();
        channel.SelectionChanged += async (_, _) => await LoadEvents();
        dialog.Opened += async (_, _) => await LoadEvents();
        var top = new StackPanel { Spacing = 5, Children = { time, Bar(Label("対象ログ："), channel, reload), hint, rows } };
        var bottom = Bar(attach, Button("閉じる", () => { dialog.Close(false); return Task.CompletedTask; }));
        DockPanel.SetDock(bottom, PanelDock.Bottom);
        dialog.Content = new DockPanel { Margin = new Thickness(12), Children = { Top(top), bottom, details } };
        if (!await dialog.ShowDialog<bool>(this) || Active != run || entries.Length == 0 || !await SaveAsync())
        {
            return;
        }
        await PreserveEventEvidence(run, channel.SelectedItem as string ?? "Application", from, to, entries);
    }

    private Task PreserveEventEvidence(TrialRun run, string channel, DateTimeOffset from, DateTimeOffset to,
        TrialEventLog.Entry[] entries) => Work(async stop =>
    {
        var id = Guid.NewGuid().ToString("N");
        var directory = CapturePath(id);
        string file = $"windows-{channel.ToLowerInvariant()}-events.txt";
        var content = new StringBuilder($"Windows {channel}｜{from:O} ～ {to:O}｜重大・エラー・警告 {entries.Length}件\n");
        foreach (var entry in entries)
        {
            content.Append("\n").AppendLine(entry.ToString()).AppendLine(entry.Message);
        }
        Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(Path.Combine(directory, file), content.ToString(), new UTF8Encoding(true), stop);
        run.Captures.Add(new(id, DateTimeOffset.UtcNow, [new(file, file, "収集済み", null, Sha256: TrialEvidence.Digest(Path.Combine(directory, file)))], "手動添付"));
        _dirty = true;
        if (await SaveAsync() && !_publishPending)
        {
            _status.Text = "Windowsイベントログをエビデンスに保存しました。";
        }
        ShowCapture(run);
    });
}
