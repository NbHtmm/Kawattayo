namespace ShareFileWatch;

/// @brief パケット記録と、パケットが取れない場合の診断イベント保存を個別に選択する。
internal sealed record MapCaptureMethods(bool Netsh = true, bool Pktmon = true, bool Logman = true);

internal interface IMapCaptureSession
{
    string Method { get; }
    bool HasPackets { get; }
    Task Completion { get; }
    void RequestStop();
    Task<TrialArtifact[]> Save(string directory);
}

/// @brief この試行が開始前に終了し、次の方式へ進めると確定した場合だけ通知する。
internal sealed class MapCaptureUnavailable(string message) : IOException(message);

internal static class MapCaptureSelection
{
    /// @brief 起動・所有確認の失敗は切り替えず、開始前の既知の競合や未搭載のみを飛ばす。
    internal static async Task<IMapCaptureSession> Start(MapCaptureMethods methods, ICommandRunner runner,
        string directory, PacketCaptureOptions options, bool owners, Action<string> progress)
    {
        var candidates = new List<(string Name, Func<Task<IMapCaptureSession>> Start)>();
        if (methods.Netsh)
        {
            candidates.Add(("netsh trace", async () => await MapCommandCapture.StartNetsh(runner, directory, options, owners)
                .ConfigureAwait(false)));
        }
        if (methods.Pktmon)
        {
            candidates.Add(("Pktmon", async () => await TrialPacketCapture.Start(runner, directory,
                CancellationToken.None, options, recordOwners: owners).ConfigureAwait(false)));
        }
        // ログだけの方式はパケット記録の成功と扱わない。Enabledの場合だけ診断用に使う。
        if (methods.Logman)
        {
            candidates.Add(("Logman（イベントのみ）", async () => await MapCommandCapture.StartLogman(runner, directory, options)
                .ConfigureAwait(false)));
        }
        if (candidates.Count == 0)
        {
            throw new IOException("記録設定で少なくとも1つの方式を有効にしてください。");
        }
        var skipped = new List<string>();
        foreach (var candidate in candidates)
        {
            progress(string.Join(Environment.NewLine, skipped.Append(candidate.Name + " を確認しています…")));
            try
            {
                return await candidate.Start().ConfigureAwait(false);
            }
            catch (MapCaptureUnavailable error)
            {
                AppLog.Info("map.capture.backend_skipped");
                skipped.Add(error.Message);
            }
        }
        throw new IOException("利用できる記録方式がありません。" + Environment.NewLine + string.Join(Environment.NewLine, skipped));
    }
}
