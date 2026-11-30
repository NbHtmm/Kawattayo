using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ShareFileWatch;

internal sealed record TrialFolderMove(string From, string Stage, string To);
internal sealed record TrialManifestFile(string File, string CapturedAt, DateTimeOffset? OriginalLastWriteUtc, string Sha256);
internal sealed record TrialRunManifest(string ItemId, string RunId, int RunNumber, string NumberAtRun, int Revision,
    DateTimeOffset Started, DateTimeOffset? Completed, string Verdict, TrialManifestFile[] Files);

internal static class TrialFolders
{
    internal static string Root(string result) => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(result)!,
        Path.GetFileNameWithoutExtension(result) + "_evidence"));

    internal const string Published = "evidence";

    // 名前は収集順に固定する。既存のアプリ内参照は従来どおり収集UUIDを使う。
    internal static string CaptureName(TrialRun run, string id)
    {
        int index = run.Captures.FindIndex(c => c.Id == id);
        return "収集" + (index < 0 ? run.Captures.Count + 1 : index + 1).ToString("D3", CultureInfo.InvariantCulture) +
            "_" + Guid.ParseExact(id, "N").ToString("N")[..8];
    }

    internal static string Pending(string runId) => Path.Combine(".working", Guid.ParseExact(runId, "N").ToString("N"));

    internal static string Segment(string number)
    {
        if (!TrialCsv.ValidId(number) || number.Length > 96 ||
            number.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || number is "." or ".." ||
            number.EndsWith('.') || number.EndsWith(' '))
            throw new IOException("フォルダ名に使えない試験番号です：" + number);
        return number;
    }

    internal static string Within(string root, string relative)
    {
        if (string.IsNullOrEmpty(relative) || Path.IsPathRooted(relative) || relative.Contains(':') ||
            relative.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar]).Any(x => x is "" or "." or ".."))
            throw new IOException("無効なエビデンスパスです。");
        var full = Path.GetFullPath(Path.Combine(root, relative));
        if (!full.StartsWith(Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new IOException("エビデンスフォルダ外は変更しません。");
        for (var cursor = full; cursor is not null; cursor = Path.GetDirectoryName(cursor))
        {
            try
            {
                if (File.GetAttributes(cursor).HasFlag(FileAttributes.ReparsePoint))
                    throw new IOException("リンクの先にエビデンスを保存しません。");
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
            if (string.Equals(cursor, root, StringComparison.OrdinalIgnoreCase)) break;
        }
        return full;
    }

    internal static string Relative(TrialCase item, TrialRun run, IReadOnlyList<TrialRun> runs, bool archived)
    {
        if (run.Completed is null) return Pending(run.Id);
        string number = archived ? Path.Combine(".archived", Guid.ParseExact(item.Key, "N").ToString("N")) : Path.Combine(Published, Segment(item.Id));
        int rev = run.Specification?.Revision ?? 1;
        var finished = runs.Where(r => r.Completed is not null).ToArray();
        bool versions = finished.Any(r => (r.Specification?.Revision ?? 1) != item.Revision);
        if (versions) number = Path.Combine(number, "仕様v" + rev.ToString("D2", CultureInfo.InvariantCulture));
        if (!versions && finished.Length == 1) return number;
        return Path.Combine(number, run.Started.ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture) +
            "_" + (run.Verdict == "合格" ? "OK" : run.Verdict == "不合格" ? "NG" : "中止") +
            (finished.Count(r => r.Started.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture) ==
                run.Started.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture)) > 1
                ? "_" + run.Number.ToString("D3", CultureInfo.InvariantCulture) : ""));
    }

    internal static TrialFolderMove[] Plan(TrialProject project)
    {
        string root = Root(project.ResultPath);
        if (project.Cases.Select(c => c.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count() != project.Cases.Length)
            throw new IOException("試験番号が重複しています。");
        List<TrialFolderMove> plan = [];
        foreach (var item in project.Cases.Concat(project.Archived))
        {
            bool archived = project.Archived.Contains(item);
            if (!archived) _ = Segment(item.Id);
            if (!project.Runs.TryGetValue(item.Key, out var runs)) continue;
            foreach (var run in runs)
            {
                if (run.Completed is null || run.EvidenceFolder.Length == 0) continue;
                string target = Relative(item, run, runs, archived);
                if (string.Equals(target, run.EvidenceFolder, StringComparison.Ordinal)) continue;
                if (!Directory.Exists(Within(root, run.EvidenceFolder)))
                    throw new IOException("移動するエビデンスが見つかりません：" + run.EvidenceFolder);
                plan.Add(new(run.EvidenceFolder, Path.Combine(".moving", run.Id), target));
            }
        }
        var byFrom = plan.ToDictionary(x => x.From, StringComparer.OrdinalIgnoreCase);
        foreach (var run in project.Runs.Values.SelectMany(x => x))
            if (byFrom.TryGetValue(run.EvidenceFolder, out var move)) run.EvidenceFolder = move.To;
        return plan.ToArray();
    }

    // Two phases free up all old names before creating any of the new ones.
    // Separate durable phase marker makes an interrupted rename safe to resume.
    internal static void Resume(string root, long generation, TrialFolderMove[] moves)
    {
        if (moves.Length == 0) return;
        string marker = PhaseMarker(root, generation, moves);
        if (!File.Exists(marker))
        {
            foreach (var m in moves) Move(Within(root, m.From), Within(root, m.Stage), Path.GetFileName(m.Stage));
            // Only known former containers may be removed, and only while empty.
            var parents = moves.SelectMany(m => Parents(m.From)).Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(x => x.Length);
            foreach (var relative in parents)
            {
                var path = Within(root, relative);
                if (Directory.Exists(path) && !Directory.EnumerateFileSystemEntries(path).Any()) Directory.Delete(path);
            }
            Directory.CreateDirectory(Path.GetDirectoryName(marker)!);
            using var phase = new FileStream(marker, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            phase.WriteByte(1); phase.Flush(true);
        }
        foreach (var m in moves) Move(Within(root, m.Stage), Within(root, m.To), Path.GetFileName(m.Stage));
        // Keep the phase marker until the DB no longer holds this plan.
    }

    internal static string PhaseMarker(string root, long generation, TrialFolderMove[] moves) =>
        Within(root, Path.Combine(".moving", generation.ToString(CultureInfo.InvariantCulture) + "-" +
            Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(moves, TrialJson.Default.TrialFolderMoveArray))) + ".phase2"));

    private static IEnumerable<string> Parents(string relative)
    {
        for (string? p = Path.GetDirectoryName(relative); !string.IsNullOrEmpty(p) && !p.StartsWith('.');
             p = Path.GetDirectoryName(p)) yield return p;
    }

    private static void Move(string from, string to, string id)
    {
        if (!Directory.Exists(from) && Directory.Exists(to) && HasRunIdentity(to, id)) return;
        if (!Directory.Exists(from) || Directory.Exists(to) || File.Exists(to))
            throw new IOException("エビデンスを上書きせず停止しました：" + to);
        if (!HasRunIdentity(from, id)) throw new IOException("エビデンスの実施UUIDが一致しません：" + from);
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        Directory.Move(from, to);
    }

    internal static void Initialize(string root, TrialRun run)
    {
        var dir = Within(root, run.EvidenceFolder);
        Directory.CreateDirectory(dir);
        WriteNew(Within(dir, ".run-id"), Encoding.ASCII.GetBytes(run.Id));
    }

    internal static bool HasRunIdentity(string dir, string id)
    {
        var path = Within(dir, ".run-id");
        if (!File.Exists(path)) return false;
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        if (input.Length != 32) return false;
        Span<byte> buffer = stackalloc byte[32];
        input.ReadExactly(buffer);
        return Encoding.ASCII.GetString(buffer) == id;
    }

    internal static string? Locate(string root, string id)
    {
        if (!Directory.Exists(root)) return null;
        if (File.GetAttributes(root).HasFlag(FileAttributes.ReparsePoint)) throw new IOException("リンクされたエビデンスは復元しません。");
        var files = Directory.EnumerateFiles(root, ".run-id", new EnumerationOptions
        {
            RecurseSubdirectories = true, MaxRecursionDepth = 4, AttributesToSkip = FileAttributes.ReparsePoint,
            IgnoreInaccessible = false
        });
        var matches = files.Select(x => Path.GetDirectoryName(x)!).Where(x => HasRunIdentity(x, id)).Take(2).ToArray();
        if (matches.Length > 1) throw new IOException("重複する実施UUIDがあります：" + id);
        return matches.Length == 0 ? null : Path.GetRelativePath(root, matches[0]);
    }

    internal static void WriteManifests(TrialProject project)
    {
        var root = Root(project.ResultPath);
        foreach (var item in project.Cases.Concat(project.Archived))
        {
            if (!project.Runs.TryGetValue(item.Key, out var runs)) continue;
            foreach (var run in runs.Where(r => r.Completed is not null && r.EvidenceFolder.Length != 0))
            {
                var folder = Within(root, run.EvidenceFolder);
                string path = Within(folder, "manifest.json");
                var spec = run.Specification ?? item;
                if (!File.Exists(path))
                {
                    List<TrialManifestFile> list = [];
                    foreach (var capture in run.Captures)
                    {
                        var directory = CaptureName(run, capture.Id);
                        foreach (var entry in capture.Files.Where(f => f.Status == "収集済み"))
                        {
                            var relative = Path.Combine(directory, entry.Relative);
                            string actual = TrialEvidence.Digest(Within(folder, relative));
                            if (entry.Sha256 is { } recorded && actual != recorded)
                                throw new IOException("収集後にエビデンスの内容が変わりました：" + relative);
                            list.Add(new(relative, capture.At.ToString("O", CultureInfo.InvariantCulture),
                                entry.SourceModified is long time ? DateTimeOffset.FromFileTime(time).ToUniversalTime() : null,
                                entry.Sha256 ?? actual));
                        }
                    }
                    var manifest = new TrialRunManifest(item.Key, run.Id, run.Number, spec.Id, spec.Revision,
                        run.Started, run.Completed, run.Verdict, list.ToArray());
                    WriteNew(path, JsonSerializer.SerializeToUtf8Bytes(manifest, TrialJson.Default.TrialRunManifest));
                }
                if (run != runs.LastOrDefault(r => r.Completed is not null) || item.Revision != spec.Revision ||
                    project.Archived.Contains(item))
                {
                    var markdown = Within(folder, "試験仕様.md");
                    if (!File.Exists(markdown))
                        WriteNew(markdown, Encoding.UTF8.GetBytes($"# 試験仕様\n\n- 実施時の試験番号：{spec.Id}\n- 項目：{spec.Major} / {spec.Middle} / {spec.Minor} / {spec.Title}\n- 仕様版：{spec.Revision}\n- 実施UUID：{run.Id}\n\n## 手順\n\n{(run.SpecificationUnknown ? "旧版では実施時点の手順が記録されていません。" : spec.Procedure)}\n\n## 規格\n\n{(run.SpecificationUnknown ? "旧版では実施時点の規格が記録されていません。" : spec.Criteria)}\n"));
                }
            }
        }
    }

    private static void WriteNew(string path, byte[] content)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { output.Write(content); output.Flush(true); }
            File.Move(temp, path);
        }
        finally { File.Delete(temp); }
    }
}
