using Xunit;

namespace ShareFileWatch;

public sealed class MapCaptureSelectionTests
{
    [Fact]
    public async Task StopStarted_SignalsAllSessionsBeforeWaitingAndReportsFailedStop()
    {
        var first = new FakeSession("owners");
        var second = new FakeSession("packets");
        var startError = new IOException("Npcap start failed");

        var cleanup = MapCaptureSelection.StopStarted([first, second], startError);
        Assert.True(first.StopRequested);
        Assert.True(second.StopRequested);
        first.Finish(new IOException("stop failed"));
        second.Finish();

        var error = await Assert.ThrowsAsync<IOException>(() => cleanup);
        Assert.Same(startError, error.InnerException);
        Assert.Contains("owners", error.Message);
        Assert.DoesNotContain("packets", error.Message);
    }

    private sealed class FakeSession(string method) : IMapCaptureSession
    {
        private readonly TaskCompletionSource _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public string Method => method;
        public bool HasPackets => true;
        public bool CanReplay => true;
        public Task Completion => _completion.Task;
        public bool StopRequested { get; private set; }

        public void RequestStop() => StopRequested = true;
        public void Finish(Exception? error = null)
        {
            if (error is null) _completion.SetResult();
            else _completion.SetException(error);
        }
        public Task<TrialArtifact[]> Save(string directory) => throw new NotSupportedException();
    }
}
