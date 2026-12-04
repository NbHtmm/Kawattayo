using Avalonia.Controls;
using Avalonia.Threading;
namespace ShareFileWatch;

internal sealed partial class DesktopWindow
{
    private CollectorWindow? collector;
    private TestWorkspaceWindow? trialWorkspace;
    private CommunicationMapWindow? _communicationMap;
    private RestoreCheckpointWindow? restoreWindow;
    private CheckpointCreateWindow? _checkpointCreator;
    private readonly TrafficLabIntegration _trafficLab = new();

    internal void ActivateWindow(WindowRequest request)
    {
        if (__closing) return;
        if (request == WindowRequest.Collector) ShowCollector();
        else ShowFromTray();
    }

    internal void ShowCollector()
    {
        if (__closing) return;
        if (collector is null)
        {
            collector = new(checkpoints, ShowCheckpointCreator, BuildToolsMenu, __state, () => __monitor.UpdateSettings(), CommonSettingsButton);
            collector.RestoreBusy = () => restoreWindow?.IsMutating == true;
            collector.OpenRestore = ShowRestoreManager;
            collector.Closed += (_, _) =>
            {
                collector = null;
                RestoreMonitorIfOnlyWindow();
            };
            // 所有ウィンドウにしない。監視画面をトレイへ隠してもこちらは残す。
            collector.Show();
        }
        FocusTool(collector);
    }

    private Button BuildToolsMenu() => WindowCommandBar.ToolsMenu(ShowFromTray, ShowCollector, ShowTestWorkspace,
        ShowCommunicationMap, TrafficLabIntegration.Available ? ShowTrafficLab : null);

    private void ShowTrafficLab()
    {
        if (__closing) return;
        try
        {
            AppLog.Info("traffic_lab.open");
            _trafficLab.Open(__state.TrafficNodeExecutable, error => Dispatcher.UIThread.Post(() => ShowTrafficLabError(error)));
        }
        catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
        {
            ShowTrafficLabError(e);
        }
    }

    private void ShowTrafficLabError(Exception cause)
    {
        AppLog.Warning("traffic_lab.launch_failed", cause);
        if (__closing)
        {
            return;
        }
        var error = new Window { Title = "通信模擬", Width = 510, SizeToContent = SizeToContent.Height };
        var close = new Button { Content = "閉じる" };
        close.Click += (_, _) => error.Close();
        error.Content = new StackPanel { Spacing = 12, Margin = new Avalonia.Thickness(16), Children =
        {
            new TextBlock { Text = cause.Message, TextWrapping = Avalonia.Media.TextWrapping.Wrap }, close
        } };
        error.Show();
    }

    /// @brief 通信マップは独立ウィンドウとし、更新監視を閉じない。
    private void ShowCommunicationMap()
    {
        if (__closing)
        {
            return;
        }
        if (_communicationMap is null)
        {
            _communicationMap = new(BuildToolsMenu, CommonSettingsButton);
            _communicationMap.Closed += (_, _) =>
            {
                _communicationMap = null;
                RestoreMonitorIfOnlyWindow();
            };
            _communicationMap.Show();
        }
        FocusTool(_communicationMap);
    }

    private void ShowTestWorkspace()
    {
        if (__closing) return;
        if (trialWorkspace is null)
        {
            trialWorkspace = new(checkpoints, AppContext.BaseDirectory, ShowCheckpointCreator, BuildToolsMenu, CommonSettingsButton, owner => ShowCommonSettings(owner, integrations: true), () => __state.WinMergeExecutable)
            {
                RestoreBusy = () => restoreWindow?.IsMutating == true
            };
            trialWorkspace.Closed += (_, _) => { trialWorkspace = null; RestoreMonitorIfOnlyWindow(); };
            trialWorkspace.Show();
        }
        FocusTool(trialWorkspace);
    }

    private async Task ShowCheckpointCreator(Window owner)
    {
        // 復元中のファイルからチェックポイントを作ったり、登録画面を二重に開いたりしない。
        if (restoreWindow?.IsMutating == true || __closing)
        {
            return;
        }
        if (_checkpointCreator is { } current)
        {
            FocusTool(current);
            return;
        }
        var dialog = new CheckpointCreateWindow(checkpoints, __state.CollectorRecursive, __state.CollectorExclusions);
        _checkpointCreator = dialog;
        CheckpointInfo? created;
        try
        {
            created = await dialog.ShowDialog<CheckpointInfo?>(owner);
        }
        finally
        {
            _checkpointCreator = null;
        }
        if (created is not null && trialWorkspace is { } workspace && ReferenceEquals(owner, workspace))
        {
            workspace.SelectCreatedCheckpoint(created.Id);
        }
        if (created is not null && collector is { } collection)
        {
            await collection.SelectCreatedCheckpoint(created.Id);
        }
    }

    private void ShowRestoreManager()
    {
        if (collector is not { } window || __closing) return;
        if (restoreWindow is null)
        {
            restoreWindow = new(new RestoreCheckpoint(AppContext.BaseDirectory),
                () => _checkpointCreator is not null || collector?.CollectionBusy == true || trialWorkspace?.HasOpenTrial == true);
            restoreWindow.Closed += (_, _) => restoreWindow = null;
            restoreWindow.Show(window);
        }
        FocusTool(restoreWindow);
    }

    private void RestoreMonitorIfOnlyWindow()
    {
        if (!__closing && !IsVisible && !__native.IsVisible && collector?.IsVisible != true && trialWorkspace?.IsVisible != true && _communicationMap?.IsVisible != true)
            ShowFromTray();
    }

    private static void FocusTool(Window window)
    {
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        window.Activate();
    }
}
