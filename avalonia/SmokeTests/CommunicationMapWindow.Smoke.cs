#if KAWATTAYO_SMOKE
using System.Net;
using System.Net.Sockets;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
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
