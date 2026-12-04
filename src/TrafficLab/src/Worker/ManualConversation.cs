using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;

namespace TrafficLab;

internal static partial class Worker
{
    /// @brief 手動送信用の会話。自動運転の接続とは別で、UIの連続送信間に相手の状態を維持する。
    private sealed class ManualConversation : IDisposable
    {
        private readonly TcpClient tcp;
        private readonly UdpClient udp;
        private readonly IPEndPoint target;
        private readonly bool raw;
        private int closed;
        internal bool Closed => Volatile.Read(ref closed) != 0;

        internal ManualConversation(NodeDestination route, IPEndPoint target, IPAddress source)
        {
            this.target = target;
            raw = route.Raw;
            try
            {
                if (route.Protocol == "TCP")
                {
                    tcp = new TcpClient(new IPEndPoint(source, 0)) { NoDelay = true, SendTimeout = 1500 };
                    using var timeout = new CancellationTokenSource(1500);
                    tcp.ConnectAsync(target, timeout.Token).AsTask().GetAwaiter().GetResult();
                    Start(ReadTcp);
                }
                else
                {
                    udp = new UdpClient(new IPEndPoint(source, 0));
                    udp.Connect(target);
                    Start(() => ReadUdpReplies(udp, target.Port));
                }
            }
            catch { Dispose(); throw; }
        }

        internal void Send(byte[] bytes)
        {
            if (Closed) throw new IOException("手動接続が切れました。もう一度送信してください。");
            if (tcp != null) WritePayload(tcp.GetStream(), bytes, raw);
            else udp.Send(bytes, bytes.Length);
        }

        private void ReadTcp()
        {
            try
            {
                if (raw) { ReadTcpReplies(tcp, target.Port); return; }
                var stream = tcp.GetStream();
                var header = new byte[4];
                while (ReadAll(stream, header))
                {
                    int length = IPAddress.NetworkToHostOrder(BitConverter.ToInt32(header, 0));
                    if (length is < 1 or > Format.MaxData) break;
                    var bytes = new byte[length];
                    if (!ReadAll(stream, bytes)) break;
                    Emit("RX", "TCP", target.Port, bytes);
                }
            }
            catch (Exception error) when (error is IOException or SocketException or InvalidOperationException) { }
            finally { Dispose(); }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref closed, 1) != 0) return;
            tcp?.Dispose();
            udp?.Dispose();
        }
    }
}
