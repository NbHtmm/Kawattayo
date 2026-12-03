using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using System.Text.Json;

namespace ShareFileWatch;

internal sealed partial class CommunicationMapWindow
{
    /// @brief 通信マップの設定とアプリ共通設定をタイトルバー上で分ける。
    private Button MapSettingsButton()
    {
        var button = new Button { Content = "設定" };
        AutomationProperties.SetAutomationId(button, "CommunicationMapSettings");
        button.Click += async (_, _) => await CreateSettingsWindow().ShowDialog(this);
        return button;
    }

    /// @brief ダイアログの値は保存成功後に反映し、キャンセル時は元のままにする。
    private Window CreateSettingsWindow()
    {
        var display = _preferences.Display;
        var dialog = new Window
        {
            Title = "通信マップの設定", Width = 510, SizeToContent = SizeToContent.Height, MaxHeight = 650,
            CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        AutomationProperties.SetAutomationId(dialog, "CommunicationMapSettingsWindow");
        var interval = new NumericUpDown
        {
            Minimum = MapDisplayPreferences.MinRefreshSeconds, Maximum = MapDisplayPreferences.MaxRefreshSeconds,
            Value = display.RefreshSeconds, Increment = 1, FormatString = "0", Width = 105,
            HorizontalAlignment = HorizontalAlignment.Left,
            IsEnabled = !display.AlwaysObserve
        };
        AutomationProperties.SetAutomationId(interval, "MapConnectionInterval");
        var routing = new ComboBox
        {
            ItemsSource = new[] { "折れ線", "折れ線＋直線", "直線" },
            SelectedIndex = display.StraightOnly ? 2 : display.PreferStraightLinks ? 1 : 0
        };
        AutomationProperties.SetAutomationId(routing, "MapLinkStyle");
        var external = new CheckBox { Content = "別ホストとの接続を表示", IsChecked = display.ShowExternal };
        var udp = new CheckBox { Content = "UDPポートと通信線を表示", IsChecked = display.ShowUdp };
        var bundle = new CheckBox { Content = "同じIP間の接続をポートにかかわらず1本にまとめる", IsChecked = display.BundleByAddress };
        var history = new CheckBox { Content = "送受信イベント欄を表示", IsChecked = display.ShowTimeline };
        var role = new CheckBox { Content = "図に S / C（推定の役割）を表示", IsChecked = display.ShowRoles };
        var auto = new CheckBox { Content = "通信マップを開いている間は常に観測", IsChecked = display.AlwaysObserve };
        var autoTrace = new CheckBox { Content = "表示中の別ホストを自動で経路調査", IsChecked = display.TraceVisibleHosts };
        var traceInterval = new NumericUpDown
        {
            Minimum = MapDisplayPreferences.MinTraceRefreshSeconds, Maximum = MapDisplayPreferences.MaxTraceRefreshSeconds,
            Value = display.TraceRefreshSeconds, Increment = 30, FormatString = "0", Width = 105,
            HorizontalAlignment = HorizontalAlignment.Left, IsEnabled = display.TraceVisibleHosts
        };
        AutomationProperties.SetAutomationId(traceInterval, "MapTraceInterval");
        auto.IsCheckedChanged += (_, _) => interval.IsEnabled = auto.IsChecked != true;
        autoTrace.IsCheckedChanged += (_, _) => traceInterval.IsEnabled = autoTrace.IsChecked == true;
        var notice = Label(_preferencesBlocked ? "設定を読み込めなかったため、上書きはできません。" : "");
        notice.Foreground = Brushes.IndianRed;
        var save = ActionButton("保存", () =>
        {
            var next = new MapDisplayPreferences((int)(interval.Value ?? display.RefreshSeconds),
                external.IsChecked == true, udp.IsChecked == true, history.IsChecked == true, role.IsChecked == true, auto.IsChecked == true, autoTrace.IsChecked == true,
                routing.SelectedIndex == 1, (int)(traceInterval.Value ?? display.TraceRefreshSeconds),
                bundle.IsChecked == true, StraightOnly: routing.SelectedIndex == 2);
            // 保存できなければ設定画面を開いたままにし、再試行やキャンセルを可能にする。
            if (TrySaveDisplayPreferences(next))
            {
                dialog.Close();
            }
            else
            {
                notice.Text = "設定を保存できませんでした。保存先と権限を確認してください。";
            }
        });
        save.IsEnabled = !_preferencesBlocked;
        save.IsDefault = true;
        var cancel = ActionButton("キャンセル", dialog.Close);
        cancel.IsCancel = true;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right, Children = { cancel, save } };
        var form = new StackPanel { Spacing = 9, Margin = new Thickness(20), Children = {
            new TextBlock { Text = "通信マップの設定", FontSize = 19, FontWeight = FontWeight.SemiBold },
            SectionTitle("表示と更新"), Label("更新周期（秒）"), interval,
            Label("Windowsの接続一覧を読む間隔です。常時観測中は3秒間隔で照合します。"),
            Label("配線の表示形式"), routing,
            Label("直線は迂回や交差のアーチを描かず、ピン同士を直接結びます。"),
            new Separator(), external, udp, bundle, history, role,
            new Separator(), SectionTitle("送受信の観測（ETW）"), auto,
            Label("画面を閉じると停止します。本文は取得せず、自動でファイルに保存しません。"),
            new Separator(), SectionTitle("自動経路調査（tracert）"), autoTrace,
            Label("有効にすると、図に出ている別ホストへ実際にICMPを送信します。調査が許可された環境で使ってください。"),
            Label("同じホストを再調査する間隔（秒）"), traceInterval, notice } };
        buttons.Margin = new Thickness(20, 8, 20, 16);
        DockPanel.SetDock(buttons, PanelDock.Bottom);
        var scroll = new ScrollViewer { Content = form,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto };
        dialog.Content = new DockPanel { Children = { buttons, scroll } };
        return dialog;
    }

    /// @brief 既存の用途名と表示セットを維持したまま表示設定を保存する。
    private bool TrySaveDisplayPreferences(MapDisplayPreferences next)
    {
        var original = _preferences.Display;
        _preferences.Display = next.Normalize();
        try
        {
            CommunicationMapSettings.Save(_preferences, OrganizationPath);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            _preferences.Display = original;
            AppLog.Warning("map.preferences.save_failed", e);
            return false;
        }
        ApplyDisplayPreferences();
        // 観測方法が変わった場合のみ、現在のセッションを作り直す。
        if (original.AlwaysObserve != _preferences.Display.AlwaysObserve)
        {
            ResetObservationMode();
        }
        if (original.TraceVisibleHosts != _preferences.Display.TraceVisibleHosts)
        {
            ResetTraces();
            _ = QueueTrace();
        }
        return true;
    }

    /// @brief 保存した表示設定を反映する。ツールバーのチェックはその場だけの絞り込み。
    private void ApplyDisplayPreferences()
    {
        var display = _preferences.Display;
        _timer.Interval = TimeSpan.FromSeconds(display.SnapshotRefreshSeconds);
        _externalToggle.IsChecked = display.ShowExternal;
        _udpToggle.IsChecked = display.ShowUdp;
        // 初期化でペインが未構築の場合は、後の組み立てで同じ設定を反映する。
        if (_historyPane is not null)
        {
            _historyPane.IsVisible = !_showingReplay && display.ShowTimeline;
        }
        if (_showingReplay) RefreshReplayTopology(reset: true);
        else Render(true);
    }
}
