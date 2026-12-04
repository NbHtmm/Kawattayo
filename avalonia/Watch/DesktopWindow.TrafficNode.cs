using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using System.Net.Http;

namespace ShareFileWatch;

internal sealed partial class DesktopWindow
{
    /// @brief 実行ファイルの明示登録と、公式リリースからの導入を同じ設定欄に置く。
    private Control BuildTrafficNodeOptions(Window owner)
    {
        var path = new TextBox { Text = __state.TrafficNodeExecutable, PlaceholderText = "TrafficNode.exe の場所" };
        AutomationProperties.SetName(path, "TrafficNode実行ファイルのパス");
        var status = IntegrationText("");
        var link = new HyperlinkButton { Content = "GitHub Releases", NavigateUri = new(TrafficNodeInstaller.ReleasePage) };
        var choose = new Button { Content = "TrafficNodeを参照…" };
        var save = Button("TrafficNode設定を保存", () => SaveTrafficNodePath(path, status));
        var download = new Button { Content = "GitHubからダウンロード" };
        var progress = new ProgressBar { IsIndeterminate = true, IsVisible = false };
        var cancel = new Button { Content = "ダウンロードを中止", IsVisible = false };
        CancellationTokenSource? active = null;

        choose.Click += async (_, _) =>
        {
            var files = await owner.StorageProvider.OpenFilePickerAsync(new()
            {
                Title = "インストール済みの TrafficNode.exe",
                AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType("TrafficNode実行ファイル") { Patterns = ["TrafficNode.exe"] }]
            });
            if (files.FirstOrDefault()?.TryGetLocalPath() is { } selected)
            {
                path.Text = selected;
            }
        };
        cancel.Click += (_, _) => active?.Cancel();
        owner.Closed += (_, _) => active?.Cancel();
        download.Click += async (_, _) =>
        {
            if (active is not null)
            {
                return;
            }
            using var operation = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            active = operation;
            download.IsEnabled = choose.IsEnabled = save.IsEnabled = path.IsEnabled = false;
            progress.IsVisible = cancel.IsVisible = true;
            status.Text = "GitHubの配布ZIPを確認しています…";
            try
            {
                string installed = await TrafficNodeInstaller.InstallAsync(AppContext.BaseDirectory, operation.Token);
                path.Text = Path.GetRelativePath(AppContext.BaseDirectory, installed);
                SaveTrafficNodePath(path, status);
            }
            catch (OperationCanceledException)
            {
                status.Text = "ダウンロードを中止しました。変更前の登録先はそのままです。";
            }
            catch (Exception error) when (error is HttpRequestException or IOException or InvalidDataException or
                UnauthorizedAccessException or System.Text.Json.JsonException or ArgumentException or
                KeyNotFoundException or InvalidOperationException or FormatException)
            {
                status.Text = "ダウンロードできませんでした。" + error.Message;
            }
            finally
            {
                active = null;
                download.IsEnabled = choose.IsEnabled = save.IsEnabled = path.IsEnabled = true;
                progress.IsVisible = cancel.IsVisible = false;
            }
        };
        return OptionGroup("通信模擬 · TrafficNode",
            IntegrationText("TrafficNodeは別配布です。既に導入したEXEを登録するか、かわったよの隣の plugins フォルダーへ取得します。"),
            path, Bar(choose, save), Bar(link, download, cancel), progress, status);
    }

    private void SaveTrafficNodePath(TextBox path, TextBlock status)
    {
        try
        {
            string value = path.Text?.Trim() ?? "";
            if (value.Length != 0)
            {
                string resolved = TrafficLabIntegration.ResolveExecutable(value);
                string relative = Path.GetRelativePath(AppContext.BaseDirectory, resolved);
                // 持ち運び可能なプラグインだけ相対で保持し、別にインストールしたものは絶対パスにする。
                value = relative.StartsWith(Path.Combine("plugins", "TrafficNode") + Path.DirectorySeparatorChar,
                    StringComparison.OrdinalIgnoreCase) ? relative : resolved;
            }
            __state.TrafficNodeExecutable = value;
            __monitor.UpdateSettings();
            status.Text = value.Length == 0 ? "TrafficNodeの登録を解除しました。" : "TrafficNodeを登録しました。";
        }
        catch (Exception error) when (error is ArgumentException or IOException or UnauthorizedAccessException)
        {
            status.Text = error.Message;
        }
    }
}
