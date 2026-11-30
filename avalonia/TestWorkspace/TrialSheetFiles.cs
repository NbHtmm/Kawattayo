using System.Globalization;
using System.Text.Json;

namespace ShareFileWatch;

internal static class TrialSheetFiles
{
    internal static string Database(string result) => Path.ChangeExtension(result, ".kwtest");
    internal static string Recovery(string result) => Path.ChangeExtension(result, ".recovery.csv");

    internal static TrialProject Open(string result)
    {
        string path = Database(result);
        if (File.Exists(path))
        {
            using var db = new InventoryDb(path, false);
            if (db.ReadTrialSheet() is { } rows)
            {
                var project = JsonSerializer.Deserialize(rows.Header, TrialJson.Default.TrialProject) ?? throw new IOException("試験DBが空です。");
                project.ResultPath = result;
                var items = rows.Items.Select(x => JsonSerializer.Deserialize(x, TrialJson.Default.TrialCase)
                    ?? throw new IOException("試験項目が無効です。")).ToArray();
                project.Cases = items.Take(project.Cases.Length).ToArray();
                project.Archived = items.Skip(project.Cases.Length).ToArray();
                foreach (var row in rows.Runs)
                {
                    if (!project.Runs.TryGetValue(row.Key, out var list)) project.Runs[row.Key] = list = [];
                    list.Add(JsonSerializer.Deserialize(row.Run, TrialJson.Default.TrialRun) ?? throw new IOException("実施記録が無効です。"));
                }
                return project;
            }
            throw new IOException("試験DBに試験票がありません。復元用CSVを選んでください。");
        }
        var bytes = TrialResultFiles.ReadBytes(result);
        if (TrialResultCsv.IsProjection(bytes))
            throw new IOException("試験DBが見つかりません。バックアップから復元を選び、復元用CSVを指定してください。");
        var legacy = TrialResultCsv.Parse(bytes, result);
        legacy.CsvDigest = TrialResultFiles.Revision(bytes);
        NormalizeLegacy(legacy);
        return legacy;
    }

    internal static void NormalizeLegacy(TrialProject p)
    {
        if (p.Cases.All(x => x.ItemKey.Length != 0)) return;
        var cases = p.Cases.Select(TrialReconcile.NewItem).ToArray();
        for (int i = 0; i < cases.Length; i++)
        {
            var item = cases[i];
            if (!p.Runs.Remove(p.Cases[i].Id, out var runs)) continue;
            foreach (var run in runs)
            {
                if (run.Specification is not null) continue;
                run.Specification = item with { Procedure = "", Criteria = "" };
                run.SpecificationUnknown = true;
            }
            p.Runs[item.Key] = runs;
        }
        p.Cases = cases;
        if (p.Source.Length == 0) p.Source = cases;
    }

    internal static void ImportLegacyEvidence(TrialProject p, Func<string, string> capturePath)
    {
        string root = TrialFolders.Root(p.ResultPath);
        foreach (var run in p.Runs.Values.SelectMany(x => x).Where(r => r.EvidenceFolder.Length == 0 &&
                     (r.Captures.Count != 0 || r.Completed is null)))
        {
            run.EvidenceFolder = TrialFolders.Pending(run.Id);
            var folder = TrialFolders.Within(root, run.EvidenceFolder);
            if (!TrialFolders.HasRunIdentity(folder, run.Id)) TrialFolders.Initialize(root, run);
            foreach (var capture in run.Captures)
            {
                string from = capturePath(capture.Id);
                string to = TrialFolders.Within(folder, TrialFolders.CaptureName(run, capture.Id));
                for (int i = 0; i < capture.Files.Count; i++)
                {
                    var artifact = capture.Files[i];
                    if (artifact.Status != "収集済み") continue;
                    try
                    {
                        string source = TrialEvidence.ExistingCopy(from, artifact);
                        string target = TrialFolders.Within(to, artifact.Relative);
                        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                        if (!File.Exists(target)) CopyFile(source, target, CancellationToken.None);
                        if (TrialEvidence.Digest(target) != TrialEvidence.Digest(source))
                            throw new IOException("移行先の既存ファイルと元ファイルの内容が異なります。");
                    }
                    catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
                    {
                        capture.Files[i] = artifact with { Status = "確認不可", Error = "旧版の収集ファイルを確認できません。" };
                    }
                }
            }
        }
    }

    internal static void Save(TrialProject project)
    {
        using var gate = Gate(project);
        var oldPaths = project.Runs.Values.SelectMany(x => x).Select(r => (Run: r, r.EvidenceFolder)).ToArray();
        var oldPlan = project.PendingMoves;
        var generation = project.Generation;
        try
        {
            if (oldPlan.Length != 0) CompleteMoves(project);
            project.PendingMoves = TrialFolders.Plan(project);
            Persist(project, checked(generation + 1));
        }
        catch
        {
            foreach (var old in oldPaths) old.Run.EvidenceFolder = old.EvidenceFolder;
            project.PendingMoves = oldPlan;
            throw;
        }
    }

    internal static void Publish(TrialProject project)
    {
        using var gate = Gate(project);
        AssertCurrent(project);
        CompleteMoves(project);
        TrialFolders.WriteManifests(project);
        string recoveryPath = Recovery(project.ResultPath);
        var recovery = RecoveryBytes(project);
        string recoveryDigest = PublishFile(recoveryPath, recovery, project.RecoveryDigest);
        if (recoveryDigest != project.RecoveryDigest)
        {
            project.RecoveryDigest = recoveryDigest;
            Persist(project, project.Generation);
        }
        string resultDigest = PublishFile(project.ResultPath, TrialResultCsv.Projection(project), project.CsvDigest);
        if (resultDigest != project.CsvDigest)
        {
            project.CsvDigest = resultDigest;
            Persist(project, project.Generation);
        }
    }

    private static FileStream Gate(TrialProject project) =>
        new(Database(project.ResultPath) + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

    private static void AssertCurrent(TrialProject project)
    {
        using var db = new InventoryDb(Database(project.ResultPath), false);
        if (db.ReadTrialGeneration() != project.Generation)
            throw new IOException("試験票は別の操作で更新されました。開き直してください。");
    }

    private static void CompleteMoves(TrialProject project)
    {
        if (project.PendingMoves.Length == 0) return;
        AssertCurrent(project);
        TrialFolders.Resume(TrialFolders.Root(project.ResultPath), project.Generation, project.PendingMoves);
        var plan = project.PendingMoves;
        project.PendingMoves = [];
        try { Persist(project, project.Generation); }
        catch { project.PendingMoves = plan; throw; }
        // If the process stops here, the unused marker is harmless and cannot match a different plan.
        try { File.Delete(TrialFolders.PhaseMarker(TrialFolders.Root(project.ResultPath), project.Generation, plan)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static string PublishFile(string path, byte[] bytes, string? expected)
    {
        var hash = TrialResultFiles.Revision(bytes);
        if (File.Exists(path) && TrialResultFiles.Revision(TrialResultFiles.ReadBytes(path)) == hash) return hash;
        TrialResultFiles.Write(path, bytes, expected);
        return hash;
    }

    private static void Persist(TrialProject p, long generation)
    {
        using var db = new InventoryDb(Database(p.ResultPath), true);
        // Active positions are represented by the ordered table. Keep only the count in the header.
        var header = new TrialProject
        {
            CsvPath = p.CsvPath, Generation = generation, Source = p.Source, PendingMoves = p.PendingMoves,
            Cases = new TrialCase[p.Cases.Length], CsvDigest = p.CsvDigest, RecoveryDigest = p.RecoveryDigest
        };
        var items = p.Cases.Concat(p.Archived).Select((c, index) => (c.Key, index, index >= p.Cases.Length,
            JsonSerializer.Serialize(c, TrialJson.Default.TrialCase)));
        var runs = p.Runs.SelectMany(x => x.Value.Select(r => (x.Key, r.Id, r.Number, JsonSerializer.Serialize(r, TrialJson.Default.TrialRun))));
        db.WriteTrialSheet(p.Generation, generation, JsonSerializer.Serialize(header, TrialJson.Default.TrialProject), items, runs);
        p.Generation = generation;
    }

    internal static byte[] RecoveryBytes(TrialProject project)
    {
        var header = new TrialProject { Source = project.Source };
        List<string[]> rows = [
            ["Kawattayo復元種別", "項目ID", "現在の試験番号", "実施時の試験番号", "実施回", "実施UUID", "データ"],
            ["元のCSV", "", "", "", "", "", JsonSerializer.Serialize(header, TrialJson.Default.TrialProject)]];
        foreach (var (item, archived) in project.Cases.Select(c => (c, false)).Concat(project.Archived.Select(c => (c, true))))
        {
            rows.Add([archived ? "削除済" : "項目", item.Key, TrialResultCsv.Protect(item.Id), "", "", "", JsonSerializer.Serialize(item, TrialJson.Default.TrialCase)]);
            foreach (var run in project.Runs.GetValueOrDefault(item.Key) ?? [])
                rows.Add(["実施", item.Key, TrialResultCsv.Protect(item.Id), TrialResultCsv.Protect(run.Specification?.Id ?? item.Id),
                    run.Number.ToString(CultureInfo.InvariantCulture), run.Id, JsonSerializer.Serialize(run, TrialJson.Default.TrialRun)]);
        }
        return TrialCsv.EncodeRows(rows);
    }

    internal static bool IsRecovery(byte[] bytes) =>
        TrialCsv.ReadRows(TrialCsv.Decode(bytes)).FirstOrDefault()?.FirstOrDefault() == "Kawattayo復元種別";

    internal static TrialProject RestoreToNew(byte[] bytes, string result, string destination, CancellationToken stop)
    {
        if (File.Exists(destination) || File.Exists(destination + ".bak") || File.Exists(Database(destination)) ||
            File.Exists(Recovery(destination)) || Directory.Exists(TrialFolders.Root(destination)))
            throw new IOException("復元先は新しい名前を指定してください。");
        var p = Restore(bytes, result);
        var oldRoot = TrialFolders.Root(result);
        var newRoot = TrialFolders.Root(destination);
        // Recovery always makes an independent copy; older backup generations must never move original evidence.
        foreach (var run in p.Runs.Values.SelectMany(x => x).Where(r => r.EvidenceFolder.Length > 0))
        {
            stop.ThrowIfCancellationRequested();
            string from = TrialFolders.Within(oldRoot, run.EvidenceFolder);
            run.EvidenceFolder = TrialFolders.Pending(run.Id);
            var target = TrialFolders.Within(newRoot, run.EvidenceFolder);
            CopyTree(from, target, stop);
            foreach (var capture in run.Captures)
                foreach (var artifact in capture.Files.Where(f => f.Status == "収集済み" && f.Sha256 is not null))
                {
                    stop.ThrowIfCancellationRequested();
                    string file = TrialFolders.Within(target, Path.Combine(TrialFolders.CaptureName(run, capture.Id), artifact.Relative));
                    if (TrialEvidence.Digest(file) != artifact.Sha256)
                        throw new IOException("復元する証跡の内容が収集時と一致しません：" + artifact.Relative);
                }
        }
        p.ResultPath = destination;
        return p;
    }

    private static void CopyTree(string from, string to, CancellationToken stop)
    {
        var pending = new Stack<(string Source, string Target)>();
        pending.Push((from, to));
        while (pending.TryPop(out var step))
        {
            stop.ThrowIfCancellationRequested();
            if (File.GetAttributes(step.Source).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("エビデンスにはリンクを含められません。");
            Directory.CreateDirectory(step.Target);
            foreach (var path in Directory.EnumerateFileSystemEntries(step.Source))
            {
                stop.ThrowIfCancellationRequested();
                var attributes = File.GetAttributes(path);
                if (attributes.HasFlag(FileAttributes.ReparsePoint))
                    throw new IOException("エビデンスにはリンクを含められません。");
                string target = TrialFolders.Within(step.Target, Path.GetFileName(path));
                if (attributes.HasFlag(FileAttributes.Directory)) pending.Push((path, target));
                else CopyFile(path, target, stop);
            }
        }
    }

    private static void CopyFile(string source, string target, CancellationToken stop)
    {
        string temp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                input.CopyToAsync(output, stop).GetAwaiter().GetResult();
                output.Flush(true);
            }
            File.Move(temp, target);
        }
        finally { File.Delete(temp); }
    }

    internal static TrialProject Restore(byte[] bytes, string result)
    {
        var rows = TrialCsv.ReadRows(TrialCsv.Decode(bytes)).ToArray();
        if (rows.Length < 2 || rows[0].FirstOrDefault() != "Kawattayo復元種別") throw new IOException("復元用CSVではありません。");
        var p = new TrialProject { ResultPath = result };
        List<TrialCase> active = [], archived = [];
        HashSet<string> keys = [], runs = [];
        foreach (var row in rows.Skip(1))
        {
            if (row.Length != 7) throw new IOException("復元用CSVの列が不足しています。");
            switch (row[0])
            {
                case "元のCSV":
                    p.Source = JsonSerializer.Deserialize(row[6], TrialJson.Default.TrialProject)?.Source ?? [];
                    break;
                case "項目":
                case "削除済":
                    var item = JsonSerializer.Deserialize(row[6], TrialJson.Default.TrialCase);
                    if (item is null || !Guid.TryParseExact(item.Key, "N", out _) || item.Key != row[1] || item.Id != TrialResultCsv.Unprotect(row[2]) || !keys.Add(item.Key))
                        throw new IOException("復元用CSVの試験項目IDが無効または重複です。");
                    _ = TrialFolders.Segment(item.Id);
                    (row[0] == "項目" ? active : archived).Add(item);
                    break;
                case "実施":
                    var run = JsonSerializer.Deserialize(row[6], TrialJson.Default.TrialRun);
                    if (run is null || !Guid.TryParseExact(run.Id, "N", out _) || row[5] != run.Id || !runs.Add(run.Id) || !keys.Contains(row[1]))
                        throw new IOException("復元用CSVの実施IDまたは対応するエビデンスを確認してください。");
                    if (run.EvidenceFolder.Length > 0)
                    {
                        var root = TrialFolders.Root(result);
                        if (!TrialFolders.HasRunIdentity(TrialFolders.Within(root, run.EvidenceFolder), run.Id))
                            run.EvidenceFolder = TrialFolders.Locate(root, run.Id) ?? throw new IOException("対応するエビデンスが見つかりません：" + run.Id);
                    }
                    if (!p.Runs.TryGetValue(row[1], out var list)) p.Runs[row[1]] = list = [];
                    if (run.Number != list.Count + 1) throw new IOException("復元用CSVの実施順が無効です。");
                    list.Add(run);
                    break;
                default: throw new IOException("復元用CSVに不明な種別があります。");
            }
        }
        if (active.Select(c => c.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count() != active.Count)
            throw new IOException("復元用CSVの試験番号が重複しています。");
        p.Cases = active.ToArray();
        p.Archived = archived.ToArray();
        return p;
    }
}
