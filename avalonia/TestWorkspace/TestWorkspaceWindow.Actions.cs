using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;

namespace ShareFileWatch;

internal sealed partial class TestWorkspaceWindow
{
    private async Task StartTrial()
    {
        if (_busy || RestoreBusy?.Invoke() == true || _case is not { } item || _project is not { } project ||
            HasOpenTrial || !await SaveAsync()) return;
        if (project.PendingMoves.Length != 0) { _status.Text = "エビデンスの反映を再試行してから試験を開始してください。"; return; }
        await Work(async stop =>
        {
            if (!project.Runs.TryGetValue(item.Key, out var runs)) project.Runs[item.Key] = runs = [];
            var run = new TrialRun { Number = runs.Count + 1, Started = DateTimeOffset.UtcNow, Specification = item };
            run.EvidenceFolder = TrialFolders.Pending(run.Id);
            if (_baseline.SelectedItem is ListBoxItem { Tag: CheckpointInfo existing })
                run.Baselines = [existing.Id];
            else if (_preferences.EvidenceRoots.Length > 0)
            {
                _status.Text = "収集基準を作成中…";
                var baseline = await Task.Run(() => _checkpoints.CreateTargets($"試験 {item.Id} / {run.Number}",
                    _preferences.EvidenceRoots, _preferences.EvidenceRecursive, _preferences.EvidenceExclusions, stop), stop);
                run.Baselines = [baseline.Id];
            }
            if (PendingCommit(project, item) is { } commit)
            {
                run.Sha = commit;
                run.GitNote = SelectedGitNote;
            }
            else if (_preferences.GitDirectory.Length > 0)
            {
                try
                {
                    var git = _preferences.GitDirectory;
                    var head = (await ReadGit(git, ["rev-parse", "--verify", "HEAD"])).Trim();
                    if (!ValidSha(head)) throw new IOException("不正なコミットSHAです。");
                    run.Sha = head;
                    if ((await ReadGit(git, ["--no-optional-locks", "-c", "core.fsmonitor=false", "status", "--porcelain"])).Length > 0)
                        run.GitNote = "開始時に未コミットの変更があります。";
                }
                catch (Exception e) when (e is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    AppLog.Warning("trial.git.head_failed", e);
                    run.GitNote = $"Git取得失敗：{e.Message}";
                }
            }
            stop.ThrowIfCancellationRequested();
            run.Started = DateTimeOffset.Now;
            TrialFolders.Initialize(TrialFolders.Root(project.ResultPath), run);
            runs.Add(run); _dirty = true;
            if (!await SaveAsync()) { runs.Remove(run); return; }
            _selectedBaseline = null;
            _pendingGit = null;
            await StartDiagnostics(run);
            AppLog.Info("trial.run.started");
            BuildTree();
            Refresh();
            // DB保存後でも出力に失敗した場合は、再試行の案内を残す。
            if (_publishPending)
            {
                return;
            }
            _status.Text = run.Baselines.Length > 0
                ? $"試験開始。収集基準 {run.Baselines.Length} 件。{run.GitNote}"
                : $"試験開始（収集元未設定。この試行は自動差分収集なし）。{run.GitNote}";
        });
    }

    private async Task ConfigureTrialSources()
    {
        if (_busy) return;
        var roots = new TextBox { Text = string.Join(Environment.NewLine, _preferences.EvidenceRoots), AcceptsReturn = true, MinHeight = 120 };
        var exclusions = new TextBox { Text = _preferences.EvidenceExclusions, AcceptsReturn = true, MinHeight = 55 };
        var recursive = new CheckBox { Content = "サブフォルダを含める", IsChecked = _preferences.EvidenceRecursive };
        var hint = Label("変更は次に開始する試行から適用します。収集元は1行に1フォルダまたは1ファイルです。");
        var dialog = Dialog("試験の収集元設定", 670, 445);
        var pick = Button("収集元を追加…", async () =>
        {
            var selected = await dialog.StorageProvider.OpenFolderPickerAsync(new() { AllowMultiple = true });
            var paths = selected.Select(f => f.TryGetLocalPath()).OfType<string>();
            roots.Text = string.Join(Environment.NewLine, Lines(roots.Text).Concat(paths).Distinct(StringComparer.OrdinalIgnoreCase));
        });
        var pickFile = Button("ファイルを追加…", async () =>
        {
            var selected = await dialog.StorageProvider.OpenFilePickerAsync(new() { AllowMultiple = true });
            var paths = selected.Select(f => f.TryGetLocalPath()).OfType<string>();
            roots.Text = string.Join(Environment.NewLine, Lines(roots.Text).Concat(paths).Distinct(StringComparer.OrdinalIgnoreCase));
        });
        var save = Button("保存", () =>
        {
            try
            {
                if (Lines(roots.Text).Any(x => !Path.IsPathFullyQualified(x)))
                    throw new ArgumentException("フォルダは絶対パスで指定してください。");
                _ = FileExclusions.Parse(exclusions.Text ?? "");
                dialog.Close(true);
            }
            catch (ArgumentException e) { hint.Text = e.Message; }
            return Task.CompletedTask;
        });
        dialog.Content = new ScrollViewer { Content = new StackPanel { Margin = new Thickness(12), Spacing = 6, Children =
            { hint, Label("収集元"), roots, Bar(pick, pickFile), recursive, Label("除外パターン"), exclusions, save } } };
        if (!await dialog.ShowDialog<bool>(this)) return;
        _preferences.EvidenceRoots = Lines(roots.Text).Select(x => Path.TrimEndingDirectorySeparator(Path.GetFullPath(x)))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        _preferences.EvidenceExclusions = exclusions.Text ?? "";
        _preferences.EvidenceRecursive = recursive.IsChecked == true;
        try { _store.Save(_preferences); RefreshBaseline(); }
        catch (Exception ex) { _status.Text = ex.Message; }
    }

    private static string[] Lines(string? text) =>
        (text ?? "").Split(['\r', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    private async Task AbortTrial()
    {
        if (_busy || Active is not { } run) return;
        var reason = new TextBox { AcceptsReturn = true, MinHeight = 60 };
        var dialog = Dialog("試験を中止", 490, 235);
        dialog.Content = new StackPanel { Margin = new Thickness(12), Spacing = 6, Children =
            { Label("記録と収集済みファイルは残します。中止理由を入力してください。"), reason,
              Button("中止を確定", () => { if (!string.IsNullOrWhiteSpace(reason.Text)) dialog.Close(true); return Task.CompletedTask; }) } };
        if (!await dialog.ShowDialog<bool>(this) || Active != run) return;
        await Work(_ => SealDiagnostics());
        run.StopReason = reason.Text!.Trim(); run.Completed = DateTimeOffset.UtcNow; _dirty = true;
        if (!await SaveAsync()) { run.StopReason = ""; run.Completed = null; return; }
        BuildTree(); Refresh();
    }

    private async Task CopySha()
    {
        if (Current is { Sha.Length: > 0 } run && Clipboard is { } clipboard)
            await clipboard.SetTextAsync(run.Sha);
    }

    private async Task Pause()
    {
        if (Active is null || _busy) return;
        await Work(_ => SealDiagnostics());
        if (await SaveAsync() && !_publishPending)
        {
            _status.Text = "中断しました。同じ項目を開くと下書きから再開できます。";
        }
    }

    private async Task Finish(string verdict)
    {
        if (Active is not { } run || _busy) return;
        if (_preferences.AutoCollectOnVerdict && BaselineIds(run).Length > 0)
        {
            // 表示中の証跡に関係なく、確定する実施そのものを対象にする。
            if (!await CollectRun(run))
            {
                return;
            }
        }
        if (run.Captures.LastOrDefault(x => x.Outcome is not ("手動添付" or "実行支援" or "パケット取得")) is { Outcome: "収集失敗" or "一部成功" or "中止" })
        {
            var dialog = Dialog("収集結果を確認", 500, 155);
            dialog.Content = new StackPanel { Margin = new Thickness(12), Spacing = 8, Children =
            { Label($"最新の差分収集に失敗・中止が含まれます。「{verdict}」を記録しますか？"),
              Button("確認して確定", () => { dialog.Close(true); return Task.CompletedTask; }) } };
            if (!await dialog.ShowDialog<bool>(this) || Active != run) return;
        }
        await Work(_ => SealDiagnostics());
        string old = run.Verdict;
        run.Verdict = verdict; run.Completed = DateTimeOffset.UtcNow; _dirty = true;
        if (!await SaveAsync()) { run.Verdict = old; run.Completed = null; return; }
        AppLog.Info("trial.run.verdict_saved");
        BuildTree(); Refresh();
        if (!_publishPending) _status.Text = $"第{run.Number}回の判定「{verdict}」を記録しました。";
        return;
    }

    private async Task AddDefect()
    {
        if (_busy || Active is not { } run) return;
        var procedure = new TextBox { Text = _procedure.SelectedText, AcceptsReturn = true };
        var criteria = new TextBox { Text = _criteria.SelectedText, AcceptsReturn = true };
        var description = new TextBox { AcceptsReturn = true, MinHeight = 85 };
        var selected = _evidenceRun == run && _capture is not null && (_files.SelectedItem as ListBoxItem)?.Tag is TrialArtifact { Status: "収集済み" } file
            ? (Capture: _capture.Id, Path: file.Relative) : (Capture: (string?)null, Path: (string?)null);
        var link = new CheckBox { Content = "選択したエビデンスを関連付ける", IsEnabled = selected.Capture is not null };
        var dialog = Dialog("不具合を追加", 480, 460);
        var add = Button("登録", () =>
        {
            if (!string.IsNullOrWhiteSpace(description.Text)) dialog.Close(true);
            return Task.CompletedTask;
        });
        dialog.Content = new StackPanel { Margin = new Thickness(12), Spacing = 6, Children =
            { Label($"第{run.Number}回"), Label("手順の原文・抜粋"), procedure, Label("規格の原文・抜粋"), criteria, Label("観測した現象と実測値"), description, link, add } };
        if (!await dialog.ShowDialog<bool>(this) || Active != run) return;
        run.Defects.Add(new(description.Text!.Trim(), procedure.Text ?? "", criteria.Text ?? "", link.IsChecked == true ? selected.Capture : null, link.IsChecked == true ? selected.Path : null));
        _dirty = true; await SaveAsync(); Refresh();
    }

    private async Task RecordSha()
    {
        if (_busy || Active is not { } run) return;
        var value = new TextBox { Text = run.Sha, PlaceholderText = "試験したビルドのフルコミットSHA" };
        Avalonia.Automation.AutomationProperties.SetAutomationId(value, "TrialShaText");
        var hint = Label("別のビルドを試験している場合は、そのビルド自身のSHAを入力してください。");
        var dialog = Dialog("試験したGitコミット", 610, 250);
        var choose = Button("ローカルリポジトリのHEADを読み込む…", async () =>
        {
            try
            {
                var folders = await dialog.StorageProvider.OpenFolderPickerAsync(new() { Title = "対象のGitリポジトリ", AllowMultiple = false });
                if (folders.FirstOrDefault()?.TryGetLocalPath() is not { } path) return;
                string head = await ReadGit(path, ["rev-parse", "--verify", "HEAD"]);
                string status = await ReadGit(path, ["--no-optional-locks", "-c", "core.fsmonitor=false", "status", "--porcelain"]);
                value.Text = head.Trim();
                hint.Text = status.Length == 0 ? "ローカルのHEADです。実際に試験したビルドと一致することを確認してください。"
                    : "未コミットの変更があります。SHAだけでは試験した内容を特定できません。";
            }
            catch (Exception e) { hint.Text = $"取得できません：{e.Message}"; }
        });
        var save = Button("このSHAを記録", () =>
        {
            if (ValidSha(value.Text?.Trim() ?? "")) dialog.Close(true);
            else hint.Text = "40桁または64桁の16進数のコミットSHAを入力してください。";
            return Task.CompletedTask;
        });
        dialog.Content = new StackPanel { Margin = new Thickness(12), Spacing = 7, Children = { hint, value, Bar(choose, save) } };
        if (!await dialog.ShowDialog<bool>(this) || Active != run) return;
        run.Sha = value.Text!.Trim().ToLowerInvariant(); run.GitNote = hint.Text ?? ""; _dirty = true; await SaveAsync(); Refresh();
    }

    internal static bool ValidSha(string text) => TrialReconcile.ValidSha(text);

    private static async Task<string> ReadGit(string directory, string[] args)
    {
        try
        {
            var result = await WindowsCommandRunner.Shared.RunAsync(
                new("git", args, directory, System.Text.Encoding.UTF8), TimeSpan.FromSeconds(8), CancellationToken.None);
            if (result.ExitCode != 0) throw new IOException(result.StandardError.Trim());
            return result.StandardOutput;
        }
        catch (TimeoutException e) { throw new IOException("Gitの応答がタイムアウトしました。", e); }
    }

    private Window Dialog(string title, int width, int height) => new()
    {
        Title = title, Width = width, Height = height, MinWidth = 360,
        WindowStartupLocation = WindowStartupLocation.CenterOwner
    };
}
