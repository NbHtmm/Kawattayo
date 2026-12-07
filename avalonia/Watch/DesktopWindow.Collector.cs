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
    private MessageDefinitionWindow? _messageDefinitions;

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
        ShowCommunicationMap, () => ShowMessageDefinitions(), TrafficLabIntegration.Available ? ShowTrafficLab : null);

    /// @brief 共有のメッセージ定義を編集する独立ウィンドウを開く。select を指定すると、その定義を選んで開く。
    internal void ShowMessageDefinitions(string? select = null)
    {
        // 終了処理中は新しい画面を開かない。
        if (__closing)
        {
            return;
        }
        // まだ開いていないときだけ作り、開いているときは前面に出すだけにする。
        if (_messageDefinitions is null)
        {
            var view = new MessageDefinitionView(TrafficLabIntegration.RegistrationDirectory)
            {
                TranslationOptions = () => __state.NameTranslation,
                DesignChecksOff = () => __state.MessageDesignChecksOff ?? [],
                SaveDesignChecksOff = off =>
                {
                    // すべて検査する既定の状態は、設定に書かない。
                    __state.MessageDesignChecksOff = off.Length == 0 ? null : off;
                    __monitor.UpdateSettings();
                },
                OpenTranslationSettings = owner => ShowCommonSettings(owner, integrations: true),
                SaveTranslationOptions = options =>
                {
                    __state.NameTranslation = options;
                    __monitor.UpdateSettings();
                }
            };
            _messageDefinitions = new(view, new ToolWindowCommands(CommonSettingsButton, BuildToolsMenu));

            _messageDefinitions.Saved += () => _communicationMap?.ReloadMessageDefinitions();
            _messageDefinitions.Closed += (_, _) =>
            {
                _messageDefinitions = null;
                RestoreMonitorIfOnlyWindow();
            };
            _messageDefinitions.Show();
        }
        FocusTool(_messageDefinitions);
        // 他の画面から特定の定義を指定されたときは、読み込み後にその定義を選ぶ。
        if (select is not null)
        {
            var window = _messageDefinitions;
            _ = window.Ready.ContinueWith(_ => window.SelectDefinition(select), TaskScheduler.FromCurrentSynchronizationContext());
        }
    }

    private void ShowTrafficLab()
    {
        if (__closing) return;
        try
        {
            AppLog.Info("traffic_lab.open");
            _trafficLab.Open(__state.TrafficNodeExecutable, error => Dispatcher.UIThread.Post(() => ShowTrafficLabError(error)),
                name => Dispatcher.UIThread.Post(() => ShowMessageDefinitions(name)));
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
        if (!__closing && !IsVisible && !__native.IsVisible && collector?.IsVisible != true && trialWorkspace?.IsVisible != true && _communicationMap?.IsVisible != true && _messageDefinitions?.IsVisible != true)
            ShowFromTray();
    }

    private static void FocusTool(Window window)
    {
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        window.Activate();
    }
}
