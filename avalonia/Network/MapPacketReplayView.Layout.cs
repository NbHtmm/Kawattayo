namespace ShareFileWatch;

internal sealed partial class MapPacketReplayView
{
    internal string? ReplaySetName => (_filter.SelectedItem as Scope)?.Label is { } label &&
        label.StartsWith("セット: ", StringComparison.Ordinal) ? label["セット: ".Length..] : null;

    internal MapReplayRecording? RecordingIdentity => _recording;
}
