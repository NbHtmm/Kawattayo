using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Platform.Storage;

namespace ShareFileWatch;

internal sealed partial class DesktopWindow
{
    /// @brief WinMergeを登録し、利用者が選んだ2ファイルを読み取り専用で開く。
    private Control BuildWinMergeOptions(Window owner)
    {
        var path = new TextBox { Text = __state.WinMergeExecutable ?? "", PlaceholderText = @"C:\Program Files\WinMerge\WinMergeU.exe" };
        AutomationProperties.SetName(path, "WinMerge実行ファイルのパス");
        var status = IntegrationText("");
        var compare = new Button { Content = "2ファイルを比較…" };
        var choose = new Button { Content = "参照…" };
        choose.Click += async (_, _) =>
        {
            var files = await owner.StorageProvider.OpenFilePickerAsync(new()
            {
                Title = "WinMergeの実行ファイル", AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType("WinMerge実行ファイル") { Patterns = ["WinMergeU.exe", "WinMerge.exe"] }]
            });
            if (files.FirstOrDefault()?.TryGetLocalPath() is { } selected)
            {
                path.Text = selected;
            }
        };
        compare.Click += async (_, _) => await CompareWithWinMerge(owner);
        var save = Button("WinMerge設定を保存", () =>
        {
            try
            {
                var value = path.Text?.Trim() ?? "";
                __state.WinMergeExecutable = value.Length == 0 ? "" : ResolveWinMerge(value);
                __monitor.UpdateSettings();
                compare.IsEnabled = __state.WinMergeExecutable.Length != 0;
                status.Text = compare.IsEnabled ? "WinMergeを登録しました。" : "WinMergeの登録を解除しました。";
            }
            catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException)
            {
                status.Text = e.Message;
            }
        });
        compare.IsEnabled = !string.IsNullOrEmpty(__state.WinMergeExecutable);
        return OptionGroup("ファイル比較 · WinMerge",
            IntegrationText("インストール済みのWinMergeを登録します。比較するファイルは両方とも読み取り専用で開きます。"),
            path, Bar(choose, save, compare), status);
    }

    private async Task CompareWithWinMerge(Window owner)
    {
        var dialog = new Window { Title = "WinMergeでファイルを比較", Width = 630, Height = 280,
            MinWidth = 450, MinHeight = 260, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var left = new TextBox { PlaceholderText = "左側に表示するファイルのパス" };
        var right = new TextBox { PlaceholderText = "右側に表示するファイルのパス" };
        AutomationProperties.SetName(left, "比較ファイル（左）");
        AutomationProperties.SetName(right, "比較ファイル（右）");
        var hint = IntegrationText("比較したい2つのファイルを指定してください。");
        var compare = Button("WinMergeで開く", () =>
        {
            try
            {
                var a = Checkpoints.NormalizeTarget(left.Text ?? "");
                var b = Checkpoints.NormalizeTarget(right.Text ?? "");
                if (!File.Exists(a) || !File.Exists(b))
                {
                    throw new IOException("存在するファイルを2つ指定してください。");
                }
                var exe = ResolveWinMerge(__state.WinMergeExecutable);
                using var process = Process.Start(WinMergeStartInfo(exe, a, b)) ?? throw new IOException("WinMergeを起動できません。");
                dialog.Close();
            }
            catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
            {
                hint.Text = e.Message;
            }
        });
        dialog.Content = new StackPanel { Margin = new Thickness(12), Spacing = 6, Children = {
            hint, WinMergeFileRow(dialog, left, "左側"), WinMergeFileRow(dialog, right, "右側"),
            Bar(compare, Button("キャンセル", () => dialog.Close())) } };
        await dialog.ShowDialog(owner);
    }

    private static Control WinMergeFileRow(Window owner, TextBox field, string label)
    {
        var browse = new Button { Content = label + "のファイルを選択…" };
        browse.Click += async (_, _) =>
        {
            var files = await owner.StorageProvider.OpenFilePickerAsync(new() { Title = label + "のファイル", AllowMultiple = false });
            if (files.FirstOrDefault()?.TryGetLocalPath() is { } path)
            {
                field.Text = path;
            }
        };
        DockPanel.SetDock(browse, Dock.Right);
        return new DockPanel { Children = { browse, field } };
    }

    private static string ResolveWinMerge(string raw)
    {
        var path = Checkpoints.NormalizeTarget(raw);
        if (path.StartsWith(@"\\") ||
            !new[] { "WinMergeU.exe", "WinMerge.exe" }.Contains(Path.GetFileName(path), StringComparer.OrdinalIgnoreCase) ||
            !File.Exists(path))
        {
            throw new ArgumentException("このPCにある WinMergeU.exe または WinMerge.exe を選んでください。");
        }
        return path;
    }

    internal static ProcessStartInfo WinMergeStartInfo(string executable, string left, string right)
    {
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(executable)! };
        // 各パスを個別引数として渡す。/wl・/wr は双方読み取り専用、/u は比較先を履歴に残さない。
        foreach (var arg in new[] { "/wl", "/wr", "/u", left, right })
        {
            start.ArgumentList.Add(arg);
        }
        return start;
    }
}
