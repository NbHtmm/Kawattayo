using TrafficLab;

namespace ShareFileWatch;

/// @brief 記録から検索結果の位置だけを計算する。UIのデコードキャッシュは操作しない。
internal static class MapReplaySearchQuery
{
    internal static int[] Find(IReadOnlyList<MapReplayRow> rows, string query,
        CaptureMessageCatalog? catalog, CancellationToken cancellation)
    {
        var matches = new List<int>();
        for (int i = 0; i < rows.Count; i++)
        {
            cancellation.ThrowIfCancellationRequested();
            if (Matches(rows[i], query, catalog))
            {
                matches.Add(i);
            }
        }
        return [.. matches];
    }

    private static bool Matches(MapReplayRow row, string query, CaptureMessageCatalog? catalog)
    {
        bool Contains(string? value) => value?.Contains(query, StringComparison.OrdinalIgnoreCase) == true;
        var packet = row.Packet;
        if (Contains(packet.Protocol) || Contains(packet.Source?.ToString()) || Contains(packet.Destination?.ToString()) ||
            Contains(row.SourceOwner?.Name) || Contains(row.DestinationOwner?.Name) || Contains(row.MachineLabel))
        {
            return true;
        }

        var message = Decode(packet, catalog, out _);
        return message is not null && (Contains(message.Name) || Contains(message.DefinitionKey) ||
            message.Values.Any(value => Contains(value.Value) || Contains(value.Field) || Contains(value.JapaneseName)));
    }

    /// @brief 一覧・詳細と同じ定義・完全なメッセージでだけ照合する。
    internal static CaptureMessageMatch? Decode(MapReplayPacket packet, CaptureMessageCatalog? catalog, out bool ambiguous)
    {
        ambiguous = false;
        if (catalog is null || packet.CompleteMessagePayload is not { } payload ||
            packet.Source is null || packet.Destination is null)
        {
            return null;
        }
        return catalog.Match(packet.Protocol, packet.Source.Port, packet.Destination.Port, payload, out ambiguous);
    }

    /// @brief 端まで到達したら逆端へ巡回する。現在が不一致の場合も次の候補を探す。
    internal static int Adjacent(int[] matches, int index, int direction)
    {
        if (matches.Length == 0)
        {
            return -1;
        }

        int found = Array.BinarySearch(matches, index);
        int next = found >= 0 ? found + direction : (direction > 0 ? ~found : ~found - 1);
        return matches[(next + matches.Length) % matches.Length];
    }
}
