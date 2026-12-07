using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Chrome;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Automation;
using Avalonia.Styling;

namespace ShareFileWatch;

/// @brief 標準のウィンドウ操作を残し、各画面が選んだコマンドをタイトルバーに並べる。
internal static class WindowCommandBar
{
    private const string MinimizeShape = "M0,5 H10 V6 H0 Z";
    private const string MaximizeShape = "F0 M0,0 H10 V10 H0 Z M1,1 H9 V9 H1 Z";
    private const string RestoreShape = "F0 M0,2 H8 V10 H0 Z M1,3 H7 V9 H1 Z M2,0 H10 V8 H9 V1 H2 Z";
    private const string CloseShape = "M0,0.7 L0.7,0 5,4.3 9.3,0 10,0.7 5.7,5 10,9.3 9.3,10 5,5.7 0.7,10 0,9.3 4.3,5 Z";
    internal static Control Wrap(Window window, Control body, string iconResource, params Button[] buttons)
    {
        const int height = 34;
        window.WindowDecorations = WindowDecorations.BorderOnly;
        window.ExtendClientAreaToDecorationsHint = true;
        window.ExtendClientAreaTitleBarHeightHint = height;
        var commands = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
        foreach (var button in buttons)
        {
            MakeFlat(button);
            WindowDecorationProperties.SetElementRole(button, WindowDecorationsElementRole.User);
            commands.Children.Add(button);
        }
        var minimize = Caption(MinimizeShape, "最小化", () => window.WindowState = WindowState.Minimized);
        var maximize = Caption(MaximizeShape, "最大化", () => window.WindowState = window.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized);
        commands.Children.Add(minimize);
        commands.Children.Add(maximize);
        commands.Children.Add(Caption(CloseShape, "閉じる", window.Close));
        var bar = new DockPanel { Height = height, Margin = new Thickness(8, 0, 0, 0), Background = Brushes.Transparent };
        WindowDecorationProperties.SetElementRole(bar, WindowDecorationsElementRole.TitleBar);
        DockPanel.SetDock(commands, PanelDock.Right);
        bar.Children.Add(commands);
        using var iconStream = typeof(WindowCommandBar).Assembly.GetManifestResourceStream(iconResource)
            ?? throw new InvalidOperationException(iconResource);
        var bitmap = new Avalonia.Media.Imaging.Bitmap(iconStream);
        var icon = new Image { Name = "CaptionIcon", Source = bitmap, Width = 16, Height = 16,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 7, 0), IsHitTestVisible = false };
        DockPanel.SetDock(icon, PanelDock.Left);
        bar.Children.Add(icon);
        window.Closed += (_, _) => bitmap.Dispose();
        var title = new TextBlock { Text = window.Title, FontSize = 14, VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis, IsHitTestVisible = false };
        bar.Children.Add(title);
        DockPanel.SetDock(bar, PanelDock.Top);
        var page = new DockPanel { Children = { bar, body }, Margin = window.OffScreenMargin };
        window.PropertyChanged += (_, e) =>
        {
            // 最大化時に画面外へ出る枠の内側に操作領域を保つ。
            if (e.Property == Window.OffScreenMarginProperty)
            {
                page.Margin = window.OffScreenMargin;
            }
            // 未保存の印など、画面がタイトルを変えたときはタイトルバーの表示も合わせる。
            if (e.Property == Window.TitleProperty)
            {
                title.Text = window.Title;
            }
            if (e.Property == Window.WindowStateProperty)
            {
                bool expanded = window.WindowState == WindowState.Maximized;
                maximize.Content = Glyph(expanded ? RestoreShape : MaximizeShape);
                string name = expanded ? "元に戻す" : "最大化";
                AutomationProperties.SetName(maximize, name);
                ToolTip.SetTip(maximize, name);
            }
        };
        return page;
    }

    private static Button Caption(string glyph, string name, Action action)
    {
        var button = new Button { Content = Glyph(glyph), Width = 42 };
        MakeFlat(button);
        AutomationProperties.SetName(button, name);
        ToolTip.SetTip(button, name);
        WindowDecorationProperties.SetElementRole(button, WindowDecorationsElementRole.User);
        button.Click += (_, _) => action();
        return button;
    }

    private static PathIcon Glyph(string shape) => new() { Data = Geometry.Parse(shape), Width = 10,
        Height = shape == MinimizeShape ? 1 : 10, IsHitTestVisible = false };

    /// @brief 画面ごとの部品（表示・設定など）の後ろに、共通設定・ツールを同じ順で並べてタイトルバーを作る。
    internal static Control WrapTool(Window window, Control body, string iconResource, ToolWindowCommands shared, params Button[] own) =>
        Wrap(window, body, iconResource, [.. own, .. shared.Create(window)]);

    /// @brief 押すと一覧を開くタイトルバー用のボタン（「表示」「設定」など）。
    internal static Button DropDown(string label, string automationId, params Control[] items)
    {
        var menu = new MenuFlyout();
        foreach (var item in items)
        {
            menu.Items.Add(item);
        }
        var button = new Button { Content = label, Flyout = menu };
        AutomationProperties.SetAutomationId(button, automationId);
        return button;
    }

    /// @brief チェックで切り替えるメニュー項目。押すと current の反対を set に渡し、表示は current に合わせる。
    internal static MenuItem Check(string header, string automationId, Func<bool> current, Action<bool> set)
    {
        var item = new MenuItem { Header = header, ToggleType = MenuItemToggleType.CheckBox, IsChecked = current() };
        AutomationProperties.SetAutomationId(item, automationId);
        item.Click += (_, _) =>
        {
            set(!current());
            // メニュー側の切り替えと順序に依らず、実際の状態を表示する。
            Avalonia.Threading.Dispatcher.UIThread.Post(() => item.IsChecked = current());
        };
        // 開くたびに、画面の外で変わった状態も反映する。
        item.AttachedToVisualTree += (_, _) => item.IsChecked = current();
        return item;
    }

    /// @brief 押すと action を実行するメニュー項目。
    internal static MenuItem Item(string header, string automationId, Action action)
    {
        var item = new MenuItem { Header = header };
        AutomationProperties.SetAutomationId(item, automationId);
        item.Click += (_, _) => action();
        return item;
    }

    internal static Button ToolsMenu(Action monitor, Action collector, Action workspace, Action network, Action messages, Action? simulator)
    {
        var menu = new ContextMenu();
        foreach (var (label, show) in new[] { ("更新監視", monitor), ("差分収集…", collector), ("試験ワークスペース", workspace), ("通信マップ", network),
            ("メッセージ定義", messages), ("通信模擬", simulator) })
        {
            // 軽量ビルドでは未搭載の通信模擬をメニューに出さない。
            if (show is null)
            {
                continue;
            }
            var item = new MenuItem { Header = label };
            item.Click += (_, _) => show();
            menu.Items.Add(item);
        }
        var button = new Button { Content = "ツール ▾", ContextMenu = menu };
        button.Click += (_, _) => menu.Open(button);
        return button;
    }

    internal static void SetPin(Button button, bool pinned)
    {
        string label = pinned ? "最前面 ON（固定を解除）" : "最前面 OFF（固定する）";
        // 巡回のステータス更新だけでアイコンを作り直さない。
        if (AutomationProperties.GetName(button) == label)
        {
            return;
        }
        const string outline = "F0 M3,1 H11 V3 H10 V7 L12,9 V10 H7.6 L7,15 6.4,10 H2 V9 L4,7 V3 H3 Z";
        button.Content = new PathIcon { Width = 15, Height = 15, Data = Geometry.Parse(pinned ? outline : outline + " M5,2 V7.5 L3.5,9 H10.5 L9,7.5 V2 Z"),
            RenderTransform = new RotateTransform(pinned ? 0 : 35) };
        AutomationProperties.SetName(button, label);
        ToolTip.SetTip(button, label);
    }

    private static void MakeFlat(Button button)
    {
        button.Background = Brushes.Transparent;
        button.BorderThickness = new Thickness(0);
        button.HorizontalContentAlignment = HorizontalAlignment.Center;
        button.VerticalContentAlignment = VerticalAlignment.Center;
        button.Padding = new Thickness(6, 0);
        button.Margin = new Thickness(0);
        button.Height = 30;
        button.FontSize = 13;
    }
}
