using Avalonia.Controls;
using Avalonia.Platform.Storage;

namespace ShareFileWatch;

internal sealed partial class TestWorkspaceWindow
{
    private readonly Func<string> _winMergeExecutable;

    /// @brief 選択中の行ではなく、実際に右クリックした収集済みファイルを操作する。
    private void AttachEvidenceMenu(ListBoxItem row, TrialArtifact file, TrialRun? run, TrialCapture? capture)
    {
        if (capture is null || run is null || file.Status != "収集済み")
        {
            return;
        }
        var menu = new ContextMenu();
        if (CanOpenWithWindows(file.Name))
        {
            var open = new MenuItem { Header = "既定のアプリで開く" };
            open.Click += (_, _) => OpenCollectedFile(capture, file);
            menu.Items.Add(open);
        }
        var compare = new MenuItem { Header = "差分" };
        compare.Click += async (_, _) => await CompareCollectedFile(run, capture, file);
        menu.Items.Add(compare);
        row.ContextMenu = menu;
    }

    internal static bool CanOpenWithWindows(string name)
    {
        // 実行やリンクの解決ではなく、一般的なデータファイルの関連付けだけを利用する。
        return Path.GetExtension(name).ToLowerInvariant() is
            ".txt" or ".log" or ".csv" or ".tsv" or ".json" or ".xml" or ".ini" or ".yaml" or ".yml" or
            ".md" or ".cfg" or ".conf" or ".pcap" or ".pcapng" or ".cap" or ".evtx" or ".dmp" or
            ".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif" or ".webp" or ".pdf";
    }

    private void OpenCollectedFile(TrialCapture capture, TrialArtifact file)
    {
        try
        {
            if (!WindowsShell.OpenFile(TrialEvidence.ExistingCopy(_store.CapturePath(capture.Id), file)))
            {
                _status.Text = "収集済みファイルを開けません。";
            }
        }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            _status.Text = $"既定のアプリで開けません：{e.Message}";
        }
    }

    private async Task CompareCollectedFile(TrialRun run, TrialCapture capture, TrialArtifact file)
    {
        if (_busy)
        {
            return;
        }
        var executable = _winMergeExecutable() ?? "";
        if (executable.Length == 0)
        {
            _status.Text = "共通設定 → 外部プログラム連携 でWinMergeを登録してください。";
            _openIntegrations?.Invoke(this);
            return;
        }
        try
        {
            var right = TrialEvidence.ExistingCopy(_store.CapturePath(capture.Id), file);
            var previous = PreviousEvidenceVersion(run.Captures, capture, file);
            string? left = previous is { } candidate
                ? TrialEvidence.ExistingCopy(_store.CapturePath(candidate.Capture.Id), candidate.File)
                : await PickEvidenceComparisonFile();
            if (left is null)
            {
                return;
            }
            if (string.Equals(left, right, StringComparison.OrdinalIgnoreCase))
            {
                _status.Text = "比較元には別のファイルを選んでください。";
                return;
            }
            WinMergeIntegration.Open(executable, left, right);
        }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            _status.Text = $"差分を開けません：{e.Message}";
        }
    }

    private async Task<string?> PickEvidenceComparisonFile()
    {
        var chosen = await StorageProvider.OpenFilePickerAsync(new()
            { Title = "前回の収集コピーがないため、比較元ファイルを選択", AllowMultiple = false });
        return chosen.FirstOrDefault()?.TryGetLocalPath();
    }

    internal static (TrialCapture Capture, TrialArtifact File)? PreviousEvidenceVersion(
        IReadOnlyList<TrialCapture> captures, TrialCapture current, TrialArtifact item)
    {
        // 表示中より前の、同じ収集先相対パスに保存されたファイルだけを候補にする。
        var position = captures.ToList().FindIndex(c => c.Id == current.Id);
        for (int i = position - 1; i >= 0; i--)
        {
            var previous = captures[i];
            var match = previous.Files.FirstOrDefault(f => f.Status == "収集済み" &&
                string.Equals(f.Relative, item.Relative, StringComparison.OrdinalIgnoreCase));
            if (match is not null)
            {
                return (previous, match);
            }
        }
        return null;
    }
}
