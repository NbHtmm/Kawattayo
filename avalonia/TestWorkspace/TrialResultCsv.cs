using System.Globalization;
using System.Text.Json;

namespace ShareFileWatch;

internal static class TrialResultCsv
{
    private static readonly string[] ResultHeaders = [..TrialCsv.Headers, "合否", "試験結果", "Git SHA",
        "実施日時", "完了日時", "実施状況", "中止理由", "復元用履歴"];

    internal static byte[] Serialize(TrialProject project) => TrialCsv.EncodeRows([ResultHeaders,
        ..project.Cases.Select(item => Row(item, project.Runs.GetValueOrDefault(item.Key) ?? []))]);

    internal static byte[] Projection(TrialProject project) => TrialCsv.EncodeRows(
        [ResultHeaders[..14].Concat(new[] { "仕様版", "実施UUID", "エビデンス" }).ToArray(),
            ..project.Cases.Select(item => ProjectionRow(project, item))]);

    private static string[] ProjectionRow(TrialProject project, TrialCase item)
    {
        var runs = project.Runs.GetValueOrDefault(item.Key) ?? [];
        var latest = TrialReconcile.Latest(item, runs);
        var row = Row(item, latest is null ? [] : [latest])[..14];
        if (latest is null && runs.Any(r => r.Completed is not null && (r.Specification?.Revision ?? 1) != item.Revision))
            row[12] = "要再試験";
        if (latest is null && runs.LastOrDefault() is { Completed: null }) row[12] = "実施中";
        string path = latest is { EvidenceFolder.Length: > 0 }
            ? Path.Combine(Path.GetFileName(TrialFolders.Root(project.ResultPath)), latest.EvidenceFolder) : "";
        return [..row, item.Revision.ToString(CultureInfo.InvariantCulture), latest?.Id ?? "", Protect(path)];
    }

    internal static bool IsProjection(byte[] bytes) =>
        TrialCsv.ReadRows(TrialCsv.Decode(bytes)).FirstOrDefault()?.Any(value => value.Trim() == "実施UUID") == true;

    private static string[] Row(TrialCase item, List<TrialRun> runs)
    {
        var latest = runs.LastOrDefault();
        return [..new[] { item.Id, item.Major, item.Middle, item.Minor, item.Title, item.Procedure, item.Criteria }.Select(Protect),
            latest is null || latest.Verdict == "未確定" ? "" : latest.Verdict,
            Protect(latest?.Result ?? ""), Protect(latest?.Sha ?? ""),
            latest?.Started.ToLocalTime().ToString("O", CultureInfo.InvariantCulture) ?? "",
            latest?.Completed?.ToLocalTime().ToString("O", CultureInfo.InvariantCulture) ?? "",
            latest is null ? "未実施" : latest.Completed is null ? "実施中" : latest.StopReason.Length != 0 ? "中止" : "完了",
            Protect(latest?.StopReason ?? ""), JsonSerializer.Serialize(runs, TrialJson.Default.ListTrialRun)];
    }

    internal static bool IsResult(byte[] bytes) =>
        TrialCsv.ReadRows(TrialCsv.Decode(bytes)).FirstOrDefault()?.Any(value => value.Trim() == "復元用履歴") == true;

    internal static TrialProject Parse(byte[] bytes, string resultPath)
    {
        var rows = TrialCsv.ReadRows(TrialCsv.Decode(bytes)).ToArray();
        if (rows.Length == 0) throw new IOException("結果CSVにヘッダーがありません。");
        var columns = TrialCsv.ReadColumns(rows[0], ResultHeaders);
        var project = new TrialProject { ResultPath = resultPath };
        var items = new List<TrialCase>();
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 1; i < rows.Length; i++)
        {
            var row = rows[i];
            if (row.All(string.IsNullOrWhiteSpace)) continue;
            if (row.Length <= columns.Max()) throw new IOException($"結果CSV レコード {i + 1}：列が不足しています。");
            var v = columns.Select(index => row[index]).ToArray();
            var item = TrialCsv.CreateCase(v.Take(TrialCsv.Headers.Length).Select(Unprotect).ToArray(), ids, i + 1);
            var runs = JsonSerializer.Deserialize(v[14], TrialJson.Default.ListTrialRun)
                ?? throw new IOException($"結果CSV レコード {i + 1}：実施履歴が無効です。");
            if (runs.Any(r => r is null || r.Defects is null || r.Captures is null || r.Baselines is null) ||
                runs.Select(r => r.Number).Where((number, index) => number != index + 1).Any() ||
                runs.SkipLast(1).Any(r => r.Completed is null))
                throw new IOException($"結果CSV レコード {i + 1}：実施履歴の順序または内容が無効です。");
            if (runs.LastOrDefault() is { } latest)
            {
                if (v[7] is not ("" or "合格" or "不合格") || v[9].Length != 0 && !TestWorkspaceWindow.ValidSha(v[9]))
                    throw new IOException($"結果CSV レコード {i + 1}：合否またはGit SHAが無効です。");
                latest.Verdict = v[7].Length == 0 ? "未確定" : v[7];
                latest.Result = Unprotect(v[8]); latest.Sha = v[9]; latest.StopReason = Unprotect(v[13]);
                latest.Started = ReadDate(v[10], i + 1);
                latest.Completed = v[11].Length == 0 ? null : ReadDate(v[11], i + 1);
            }
            items.Add(item);
            if (runs.Count > 0) project.Runs.Add(item.Id, runs);
        }
        project.Cases = items.ToArray();
        return project;
    }

    private static DateTimeOffset ReadDate(string value, int record) =>
        DateTimeOffset.TryParseExact(value, "O", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date : throw new IOException($"結果CSV レコード {record}：実施日時または完了日時が無効です。");

    // 二重引用符だけではExcelの数式評価を防げない。結果CSVの再読込時には付加した印だけを外す。
    internal static string Protect(string value)
    {
        var trimmed = value.AsSpan().TrimStart();
        return value.StartsWith('\'') || value.StartsWith('\t') || value.StartsWith('\r') || value.StartsWith('\n') ||
            (!trimmed.IsEmpty && trimmed[0] is '=' or '+' or '-' or '@') ? "'" + value : value;
    }

    internal static string Unprotect(string value) => value.StartsWith('\'') ? value[1..] : value;
}
