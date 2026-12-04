using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace ShareFileWatch;

internal sealed partial class CommunicationMapWindow
{
    private readonly Button _replayFindButton = new() { Content = "検索", IsEnabled = false };

    private void ConfigureReplaySearchCommand()
    {
        AutomationProperties.SetAutomationId(_replayFindButton, "MapReplayFind");
        ToolTip.SetTip(_replayFindButton, "パケット検索（Ctrl+F）");
        _replayFindButton.Click += (_, _) => OpenReplaySearch();
        AddHandler(KeyDownEvent, (_, args) =>
        {
            if (args.Key == Key.F && args.KeyModifiers == KeyModifiers.Control && OpenReplaySearch())
            {
                args.Handled = true;
            }
        }, RoutingStrategies.Tunnel);
    }

    private void UpdateReplaySearchCommand() => _replayFindButton.IsEnabled = CanSearchReplay;

    private bool CanSearchReplay => _mapBody?.IsVisible == true && _packetReplay.HasRecording &&
        _captureStage == CaptureStage.Idle && !_openingRecording;

    private bool OpenReplaySearch()
    {
        if (!CanSearchReplay)
        {
            return false;
        }
        if (!_showingReplay)
        {
            SetReplayVisible(true);
        }
        _packetReplay.OpenSearch(() => SaveWorkspace(replay: true));
        return true;
    }
}
