using System.Text;
using Xunit;

namespace ShareFileWatch;

public class TrialCsvTests
{
    internal const string Header = "試験番号,試験大,試験中,試験小,詳細項目,試験手順,試験規格";
    [Fact]
    public void Parse_PreservesBlankLineCommaAndEscapedQuotes()
    {
        var data = Header + "\r\n01-02-03-04,大,中,小,詳細,\"開始,\r\n\r\n\"\"ボタン\"\"を押す\",3秒以内";
        var item = Assert.Single(TrialCsv.Parse(Encoding.UTF8.GetBytes(data)));
        Assert.Equal("開始,\r\n\r\n\"ボタン\"を押す", item.Procedure);
        Assert.Equal("3秒以内", item.Criteria);
    }

    [Fact]
    public void Parse_ReportsRecordAndColumnForMalformedValue()
    {
        var invalid = Header + "\n01-02-03-04,大,中,小,詳細,alpha\"beta,x";
        var error = Assert.Throws<IOException>(() => TrialCsv.Parse(Encoding.UTF8.GetBytes(invalid)));
        Assert.Contains("レコード 2、6列目", error.Message);
    }

    [Fact]
    public void Parse_Cp932PreservesIdAndUsesHeaderOrder()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var csv = "試験規格,試験番号,試験大,試験中,試験小,詳細項目,試験手順,備考\n"
            + "規格,01-02-03-04,大,中,小,詳細,手順,無視";
        var item = Assert.Single(TrialCsv.Parse(Encoding.GetEncoding(932).GetBytes(csv)));
        Assert.Equal("01-02-03-04", item.Id);
        Assert.Equal("手順", item.Procedure);
        Assert.Equal("規格", item.Criteria);
    }

    [Fact]
    public void Parse_RejectsDuplicateIds()
    {
        const string row = "01-02-03-04,大,中,小,詳細,手順,規格";
        Assert.Throws<IOException>(() => TrialCsv.Parse(Encoding.UTF8.GetBytes(Header + "\n" + row + "\n" + row)));
    }

    [Fact]
    public void Parse_UsesSelectedRecordsAndCombinesColumnOverridesWithNames()
    {
        var csv = "報告書\n試験大,事例番号,試験中,試験小,詳細項目,試験規格,別名手順,担当,内部ID\n記入例\n" +
            "大,01-02-03-04,中,小,詳細,規格,\"1行目\n2行目\",担当,A";
        var mapping = new TrialCsvImportOptions
        {
            HeaderRecord = 2, FirstDataRecord = 4, NumberColumn = 2, ProcedureColumn = 7, SourceIdColumn = 9
        };
        var item = Assert.Single(TrialCsv.Parse(Encoding.UTF8.GetBytes(csv), options: mapping));
        Assert.Equal("01-02-03-04", item.Id);
        Assert.Equal("1行目\n2行目", item.Procedure);
        Assert.Equal("規格", item.Criteria);
        Assert.Equal("A", item.SourceId);
    }

    [Fact]
    public void Parse_ReadsHeaderlessCsvWithNumberedColumns()
    {
        var mapping = new TrialCsvImportOptions
        {
            HeaderRecord = null, NumberColumn = 7, MajorColumn = 6, MiddleColumn = 5, MinorColumn = 4,
            TitleColumn = 3, ProcedureColumn = 2, CriteriaColumn = 1
        };
        var item = Assert.Single(TrialCsv.Parse(Encoding.UTF8.GetBytes("規格,手順,詳細,小,中,大,01-02-03-04"), options: mapping));
        Assert.Equal("01-02-03-04", item.Id);
        Assert.Equal("詳細", item.Title);
        Assert.Equal("規格", item.Criteria);
    }

    [Fact]
    public void Parse_RejectsMissingHeaderOrDuplicateResolvedColumnsRatherThanGuessing()
    {
        var csv = Encoding.UTF8.GetBytes(Header + "\n01-02-03-04,大,中,小,詳細,手順,規格");
        var missing = Assert.Throws<IOException>(() => TrialCsv.Parse(csv, options: new() { HeaderRecord = 3 }));
        Assert.Contains("レコード 3", missing.Message);
        var repeated = Assert.Throws<IOException>(() => TrialCsv.Parse(csv, options: new() { NumberColumn = 2 }));
        Assert.Contains("同じ列", repeated.Message);
    }

    [Fact]
    public void Parse_ReportsActualRecordForMissingExplicitSourceIdColumn()
    {
        var csv = Encoding.UTF8.GetBytes("報告書\n" + Header + "\n01-02-03-04,大,中,小,詳細,手順,規格");
        var error = Assert.Throws<IOException>(() => TrialCsv.Parse(csv, options: new() { HeaderRecord = 2, SourceIdColumn = 8 }));
        Assert.Contains("レコード 3", error.Message);
        Assert.Contains("8列目", error.Message);
    }

    [Fact]
    public void Parse_RejectsOutOfRangeDataStartEvenForAmendments()
    {
        var csv = Encoding.UTF8.GetBytes(Header);
        var error = Assert.Throws<IOException>(() => TrialCsv.Parse(csv, allowEmpty: true, options: new() { FirstDataRecord = 3 }));
        Assert.Contains("レコード 3", error.Message);
        Assert.Empty(TrialCsv.Parse(csv, allowEmpty: true));
    }
}
