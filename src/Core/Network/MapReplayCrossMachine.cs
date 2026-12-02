using System.Net;
using System.Security.Cryptography;

namespace ShareFileWatch;

/// @brief 別PCで観測された同じ方向のパケットを、両端のローカル所有者を示す証拠でつなぐ。
internal static class MapReplayCrossMachine
{
    private const long MatchWindow = 100 * TimeSpan.TicksPerMillisecond;
    private sealed record Entry(long Time, string Machine, MapReplayOwner Owner);
    private readonly record struct MatchKey(string Flow, string Digest, int PayloadLength);

    internal static MapReplayRow[] Link(MapReplayRow[] rows, CancellationToken token)
    {
        // 所有者が判明していない採取元の記録は、他端を確認する証拠にならない。
        if (rows.Where(HasOwner).Select(row => row.Machine).OfType<string>().Distinct(StringComparer.Ordinal).Take(2).Count() < 2)
        {
            return rows;
        }
        var candidates = new Dictionary<(MatchKey Key, bool Source), List<Entry>>();
        var keys = new MatchKey?[rows.Length];
        for (int i = 0; i < rows.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var row = rows[i];
            if (!HasOwner(row) || !TryKey(row, out var key) || row.Packet.Time is not { } time || row.Machine is not { } machine) continue;
            keys[i] = key;
            Add(candidates, key, true, row.SourceOwner, time.UtcTicks, machine);
            Add(candidates, key, false, row.DestinationOwner, time.UtcTicks, machine);
        }
        var result = (MapReplayRow[])rows.Clone();
        for (int i = 0; i < rows.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var row = rows[i];
            if (keys[i] is not { } key || row.Packet.Time is not { } time || row.Machine is not { } machine) continue;
            // 一方のローカル所有者がない場合や候補が複数ある場合は、他PCのEXEを断定しない。
            if (row.SourceOwner is not null && row.DestinationOwner is null &&
                Find(candidates, key, false, time.UtcTicks, machine) is { } destination)
            {
                result[i] = row with { DestinationOwner = destination, CrossMachineInferred = true };
            }
            else if (row.SourceOwner is null && row.DestinationOwner is not null &&
                Find(candidates, key, true, time.UtcTicks, machine) is { } source)
            {
                result[i] = row with { SourceOwner = source, CrossMachineInferred = true };
            }
        }
        return result;
    }

    private static bool HasOwner(MapReplayRow row) => row.SourceOwner is not null || row.DestinationOwner is not null;

    private static bool TryKey(MapReplayRow row, out MatchKey key)
    {
        key = default;
        var p = row.Packet;
        if (p.Source is not { } s || p.Destination is not { } d || IsLocal(s.Address) || IsLocal(d.Address) ||
            !p.IsTransportPayloadComplete || p.PayloadPreview.Length == 0 ||
            (p.FullPayloadSha256 is null && p.PayloadPreview.Length != p.CapturedPayloadLength))
        {
            return false;
        }
        // 断片的なプレビューだけや中身のないACKは証拠にしない。
        key = new($"{p.Protocol}|{s}|{d}", p.FullPayloadSha256 ?? Convert.ToHexString(SHA256.HashData(p.PayloadPreview)),
            p.CapturedPayloadLength);
        return true;
    }

    private static bool IsLocal(IPAddress ip)
    {
        var address = ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip;
        return IPAddress.IsLoopback(address) || address.IsIPv6LinkLocal ||
            (address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork &&
                address.GetAddressBytes() is [169, 254, _, _]);
    }

    private static void Add(Dictionary<(MatchKey, bool), List<Entry>> candidates, MatchKey key,
        bool source, MapReplayOwner? owner, long time, string machine)
    {
        if (owner is null) return;
        if (!candidates.TryGetValue((key, source), out var list))
        {
            candidates.Add((key, source), list = []);
        }
        list.Add(new(time, machine, owner));
    }

    private static MapReplayOwner? Find(Dictionary<(MatchKey, bool), List<Entry>> candidates,
        MatchKey key, bool source, long time, string machine)
    {
        if (!candidates.TryGetValue((key, source), out var list)) return null;
        int lo = 0, hi = list.Count;
        while (lo < hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (list[mid].Time < time - MatchWindow) lo = mid + 1;
            else hi = mid;
        }
        MapReplayOwner? owner = null;
        for (int i = lo; i < list.Count && list[i].Time <= time + MatchWindow; i++)
        {
            if (i - lo >= 64) return null;
            var candidate = list[i];
            if (candidate.Machine == machine || candidate.Owner.Started > time) continue;
            if (owner is not null && owner.Key != candidate.Owner.Key) return null;
            owner = candidate.Owner;
        }
        return owner;
    }
}
