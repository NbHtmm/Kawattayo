using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform.Storage;

namespace ShareFileWatch;

internal sealed partial class TestWorkspaceWindow
{
    private TrialProcessDiagnostics? _diagnostics; //!< このウィンドウで観測中の一つの試験だけを保持する。
    private TrialRun? _diagnosticsRun;
    private readonly TextBlock _diagnosticsState = Label("");
    private Button _resumeDiagnostics = null!;

    /// @brief 収集を有効にするかと、観測するEXEを明示的に指定する。
    private async Task ConfigureDiagnostics()
    {
        if (_busy || HasOpenTrial)
        {
            _status.Text = "試験を完了または中止してから、次回の実行支援を設定してください。";
            return;
        }
        var dialog = Dialog("試験の実行支援", 700, 325);
        var path = new TextBox { Text = _preferences.DiagnosticsExecutable, PlaceholderText = @"C:\試験\対象.exe" };
        Avalonia.Automation.AutomationProperties.SetAutomationId(path, "TrialDiagnosticsExecutable");
        var auto = new CheckBox { Content = "合格・不合格を確定する前に差分を収集する", IsChecked = _preferences.AutoCollectOnVerdict };
        var hint = Label("");
        var pick = Button("EXEを選択…", async () =>
        {
            var files = await dialog.StorageProvider.OpenFilePickerAsync(new()
            {
                Title = "試験する実行ファイル", AllowMultiple = false,
                FileTypeFilter = [new("実行ファイル") { Patterns = ["*.exe"] }]
            });
            if (files.FirstOrDefault()?.TryGetLocalPath() is { } file)
            {
                path.Text = file;
            }
        });
        var save = Button("保存", () =>
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(path.Text))
                {
                    _ = TrialProcessDiagnostics.CheckTarget(path.Text.Trim());
                }
                dialog.Close(true);
            }
            catch (ArgumentException e) { hint.Text = e.Message; }
            return Task.CompletedTask;
        });
        dialog.Content = new StackPanel { Margin = new Thickness(12), Spacing = 9, Children =
        {
            Label("試験対象EXE（任意。空欄で無効）"), path, pick,
            Label("実行中の登録EXEだけを5秒間隔で観測します。メモリとTCP接続を記録し、終了時に該当EXEを示すWindowsイベントを検索します。EXEは起動せず、通信の中身は取りません。"),
            auto, hint, save
        } };
        if (!await dialog.ShowDialog<bool>(this))
        {
            return;
        }
        var before = (_preferences.DiagnosticsExecutable, _preferences.AutoCollectOnVerdict);
        var selected = path.Text?.Trim();
        _preferences.DiagnosticsExecutable = string.IsNullOrEmpty(selected) ? "" : TrialProcessDiagnostics.CheckTarget(selected);
        _preferences.AutoCollectOnVerdict = auto.IsChecked == true;
        try { await Task.Run(() => _store.Save(_preferences)); }
        catch (Exception e)
        {
            (_preferences.DiagnosticsExecutable, _preferences.AutoCollectOnVerdict) = before;
            _status.Text = "実行支援の設定を保存できません：" + e.Message;
            return;
        }
        _status.Text = "実行支援の設定を保存しました。次の試験から適用します。";
    }

    /// @brief 開始済みまたは中断から再開する実施へ収集を結び付ける。
    private void StartDiagnostics(TrialRun run)
    {
        if (_diagnostics is not null || _preferences.DiagnosticsExecutable.Length == 0)
        {
            return;
        }
        try
        {
            _diagnostics = new(_preferences.DiagnosticsExecutable);
            _diagnosticsRun = run;
            _diagnosticsState.Text = $"観測中：{Path.GetFileName(_preferences.DiagnosticsExecutable)}（第{run.Number}回）";
        }
        catch (ArgumentException e) { _diagnosticsState.Text = "観測を開始できません：" + e.Message; }
    }

    /// @brief 試験が終わる前に観測を停止し、既存のエビデンス保存の経路へ取り込む。
    private async Task SealDiagnostics()
    {
        if (_diagnostics is not { } recorder || _diagnosticsRun is not { } run)
        {
            return;
        }
        var id = Guid.NewGuid().ToString("N");
        List<TrialArtifact> artifacts = [];
        try
        {
            byte[] bytes = await recorder.Stop();
            string directory = CapturePath(id, run);
            var file = TrialProcessDiagnostics.FileName;
            string sha = await Task.Run(() => WriteDiagnosticFile(directory, file, bytes));
            artifacts.Add(new(file, file, "収集済み", null, Sha256: sha));
            artifacts.Add(await CollectDiagnosticEvents(recorder, directory));
            _diagnosticsState.Text = artifacts.Exists(x => x.Status == "収集失敗")
                ? "実行ログを保存しました。イベントログは取得できませんでした。"
                : "実行ログをエビデンスに追加しました。";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            artifacts.Add(new(TrialProcessDiagnostics.FileName, "", "収集失敗", e.Message));
            _diagnosticsState.Text = "実行ログを保存できません：" + e.Message;
        }
        finally { _diagnostics = null; _diagnosticsRun = null; }
        if (_saveInFlight is { } pendingSave)
        {
            await pendingSave;
        }
        run.Captures.Add(new(id, DateTimeOffset.UtcNow, artifacts, "実行支援"));
        _dirty = true;
    }

    /// @brief 試験に無関係なイベントは自動収集しない。手動ビューアーの検索範囲とは区別する。
    private async Task<TrialArtifact> CollectDiagnosticEvents(TrialProcessDiagnostics recorder, string directory)
    {
        const string file = "application-events.txt";
        var to = DateTimeOffset.UtcNow;
        try
        {
            var entries = await TrialEventLog.Read("Application", recorder.Started, to, _lifetime.Token);
            var matched = TrialEventLog.ForExecutable(entries, recorder.Target);
            var content = new StringBuilder($"Application | {recorder.Started:O} ～ {to:O}\n");
            content.AppendLine($"登録EXEの完全パスが記載された重大・エラー・警告：{matched.Length} 件（最新 {TrialEventLog.Limit} 件を確認）");
            content.AppendLine("完全パスが記録されないイベントは、自動では関連付けません。");
            foreach (var entry in matched)
            {
                content.AppendLine().AppendLine(entry.ToString()).AppendLine(entry.Message);
            }
            string sha = await Task.Run(() => WriteDiagnosticFile(directory, file, Encoding.UTF8.GetBytes(content.ToString())));
            return new(file, file, "収集済み", null, Sha256: sha);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or System.ComponentModel.Win32Exception or System.Xml.XmlException)
        {
            return new(file, "", "収集失敗", e.Message);
        }
    }

    private static string WriteDiagnosticFile(string directory, string name, byte[] bytes)
    {
        Directory.CreateDirectory(directory);
        string file = Path.Combine(directory, name);
        using var output = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        output.Write(bytes);
        output.Flush(true);
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
    }

    /// @brief 中断後にユーザーが明示して再開する。中断中の時刻は収集しない。
    private Task ResumeDiagnostics()
    {
        if (!_busy && Active is { } run)
        {
            StartDiagnostics(run);
        }
        RefreshEvidenceActions();
        return Task.CompletedTask;
    }
}
