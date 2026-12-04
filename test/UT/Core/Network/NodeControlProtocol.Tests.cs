using System.IO;
using System.Text.Json;
using TrafficLab;
using Xunit;

namespace ShareFileWatch.Tests;

public sealed class NodeControlProtocolTests
{
    [Fact]
    public void Handle_PauseAndInvalidCommandsDoNotEndWorker()
    {
        var node = new FakeNode();
        Assert.False(NodeControlProtocol.Handle("""{"version":1,"id":6,"operation":"pause"}""", node, out var json));
        var paused = Parse(json);
        Assert.Equal(6, paused.Id);
        Assert.True(paused.Paused);
        Assert.True(paused.Success);

        Assert.False(NodeControlProtocol.Handle("""{"version":8,"id":7,"operation":"resume"}""", node, out json));
        Assert.False(Parse(json).Success);
        Assert.True(node.Paused);
        Assert.False(NodeControlProtocol.Handle("{bad input", node, out json));
        Assert.False(Parse(json).Success);
        Assert.True(node.Paused);
    }

    [Fact]
    public void Handle_ShutdownAndSendOnceReturnTheSameRequestId()
    {
        var node = new FakeNode();
        Assert.False(NodeControlProtocol.Handle("""{"id":56,"operation":"sendOnce","destination":0,"hex":"10"}""", node, out var json));
        var sent = Parse(json);
        Assert.Equal(56, sent.Id);
        Assert.Equal(1, sent.BytesSent);
        Assert.True(sent.Success);
        Assert.True(NodeControlProtocol.Handle("""{"id":55,"operation":"shutdown"}""", node, out json));
        Assert.Equal(55, Parse(json).Id);
    }

    [Fact]
    public void Handle_FailedReloadReturnsAnErrorAndKeepsCurrentStatus()
    {
        var node = new FakeNode { Paused = true };
        Assert.False(NodeControlProtocol.Handle("""{"id":28,"operation":"reload"}""", node, out var json));
        var state = Parse(json);
        Assert.False(state.Success);
        Assert.Equal("invalid_request", state.ErrorCode);
        Assert.True(state.Paused);
        Assert.Equal(3450, state.UdpPort);
    }

    private static NodeControlResponse Parse(string json) =>
        JsonSerializer.Deserialize(json, NodeControlJson.Default.NodeControlResponse)!;

    private sealed class FakeNode : INodeControl
    {
        internal bool Paused { get; set; }
        public void ReadStatus(NodeControlResponse response, bool includeDestinations)
        {
            response.Paused = Paused;
            response.UdpPort = 3450;
        }
        public void Apply(bool? paused, int? intervalMs, string data)
        {
            if (paused.HasValue) Paused = paused.Value;
        }
        public int SendOnce(NodeControlRequest request) => Convert.FromHexString(request.Hex).Length;
        public void ResetManualConnections() { }
        public void Reload() => throw new InvalidDataException("不正な設定");
    }
}
