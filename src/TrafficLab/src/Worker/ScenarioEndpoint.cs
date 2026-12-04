using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;

namespace TrafficLab;

// 設定された試験用ソケットだけを使う。OSレベルのフックは行わない。
internal sealed class ScenarioEndpoint
{
    private readonly ScenarioPlan plan;
    private readonly bool relay;
    private readonly Func<bool> paused;
    private readonly Action<string, string, int, byte[]> emit;
    private readonly Dictionary<IPEndPoint, Conversation> udpPeers = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<NetworkStream, byte> tcpPeers = new();
    private volatile bool retired;
    private readonly IPEndPoint tcpTarget, udpTarget;
    private readonly IPAddress bindAddress;

    public ScenarioEndpoint(ScenarioPlan plan, bool relay, IPEndPoint tcpTarget, IPEndPoint udpTarget,
        IPAddress bindAddress, Func<bool> paused,
        Action<string, string, int, byte[]> emit)
    {
        this.plan = plan; this.relay = relay; this.tcpTarget = tcpTarget; this.udpTarget = udpTarget;
        this.bindAddress = bindAddress;
        this.paused = paused; this.emit = emit;
    }

    private sealed class Conversation : IDisposable
    {
        public ScenarioState State;
        public TcpClient Tcp;
        public UdpClient Udp;
        public long Seen = Environment.TickCount64;
        public void Dispose() { Tcp?.Dispose(); Udp?.Dispose(); }
    }

    internal void Retire()
    {
        retired = true;
        foreach (var stream in tcpPeers.Keys) stream.Close();
        lock (udpPeers)
        {
            foreach (var peer in udpPeers.Values) peer.Dispose();
            udpPeers.Clear();
        }
    }

    public void ServeTcp(NetworkStream stream, int port)
    {
        tcpPeers.TryAdd(stream, 0);
        using var conversation = new Conversation { State = plan.Initial };
        try
        {
            if (retired) return;
            stream.WriteTimeout = 1500;
            while (!retired)
            {
                stream.ReadTimeout = 30000; // Idle timeout; a partial frame has its own shorter deadline.
                var frame = plan.Codec(conversation.State.RequestFormat).Read(stream);
                if (frame == null) return;
                var reply = Process(conversation, frame, "TCP", port);
                if (!retired && reply != null) stream.Write(reply);
            }
        }
        catch (Exception ex) when (Expected(ex) || ex is ObjectDisposedException)
        {
            if (!retired) Warn("TCP", port, ex);
        }
        finally { tcpPeers.TryRemove(stream, out _); }
    }

    public void ServeUdp(UdpClient listener, IPEndPoint peer, byte[] data)
    {
        lock (udpPeers)
        {
            if (!retired) ServeDatagram(listener, peer, data);
        }
    }

    private void ServeDatagram(UdpClient listener, IPEndPoint peer, byte[] data)
    {
        if (data.Length is < 1 or > Format.MaxData) return;
        long now = Environment.TickCount64;
        // Only the UDP listener thread touches this bounded table. Preserve source ports for
        // stateful upstream endpoints and evict idle conversations on the next datagram.
        if (!udpPeers.TryGetValue(peer, out var conversation) || now - conversation.Seen >= 60000)
        {
            foreach (var entry in udpPeers.Where(kv => now - kv.Value.Seen >= 60000).ToArray())
            {
                entry.Value.Dispose();
                udpPeers.Remove(entry.Key);
            }
            if (udpPeers.Count >= 128) return;
            conversation = new Conversation { State = plan.Initial };
            udpPeers.Add(peer, conversation);
        }
        conversation.Seen = now;
        try
        {
            using var frameData = new MemoryStream(data, writable: false);
            var frame = plan.Codec(conversation.State.RequestFormat).Read(frameData, datagram: true);
            if (frame == null) return;
            var reply = Process(conversation, frame, "UDP", peer.Port);
            if (!retired && reply != null) listener.Send(reply, reply.Length, peer);
        }
        catch (Exception ex) when (Expected(ex))
        {
            conversation.Dispose();
            udpPeers.Remove(peer);
            Warn("UDP", peer.Port, ex);
        }
    }

    private static bool Expected(Exception ex) => ex is IOException or SocketException or InvalidDataException or OperationCanceledException;
    private void Warn(string protocol, int port, Exception ex) =>
        emit("WARN", protocol, port, Format.Utf8.GetBytes(ex.Message));

    private byte[] Process(Conversation conversation, DecodedFrame input, string protocol, int port)
    {
        emit("RX", protocol, port, input.Bytes);
        if (paused()) return null;
        var state = conversation.State;
        var request = plan.Codec(state.RequestFormat);
        var rule = ScenarioPlan.Match(state, input.Values);
        if (rule == null)
        {
            emit("RULE", protocol, port, Format.Utf8.GetBytes($"「{state.Name}」に一致するルールなし"));
            return null;
        }
        var nextState = string.IsNullOrEmpty(rule.Next) ? state.Name : rule.Next;
        emit("RULE", protocol, port, Format.Utf8.GetBytes($"{state.Name} / {rule.Name} → {nextState}"));
        byte[] result = null;
        if (!rule.Drop)
        {
            var reply = string.IsNullOrEmpty(rule.ReplyFormat) ? null : plan.Codec(rule.ReplyFormat);
            if (relay)
            {
                ScenarioPlan.Patch(input.Values, rule.Rewrite);
                byte[] outgoing = rule.Rewrite.Count == 0 ? input.Bytes : request.Encode(input.Values);
                result = Forward(conversation, protocol, outgoing, reply, rule.RewriteReply);
            }
            else if (reply != null) result = reply.Encode(rule.Reply);
        }
        if (!string.IsNullOrEmpty(rule.Next)) conversation.State = plan.State(rule.Next);
        if (result != null) emit("TX", protocol, port, result);
        return result;
    }

    private byte[] Forward(Conversation conversation, string protocol, byte[] outgoing, MessageCodec reply,
        Dictionary<string, string> rewriteReply)
    {
        var target = protocol == "TCP" ? tcpTarget : udpTarget;
        if (target == null) throw new InvalidDataException($"{protocol} の中継先が未接続です。");
        var port = target.Port;
        DecodedFrame received = null;
        if (protocol == "TCP")
        {
            if (conversation.Tcp == null)
            {
                using var timeout = new System.Threading.CancellationTokenSource(1500);
                var connection = conversation.Tcp = new TcpClient(AddressFamily.InterNetwork) { NoDelay = true };
                connection.Client.Bind(new IPEndPoint(bindAddress, 0));
                connection.ConnectAsync(target, timeout.Token).AsTask().GetAwaiter().GetResult();
            }
            var stream = conversation.Tcp.GetStream();
            stream.WriteTimeout = 1500;
            stream.Write(outgoing);
            emit("FWD", protocol, port, outgoing);
            if (reply != null)
            {
                stream.ReadTimeout = 1500;
                received = reply.Read(stream) ?? throw new EndOfStreamException("中継先が応答せず接続を閉じました。");
            }
            else
            {
                conversation.Tcp.Dispose();
                conversation.Tcp = null;
            }
        }
        else
        {
            if (conversation.Udp == null)
            {
                conversation.Udp = new UdpClient(new IPEndPoint(bindAddress, 0));
                conversation.Udp.Connect(target);
                conversation.Udp.Client.ReceiveTimeout = 800;
            }
            conversation.Udp.Send(outgoing, outgoing.Length);
            emit("FWD", protocol, port, outgoing);
            if (reply != null)
            {
                IPEndPoint source = null;
                using var data = new MemoryStream(conversation.Udp.Receive(ref source), writable: false);
                received = reply.Read(data, datagram: true) ?? throw new InvalidDataException("中継先の応答が空です。");
            }
            else
            {
                // A send-only request must not leave a late datagram queued for the next rule.
                conversation.Udp.Dispose();
                conversation.Udp = null;
            }
        }
        if (received == null) return null;
        emit("BACK", protocol, port, received.Bytes);
        ScenarioPlan.Patch(received.Values, rewriteReply);
        return rewriteReply.Count == 0 ? received.Bytes : reply.Encode(received.Values);
    }
}
