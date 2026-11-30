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
}