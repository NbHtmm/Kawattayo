using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace TrafficLab;

/// <summary>UI-independent runtime API for a topology and its local child processes.</summary>
public sealed class TrafficSimulation : IDisposable, IAsyncDisposable
{
    private readonly Session session;
    private readonly Topology topology;
    private readonly object gate = new();
    private bool disposed;

    private TrafficSimulation(Session session, Topology topology)
    {
        this.session = session;
        this.topology = topology;
    }

    /// <summary>Starts an isolated session. The calling app supplies its own trusted, standalone worker EXE.</summary>
    public static async Task<TrafficSimulation> StartAsync(Topology topology, string workerPath, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(topology);
        ArgumentException.ThrowIfNullOrWhiteSpace(workerPath);
        cancellationToken.ThrowIfCancellationRequested();
        // The editor can continue working with its own objects; process setup uses an independent snapshot.
        var snapshot = topology.Snapshot();
        var path = Path.GetFullPath(workerPath);
        return await Task.Run(async () =>
        {
            var session = new Session(path);
            try
            {
                await session.Start(snapshot, cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                return new TrafficSimulation(session, snapshot);
            }
            catch
            {
                session.Dispose();
                throw;
            }
        }, cancellationToken).ConfigureAwait(false);
    }

    public IReadOnlyList<TrafficNodeState> GetNodes()
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            return topology.Nodes.Select(n => session.Peers.TryGetValue(n.Id, out var p)
                ? new TrafficNodeState(n.Id, n.Name, n.Kind, true, p.Alive, p.Process.Id, p.TcpPort, p.UdpPort, p.Paused,
                    p.Applied, Interlocked.Read(ref p.Sent), Interlocked.Read(ref p.Received))
                : new TrafficNodeState(n.Id, n.Name, n.Kind, false, false, null, n.Port, n.Port, false, 0, 0, 0)).ToArray();
        }
    }

    /// <summary>Queues a new send interval, payload and pause state in a traffic node. The return value is its change ID.</summary>
    public int SetTraffic(int nodeId, TimeSpan interval, string data, bool paused)
    {
        lock (gate)
        {
            var (node, peer) = FindManaged(nodeId);
            if (node.Kind != "Traffic") throw new InvalidOperationException("周期送信の設定は TCP / UDP 模擬ノード専用です。");
            var updated = new Node { Kind = node.Kind, Interval = checked((int)interval.TotalMilliseconds), Data = data };
            return peer.Set(updated, paused);
        }
    }

    /// <summary>Changes the response state of an SNMP or NTP node. An SNMP node may also update sysName.</summary>
    public int SetServiceResponse(int nodeId, bool enabled, string sysName = null)
    {
        lock (gate)
        {
            var (node, peer) = FindManaged(nodeId);
            if (!Format.Service(node.Kind) || (sysName != null && node.Kind != "SNMP"))
                throw new InvalidOperationException("SNMP / NTP 模擬ノードの応答だけを設定できます。");
            if (sysName != null && node.SnmpOids != null)
                throw new InvalidOperationException("カスタムOIDの値は停止中に構成を編集してください。");
            var updated = new Node { Kind = node.Kind, Interval = node.Interval, Data = sysName ?? node.Data,
                Community = node.Community, TimeOffset = node.TimeOffset };
            var revision = peer.Set(updated, !enabled);
            node.Data = updated.Data;
            return revision;
        }
    }

    /// <summary>Pauses or resumes a scripted responder or relay. Its messages are still received while paused.</summary>
    public int SetScenarioResponse(int nodeId, bool enabled)
    {
        lock (gate)
        {
            var (node, peer) = FindManaged(nodeId);
            if (!Format.Scripted(node.Kind)) throw new InvalidOperationException("対向模擬または中継ノードを指定してください。");
            return peer.Set(node, !enabled);
        }
    }

    public IReadOnlyList<TrafficObservation> DrainEvents(int limit = 256)
    {
        if (limit is < 1 or > 4096) throw new ArgumentOutOfRangeException(nameof(limit));
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            var events = new List<TrafficObservation>();
            while (events.Count < limit && session.Read(out var item))
                events.Add(new TrafficObservation(item.Id, item.Time, item.Kind, item.Protocol, item.Port, item.Detail));
            return events;
        }
    }

    public int DroppedEvents => Volatile.Read(ref session.Dropped);

    private (Node Node, Peer Peer) FindManaged(int id)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (!session.Peers.TryGetValue(id, out var peer)) throw new ArgumentException("模擬ノードのIDを指定してください。", nameof(id));
        if (!peer.Alive) throw new InvalidOperationException("模擬ノードが終了しています。");
        return (topology.Nodes.Find(n => n.Id == id), peer);
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
        }
        session.Dispose();
    }

    public ValueTask DisposeAsync() => new(Task.Run(Dispose));
}

public sealed record TrafficNodeState(int Id, string Name, string Kind, bool Managed, bool Running, int? ProcessId,
    int TcpPort, int UdpPort, bool Paused, int AppliedChange, long Sent, long Received);

public sealed record TrafficObservation(int NodeId, DateTime Time, string Kind, string Protocol, int PeerPort, string Detail);
