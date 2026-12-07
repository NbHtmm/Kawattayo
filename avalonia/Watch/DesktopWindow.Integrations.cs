using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Media;
using Avalonia.Input.Platform;

namespace ShareFileWatch;

internal sealed partial class DesktopWindow
{
    /// @brief 既存の連携先を共通設定に集約する。監視対象ごとのフック設定は既存の保存処理を使う。
    private Control BuildIntegrationOptions(Window owner)
    {
        var targets = new ComboBox { HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch };
        AutomationProperties.SetName(targets, "更新フックの監視対象");
        targets.ItemTemplate = new FuncDataTemplate<WatchItem>((item, _) =>
        {
            if (item is null) return null;
            var status = __monitor.Hooks.Get(item.Id, item.Path) is null ? "未設定" : "設定済み";
            var row = new TextBlock { Text = $"{Label(item)}  ｜ {status}", TextTrimming = TextTrimming.CharacterEllipsis };
            ToolTip.SetTip(row, item.Path);
            return row;
        });
        var info = IntegrationText("");
        var hooks = new Button { Content = "更新フックを設定…" };
        hooks.Click += async (_, _) =>
        {
            if (targets.SelectedItem is WatchItem item && __state.Items.Contains(item))
            {
                await ConfigureHook(item, owner);
            }
            RefreshIntegrationTargets(targets, hooks, info);
        };
        targets.SelectionChanged += (_, _) => hooks.IsEnabled = targets.SelectedItem is WatchItem;
        var git = Button("Git連携設定を開く…", () => _ = OpenIntegrationGit(owner));
        var body = new StackPanel { Spacing = 8, Margin = new Thickness(12), Children =
        {
            OptionGroup("試験ワークスペース · Git",
                IntegrationText("試験に記録するコミットの取得先として、ローカルのGitリポジトリを登録します。"), git),
            BuildWinMergeOptions(owner),
            OptionGroup("更新監視 · 更新フック",
                IntegrationText("ファイルの追加・更新時に、監視対象ごとに指定したプログラムへ変更ファイルのパスを渡します。"),
                targets, hooks, info),
            BuildLauncherOptions(owner),
            BuildNameTranslationOptions()
        }};
        if (TrafficLabIntegration.Available)
        {
            body.Children.Add(BuildTrafficNodeOptions(owner));
        }
        body.AttachedToVisualTree += (_, _) => RefreshIntegrationTargets(targets, hooks, info);
        return new ScrollViewer { Content = body };
    }

    private void RefreshIntegrationTargets(ComboBox targets, Button hooks, TextBlock info)
    {
        var id = (targets.SelectedItem as WatchItem)?.Id;
        var items = __state.Items.ToArray();
        // 連携画面は設定を参照するだけ。選択や一覧表示ではプログラムを起動しない。
        targets.ItemsSource = null;
        targets.ItemsSource = items;
        targets.SelectedItem = items.FirstOrDefault(x => x.Id == id) ?? items.FirstOrDefault();
        hooks.IsEnabled = targets.SelectedItem is not null;
        info.Text = items.Length == 0 ? "監視対象を登録すると、更新フックを設定できます。" : "";
        info.IsVisible = items.Length == 0;
    }

    private async Task OpenIntegrationGit(Window owner)
    {
        if (trialWorkspace is null)
        {
            ShowTestWorkspace();
        }
        if (trialWorkspace is { } editor)
        {
            await editor.ConfigureGitFromCommon(owner);
        }
    }

    private static Control BuildLauncherOptions(Window owner)
    {
        var commands = new ComboBox
        {
            ItemsSource = new[] { "--show-monitor", "--show-collector" }, SelectedIndex = 0, MinWidth = 155
        };
        AutomationProperties.SetName(commands, "外部ランチャーの起動引数");
        var copied = IntegrationText("");
        var copy = new Button { Content = "引数をコピー" };
        copy.Click += async (_, _) =>
        {
            if (TopLevel.GetTopLevel(owner)?.Clipboard is { } clipboard && commands.SelectedItem is string value)
            {
                await clipboard.SetTextAsync(value);
                copied.Text = value + " をコピーしました。";
            }
        };
        return OptionGroup("外部ランチャー · 起動引数",
            IntegrationText("CLaunchなどに本アプリの実行ファイルと引数を登録すると、起動済みでも指定の画面を開けます。"),
            IntegrationText("更新監視：--show-monitor　差分収集：--show-collector"), Bar(commands, copy), copied);
    }

    private static TextBlock IntegrationText(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };
}
