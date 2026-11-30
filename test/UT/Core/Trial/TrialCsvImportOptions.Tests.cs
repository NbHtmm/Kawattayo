using Xunit;

namespace ShareFileWatch;

public sealed class TrialCsvImportOptionsTests
{
    [Fact]
    public void DataStart_DefaultsToTheRecordAfterTheHeader()
    {
        Assert.Equal(2, new TrialCsvImportOptions().DataStart);
        Assert.Equal(5, new TrialCsvImportOptions { HeaderRecord = 4 }.DataStart);
        Assert.Equal(7, new TrialCsvImportOptions { HeaderRecord = 4, FirstDataRecord = 7 }.DataStart);
        Assert.Equal(1, new TrialCsvImportOptions { HeaderRecord = null }.DataStart);
    }

    [Theory]
    [InlineData(0, null)]
    [InlineData(3, 3)]
    [InlineData(5, 4)]
    [InlineData(int.MaxValue, null)]
    [InlineData(null, 0)]
    public void Validate_RejectsInvalidRecordNumbers(int? header, int? start) =>
        Assert.Throws<ArgumentException>(() => new TrialCsvImportOptions { HeaderRecord = header, FirstDataRecord = start }.Validate());

    [Fact]
    public void Validate_RejectsRepeatedOrInvalidColumns()
    {
        Assert.Throws<ArgumentException>(() => new TrialCsvImportOptions { TitleColumn = 3, SourceIdColumn = 3 }.Validate());
        Assert.Throws<ArgumentException>(() => new TrialCsvImportOptions { NumberColumn = 0 }.Validate());
        Assert.Throws<ArgumentException>(() => new TrialCsvImportOptions { HeaderRecord = null }.Validate());
    }
}
