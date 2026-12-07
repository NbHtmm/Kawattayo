using System.ComponentModel;

namespace ShareFileWatch;

internal sealed record MapReplayCaptureFolder(string Path, string Machine, string Label,
    MapReplayPacketFile[] PacketFiles, MapReplayOwnerEvent[]? Owners, string[] Warnings);

internal sealed record MapReplayPacketFile(string Path, MapReplayEtlOwners.PacketKind Kind, string? CachePath = null);

/// @brief 採取元ごとにファイルを分類する。変換は新規一時領域にのみ行う。
internal static class MapReplaySupportImport
{
    private const int MaxFiles = 128;
    private const long MaxConversionBytes = 512L * 1024 * 1024;

    internal static MapReplayCaptureFolder[] Discover(IReadOnlyList<string> locations,
        CancellationToken token = default, Func<string, CancellationToken, MapReplayEtlOwners.Inspection>? inspect = null)
    {
        var groups = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (string location in locations)
        {
            token.ThrowIfCancellationRequested();
            string path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(location));
            if (Directory.Exists(path))
            {
                foreach (string file in Directory.EnumerateFiles(path).Where(IsCaptureFile).Take(MaxFiles + 1))
                {
                    AddFile(groups, file);
                }
                AddChildFolders(path, groups, token);
            }
            else
            {
                AddFile(groups, path);
            }
            if (groups.Count > MaxFiles || groups.Values.Sum(items => items.Count) > MaxFiles)
            {
                throw new InvalidDataException($"一度に開ける採取ファイルは {MaxFiles} 件までです。");
            }
        }
        return groups.Select((group, index) => CreateFolder(group.Key, group.Value, index + 1, inspect ?? MapReplayEtlOwners.Inspect, token)).ToArray();
    }

    /// @brief 機器フォルダを走査し、上限に達したときは一部だけの結果を表示しない。
    private static void AddChildFolders(string root, Dictionary<string, HashSet<string>> groups, CancellationToken token)
    {
        int folderCount = 0;
        foreach (string child in Directory.EnumerateDirectories(root))
        {
            token.ThrowIfCancellationRequested();
            // キャッシュ・記録中の作業フォルダー・参照先は独立した機器として数えない。
            if (Path.GetFileName(child).Equals(MapReplayCaptureCache.FolderName, StringComparison.OrdinalIgnoreCase) ||
                Path.GetFileName(child).Equals(MapCaptureSelection.RecordingFolderName, StringComparison.OrdinalIgnoreCase) ||
                (File.GetAttributes(child) & FileAttributes.ReparsePoint) != 0)
            {
                continue;
            }
            // 上限超過を通知し、列挙順によって機器が欠けたまま再生されるのを防ぐ。
            if (++folderCount > MaxFiles)
            {
                throw new InvalidDataException($"一度に調べる機器フォルダは {MaxFiles} 件までです。機器フォルダを選び直してください。");
            }
            foreach (string file in Directory.EnumerateFiles(child).Where(IsCaptureFile).Take(MaxFiles + 1))
            {
                token.ThrowIfCancellationRequested();
                AddFile(groups, file);
            }
        }
    }

    private static void AddFile(Dictionary<string, HashSet<string>> groups, string file)
    {
        if (!IsCaptureFile(file)) return;
        string directory = Path.GetDirectoryName(file)!;
        if (!groups.TryGetValue(directory, out var files))
        {
            groups.Add(directory, files = new(StringComparer.OrdinalIgnoreCase));
        }
        files.Add(file);
    }

    private static bool IsCaptureFile(string file) =>
        Path.GetExtension(file).Equals(".etl", StringComparison.OrdinalIgnoreCase) ||
                Path.GetExtension(file).Equals(".pcapng", StringComparison.OrdinalIgnoreCase) ||
        Path.GetExtension(file).Equals(".pcap", StringComparison.OrdinalIgnoreCase);

    private const int MaxOwnerItemsPerMachine = 250_000;

    private static MapReplayCaptureFolder CreateFolder(string folder, HashSet<string> selected, int number,
        Func<string, CancellationToken, MapReplayEtlOwners.Inspection> inspect, CancellationToken token)
    {
        string machine = number.ToString(System.Globalization.CultureInfo.InvariantCulture);
        string label = $"PC {number} ・ {Path.GetFileName(Path.TrimEndingDirectorySeparator(folder))}";
        var warnings = new List<string>();
        var packets = new List<MapReplayPacketFile>();
        var traffic = new List<MapTraffic>();
        var processes = new List<MapReplayEtlOwners.Lifetime>();
        bool ownershipLimited = false;
        foreach (string path in selected.Order(StringComparer.OrdinalIgnoreCase))
        {
            token.ThrowIfCancellationRequested();
            if (!Path.GetExtension(path).Equals(".etl", StringComparison.OrdinalIgnoreCase))
            {
                packets.Add(new(path, MapReplayEtlOwners.PacketKind.None));
                continue;
            }
            try
            {
                var data = inspect(path, token);
                if (data.Packets != MapReplayEtlOwners.PacketKind.None)
                {
                    packets.Add(new(path, data.Packets, MapReplayCaptureCache.GetPath(path, data.Packets, token)));
                }
                // ファイル名に依存せず、混在したETLでも読み込み対象外のイベントがあることを示す。
                if (data.HasWfpTransport)
                {
                    warnings.Add($"{Path.GetFileName(path)}: Windows WFP の通信イベントが含まれますが、パケット再生には未対応です。");
                }
                // アプリの既定名で保存しても、採取結果に既知のパケットイベントがなければ区別する。
                else if (data.Packets == MapReplayEtlOwners.PacketKind.None &&
                    Path.GetFileName(path).Equals(MapWfpCapture.FileName, StringComparison.OrdinalIgnoreCase))
                {
                    warnings.Add($"{Path.GetFileName(path)}: 再生できるパケットイベントが見つかりません。");
                }
                if (data.Warning || traffic.Count + processes.Count + data.Traffic.Length + data.Processes.Length > MaxOwnerItemsPerMachine)
                {
                    // 不完全なプロセス寿命を使って PID の持ち主を断定しない。
                    ownershipLimited = true;
                }
                if (!ownershipLimited)
                {
                    traffic.AddRange(data.Traffic);
                    processes.AddRange(data.Processes);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or Win32Exception or EntryPointNotFoundException)
            {
                warnings.Add($"{label}: {Path.GetFileName(path)} を ETL として読み込めませんでした。");
                AppLog.Warning("map.replay.etl_inspection_failed", e);
            }
        }
        MapReplayOwnerEvent[]? owners = ReadOwners(folder, label, traffic, processes, ownershipLimited, warnings, token);
        return new(folder, machine, label, packets.ToArray(), owners, warnings.ToArray());
    }

    private static MapReplayOwnerEvent[]? ReadOwners(string folder, string label, List<MapTraffic> traffic,
        List<MapReplayEtlOwners.Lifetime> processes, bool limited, List<string> warnings, CancellationToken token)
    {
        if (limited)
        {
            warnings.Add(label + ": ETL の EXE 照合用イベントに不足があり、ETL からの照合を省略しました。");
            return null;
        }
        if (traffic.Count == 0) return null;
        try
        {
            processes.AddRange(MapReplayEtlOwners.ReadSnapshot(Path.Combine(folder, MapReplayProcessSnapshot.FileName)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidDataException)
        {
            warnings.Add(label + ": 採取開始時のプロセス一覧を読み込めませんでした。");
            AppLog.Warning("map.replay.etl_snapshot_failed", e);
        }
        return MapReplayEtlOwners.MatchOwners(traffic, processes, token);
    }

    internal static bool NeedsNetshConverter(MapReplayCaptureFolder[] folders) =>
        folders.SelectMany(folder => folder.PacketFiles)
            .Any(file => (file.Kind & MapReplayEtlOwners.PacketKind.Ndis) != 0 && !MapReplayCaptureCache.IsUsable(file.CachePath));

    internal static async Task<MapReplayRecording> Load(MapReplayCaptureFolder[] folders, string? converter,
        ICommandRunner runner, CancellationToken token)
    {
        var inputs = new List<MapReplayInput>();
        var warnings = folders.SelectMany(folder => folder.Warnings).ToList();
        bool multi = folders.Length > 1;
        DirectoryInfo? temporary = null;
        try
        {
            foreach (var folder in folders)
            {
                token.ThrowIfCancellationRequested();
                foreach (var file in folder.PacketFiles)
                {
                    token.ThrowIfCancellationRequested();
                    string path = file.Path;
                    string? opened = path;
                    if (MapReplayCaptureCache.IsUsable(file.CachePath))
                    {
                        opened = file.CachePath;
                    }
                    else if (file.Kind != MapReplayEtlOwners.PacketKind.None)
                    {
                        temporary ??= Directory.CreateTempSubdirectory("kawattayo-replay-");
                        opened = await TryConvert(file, temporary.FullName, converter, runner, warnings, token).ConfigureAwait(false);
                    }
                    if (opened is not null)
                    {
                        inputs.Add(new(opened, path, multi ? folder.Machine : null, multi ? folder.Label : null, folder.Owners));
                    }
                }
            }
            if (inputs.Count == 0)
            {
                throw new InvalidDataException(warnings.FirstOrDefault() ?? "パケットを含む ETL または PCAPNG がありません。");
            }
            var result = MapReplaySession.LoadInputs(inputs, token, allowPartial: true);
            return result with { ImportWarnings = [.. warnings, .. result.ImportWarnings] };
        }
        finally
        {
            // 自分で作った、変換済みファイルのある一時フォルダだけを破棄する。
            try { temporary?.Delete(recursive: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                AppLog.Warning("map.replay.temp_cleanup_failed", e);
            }
        }
    }

    private static async Task<string?> TryConvert(MapReplayPacketFile file, string scratch, string? converter, ICommandRunner runner,
        List<string> warnings, CancellationToken token)
    {
        string path = file.Path;
        try
        {
            if (new FileInfo(path).Length > MaxConversionBytes) throw new InvalidDataException("ETL が変換上限を超えました。");
            string output = Path.Combine(scratch, Guid.NewGuid().ToString("N") + ".pcapng");
            if ((file.Kind & MapReplayEtlOwners.PacketKind.Ndis) == 0)
            {
                var pktmon = new ProcessCommand(Path.Combine(Environment.SystemDirectory, "pktmon.exe"),
                    ["etl2pcap", path, "--out", output], scratch);
                var status = await runner.RunAsync(pktmon, TimeSpan.FromSeconds(60), token, maxOutputCharacters: 32768).ConfigureAwait(false);
                if (status.ExitCode == 0 && File.Exists(output))
                {
                    MapReplayCaptureCache.TryStore(file.CachePath, output);
                    return output;
                }
            }
            if (converter is not null && Path.IsPathFullyQualified(converter) &&
                Path.GetFileName(converter).Equals("etl2pcapng.exe", StringComparison.OrdinalIgnoreCase))
            {
                var command = new ProcessCommand(converter, [path, output], scratch);
                var status = await runner.RunAsync(command, TimeSpan.FromSeconds(60), token, maxOutputCharacters: 32768).ConfigureAwait(false);
                if (status.ExitCode == 0 && File.Exists(output))
                {
                    MapReplayCaptureCache.TryStore(file.CachePath, output);
                    return output;
                }
            }
            warnings.Add($"{Path.GetFileName(path)}: パケットETLを変換できません。netsh の ETL には Microsoft の etl2pcapng が必要です。");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Win32Exception or TimeoutException or InvalidDataException)
        {
            warnings.Add($"{Path.GetFileName(path)}: パケットETLの変換に失敗しました。");
            AppLog.Warning("map.replay.etl_packets_failed", e);
        }
        return null;
    }
}
