using System.ComponentModel;

namespace ShareFileWatch;

internal sealed record MapReplayCaptureFolder(string Path, string Machine, string Label,
    string[] PacketFiles, string? ProcessTrace, string ProcessSnapshot);

/// @brief 採取元ごとにファイルを分類する。変換は新規一時領域にのみ行う。
internal static class MapReplaySupportImport
{
    private const int MaxFiles = 128;
    private const long MaxConversionBytes = 512L * 1024 * 1024;

    internal static MapReplayCaptureFolder[] Discover(IReadOnlyList<string> locations)
    {
        var groups = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (string location in locations)
        {
            string path = Path.GetFullPath(location);
            if (Directory.Exists(path))
            {
                foreach (string file in Directory.EnumerateFiles(path).Where(IsCaptureFile).Take(MaxFiles + 1))
                {
                    AddFile(groups, file);
                }
                if (!groups.ContainsKey(path))
                {
                    foreach (string child in Directory.EnumerateDirectories(path).Take(MaxFiles + 1))
                    {
                        if ((File.GetAttributes(child) & FileAttributes.ReparsePoint) != 0) continue;
                        foreach (string file in Directory.EnumerateFiles(child).Where(IsCaptureFile).Take(MaxFiles + 1))
                        {
                            AddFile(groups, file);
                        }
                    }
                }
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
        return groups.Select((group, index) => CreateFolder(group.Key, group.Value, index + 1)).ToArray();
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

    private static MapReplayCaptureFolder CreateFolder(string folder, HashSet<string> selected, int number)
    {
        // 明示選択した採取フォルダだけを照合に使う。他PCのETWは流用しない。
        string[] packets = selected.Where(path => !IsProcessLog(path) && !IsLogmanOnly(path))
            .Where(path => !Path.GetExtension(path).Equals(".etl", StringComparison.OrdinalIgnoreCase) ||
                !selected.Contains(Path.ChangeExtension(path, ".pcapng")))
            .Order(StringComparer.OrdinalIgnoreCase).ToArray();
        string process = Path.Combine(folder, "process-trace.etl");
        if (!File.Exists(process))
        {
            process = selected.FirstOrDefault(IsLogmanOnly) ?? "";
        }
        return new(folder, number.ToString(System.Globalization.CultureInfo.InvariantCulture),
            $"PC {number} · {Path.GetFileName(Path.TrimEndingDirectorySeparator(folder))}", packets,
            process.Length == 0 ? null : process, Path.Combine(folder, "processes-at-start.json"));
    }

    private static bool IsProcessLog(string path) => Path.GetFileName(path).Equals("process-trace.etl", StringComparison.OrdinalIgnoreCase);
    private static bool IsLogmanOnly(string path) => Path.GetFileName(path).Equals("capture.etl", StringComparison.OrdinalIgnoreCase) &&
        ToolFor(path).Equals("Logman", StringComparison.OrdinalIgnoreCase);

    private static string ToolFor(string path)
    {
        string metadata = Path.Combine(Path.GetDirectoryName(path)!, "capture-info.txt");
        try
        {
            if (!File.Exists(metadata) || new FileInfo(metadata).Length > 32 * 1024) return "";
            string[] records = File.ReadAllLines(metadata);
            return records.FirstOrDefault(line => line.StartsWith("tool=", StringComparison.OrdinalIgnoreCase))?[5..] ?? "";
        }
        catch (IOException) { return ""; }
        catch (UnauthorizedAccessException) { return ""; }
    }

    internal static bool NeedsNetshConverter(MapReplayCaptureFolder[] folders) =>
        folders.SelectMany(folder => folder.PacketFiles).Any(IsNetsh);

    private static bool IsNetsh(string path) => Path.GetExtension(path).Equals(".etl", StringComparison.OrdinalIgnoreCase) &&
        (Path.GetFileName(path).Contains("netsh", StringComparison.OrdinalIgnoreCase) ||
            ToolFor(path).Equals("Netsh", StringComparison.OrdinalIgnoreCase));

    internal static async Task<MapReplayRecording> Load(MapReplayCaptureFolder[] folders, string? converter,
        ICommandRunner runner, CancellationToken token)
    {
        var inputs = new List<MapReplayInput>();
        var warnings = new List<string>();
        bool multi = folders.Length > 1;
        DirectoryInfo? temporary = null;
        try
        {
            foreach (var folder in folders)
            {
                token.ThrowIfCancellationRequested();
                var events = ReadOwners(folder, warnings, token);
                foreach (string path in folder.PacketFiles)
                {
                    token.ThrowIfCancellationRequested();
                    string? opened = path;
                    if (Path.GetExtension(path).Equals(".etl", StringComparison.OrdinalIgnoreCase))
                    {
                        temporary ??= Directory.CreateTempSubdirectory("kawattayo-replay-");
                        opened = await TryConvert(path, temporary.FullName, converter, runner, warnings, token).ConfigureAwait(false);
                    }
                    if (opened is not null)
                    {
                        inputs.Add(new(opened, path, multi ? folder.Machine : null, multi ? folder.Label : null, events));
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

    private static MapReplayOwnerEvent[]? ReadOwners(MapReplayCaptureFolder folder, List<string> warnings, CancellationToken token)
    {
        if (folder.ProcessTrace is not { } path) return null;
        try
        {
            var result = MapReplayEtlOwners.Read(path, folder.ProcessSnapshot, token);
            if (!result.Warning) return result.Events;
            warnings.Add(folder.Label + ": EXE 照合に使えるイベントが一部不足しています。");
            return result.Events;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or Win32Exception or EntryPointNotFoundException)
        {
            warnings.Add(folder.Label + ": プロセスETLを読めませんでした。");
            AppLog.Warning("map.replay.etl_owners_failed", e);
            return null;
        }
    }

    private static async Task<string?> TryConvert(string path, string scratch, string? converter, ICommandRunner runner,
        List<string> warnings, CancellationToken token)
    {
        try
        {
            if (new FileInfo(path).Length > MaxConversionBytes) throw new InvalidDataException("ETL が変換上限を超えました。");
            string output = Path.Combine(scratch, Guid.NewGuid().ToString("N") + ".pcapng");
            if (!IsNetsh(path))
            {
                var pktmon = new ProcessCommand(Path.Combine(Environment.SystemDirectory, "pktmon.exe"),
                    ["etl2pcap", path, "--out", output], scratch);
                var status = await runner.RunAsync(pktmon, TimeSpan.FromSeconds(60), token, maxOutputCharacters: 32768).ConfigureAwait(false);
                if (status.ExitCode == 0 && File.Exists(output)) return output;
            }
            if (converter is not null && Path.IsPathFullyQualified(converter) &&
                Path.GetFileName(converter).Equals("etl2pcapng.exe", StringComparison.OrdinalIgnoreCase))
            {
                var command = new ProcessCommand(converter, [path, output], scratch);
                var status = await runner.RunAsync(command, TimeSpan.FromSeconds(60), token, maxOutputCharacters: 32768).ConfigureAwait(false);
                if (status.ExitCode == 0 && File.Exists(output)) return output;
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
