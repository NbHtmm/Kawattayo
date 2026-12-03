using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;

namespace ShareFileWatch;

internal sealed partial class TestWorkspaceWindow
{
    private const int GitRecentCount = 20, GitHistoryPageSize = 50;
    private const string SelectedGitNote = "Git履歴から選択したコミットです。試験対象のビルドと一致するか確認してください。";
    private sealed record GitCommit(string Sha, string Subject)
    {
        internal string Label => $"{ShortSha(Sha)}  {Subject}";
    }

    private (TrialProject Project, TrialCase Case, string Sha)? _pendingGit;
    private Button _chooseGitCommit = null!;

    private string? PendingCommit(TrialProject project, TrialCase item) =>
        _pendingGit is { } pending && ReferenceEquals(pending.Project, project) && ReferenceEquals(pending.Case, item)
            ? pending.Sha : null;

    private void RefreshGitChooser(bool linked)
    {
        _chooseGitCommit.IsVisible = linked;
        _chooseGitCommit.IsEnabled = _case is not null;
        var sha = Active?.Sha ?? (_project is { } p && _case is { } item ? PendingCommit(p, item) : null);
        _chooseGitCommit.Content = string.IsNullOrEmpty(sha) ? "SHAを選択 ▾" : $"SHA：{ShortSha(sha)} ▾";
        ToolTip.SetTip(_chooseGitCommit, string.IsNullOrEmpty(sha) ? "直近20件のコミットから選ぶ" : sha);
    }

    /// @brief 現在のHEADから到達できる直近20件を表示する。選択は現在の試験項目だけに適用する。
    private async Task OpenRecentGitCommits()
    {
        if (_busy || _project is not { } project || _case is not { } item || _preferences.GitDirectory.Length == 0)
        {
            return;
        }
        var run = Active;
        var directory = _preferences.GitDirectory;
        GitCommit[] page = [];
        _chooseGitCommit.IsEnabled = false;
        try
        {
            await Work(async stop => page = await ReadCommitPage(directory, "HEAD", 0, GitRecentCount + 1, stop));
        }
        finally
        {
            RefreshGitButton();
        }
        if (page.Length == 0 || !CanChooseCommit(directory, project, item, run))
        {
            return;
        }
        var menu = new ContextMenu();
        foreach (var commit in page.Take(GitRecentCount))
        {
            var entry = new MenuItem { Header = ShortCommitLabel(commit) };
            ToolTip.SetTip(entry, $"{commit.Sha}\n{commit.Subject}");
            entry.Click += async (_, _) => await ApplyCommit(directory, project, item, run, commit);
            menu.Items.Add(entry);
        }
        if (page.Length > GitRecentCount)
        {
            var older = new MenuItem { Header = "さらに前のコミット…" };
            older.Click += async (_, _) =>
            {
                var selected = await ChooseOlderCommit(directory, page[0].Sha);
                if (selected is not null)
                {
                    await ApplyCommit(directory, project, item, run, selected);
                }
            };
            menu.Items.Add(new Separator());
            menu.Items.Add(older);
        }
        menu.Open(_chooseGitCommit);
    }

    private bool CanChooseCommit(string directory, TrialProject project, TrialCase item, TrialRun? run) =>
        !_busy && IsVisible && ReferenceEquals(_project, project) && ReferenceEquals(_case, item) &&
        ReferenceEquals(Active, run) && string.Equals(directory, _preferences.GitDirectory, StringComparison.OrdinalIgnoreCase);

    private async Task ApplyCommit(string directory, TrialProject project, TrialCase item, TrialRun? run, GitCommit commit)
    {
        if (!CanChooseCommit(directory, project, item, run))
        {
            return;
        }
        if (run is null)
        {
            _pendingGit = (project, item, commit.Sha);
            RefreshGitButton();
            _status.Text = $"次の試験で {ShortSha(commit.Sha)} を記録します。";
            return;
        }

        var previous = (run.Sha, run.GitNote);
        run.Sha = commit.Sha;
        run.GitNote = SelectedGitNote;
        _dirty = true;
        if (!await SaveAsync())
        {
            (run.Sha, run.GitNote) = previous;
            return;
        }
        Refresh();
        if (!_publishPending)
        {
            _status.Text = $"試験のSHAを {ShortSha(commit.Sha)} に変更しました。";
        }
    }

    private async Task<GitCommit?> ChooseOlderCommit(string directory, string anchor)
    {
        var dialog = Dialog("Gitコミット履歴", 730, 475);
        var list = new ListBox();
        AutomationProperties.SetName(list, "過去のコミット");
        var hint = Label("");
        int skip = GitRecentCount;
        bool loading = false;
        var use = Button("このSHAを選択", () =>
        {
            if (list.SelectedItem is ListBoxItem { Tag: GitCommit commit })
            {
                dialog.Close(commit);
            }
            return Task.CompletedTask;
        });
        var newer = new Button { Content = "前のページ" };
        var older = new Button { Content = "次のページ" };
        var cancel = Button("キャンセル", () => { dialog.Close(null); return Task.CompletedTask; });
        list.SelectionChanged += (_, _) => use.IsEnabled = !loading && list.SelectedItem is not null;
        async Task LoadPage(int nextSkip)
        {
            if (loading) return;
            loading = true;
            newer.IsEnabled = older.IsEnabled = use.IsEnabled = false;
            try
            {
                var page = await ReadCommitPage(directory, anchor, nextSkip, GitHistoryPageSize + 1, _lifetime.Token);
                if (!dialog.IsVisible) return;
                skip = nextSkip;
                var rows = page.Take(GitHistoryPageSize).Select(MakeCommitRow).ToArray();
                list.ItemsSource = rows;
                hint.Text = rows.Length == 0 ? "コミットがありません。" : $"{skip + 1:N0} ～ {skip + rows.Length:N0} 件目";
                newer.IsEnabled = skip > GitRecentCount;
                older.IsEnabled = page.Length > GitHistoryPageSize;
            }
            catch (Exception e) when (e is IOException or ArgumentException or System.ComponentModel.Win32Exception)
            {
                hint.Text = $"Git履歴を読み込めません：{e.Message}";
            }
            catch (OperationCanceledException) { }
            finally { loading = false; use.IsEnabled = list.SelectedItem is not null; }
        }
        newer.Click += async (_, _) => await LoadPage(skip - GitHistoryPageSize);
        older.Click += async (_, _) => await LoadPage(skip + GitHistoryPageSize);
        dialog.Opened += async (_, _) => await LoadPage(skip);
        var bottom = new StackPanel { Spacing = 6, Children = { hint, Bar(newer, older, use, cancel) } };
        DockPanel.SetDock(bottom, PanelDock.Bottom);
        dialog.Content = new DockPanel { Margin = new Thickness(12), Children = { bottom, list } };
        return await dialog.ShowDialog<GitCommit?>(this);
    }

    private static ListBoxItem MakeCommitRow(GitCommit commit)
    {
        var row = new ListBoxItem
        {
            Content = new TextBlock { Text = commit.Label, TextTrimming = TextTrimming.CharacterEllipsis }, Tag = commit
        };
        AutomationProperties.SetName(row, commit.Label);
        ToolTip.SetTip(row, $"{commit.Sha}\n{commit.Subject}");
        return row;
    }

    private static string ShortCommitLabel(GitCommit commit) =>
        commit.Label.Length > 88 ? commit.Label[..87] + "…" : commit.Label;

    private static async Task<GitCommit[]> ReadCommitPage(string directory, string anchor, int skip, int count,
        CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        // 引数を分離し、ページの起点を先頭コミットに固定して、途中の履歴更新で選択対象がずれないようにする。
        var result = await ReadGit(directory, ["--no-pager", "-c", "i18n.logOutputEncoding=UTF-8", "log",
            "--no-show-signature", "--no-notes", "--format=%H%x09%s", $"--skip={skip}", $"-n{count}", anchor, "--"]);
        cancellation.ThrowIfCancellationRequested();
        return result.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.TrimEnd('\r').Split('\t', 2))
            .Where(fields => fields.Length == 2 && ValidSha(fields[0]))
            .Select(fields => new GitCommit(fields[0], fields[1])).ToArray();
    }
}
