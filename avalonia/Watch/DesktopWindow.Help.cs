using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform.Storage;

namespace ShareFileWatch;

internal sealed partial class DesktopWindow
{
    private Window? __helpWindow;

    private void ShowHelp()
    {
        __helpWindow ??= BuildChild("ヘルプ", BuildLicensePage(), 880, 620);
        ShowChild(__helpWindow);
    }

    private Control BuildLicensePage()
    {
        var documents = EmbeddedLicenses.List();
        var entries = new ComboBox { ItemsSource = documents, MinWidth = 220 };
        var text = new TextBox
        {
            IsReadOnly = true, AcceptsReturn = true,
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            Margin = new Thickness(0, 6, 0, 6)
        };
        entries.SelectionChanged += (_, _) =>
            text.Text = entries.SelectedItem is EmbeddedLicenses.Document document ? document.Read() : "";
        entries.SelectedIndex = 0;

        var save = Button("すべてテキストで保存…", () => _ = SaveLicenses(documents));
        var header = new StackPanel
        {
            Spacing = 6,
            Children =
            {
                new TextBlock { Text = "ライセンスと第三者通知" },
                entries
            }
        };
        return DockPage(header, text, Bar(save));
    }

    private async Task SaveLicenses(EmbeddedLicenses.Document[] documents)
    {
        if (__helpWindow is not { } window) return;
        try
        {
            var file = await window.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "ライセンスと第三者通知を保存",
                SuggestedFileName = "Kawattayo-Licenses.txt",
                DefaultExtension = "txt"
            });
            if (file is null) return;
            await using var stream = await file.OpenWriteAsync();
            // 既存ファイルが選ばれた場合も、以前の長い内容の末尾を残さない。
            if (stream.CanSeek) stream.SetLength(0);
            await using var writer = new StreamWriter(stream);
            foreach (var document in documents)
            {
                await writer.WriteLineAsync($"===== {document.Title} =====");
                await writer.WriteLineAsync(document.Read());
                await writer.WriteLineAsync();
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            WinDesktop.Message($"ライセンスを保存できません：{error.Message}", window.TryGetPlatformHandle()?.Handle ?? 0);
        }
    }
}
