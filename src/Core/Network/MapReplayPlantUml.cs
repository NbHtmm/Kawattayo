using System.Globalization;
using System.Text;

namespace ShareFileWatch;

/// @brief 記録の方向と時刻だけを、外部参照を含まない PlantUML テキストに変換する。
internal static class MapReplayPlantUml
{
    internal const int MaxPackets = 2000;
    private const int MaxLabelLength = 160;

    private sealed record Participant(string Alias, string Label, string? Device, string? DeviceLabel);

    internal static string Build(string title, MapReplayRow[] rows, int[] positions, Func<MapReplayPacket, string> identify,
        IReadOnlyDictionary<string, string>? hostNames = null)
    {
        if (positions.Length is 0 or > MaxPackets)
        {
            throw new ArgumentException($"出力は1～{MaxPackets:N0}パケットです。再生対象を絞ってください。");
        }
        var text = new StringBuilder("@startuml\ntitle 通信シーケンス図: ");
        text.Append(Escape(title)).Append('\n');
        var aliases = new Dictionary<string, Participant>(StringComparer.Ordinal);
        foreach (int position in positions)
        {
            var row = rows[position];
            AddParticipant(aliases, row.SourceKey, MapReplaySequence.DisplayEndpoint(row.SourceKey, row.SourceLabel, hostNames), row.SourceOwner);
            AddParticipant(aliases, row.DestinationKey, MapReplaySequence.DisplayEndpoint(row.DestinationKey, row.DestinationLabel, hostNames),
                row.DestinationOwner);
        }
        WriteParticipants(text, aliases.Values);
        foreach (int position in positions)
        {
            var row = rows[position];
            text.Append(aliases[row.SourceKey].Alias).Append(" -> ").Append(aliases[row.DestinationKey].Alias).Append(" : ");
            string stamp = row.Packet.Time?.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss.fff 'UTC'", CultureInfo.InvariantCulture) ?? "時刻不明";
            text.Append(stamp).Append("  ").Append(Escape(row.Packet.Protocol));
            string message = identify(row.Packet);
            if (!string.IsNullOrWhiteSpace(message) && message != "—")
            {
                text.Append("  ").Append(Escape(message));
            }
            text.Append('\n');
        }
        return text.Append("@enduml\n").ToString();
    }

    private static void AddParticipant(Dictionary<string, Participant> aliases, string key, string label, MapReplayOwner? owner)
    {
        if (aliases.ContainsKey(key))
        {
            return;
        }
        string alias = "P" + (aliases.Count + 1).ToString(CultureInfo.InvariantCulture);
        aliases.Add(key, new(alias, label, owner?.Machine, owner?.MachineLabel));
    }

    private static void WriteParticipants(StringBuilder text, IEnumerable<Participant> participants)
    {
        // 同名の装置でも採取元の識別子で分ける。所有者不明のIPには枠を付けない。
        foreach (var device in participants.GroupBy(item => item.Device, StringComparer.Ordinal))
        {
            if (device.Key is not null)
            {
                text.Append("box \"").Append(Escape(device.First().DeviceLabel ?? "装置 " + device.Key)).Append("\"\n");
            }
            foreach (var participant in device)
            {
                text.Append("participant \"").Append(Escape(participant.Label)).Append("\" as ")
                    .Append(participant.Alias).Append('\n');
            }
            if (device.Key is not null)
            {
                text.Append("end box\n");
            }
        }
    }

    /// @brief 固有名や登録名を命令・リンク・装飾にせず、一行のリテラルとして出す。
    internal static string Escape(string value)
    {
        var text = new StringBuilder();
        int count = 0;
        foreach (var rune in value.EnumerateRunes())
        {
            if (count++ == MaxLabelLength)
            {
                text.Append('…');
                break;
            }
            if (Rune.IsWhiteSpace(rune))
            {
                text.Append(' ');
            }
            else if (Rune.IsLetterOrDigit(rune) || rune.Value is '.' or ':' or ',' or '(' or ')' or '・')
            {
                text.Append(rune.ToString());
            }
            else if (Rune.GetUnicodeCategory(rune) is not (UnicodeCategory.Control or UnicodeCategory.Format))
            {
                // Unicode の文字表現は UML パーサーが区切りを処理した後、表示テキストになる。
                text.Append("<U+").Append(rune.Value.ToString("X4", CultureInfo.InvariantCulture)).Append('>');
            }
        }
        return text.Length == 0 ? "不明" : text.ToString();
    }
}
