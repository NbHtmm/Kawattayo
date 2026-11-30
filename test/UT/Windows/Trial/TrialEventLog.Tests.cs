using Xunit;

namespace ShareFileWatch;

public class TrialEventLogTests
{
    [Fact]
    public void ForExecutable_RequiresTheRegisteredFullPathOnItsOwn()
    {
        var at = DateTimeOffset.UtcNow;
        TrialEventLog.Entry[] entries =
        [
            new(at, "Application Error", "1000", "エラー", "Faulting application path: C:\\test\\service.exe\r\nOther data"),
            new(at, "Application Error", "1000", "エラー", "Faulting application path: D:\\test\\service.exe"),
            new(at, "Application Error", "1000", "エラー", "service.exe"),
            new(at, "Application Error", "1000", "エラー", "Faulting application path: C:\\test\\service.exe.backup")
        ];
        Assert.Same(entries[0], Assert.Single(TrialEventLog.ForExecutable(entries, @"C:\test\service.exe")));
    }

    [Fact]
    public void Query_UsesUtcAndBoundsSeverityAndTime()
    {
        var from = new DateTimeOffset(2026, 11, 30, 19, 0, 0, TimeSpan.FromHours(9));
        string query = TrialEventLog.Query(from, from.AddMinutes(1));
        Assert.Contains("Level=1 or Level=2 or Level=3", query);
        Assert.Contains("@SystemTime>='2026-11-30T10:00:00.0000000Z'", query);
        Assert.Contains("@SystemTime<='2026-11-30T10:01:00.0000000Z'", query);
        Assert.Throws<ArgumentException>(() => TrialEventLog.Query(from, from.AddSeconds(-1)));
    }

    [Fact]
    public void Parse_PreservesRenderedJapaneseAndFallsBackToEventData()
    {
        const string xml = """
            <Events>
              <Event xmlns="http://schemas.microsoft.com/win/2004/08/events/event">
                <System><Provider Name="App"/><EventID>1000</EventID><Level>2</Level><TimeCreated SystemTime="2026-11-30T10:00:02Z"/></System>
                <RenderingInfo><Message>試験中に停止しました。</Message></RenderingInfo>
              </Event>
              <Event xmlns="http://schemas.microsoft.com/win/2004/08/events/event">
                <System><Provider Name="Other"/><EventID>7</EventID><Level>3</Level><TimeCreated SystemTime="2026-11-30T10:00:00Z"/></System>
                <EventData><Data>補足データ</Data></EventData>
              </Event>
            </Events>
            """;
        var events = TrialEventLog.Parse(xml);
        Assert.Equal(2, events.Length);
        Assert.Equal("エラー", events[0].Level);
        Assert.Equal("1000", events[0].EventId);
        Assert.Equal("試験中に停止しました。", events[0].Message);
        Assert.Equal("補足データ", events[1].Message);
        Assert.Empty(TrialEventLog.Parse("<Events />"));
        Assert.Throws<System.Xml.XmlException>(() => TrialEventLog.Parse("<!DOCTYPE Events [<!ENTITY e 'bad'>]><Events>&e;</Events>"));
    }
}
