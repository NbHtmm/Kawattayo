using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace ShareFileWatch;

internal sealed partial class DesktopWindow
{
    private readonly TextBlock __scope = new() { TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock __emptyInbox = new()
    {
        Text = "未読の変更はありません", IsHitTestVisible = false,
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
    };
    private readonly TextBlock __registered = new() { VerticalAlignment = VerticalAlignment.Center };
    private Window? __targetsWindow, __settingsWindow, __historyWindow;
    private Button? __pin, __pause, __failures, __detailsToggle;

    // メイン画面は未読専用。設定と履歴は WinForms 版と同じく独立したウィンドウにする。
    private Control BuildMainPage()
    {
        __pin = Button("", TogglePinned);
        var commands = Bar(Button("↻ 更新", () => _ = __monitor.Scan()), Button("監視対象", ShowTargets), Button("履歴", ShowHistory));
        commands.HorizontalAlignment = HorizontalAlignment.Right;
        __summary.VerticalAlignment = VerticalAlignment.Center;
        var header = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(commands, PanelDock.Right);
        header.Children.Add(commands);
        header.Children.Add(__summary);

        __failures = Button("", ShowFailures);
        var status = new DockPanel { Margin = new Thickness(0, 3, 0, 0) };
        DockPanel.SetDock(__failures, PanelDock.Right);
        status.Children.Add(__failures);
        status.Children.Add(__status);
        __status.VerticalAlignment = VerticalAlignment.Center;
        __status.TextTrimming = TextTrimming.CharacterEllipsis;
        ToolTip.SetTip(__status, "");
        return WindowCommandBar.Wrap(this, DockPage(header, BuildInbox(), status), "folder-bell-caption.png", __pin,
            Button("設定…", ShowSettings), CommonSettingsButton(this), Button("ヘルプ…", ShowHelp), BuildToolsMenu());
    }

    private void TogglePinned()
    {
        __state.Pinned = !__state.Pinned;
        ApplyAppearance();
        RefreshStatus();
        __monitor.UpdateSettings();
    }

    private Control BuildInbox()
    {
        __detailsToggle = Button("詳細 ▾", ToggleDetails);
        __downloadButton = Button("ダウンロード…", () =>
        {
            if (__downloadStop is { } stop) stop.Cancel();
            else _ = DownloadRows(Selected(__inbox), false);
        });
        RefreshDownloadButton();
        var actions = Bar(__downloadButton, Button("すべて展開", ExpandAll), Button("すべて折りたたむ", CollapseAll),
            Button("消失通知を消す", __monitor.ClearDeleted), __detailsToggle);
        actions.HorizontalAlignment = HorizontalAlignment.Right;
        var lower = new StackPanel();
        lower.Children.Add(__scope);
        lower.Children.Add(actions);
        lower.Children.Add(__detailsBox);
        var list = new Grid();
        list.Children.Add(__inbox);
        list.Children.Add(__emptyInbox);
        return DockPage(BuildHeadings(__inbox), list, lower);
    }

    private static Control DockPage(Control? header, Control body, Control? footer = null)
    {
        var page = new DockPanel { Margin = new Thickness(8, 3) };
        if (header is not null)
        {
            DockPanel.SetDock(header, PanelDock.Top);
            page.Children.Add(header);
        }
        if (footer is not null)
        {
            DockPanel.SetDock(footer, PanelDock.Bottom);
            page.Children.Add(footer);
        }
        page.Children.Add(body);
        return page;
    }

    private void ShowSettings()
    {
        __settingsWindow ??= BuildChild("設定", BuildPreferences(), 900, 650);
        ShowChild(__settingsWindow);
    }

    private void ShowTargets()
    {
        __targetsWindow ??= BuildChild("監視対象", BuildTargets(), 960, 530,
            Button("設定…", ShowSettings), Button("共通設定…", () => ShowCommonSettings(__targetsWindow ?? this)));
        ShowChild(__targetsWindow);
    }

    private void ShowFailures()
    {
        ShowTargets();
        var failed = __targets.Items.OfType<Row>().FirstOrDefault(r => r.Target?.Error is not null);
        if (failed is not null)
        {
            __targets.SelectedItems?.Clear();
            __targets.SelectedItem = failed;
            __targets.ScrollIntoView(failed);
        }
    }

    private void ShowHistory()
    {
        __historyWindow ??= BuildChild("変更履歴", BuildHistory(), 870, 440);
        ShowChild(__historyWindow);
    }

    private Window BuildChild(string title, Control content, int width, int height, params Button[] commands)
    {
        var window = new Window
        {
            Title = $"{AppDefaults.AppName} | {title}", Icon = Icon, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = width, Height = height, MinWidth = 380, MinHeight = 260, ShowInTaskbar = false
        };
        window.Content = WindowCommandBar.Wrap(window, content, "folder-bell-caption.png", commands);
        TableRowSurface.ApplyListStyle(window);
        // 非表示にすることで設定の入力や履歴の検索を再表示時にも維持する。
        window.Closing += (_, e) =>
        {
            if (__closed) return;
            e.Cancel = true;
            window.Hide();
        };
        return window;
    }

    private void ShowChild(Window window)
    {
        ApplyAppearance();
        if (!window.IsVisible) window.Show(this);
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        window.Activate();
        RefreshVisibleList();
        RefreshStatus();
    }

    private static Control SelectionFooter(ListBox list, string empty = "")
    {
        var footer = new TextBox { IsReadOnly = true, Text = empty, Margin = new Thickness(0, 3, 0, 0) };
        list.SelectionChanged += (_, _) => footer.Text = Selected(list).FirstOrDefault() is { } row
            ? row.Path + (row.Target?.Error is { } error ? $"  ｜  {error}" : "") : empty;
        return footer;
    }

    private void HideToTray()
    {
        if (__settingsWindow?.IsVisible == true) __settingsWindow.Hide();
        if (__targetsWindow?.IsVisible == true) __targetsWindow.Hide();
        if (__historyWindow?.IsVisible == true) __historyWindow.Hide();
        Hide();
    }


    private void CloseChildWindows()
    {
        __commonSettingsWindow?.Close();
        __settingsWindow?.Close();
        __targetsWindow?.Close();
        __historyWindow?.Close();
        _communicationMap?.Close();
        _messageDefinitions?.Close();
        trialWorkspace?.Close();
        collector?.Close();
    }

    private Control BuildTargetToolbar()
    {
        var add = new Button { Content = "＋ 追加 ▾" };
        var menu = new ContextMenu();
        var folder = new MenuItem { Header = "フォルダを選択…" };
        folder.Click += (_, _) => _ = Pick(true);
        var file = new MenuItem { Header = "ファイルを選択…" };
        file.Click += (_, _) => _ = Pick(false);
        menu.Items.Add(folder);
        menu.Items.Add(file);
        add.Click += (_, _) => menu.Open(add);
        __pause = Button("照会を中断", __monitor.PauseOrResume);
        return Bar(add, __registered, __pause);
    }
}
