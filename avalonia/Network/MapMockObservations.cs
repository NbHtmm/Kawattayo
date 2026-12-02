using System.Net;
using TrafficLab;

namespace ShareFileWatch;

internal sealed record MapMockObservation(MapReplayRow Row, string Name, string Key, string Hex, CaptureMessageMatch? Decoded)
{
    public override string ToString() =>
        $"{Row.Packet.Time?.ToLocalTime():HH:mm:ss.fff}  {Row.Packet.Protocol}  {PeerLabel(Row)}{Row.Packet.Source} → {Row.Packet.Destination}";

    private static string PeerLabel(MapReplayRow row) => row.SourceOwner is null ? "" : row.SourceLabel + " · ";
}

internal sealed record MapMockMessageGroup(string Name, IReadOnlyList<MapMockObservation> Records)
{
    public override string ToString() => $"{Name}  ·  {Records.Count} 件";
}

/// @brief 受信と返信の候補を、採取元・方向・端点で絞る。ファイルを送信処理には渡さない。
internal static class MapMockObservations
{
    internal static MapMockMessageGroup[] Group(MapNode node, MapReplayRow[] rows, CaptureMessageCatalog? catalog)
    {
        var keys = node.Pins.Select(pin => (pin.Protocol, pin.Endpoint)).ToHashSet();
        return rows.Where(row => ("replay:" + row.DestinationKey) == node.Key && row.Packet.Destination is { } endpoint &&
                keys.Contains((row.Packet.Protocol, endpoint)) && row.Packet.CompleteMessagePayload is { Length: > 0 })
            .TakeLast(1000).Select(row => Describe(row, catalog))
            .GroupBy(observation => (observation.Key, observation.Name))
            .Select(group => new MapMockMessageGroup(group.Key.Name, group.ToArray())).ToArray();
    }

    internal static MapMockObservation[] CandidateReplies(MapMockObservation request, MapReplayRow[] rows,
        CaptureMessageCatalog? catalog)
    {
        var input = request.Row;
        var sent = input.Packet;
        // 同一の観測点・逆方向・直後だけを候補にする。応答とは断定しない。
        if (sent.Time is not { } time)
        {
            return [];
        }
        return rows.Where(row => row.Machine == input.Machine && row.Packet.Protocol == sent.Protocol &&
            row.Packet.Time is { } stamp && stamp > time && stamp - time <= TimeSpan.FromSeconds(2) &&
            Equals(row.Packet.Source, sent.Destination) && Equals(row.Packet.Destination, sent.Source) &&
            row.Packet.CompleteMessagePayload is { Length: > 0 }).Take(12).Select(row => Describe(row, catalog)).ToArray();
    }

    private static MapMockObservation Describe(MapReplayRow row, CaptureMessageCatalog? catalog)
    {
        var packet = row.Packet;
        byte[] payload = packet.CompleteMessagePayload!;
        var decoded = catalog?.Match(packet.Protocol, packet.Source!.Port, packet.Destination!.Port, payload, out _);
        string hex = Convert.ToHexString(payload);
        return new(row, decoded?.Name ?? $"未識別 · {payload.Length} B · {hex[..Math.Min(hex.Length, 12)]}",
            decoded is null ? "raw:" + hex : "message:" + decoded.DefinitionKey, hex, decoded);
    }

    internal static string TestAddress(IPEndPoint observed) =>
        observed.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 ? "::1" : "127.0.0.1";
}
