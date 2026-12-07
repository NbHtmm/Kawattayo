#if KAWATTAYO_SMOKE
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Threading;

namespace ShareFileWatch;

internal sealed partial class CommunicationMapWindow
{
    /// @brief プロセスと照合できた PC と、照合できない相手の記録で、相手だけをライブと同じ別ホストの見た目にする。
    private async Task VerifyReplayExternalForSmoke(string directory)
    {
        string root = Directory.CreateDirectory(Path.Combine(directory, "replay-external")).FullName;
        string capture = DemoCapture(root, "01-Pc");
        WriteReplayFixture(capture, payloads: [[0x51]], packetTimeMicros: [1000], sourceHost: 31, destinationHost: 99);
        var folders = MapReplaySupportImport.Discover([root])
            .Select(folder => folder with { Owners = [ReplayFixtureOwner(1, 31, 99, 5678, 51, "Client.exe")] }).ToArray();
        CheckCaptureSmoke(await _packetReplay.OpenSupport(folders), "プロセスを照合した記録を開けません。");
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);

        var remote = _replayNodes?.SingleOrDefault(node => node.ReplayAddress?.ToString() == "192.0.2.99");
        var client = _replayNodes?.SingleOrDefault(node => node.Process?.Name == "Client.exe");
        CheckCaptureSmoke(remote is { ReplayExternal: true } && client is { ReplayExternal: false },
            "記録した PC の外の相手だけを別ホストと判断できません。");
        var boxes = _canvas.Children.OfType<Button>().Where(item => AutomationProperties.GetAutomationId(item) == "MapTopologyNode").ToArray();
        var remoteBox = boxes.Single(item => AutomationProperties.GetName(item)?.StartsWith("192.0.2.99", StringComparison.Ordinal) == true);
        var clientBox = boxes.Single(item => AutomationProperties.GetName(item)?.StartsWith("Client.exe", StringComparison.Ordinal) == true);
        CheckCaptureSmoke(ReferenceEquals(remoteBox.BorderBrush, MapBrush(RemoteNodeBorder)) &&
            !ReferenceEquals(clientBox.BorderBrush, MapBrush(RemoteNodeBorder)),
            "再生で別ホストの箱が、ライブと同じ紫枠になりません。");
    }
}
#endif
