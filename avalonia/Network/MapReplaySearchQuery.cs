using System.Net;
using System.Text;
using TrafficLab;

namespace ShareFileWatch;

/// @brief 空欄は条件にせず、指定された項目はすべて満たす必要がある。
internal sealed record MapReplaySearchCriteria(IPAddress? Address = null, int? Port = null,
    string Protocol = "", string Data = "", string Message = "")
{
    internal static readonly MapReplaySearchCriteria Empty = new();
}

/// @brief 記録から検索結果の位置だけを計算する。UIのデコードキャッシュは操作しない。
internal static class MapReplaySearchQuery
{
    internal static int[] Find(IReadOnlyList<MapReplayRow> rows, MapReplaySearchCriteria query,
        CaptureMessageCatalog? catalog, CancellationToken cancellation)
    {
        byte[] data = Encoding.UTF8.GetBytes(query.Data);
        var matches = new List<int>();
        for (int i = 0; i < rows.Count; i++)
        {
            cancellation.ThrowIfCancellationRequested();
            if (Matches(rows[i].Packet, query, data, catalog))
            {
                matches.Add(i);
            }
        }
        return [.. matches];
    }

    private static bool Matches(MapReplayPacket packet, MapReplaySearchCriteria query,
        byte[] data, CaptureMessageCatalog? catalog)
    {
        bool source = EndpointMatches(packet.Source, query);
        bool destination = EndpointMatches(packet.Destination, query);
        // IPとポートは同じ端点の組として扱い、送信元と宛先をまたいで一致させない。
        if ((!source && !destination) || (query.Protocol.Length != 0 &&
            !string.Equals(packet.Protocol, query.Protocol, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }
        // 解析不能なフレームのプレビューにはヘッダーも含まれ得るため、本文として検索しない。
        bool dataMatch = data.Length == 0 || (packet.Source is not null &&
            (packet.CompleteMessagePayload ?? packet.PayloadPreview).AsSpan().IndexOf(data) >= 0);
        if (query.Message.Length == 0 && dataMatch)
        {
            return true;
        }

        var message = Decode(packet, catalog, out _);
        return (query.Message.Length == 0 || Contains(message?.Name, query.Message) ||
                Contains(message?.DefinitionKey, query.Message)) &&
            (dataMatch || message?.Values.Any(value => Contains(value.Value, query.Data)) == true);
    }

    private static bool EndpointMatches(IPEndPoint? endpoint, MapReplaySearchCriteria query) =>
        (query.Address is null || query.Address.Equals(endpoint?.Address)) &&
        (query.Port is null || query.Port == endpoint?.Port);

    private static bool Contains(string? value, string word) =>
        value?.Contains(word, StringComparison.OrdinalIgnoreCase) == true;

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
