#if KAWATTAYO_SMOKE
using System.Net;
using System.Net.Sockets;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Controls.Shapes;
using Avalonia.Styling;
using Avalonia.Threading;

namespace ShareFileWatch;

internal sealed partial class CommunicationMapWindow
{
    /// @brief 実ループバックの待ち受けピンが、画面上でも一つずつ押せる間隔か確認する。
    internal async Task VerifyDensePinsForSmoke(int pid, int[] listenerPorts, string screenshot)
    {
        var graph = _graph ?? throw new InvalidOperationException("通信マップを描画できませんでした。");
        var node = graph.Nodes.Single(n => n.Process?.Pid == pid);
        var drawing = CommunicationRoutes.Route(graph, _layout.Place(graph));
        var box = drawing.Boxes[node.Key];
        var pins = node.Pins.Where(pin => listenerPorts.Contains(pin.Endpoint.Port)).ToArray();
        if (pins.Length != listenerPorts.Length)
            throw new InvalidOperationException("待ち受けポートが通信マップに表示されません。");
        var expected = pins.Select(pin => box.Pins[pin.Key].Point)
            .OrderBy(p => p.Y).ToArray();
        if (box.Height <= 60 || expected.Zip(expected.Skip(1)).Any(pair => pair.Second.Y - pair.First.Y < 20))
            throw new InvalidOperationException("待ち受けピンの間隔が不足しています。");

        var dots = _canvas.Children.OfType<Button>().Where(b => b.Width == 12 && b.Height == 12 &&
            pins.Any(pin => PinText(node, pin) == AutomationProperties.GetName(b))).ToArray();
        var centers = dots.Select(dot => new MapPoint((int)Canvas.GetLeft(dot) + 6, (int)Canvas.GetTop(dot) + 6))
            .OrderBy(point => point.Y).ToArray();
        if (!centers.SequenceEqual(expected) || _externalZoneStart != drawing.ExternalZoneStart)
            throw new InvalidOperationException("ピンまたは外部エリアが配線の座標と一致しません。");


        // 保存する画面は架空のプロセスと予約済みアドレスだけで描画する。
        _timer.Stop();
        RequestedThemeVariant = ThemeVariant.Dark;
        _preferences.Display = _preferences.Display with { PreferStraightLinks = false };
        MapProcess[] demo = [
            new(4100, "DataServer.exe", @"C:\Demo\DataServer.exe", 1),
            new(4200, "Controller.exe", @"C:\Demo\Controller.exe", 2),
            new(4300, "Dashboard.exe", @"C:\Demo\Dashboard.exe", 3),
            new(4400, "LogViewer.exe", @"C:\Demo\LogViewer.exe", 4)];
        var local = IPAddress.Loopback;
        var outside = IPAddress.Parse("192.0.2.25");
        MapSocket[] sockets = [
            .. Enumerable.Range(7400, 10).Select(port => new MapSocket(4100, "TCP", new(local, port), null, 2)),
            new(4100, "TCP", new(local, 7400), new(local, 7800), 5),
            new(4200, "TCP", new(local, 7800), new(local, 7400), 5),
            new(4100, "TCP", new(local, 7408), new(local, 7900), 5),
            new(4300, "TCP", new(local, 7900), new(local, 7408), 5),
            new(4200, "TCP", new(local, 7810), new(outside, 443), 5),
            new(4400, "TCP", new(local, 7901), null, 2)];
        _snapshot = new(DateTimeOffset.Now, sockets, demo.ToDictionary(process => process.Pid), [], false);
        const string group = "可変ボックスの例";
        _preferences.Groups[group] = demo.Select(process => process.Path!).ToArray();
        ReloadGroups(group);
        FillProcesses();
        Render(true, reset: true);
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
        var content = (Control)Content!;
        using var image = new RenderTargetBitmap(new PixelSize((int)Math.Ceiling(content.Bounds.Width),
            (int)Math.Ceiling(content.Bounds.Height)));
        image.Render(content);
        image.Save(screenshot, PngBitmapEncoderOptions.Default);
        await VerifyCrossingForSmoke(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(screenshot)!, "map-wire-crossing.png"));
    }

    /// @brief 自動配置とは独立した交差を実画面に描画し、表示とアニメーションの経路を照合する。
    private async Task VerifyCrossingForSmoke(string screenshot)
    {
        MapNode[] nodes = [
            Node(4100, "Controller.exe", "TCP"),
            Node(4200, "DataServer.exe", "TCP"),
            Node(4300, "Telemetry.exe", "UDP"),
            Node(4400, "Logger.exe", "UDP")];
        MapEdge[] edges = [
            new("tcp-cross", nodes[0].Key, "port", nodes[1].Key, "port", MapServer.Unknown),
            new("udp-cross", nodes[2].Key, "port", nodes[3].Key, "port", MapServer.Unknown, "UDP")];
        _snapshot = new(DateTimeOffset.Now, [], nodes.Select(node => node.Process!).ToDictionary(process => process.Pid), [], false);
        ReloadGroups(null);
        FillProcesses();
        _graph = new(nodes, edges, 0);
        _selected = null;
        _details.Children.Clear();
        _mapCount.Text = "4 プロセス · 2 接続";
        var origin = new MapPoint(306, 166);
        var drawing = new MapDrawing(new Dictionary<string, MapBox>
        {
            [nodes[0].Key] = Box(25, 136, new(163, 166), MapPinSide.Right),
            [nodes[1].Key] = Box(444, 136, new(444, 166), MapPinSide.Left),
            [nodes[2].Key] = Box(237, 18, new(306, 78), MapPinSide.Bottom),
            [nodes[3].Key] = Box(237, 247, new(306, 247), MapPinSide.Top)
        }, new Dictionary<string, MapPoint[]>
        {
            [edges[0].Key] = [new(163, 166), new(444, 166)],
            [edges[1].Key] = [new(306, 78), new(306, 247)]
        }, 875, 350, 620);
        DrawMapDrawing(_graph, drawing);
        var apex = new MapPoint(origin.X, origin.Y - 7);
        if (!_pulseRoutes[edges[0].Key].Contains(apex) || _pulseRoutes[edges[1].Key].Length != 2 ||
            !_canvas.Children.OfType<Polyline>().Any(line => line.StrokeThickness == 8 &&
                line.Points.Contains(new Point(apex.X, apex.Y))))
            throw new InvalidOperationException("交差のアーチが表示とアニメーションに反映されません。");

        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
        var content = (Control)Content!;
        using var image = new RenderTargetBitmap(new PixelSize((int)Math.Ceiling(content.Bounds.Width),
            (int)Math.Ceiling(content.Bounds.Height)));
        image.Render(content);
        image.Save(screenshot, PngBitmapEncoderOptions.Default);

        static MapNode Node(int pid, string name, string protocol)
        {
            var process = new MapProcess(pid, name, null, 1);
            return new(process.Key, name, process, [new("port", new(IPAddress.Loopback, pid), protocol, "接続中")]);
        }

        static MapBox Box(int x, int y, MapPoint pin, MapPinSide side) =>
            new(x, y, 138, 60, new Dictionary<string, MapPinPlacement> { ["port"] = new(pin, side) });
    }
}

internal sealed class DenseMapListeners : IDisposable
{
    private readonly List<TcpListener> _listeners = [];

    internal DenseMapListeners()
    {
        try
        {
            for (int i = 0; i < 8; i++)
            {
                var listener = new TcpListener(IPAddress.Loopback, 0);
                _listeners.Add(listener);
                listener.Start();
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    internal int[] Ports => _listeners.Select(listener => ((IPEndPoint)listener.LocalEndpoint).Port).ToArray();

    public void Dispose()
    {
        foreach (var listener in _listeners)
            listener.Dispose();
    }
}
#endif
