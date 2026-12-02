using System.Net;
using Xunit;

namespace ShareFileWatch;

public sealed class MapReplayCrossMachineTests
{
    [Fact]
    public void Link_ShowsTheSameFlowFromBothMachinesWithoutMergingObservations()
    {
        var a = Row("A", "Sender.exe", true, 0);
        var b = Row("B", "Receiver.exe", false, 9);
        var result = MapReplayCrossMachine.Link([a, b], CancellationToken.None);
        Assert.Equal(2, result.Length);
        Assert.All(result, row => Assert.True(row.CrossMachineInferred));
        Assert.Equal(result[0].FlowKey, result[1].FlowKey);
        Assert.Equal("B / Receiver.exe [42]", result[0].DestinationLabel);
        Assert.Equal("A / Sender.exe [42]", result[1].SourceLabel);
    }

    [Fact]
    public void Link_DoesNotGuessIfDifferentMachinesClaimTheSameEndpoint()
    {
        var a = Row("A", "Sender.exe", true, 0);
        var b = Row("B", "Receiver.exe", false, 9);
        var c = Row("C", "Other.exe", false, 10);
        var result = MapReplayCrossMachine.Link([a, b, c], CancellationToken.None);
        Assert.Null(result[0].DestinationOwner);
        Assert.False(result[0].CrossMachineInferred);
    }

    [Theory]
    [InlineData(101, 4)]
    [InlineData(8, 5)]
    public void Link_RejectsTimeOrPayloadMismatch(int delay, byte body)
    {
        var a = Row("A", "Sender.exe", true, 0);
        var b = Row("B", "Receiver.exe", false, delay);
        b = b with { Packet = b.Packet with { PayloadPreview = [body] } };
        var result = MapReplayCrossMachine.Link([a, b], CancellationToken.None);
        Assert.All(result, row => Assert.False(row.CrossMachineInferred));
    }

    [Fact]
    public void Link_DoesNotTreatCompleteCaptureOfAFragmentAsCompletePayload()
    {
        var a = Row("A", "Sender.exe", true, 0);
        var b = Row("B", "Receiver.exe", false, 9);
        b = b with { Packet = b.Packet with { IsTransportPayloadComplete = false } };
        var result = MapReplayCrossMachine.Link([a, b], TestContext.Current.CancellationToken);
        Assert.All(result, row => Assert.False(row.CrossMachineInferred));
    }

    private static MapReplayRow Row(string host, string exe, bool source, int delay)
    {
        var time = DateTimeOffset.UnixEpoch.AddMilliseconds(delay);
        var packet = new MapReplayPacket(1, time, "UDP", new(IPAddress.Parse("192.0.2.1"), 3000),
            new(IPAddress.Parse("192.0.2.2"), 4000), 43, 43, [4], 1) { IsTransportPayloadComplete = true };
        var owner = new MapReplayOwner(42, time.AddSeconds(-10).UtcTicks, exe, null)
            { Machine = host, MachineLabel = host };
        return new("capture", packet, source ? owner : null, source ? null : owner) { Machine = host };
    }
}
