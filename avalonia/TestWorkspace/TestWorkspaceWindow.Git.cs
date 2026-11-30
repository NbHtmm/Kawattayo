using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Platform.Storage;

namespace ShareFileWatch;

internal sealed partial class TestWorkspaceWindow
{
    private readonly Action<Window>? _openIntegrations;

    private Task OpenGitSettings()
    {
        if (_openIntegrations is null)
        {
            return ConfigureGitFromCommon(this);
        }
        _openIntegrations(this);
        return Task.CompletedTask;
    }

    /// @brief 登録済みのローカルリポジトリを表示し、同じボタンから設定を開く。
    private void RefreshGitButton()
    {
        bool linked = !string.IsNullOrWhiteSpace(_preferences.GitDirectory);
        RefreshGitChooser(linked);
        _gitButton.Content = linked ? "Git連携済" : "Gitと連携";
        ToolTip.SetTip(_gitButton, linked ? $"共通設定で連携先を変更：{_preferences.GitDirectory}" : "試験開始時にローカルリポジトリのSHAを記録");
    }

    /// @brief Git連携先を検証して保存する。既存の試験記録は書き換えない。
    internal async Task ConfigureGitFromCommon(Window owner)
    {
        if (_busy)
        {
            return;
        }
        var dialog = Dialog("Git連携設定", 610, 240);
        var folder = new TextBox { Text = _preferences.GitDirectory, PlaceholderText = "ローカルリポジトリのフォルダ" };
        AutomationProperties.SetName(folder, "Gitリポジトリのパス");
        var hint = Label("試験開始時に、このリポジトリのコミットSHAを記録します。設定変更は次に開始する試験から適用されます。");
        var browse = Button("フォルダを選択…", async () =>
        {
            var paths = await dialog.StorageProvider.OpenFolderPickerAsync(new() { Title = "Gitリポジトリを選択", AllowMultiple = false });
            if (paths.FirstOrDefault()?.TryGetLocalPath() is { } path)
            {
                folder.Text = path;
            }
        });
        var cancel = Button("キャンセル", () => { dialog.Close(); return Task.CompletedTask; });
        var unlink = Button("連携を解除", () =>
        {
            if (SaveGitDirectory("", hint))
            {
                dialog.Close();
            }
            return Task.CompletedTask;
        });
        unlink.IsVisible = _preferences.GitDirectory.Length > 0;
        var save = new Button { Content = "連携する", Margin = new Thickness(0, 0, 4, 0) };
        save.Click += async (_, _) =>
        {
            var path = folder.Text?.Trim() ?? "";
            folder.IsEnabled = browse.IsEnabled = save.IsEnabled = unlink.IsEnabled = false;
            hint.Text = "ローカルリポジトリを確認中…";
            try
            {
                if (!Path.IsPathFullyQualified(path))
                {
                    throw new ArgumentException("フォルダを絶対パスで指定してください。");
                }
                path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
                var head = (await ReadGit(path, ["rev-parse", "--verify", "HEAD"])).Trim();
                if (!ValidSha(head))
                {
                    throw new IOException("コミットSHAを読み取れませんでした。");
                }
                if (dialog.IsVisible && SaveGitDirectory(path, hint))
                {
                    dialog.Close();
                }
            }
            catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
            {
                hint.Text = $"連携できません：{e.Message}";
            }
            finally
            {
                folder.IsEnabled = browse.IsEnabled = save.IsEnabled = unlink.IsEnabled = true;
            }
        };
        dialog.Content = new StackPanel { Margin = new Thickness(12), Spacing = 7, Children =
            { hint, Label("Gitリポジトリ"), folder, Bar(browse, save, unlink, cancel) } };
        await dialog.ShowDialog(owner);
    }

    private bool SaveGitDirectory(string path, TextBlock hint)
    {
        string old = _preferences.GitDirectory;
        _preferences.GitDirectory = path;
        try
        {
            _store.Save(_preferences);
            if (!string.Equals(old, path, StringComparison.OrdinalIgnoreCase)) _pendingGit = null;
            RefreshGitButton();
            return true;
        }
        catch (Exception e)
        {
            _preferences.GitDirectory = old;
            hint.Text = $"設定を保存できません：{e.Message}";
            return false;
        }
    }
}
