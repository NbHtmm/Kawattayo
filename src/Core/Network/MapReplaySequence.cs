namespace ShareFileWatch;

/// @brief 現在の再生フィルター内から、選択した箱・ピン・線に一致する時系列位置を得る。
internal static class MapReplaySequence
{
    internal const int PageSize = 32;

    internal static int[] FindPositions(MapReplayRow[] rows, MapReplayTopology topology,
        string? nodeKey = null, string? pinKey = null, string? flowKey = null)
    {
        string? endpointKey = nodeKey;
        // 描画の接頭辞を外し、記録由来の端点キーと比較する。
        if (nodeKey?.StartsWith("replay:", StringComparison.Ordinal) == true)
        {
            endpointKey = nodeKey["replay:".Length..];
        }
        var matches = new List<int>();
        for (int index = 0; index < rows.Length; index++)
        {
            var row = rows[index];
            // 端点がないフレームは方向を描けないため、パケット一覧だけに残す。
            if (row.Packet.Source is null || row.Packet.Destination is null)
            {
                continue;
            }
            if (flowKey is not null && topology.FlowAt(index) != flowKey)
            {
                continue;
            }
            if (endpointKey is not null && !MatchesEndpoint(row, endpointKey, pinKey))
            {
                continue;
            }
            matches.Add(index);
        }
        return matches.ToArray();
    }

    private static bool MatchesEndpoint(MapReplayRow row, string endpointKey, string? pinKey) =>
        (row.SourceKey == endpointKey && (pinKey is null || CommunicationMap.PinKey(row.Packet.Protocol, row.Packet.Source!) == pinKey)) ||
        (row.DestinationKey == endpointKey && (pinKey is null || CommunicationMap.PinKey(row.Packet.Protocol, row.Packet.Destination!) == pinKey));

    /// @brief 履歴のキーを変えず、マップに登録された外部IPの表示名だけを反映する。
    internal static string DisplayEndpoint(string key, string fallback, IReadOnlyDictionary<string, string>? hostNames)
    {
        const string prefix = "address:";
        if (hostNames is null || !key.StartsWith(prefix, StringComparison.Ordinal) ||
            !System.Net.IPAddress.TryParse(key.AsSpan(prefix.Length), out var address))
        {
            return fallback;
        }
        address = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
        return hostNames.TryGetValue("remote:" + address, out var alias) && !string.IsNullOrWhiteSpace(alias)
            ? alias + " (" + fallback + ")" : fallback;
    }

    /// @brief 現在の位置に最も近い行を含むページを最初に表示する。
    internal static int PageNear(int[] positions, int index)
    {
        var at = Array.BinarySearch(positions, index);
        if (at >= 0)
        {
            return at / PageSize;
        }
        int next = ~at;
        if (next >= positions.Length)
        {
            return Math.Max(0, positions.Length - 1) / PageSize;
        }
        if (next > 0 && (long)index - positions[next - 1] <= (long)positions[next] - index)
        {
            return (next - 1) / PageSize;
        }
        return next / PageSize;
    }
}
