using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;

namespace ShareFileWatch;

/// @brief 専用 PID のループバック受信機。起動元のパイプが閉じたら終了する。
internal static class MapMockWorker
{
    internal const string Switch = "--map-mock-worker";
    private const int MaxPeers = 128;

    internal static async Task<int> Run()
    {
        try
        {
            var line = await Console.In.ReadLineAsync();
            var plan = JsonSerializer.Deserialize(line ?? "", MapMockJson.Default.MapMockPlan)
                ?? throw new InvalidDataException("模擬構成がありません。");
            var compiled = new MapMockRules(plan);
            using var stop = new CancellationTokenSource();
            var sockets = new List<Socket>();
            try
            {
                // 全口を確保できてから起動を通知する。部分起動は返さない。
                for (int i = 0; i < plan.Ports.Length; i++)
                {
                    sockets.Add(Bind(plan.Ports[i], compiled.Endpoints[i]));
                }
                Console.WriteLine("READY");
                Console.Out.Flush();
                Task[] work = sockets.Select((socket, index) =>
                    RunPort(socket, plan.Ports[index], compiled, index, stop.Token)).ToArray();
                var listening = Task.WhenAny(work);
                // 標準入力の ReadLineAsync は実装によって同期で待つ。受信タスクを止めない。
                var closed = Task.Run(() => Console.In.ReadLine());
                if (await Task.WhenAny(closed, listening) == listening)
                {
                    await await listening;
                }
                return 0;
            }
            finally
            {
                stop.Cancel();
                foreach (var socket in sockets)
                {
                    socket.Dispose();
                }
            }
        }
        catch (Exception error) when (error is IOException or InvalidDataException or SocketException or JsonException or ArgumentException)
        {
            Console.WriteLine("ERROR " + error.Message.Replace('\r', ' ').Replace('\n', ' '));
            return 1;
        }
    }

    private static Socket Bind(MapMockPort port, IPEndPoint endpoint)
    {
        bool tcp = port.Protocol == "TCP";
        var socket = new Socket(endpoint.AddressFamily, tcp ? SocketType.Stream : SocketType.Dgram,
            tcp ? ProtocolType.Tcp : ProtocolType.Udp);
        try
        {
            socket.ExclusiveAddressUse = true;
            socket.Bind(endpoint);
            if (tcp)
            {
                socket.Listen(32);
            }
            else if (OperatingSystem.IsWindows())
            {
                // 相手が先に UDP 口を閉じても、他の相手への応答まで止めない。
                socket.IOControl(unchecked((int)0x9800000C), [0, 0, 0, 0], null);
            }
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private static Task RunPort(Socket socket, MapMockPort port, MapMockRules rules, int index, CancellationToken token) =>
        port.Protocol == "TCP" ? ReceiveTcp(socket, port.FrameSize, rules, index, token) : ReceiveUdp(socket, rules, index, token);

    private static async Task ReceiveTcp(Socket socket, int frame, MapMockRules rules, int index, CancellationToken token)
    {
        var clients = new List<Task>();
        while (!token.IsCancellationRequested)
        {
            var next = await socket.AcceptAsync(token);
            clients.RemoveAll(task => task.IsCompleted);
            // ループバックで待ち受けるだけでなく、試験 PC 内のループバック送信元だけを受け付ける。
            if (clients.Count >= MaxPeers || next.RemoteEndPoint is not IPEndPoint peer || !IPAddress.IsLoopback(peer.Address))
            {
                next.Dispose();
                continue;
            }
            clients.Add(ServeTcp(next, frame, rules, index, token));
        }
    }

    private static async Task ServeTcp(Socket socket, int frame, MapMockRules rules, int index, CancellationToken token)
    {
        using (socket)
        using (var stream = new NetworkStream(socket))
        using (var idle = CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            var peer = (IPEndPoint)socket.RemoteEndPoint!;
            string state = MapMockRules.Initial;
            var request = new byte[frame];
            try
            {
                while (!token.IsCancellationRequested)
                {
                    idle.CancelAfter(TimeSpan.FromSeconds(30));
                    await stream.ReadExactlyAsync(request, idle.Token);
                    var rule = rules.Match(index, peer, state, request);
                    if (rule is not null)
                    {
                        await stream.WriteAsync(rule.Reply, idle.Token);
                        state = rule.Spec.Next;
                    }
                }
            }
            catch (Exception error) when (error is IOException or SocketException or OperationCanceledException) { }
        }
    }

    private static async Task ReceiveUdp(Socket socket, MapMockRules rules, int index, CancellationToken token)
    {
        using var listener = new UdpClient(socket.AddressFamily);
        listener.Client.Dispose();
        listener.Client = socket;
        var peers = new Dictionary<IPEndPoint, (string State, long Time)>();
        while (!token.IsCancellationRequested)
        {
            var packet = await listener.ReceiveAsync(token);
            if (!IPAddress.IsLoopback(packet.RemoteEndPoint.Address) || packet.Buffer.Length is < 1 or > MapMockRules.MaxFrame)
            {
                continue;
            }
            long now = Environment.TickCount64;
            foreach (var stale in peers.Where(pair => now - pair.Value.Time >= 60_000).Select(pair => pair.Key).ToArray())
            {
                peers.Remove(stale);
            }
            var peer = packet.RemoteEndPoint;
            var previous = peers.GetValueOrDefault(peer, (MapMockRules.Initial, now));
            var rule = rules.Match(index, peer, previous.Item1, packet.Buffer);
            if (rule is null || !peers.ContainsKey(peer) && peers.Count >= MaxPeers)
            {
                continue;
            }
            await listener.SendAsync(rule.Reply, peer, token);
            peers[peer] = (rule.Spec.Next, now);
        }
    }

    internal static Process StartProcess()
    {
        var info = new ProcessStartInfo(Environment.ProcessPath!)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true,
            StandardInputEncoding = new System.Text.UTF8Encoding(false), StandardOutputEncoding = System.Text.Encoding.UTF8
        };
        info.ArgumentList.Add(Switch);
        return Process.Start(info) ?? throw new IOException("模擬プロセスを起動できません。");
    }
}
