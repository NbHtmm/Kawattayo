namespace ShareFileWatch;

internal enum MapCaptureMethod { Netsh, Pktmon, Logman, Wfp, Npcap }

internal interface IMapCaptureSession
{
    string Method { get; }
    bool HasPackets { get; }
    bool CanReplay => HasPackets;
    Task Completion { get; }
    void RequestStop();
    Task<TrialArtifact[]> Save(string directory);
}

/// @brief 対象方式が競合または未搭載で開始できないことを通知する。
internal sealed class MapCaptureUnavailable(string message) : IOException(message);

internal static class MapCaptureSelection
{
    internal static string Label(MapCaptureMethod method) => method switch
    {
        MapCaptureMethod.Netsh => "netsh trace",
        MapCaptureMethod.Pktmon => "Pktmon",
        MapCaptureMethod.Logman => "Logman（イベントのみ）",
        MapCaptureMethod.Wfp => "Windows WFP（localhost・ETL保存）",
        MapCaptureMethod.Npcap => "Npcap（localhost・PCAP）",
        _ => throw new ArgumentOutOfRangeException(nameof(method))
    };

    /// @brief 選択された方式だけを起動する。競合や失敗時に別方式を試さない。
    internal static async Task<IMapCaptureSession> Start(MapCaptureMethod method, ICommandRunner runner,
        string directory, PacketCaptureOptions options, bool owners)
    {
        return method switch
        {
            MapCaptureMethod.Netsh => await MapCommandCapture.StartNetsh(runner, directory, options, owners).ConfigureAwait(false),
            MapCaptureMethod.Pktmon => await TrialPacketCapture.Start(runner, directory,
                CancellationToken.None, options, recordOwners: owners).ConfigureAwait(false),
            MapCaptureMethod.Logman => await MapCommandCapture.StartLogman(runner, directory, options).ConfigureAwait(false),
            MapCaptureMethod.Wfp => await MapWfpCapture.Start(runner, directory, options, owners).ConfigureAwait(false),
            MapCaptureMethod.Npcap => await MapNpcapCapture.Start(runner, directory, options, owners).ConfigureAwait(false),
            _ => throw new ArgumentOutOfRangeException(nameof(method))
        };
    }
}
