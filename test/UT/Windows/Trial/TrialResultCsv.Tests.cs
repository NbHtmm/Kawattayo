using System.Text;
using Xunit;

namespace ShareFileWatch;

// 旧版で作られたCSVの書式を試験用に残し、製品側は読み込みだけを担当する。
internal static class TrialLegacyFixture
{
    internal static byte[] Serialize(TrialProject project)
    {
        var headers = TrialCsv.ReadRows(TrialCsv.Decode(TrialResultCsv.Projection(new TrialProject()))).First();
        List<string[]> rows = [[..headers[..14], "復元用履歴"]];
        foreach (var item in project.Cases)
        {
            var runs = project.Runs.GetValueOrDefault(item.Key) ?? [];
            var latest = runs.LastOrDefault();
            string P(string value) => TrialResultCsv.Protect(value);
            rows.Add([..new[] { item.Id, item.Major, item.Middle, item.Minor, item.Title, item.Procedure, item.Criteria }.Select(P),
                latest?.Verdict is "合格" or "不合格" ? latest.Verdict : "", P(latest?.Result ?? ""), latest?.Sha ?? "",
                latest?.Started.ToString("O") ?? "", latest?.Completed?.ToString("O") ?? "", "", P(latest?.StopReason ?? ""),
                System.Text.Json.JsonSerializer.Serialize(runs, TrialJson.Default.ListTrialRun)]);
        }
        return TrialCsv.EncodeRows(rows);
    }

    internal static string Save(TrialProject project, string? expected)
    {
        byte[] bytes = Serialize(project);
        TrialResultFiles.Write(project.ResultPath, bytes, expected);
        return TrialResultFiles.Revision(bytes);
    }

    internal static (TrialProject Project, string Revision) Read(string path)
    {
        byte[] bytes = TrialResultFiles.ReadBytes(path);
        return (TrialResultCsv.Parse(bytes, path), TrialResultFiles.Revision(bytes));
    }
}

public class TrialResultCsvTests
{
    [Fact]
    public void RoundTrip_PreservesEditedItemsLatestColumnsAndCompleteHistory()
    {
        var item = new TrialCase("1-2-3-4", "大", "中", "小", "'項目", "スイッチを押す,\r\n\"表示\"を見る", "  =1+2");
        var sha = new string('a', 40);
        var completed = new DateTimeOffset(2026, 11, 30, 6, 0, 0, TimeSpan.Zero);
        var project = new TrialProject { Cases = [item,
            item with { Id = "1-2-3-5", Title = "挿入" }], Runs = { [item.Id] = [
                new() { Number = 1, Started = completed.AddMinutes(-3), Completed = completed.AddMinutes(-1),
                    Verdict = "不合格", Result = "前回", Defects = [new("遅い", "手順", "規格")] },
                new() { Number = 2, Started = completed, Sha = sha, Verdict = "合格", Result = "+1.0\n再試行",
                    Captures = [new("sample", completed, [new("sample.log", "sample.log", "収集済み", null)])] }
            ] } };

        var bytes = TrialLegacyFixture.Serialize(project);
        Assert.True(bytes.AsSpan().StartsWith(Encoding.UTF8.GetPreamble()));
        Assert.True(TrialResultCsv.IsResult(bytes));
        var visible = TrialCsv.ReadRows(TrialCsv.Decode(bytes)).ToArray();
        Assert.Equal(new[] { "合否", "試験結果", "Git SHA" }, visible[0][7..10]);
        Assert.Equal(new[] { "合格", "'+1.0\n再試行", sha }, visible[1][7..10]);
        Assert.Equal("'  =1+2", visible[1][6]);
        var restored = TrialResultCsv.Parse(bytes, "test_result.csv");
        Assert.Equal(project.Cases, restored.Cases);
        Assert.Equal("test_result.csv", restored.ResultPath);
        Assert.Equal("遅い", Assert.Single(restored.Runs[item.Id][0].Defects).Text);
        var latest = restored.Runs[item.Id][1];
        Assert.Null(latest.Completed);
        Assert.Equal("合格", latest.Verdict);
        Assert.Equal("+1.0\n再試行", latest.Result);
        Assert.Equal(sha, latest.Sha);
        Assert.Equal("sample.log", Assert.Single(Assert.Single(latest.Captures).Files).Relative);
    }

    [Fact]
    public void Projection_UsesCurrentCompletedResultWithoutEmbeddingPreviousHistory()
    {
        var item = new TrialCase("1-2-3-4", "大", "中", "小", "項目", "手順", "規格");
        var time = new DateTimeOffset(2026, 11, 30, 6, 0, 0, TimeSpan.Zero);
        var earlier = new TrialRun { Number = 1, Started = time, Completed = time, Verdict = "不合格", Result = "old-only" };
        var current = new TrialRun { Number = 2, Started = time.AddMinutes(1), Completed = time.AddMinutes(2),
            Verdict = "合格", Result = "current", EvidenceFolder = "saved" };
        var project = new TrialProject { ResultPath = "test_result.csv", Cases = [item],
            Runs = { [item.Key] = [earlier, current] } };

        byte[] bytes = TrialResultCsv.Projection(project);
        var rows = TrialCsv.ReadRows(TrialCsv.Decode(bytes)).ToArray();

        Assert.True(TrialResultCsv.IsProjection(bytes));
        Assert.False(TrialResultCsv.IsResult(bytes));
        Assert.Equal(new[] { "合格", "current" }, rows[1][7..9]);
        Assert.Equal(current.Id, rows[1][Array.IndexOf(rows[0], "実施UUID")]);
        Assert.EndsWith("saved", rows[1][Array.IndexOf(rows[0], "エビデンス")]);
        Assert.DoesNotContain("old-only", TrialCsv.Decode(bytes));
    }

    [Fact]
    public void EmptyResult_RoundTripsAfterLastItemIsDeleted()
    {
        var bytes = TrialLegacyFixture.Serialize(new());
        Assert.Empty(TrialResultCsv.Parse(bytes, "empty.csv").Cases);
        Assert.False(TrialResultCsv.IsResult(TrialCsv.EncodeRows([TrialCsv.Headers])));
    }
}
