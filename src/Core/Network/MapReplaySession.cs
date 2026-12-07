using System.Net;
using System.Text.Json;

namespace ShareFileWatch;

internal sealed record MapReplayOwnerEvent(long UtcTicks, string Protocol,
    string SourceAddress, int SourcePort, string DestinationAddress, int DestinationPort,
    bool Send, int Pid, long ProcessStarted, string Name, string? Path);

internal sealed record MapReplaySet(string Name, string[] ProcessPaths, string[] RemoteHosts);

internal sealed record MapReplayOwner(int Pid, long Started, string Name, string? Path)
{
    internal string? Machine { get; init; }
    internal string? MachineLabel { get; init; }
    internal string Key => $"process:{Machine}:{Pid}:{Started}";
    internal string Label => MachineLabel is null ? $"{Name}  [{Pid}]" : $"{MachineLabel} / {Name} [{Pid}]";
}

internal sealed record MapReplayRow(string File, MapReplayPacket Packet, MapReplayOwner? SourceOwner, MapReplayOwner? DestinationOwner)
{
    internal string? Machine { get; init; }
    internal string? MachineLabel { get; init; }
    internal bool CrossMachineInferred { get; init; }
    internal string SourceKey => SourceOwner?.Key ?? AddressKey(Packet.Source);
    internal string DestinationKey => DestinationOwner?.Key ?? AddressKey(Packet.Destination);
    internal string SourceLabel => SourceOwner?.Label ?? AddressLabel(Packet.Source);
    internal string DestinationLabel => DestinationOwner?.Label ?? AddressLabel(Packet.Destination);

    // ループバックやリンクローカルを他の採取元と混ぜない（別ホストとしても扱わない）。
    internal static bool HostLocal(IPAddress address) =>
        IPAddress.IsLoopback(address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address) ||
        address.IsIPv6LinkLocal ||
        (address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork &&
            address.GetAddressBytes() is [169, 254, _, _]);

    private string AddressKey(IPEndPoint? value) => value is not null && HostLocal(value.Address)
        ? $"address:{Machine}/{value.Address}" : "address:" + value?.Address;
    private string AddressLabel(IPEndPoint? value) => value is not null && MachineLabel is not null && HostLocal(value.Address)
        ? $"{MachineLabel} / {value.Address}" : value?.Address.ToString() ?? "不明";

    internal string FlowKey
    {
        get
        {
            if (Packet.Source is null || Packet.Destination is null) return "";
            string source = SourceKey + "/" + Packet.Source;
            string destination = DestinationKey + "/" + Packet.Destination;
            return string.CompareOrdinal(source, destination) <= 0
                ? $"{Packet.Protocol}|{source}|{destination}"
                : $"{Packet.Protocol}|{destination}|{source}";
        }
    }

    internal bool Matches(MapReplaySet set)
    {
        return MatchesPath(SourceOwner, set) || MatchesPath(DestinationOwner, set) ||
            MatchesHost(Packet.Source, SourceOwner, set) || MatchesHost(Packet.Destination, DestinationOwner, set);
    }

    private static bool MatchesPath(MapReplayOwner? owner, MapReplaySet set) =>
        owner?.Path is { } path && set.ProcessPaths.Contains(path, StringComparer.OrdinalIgnoreCase);

    private static bool MatchesHost(IPEndPoint? endpoint, MapReplayOwner? owner, MapReplaySet set) =>
        owner is null && endpoint is not null && set.RemoteHosts.Any(host =>
            string.Equals(host, endpoint.Address.ToString(), StringComparison.OrdinalIgnoreCase) ||
            string.Equals(host, "remote:" + endpoint.Address, StringComparison.OrdinalIgnoreCase));
}

internal sealed record MapReplayRecording(MapReplayRow[] Rows, bool Limited, bool OwnershipWarning)
{
    internal string[] ImportWarnings { get; init; } = [];
}

internal sealed record MapReplayInput(string Path, string? OriginalPath = null, string? Machine = null,
    string? MachineLabel = null, MapReplayOwnerEvent[]? Events = null);

/// @brief 記録済みのフレームと同時刻の通信イベントを照合する。現在のPIDやソケットを参照しない。
internal static class MapReplaySession
{
    private const long OwnerWindow = 250 * TimeSpan.TicksPerMillisecond;
    private const int MaxOwnerEvents = 250_000;
    private const long MaxOwnerFile = 128L * 1024 * 1024;
    private const int MaxFiles = 128;
    private static readonly JsonDocumentOptions JsonOptions = new() { MaxDepth = 4 };

    private sealed record OwnerAt(long Time, MapReplayOwner Owner);
    private sealed record OwnerIndex(Dictionary<(string Key, bool Sender), OwnerAt[]> Entries, bool Limited);

    internal static string[] ExpandPath(string path)
    {
        if (!Directory.Exists(path)) return [path];
        return Directory.EnumerateFiles(path).Where(file => Path.GetExtension(file) is var extension && (extension.Equals(".pcapng", StringComparison.OrdinalIgnoreCase) || extension.Equals(".pcap", StringComparison.OrdinalIgnoreCase)))
            .Take(MaxFiles + 1).Order(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    internal static MapReplayRecording Load(IReadOnlyList<string> files, CancellationToken token) =>
        LoadInputs(files.Select(path => new MapReplayInput(path)).ToArray(), token);

    internal static MapReplayRecording LoadInputs(IReadOnlyList<MapReplayInput> files, CancellationToken token, bool allowPartial = false)
    {
        if (files.Count == 0) throw new InvalidDataException("パケット記録ファイルが見つかりません。");
        if (files.Count > MaxFiles) throw new InvalidDataException($"一度に開けるファイルは {MaxFiles} 件までです。");
        var ownerFiles = new Dictionary<string, OwnerIndex?>(StringComparer.OrdinalIgnoreCase);
        var byEvents = new Dictionary<MapReplayOwnerEvent[], OwnerIndex>();
        var rows = new List<MapReplayRow>();
        var warnings = new List<string>();
        int readable = 0;
        bool limited = false;
        bool warning = false;
        foreach (var input in files.DistinctBy(item => item.Path, StringComparer.OrdinalIgnoreCase))
        {
            token.ThrowIfCancellationRequested();
            if (rows.Count == MapReplayPcapReader.MaxPackets) { limited = true; break; }
            string path = input.Path;
            string original = input.OriginalPath ?? path;
            MapReplayCapture capture;
            try
            {
                using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
                    64 * 1024, FileOptions.SequentialScan);
                capture = MapReplayPcapReader.Read(file, token, MapReplayPcapReader.MaxPackets - rows.Count);
                readable++;
            }
            catch (Exception e) when (allowPartial && e is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                warnings.Add(Path.GetFileName(original) + ": 記録を読み込めませんでした。");
                continue;
            }
            limited |= capture.Limited;
            var index = ResolveOwners(input, original, ownerFiles, byEvents, token, ref warning);
            string fileName = Path.GetFileName(original);
            foreach (var packet in capture.Packets)
            {
                // EXEの証跡がない記録では、全パケット分の照合用キーを作らない。
                var key = index is null ? null : DirectedKey(packet.Protocol, packet.Source, packet.Destination);
                var source = Find(index, key, true, packet.Time?.UtcTicks);
                var destination = Find(index, key, false, packet.Time?.UtcTicks);
                if (source is not null) source = source with { Machine = input.Machine, MachineLabel = input.MachineLabel };
                if (destination is not null) destination = destination with { Machine = input.Machine, MachineLabel = input.MachineLabel };
                rows.Add(new(fileName, packet, source, destination)
                    { Machine = input.Machine, MachineLabel = input.MachineLabel });
            }
        }
        // 同じ時刻は取得ファイルとそのパケット順序を保つ（時刻のないSPBは末尾）。
        var ordered = rows.OrderBy(row => row.Packet.Time ?? DateTimeOffset.MaxValue).ToArray();
        if (readable == 0 && warnings.Count > 0)
        {
            throw new InvalidDataException(warnings[0]);
        }
        return new MapReplayRecording(MapReplayCrossMachine.Link(ordered, token), limited, warning)
            { ImportWarnings = warnings.ToArray() };
    }

    private static OwnerIndex? ResolveOwners(MapReplayInput input, string original,
        Dictionary<string, OwnerIndex?> ownerFiles, Dictionary<MapReplayOwnerEvent[], OwnerIndex> byEvents,
        CancellationToken token, ref bool warning)
    {
        // ETL の照合イベントがあるときは、旧版の JSONL を読まずに原本を優先する。
        if (input.Events is { Length: > 0 } events)
        {
            if (!byEvents.TryGetValue(events, out var etl))
                byEvents.Add(events, etl = IndexEvents(events));
            return etl;
        }
        string ownerPath = original + ".owners.jsonl";
        if (!File.Exists(ownerPath))
            ownerPath = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(original))!, "packet-owners.jsonl");
        if (!ownerFiles.TryGetValue(ownerPath, out var index))
        {
            try { index = File.Exists(ownerPath) ? ReadOwners(ownerPath, token) : null; }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or FormatException)
            {
                index = null;
                warning = true;
            }
            ownerFiles.Add(ownerPath, index);
        }
        warning |= index?.Limited == true;
        return index;
    }

    private static OwnerIndex IndexEvents(IEnumerable<MapReplayOwnerEvent> events)
    {
        var entries = new Dictionary<(string Key, bool Sender), List<OwnerAt>>();
        foreach (var ev in events)
        {
            if (!IPAddress.TryParse(ev.SourceAddress, out var source) ||
                !IPAddress.TryParse(ev.DestinationAddress, out var destination)) continue;
            var key = DirectedKey(ev.Protocol, new(source, ev.SourcePort), new(destination, ev.DestinationPort));
            if (key is null) continue;
            var lookup = (key, ev.Send);
            if (!entries.TryGetValue(lookup, out var list)) entries.Add(lookup, list = []);
            list.Add(new(ev.UtcTicks, new(ev.Pid, ev.ProcessStarted, ev.Name, ev.Path)));
        }
        return new(entries.ToDictionary(pair => pair.Key, pair => pair.Value.OrderBy(item => item.Time).ToArray()), false);
    }

    private static OwnerIndex ReadOwners(string path, CancellationToken token)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (file.Length > MaxOwnerFile) throw new InvalidDataException("プロセス記録が大きすぎます。");
        using var reader = new StreamReader(file);
        var entries = new Dictionary<(string Key, bool Sender), List<OwnerAt>>();
        int count = 0;
        while (reader.ReadLine() is { } line)
        {
            token.ThrowIfCancellationRequested();
            if (++count > MaxOwnerEvents)
            {
                // 一部だけを使うと曖昧な割当を見落とす可能性がある。
                return new(new(), true);
            }
            if (line.Length is 0 or > 8192) continue;
            using var document = JsonDocument.Parse(line, JsonOptions);
            if (document.RootElement.ValueKind != JsonValueKind.Object) continue;
            var obj = document.RootElement;
            string? protocol = String(obj, "Protocol");
            if (protocol is not ("TCP" or "UDP")) continue;
            string? key = DirectedKey(protocol, EndPoint(obj, "Source"), EndPoint(obj, "Destination"));
            long rawPid = Integer(obj, "Pid");
            if (key is null || rawPid is <= 0 or > int.MaxValue) continue;
            int pid = (int)rawPid;
            long time = Integer(obj, "UtcTicks");
            long started = Integer(obj, "ProcessStarted");
            if (started <= 0 || time < started || time > DateTimeOffset.MaxValue.Ticks) continue;
            if (!obj.TryGetProperty("Send", out var send) || send.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) continue;
            var lookup = (key, send.GetBoolean());
            if (!entries.TryGetValue(lookup, out var list)) entries.Add(lookup, list = []);
            list.Add(new(time, new(pid, started, String(obj, "Name") ?? $"PID {pid}", String(obj, "Path"))));
        }
        return new(entries.ToDictionary(pair => pair.Key, pair => pair.Value.OrderBy(item => item.Time).ToArray()), false);
    }

    private static MapReplayOwner? Find(OwnerIndex? index, string? key, bool source, long? time)
    {
        if (key is null || time is not long stamp || index is null ||
            !index.Entries.TryGetValue((key, source), out var events)) return null;

        long lower = stamp - OwnerWindow;
        long upper = stamp + OwnerWindow;
        int lo = 0, hi = events.Length;
        while (lo < hi)
        {
            int middle = lo + (hi - lo) / 2;
            if (events[middle].Time < lower) lo = middle + 1;
            else hi = middle;
        }
        MapReplayOwner? owner = null;
        for (int i = lo; i < events.Length && events[i].Time <= upper; i++)
        {
            if (i - lo == 64) return null; // 高密度で候補を確認しきれないときは相手不明。
            if (events[i].Owner.Started > stamp) continue;
            if (owner is { } previous && previous.Key != events[i].Owner.Key) return null;
            owner = events[i].Owner;
        }
        return owner;
    }

    private static string? DirectedKey(string protocol, IPEndPoint? source, IPEndPoint? destination) =>
        source is null || destination is null ? null : $"{protocol}|{Normalize(source)}|{Normalize(destination)}";

    private static IPEndPoint Normalize(IPEndPoint endpoint)
    {
        var address = endpoint.Address;
        if (address.IsIPv4MappedToIPv6) return new(address.MapToIPv4(), endpoint.Port);
        if (address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 && address.ScopeId != 0)
            return new(new IPAddress(address.GetAddressBytes()), endpoint.Port);
        return endpoint;
    }

    private static IPEndPoint? EndPoint(JsonElement obj, string side)
    {
        long port = Integer(obj, side + "Port");
        return port is >= 0 and <= 65535 && IPAddress.TryParse(String(obj, side + "Address"), out var address)
            ? new(address, (int)port) : null;
    }

    private static long Integer(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number &&
        value.TryGetInt64(out long number) ? number : -1;
    private static string? String(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
