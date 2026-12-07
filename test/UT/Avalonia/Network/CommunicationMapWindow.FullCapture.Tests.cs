using Xunit;

namespace ShareFileWatch;

public sealed class CommunicationMapFullCaptureTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CaptureSaveSummary_UsesSavedLoopbackArtifactEvenWhenAnotherFileFails(bool loopbackSaved)
    {
        var plan = new MapCapturePlan(MapCaptureMethod.Netsh, MapOwnerCapture.Logman, Loopback: true);
        TrialArtifact[] artifacts = [
            new("other", "", "収集失敗", "save failed"),
            new(MapNpcapCapture.FileName, loopbackSaved ? MapNpcapCapture.FileName : "",
                loopbackSaved ? "収集済み" : "収集失敗", null)
        ];

        string summary = CommunicationMapWindow.CaptureSaveSummary(plan, artifacts);

        Assert.Contains("一部を保存できませんでした", summary);
        Assert.Contains(loopbackSaved ? "PCAP も保存しました" : "PCAP は保存できませんでした", summary);
        Assert.DoesNotContain(loopbackSaved ? "PCAP は保存できませんでした" : "PCAP も保存しました", summary);
    }
}
