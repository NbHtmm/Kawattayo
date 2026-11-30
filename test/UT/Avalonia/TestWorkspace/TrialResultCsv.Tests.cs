using System.Text;
using Xunit;

namespace ShareFileWatch;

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

        var bytes = TrialResultCsv.Serialize(project);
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
    public void EmptyResult_RoundTripsAfterLastItemIsDeleted()
    {
        var bytes = TrialResultCsv.Serialize(new());
        Assert.Empty(TrialResultCsv.Parse(bytes, "empty.csv").Cases);
        Assert.False(TrialResultCsv.IsResult(TrialCsv.EncodeRows([TrialCsv.Headers])));
    }
}
