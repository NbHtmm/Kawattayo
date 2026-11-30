using Avalonia.Controls;
namespace ShareFileWatch;

internal sealed partial class DesktopWindow
{
    private CollectorWindow? collector;
    private TestWorkspaceWindow? trialWorkspace;
    private CommunicationMapWindow? _communicationMap;
    private RestoreCheckpointWindow? restoreWindow;
    private CheckpointCreateWindow? _checkpointCreator;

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
            collector = new(checkpoints, ShowFromTray, ShowCheckpointCreator, BuildToolsMenu, __state, () => __monitor.UpdateSettings(), CommonSettingsButton);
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

    private Button BuildToolsMenu() => WindowCommandBar.ToolsMenu(ShowFromTray, ShowCollector, ShowTestWorkspace, ShowCommunicationMap);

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
