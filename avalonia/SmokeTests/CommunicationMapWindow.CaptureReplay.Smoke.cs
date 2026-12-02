#if KAWATTAYO_SMOKE
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace ShareFileWatch;

internal sealed partial class CommunicationMapWindow
{
    private async Task VerifyCaptureReplayEntryPointsForSmoke(string directory)
    {
        var buttons = this.GetVisualDescendants().OfType<Button>().ToArray();
        var capture = buttons.Single(button => AutomationProperties.GetAutomationId(button) == "MapCaptureAll");
        var playback = buttons.Single(button => AutomationProperties.GetAutomationId(button) == "MapReplayCapture");

        // ダイアログを開くだけにし、システムのPktmonやETWは起動しない。
        capture.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
        var dialog = OwnedWindows.Single(window => AutomationProperties.GetAutomationId(window) == "MapFullCaptureWindow");
        try
        {
            var etw = Find<CheckBox>(dialog, "MapFullCaptureOwners");
            if (etw.IsChecked == true) throw new InvalidOperationException("PC全体のETW記録が既定でオンです。");
        }
        finally { dialog.Close(); }

        playback.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
        OwnedWindows.OfType<MapPacketReplayWindow>().Single().Close();

        string fixture = Path.Combine(directory, "synthetic-map-replay.pcapng");
        WriteReplayFixture(fixture);
        // 1件目だけ架空EXEの送信として照合できる記録を置く。
        const string testExe = @"C:\Demo\Sampler.exe";
        long stamp = DateTimeOffset.UnixEpoch.AddMilliseconds(1).UtcTicks;
        var owner = new MapReplayOwnerEvent(stamp, "UDP", "192.0.2.1", 1234, "192.0.2.2", 5678,
            true, 42, stamp - 1, "Sampler.exe", testExe);
        File.WriteAllText(fixture + ".owners.jsonl",
            System.Text.Json.JsonSerializer.Serialize(owner, MapPacketOwnershipJson.Default.MapReplayOwnerEvent));
        var window = new MapPacketReplayWindow(fixture, [new("サンプル", [testExe], [])]);
        window.Show(this);
        try
        {
            var list = Find<ListBox>(window, "MapReplayPacketList");
            var next = Find<Button>(window, "MapReplayNext");
            var previous = Find<Button>(window, "MapReplayPrevious");
            var payload = Find<SelectableTextBlock>(window, "MapReplayPayload");
            for (int attempt = 0; !next.IsEnabled && attempt < 100; attempt++) await Task.Delay(20);
            var graph = window.GetVisualDescendants().OfType<MapReplayGraphView>().Single();
            var first = Highlighted(graph);
            if (list.SelectedIndex != 0 || payload.Text?.Contains("41", StringComparison.Ordinal) != true)
                throw new InvalidOperationException("PCAPNGの先頭パケットを表示できません。");
            next.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (list.SelectedIndex != 1 || payload.Text?.Contains("42", StringComparison.Ordinal) != true ||
                ReferenceEquals(first, Highlighted(graph)))
                throw new InvalidOperationException("コマ送りで一覧と本文が同期しません。");
            previous.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (list.SelectedIndex != 0 || !ReferenceEquals(first, Highlighted(graph)))
                throw new InvalidOperationException("前のパケットと通信線に戻れません。");
            var filter = Find<ComboBox>(window, "MapReplayScope");
            filter.SelectedIndex = 2;
            if (list.ItemCount != 1 || list.SelectedIndex != 0 || next.IsEnabled)
                throw new InvalidOperationException("表示セットで記録済みのEXEに絞れません。");
        }
        finally { window.Close(); }

        static Avalonia.Controls.Shapes.Path Highlighted(MapReplayGraphView view) =>
            view.Children.OfType<Avalonia.Controls.Shapes.Path>().Single(stroke => stroke.StrokeThickness == 3.5);

        static T Find<T>(Window window, string id) where T : Control => window.GetVisualDescendants().OfType<T>()
            .Single(control => AutomationProperties.GetAutomationId(control) == id);
    }

    private static void WriteReplayFixture(string path)
    {
        using var output = new BinaryWriter(File.Create(path));
        output.Write(Convert.FromHexString("0A0D0D0A1C0000004D3C2B1A01000000FFFFFFFFFFFFFFFF1C000000"));
        output.Write(Convert.FromHexString("010000001400000001000000FFFF000014000000"));
        // Ethernet + IPv4 + UDP。異なる宛先ポートと1バイトの本文を持たせる。
        byte[] frame = Convert.FromHexString("00000000000000000000000008004500001D0000000040110000C0000201C000020204D2162E0009000041");
        for (int index = 0; index < 2; index++)
        {
            int padding = (4 - frame.Length % 4) % 4;
            int blockSize = 32 + frame.Length + padding;
            output.Write(6);
            output.Write(blockSize);
            output.Write(0);
            output.Write(0);
            output.Write(1000 + index * 1000);
            output.Write(frame.Length);
            output.Write(frame.Length);
            output.Write(frame);
            output.Write(new byte[padding]);
            output.Write(blockSize);
            frame[37]++;
            frame[^1]++;
        }
    }
}
#endif