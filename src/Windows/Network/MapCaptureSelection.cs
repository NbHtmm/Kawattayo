using System.ComponentModel;

namespace ShareFileWatch;

internal enum MapCaptureMethod { Netsh, Pktmon, Wfp, Npcap, None }
internal enum MapOwnerCapture { None, Netsh, Logman }

/// @brief パケットとEXE照合用イベントの指定。netsh 同士はひとつの ETL にまとめる。
internal readonly record struct MapCapturePlan(MapCaptureMethod Packets, MapOwnerCapture Owners)
{
    internal bool HasSelection => Packets != MapCaptureMethod.None || Owners != MapOwnerCapture.None;
    internal bool UsesSharedNetsh => Packets == MapCaptureMethod.Netsh && Owners == MapOwnerCapture.Netsh;
}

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
        MapCaptureMethod.Wfp => "Windows WFP（localhost）",
        MapCaptureMethod.Npcap => "Npcap（localhost）",
        MapCaptureMethod.None => "取得しない",
        _ => throw new ArgumentOutOfRangeException(nameof(method))
    };

    internal static string Label(MapOwnerCapture method) => method switch
    {
        MapOwnerCapture.None => "取得しない",
        MapOwnerCapture.Netsh => "netsh trace",
        MapOwnerCapture.Logman => "Logman",
        _ => throw new ArgumentOutOfRangeException(nameof(method))
    };

    /// @brief 指定された方式だけを起動し、失敗時に別方式では記録しない。
    internal static async Task<IMapCaptureSession> Start(MapCapturePlan plan, ICommandRunner runner,
        string directory, PacketCaptureOptions options)
    {
        if (!plan.HasSelection)
        {
            throw new IOException("少なくとも一方の取得方式を選択してください。");
        }
        if (plan.UsesSharedNetsh)
        {
            return await MapCommandCapture.StartNetsh(runner, directory, options, owners: true).ConfigureAwait(false);
        }
        if (plan.Packets == MapCaptureMethod.None)
        {
            return await StartOwners(plan.Owners, runner, directory, options).ConfigureAwait(false);
        }
        if (plan.Owners == MapOwnerCapture.None)
        {
            return await StartPackets(plan.Packets, runner, directory, options).ConfigureAwait(false);
        }
        return await StartSeparate(plan, runner, directory, options).ConfigureAwait(false);
    }

    private static async Task<IMapCaptureSession> StartSeparate(MapCapturePlan plan, ICommandRunner runner,
        string directory, PacketCaptureOptions options)
    {
        // 最初のパケットと照合できるように、EXE のイベント記録を先に開く。
        var owners = await StartOwners(plan.Owners, runner, Path.Combine(directory, "owners"), options).ConfigureAwait(false);
        try
        {
            var packets = await StartPackets(plan.Packets, runner, Path.Combine(directory, "packets"), options).ConfigureAwait(false);
            return new ParallelCapture(owners, packets, directory, options.SizeBytes);
        }
        catch (Exception error)
        {
            owners.RequestStop();
            try
            {
                await owners.Completion.ConfigureAwait(false);
            }
            catch (Exception cleanup) when (IsRecordError(cleanup))
            {
                AppLog.Warning("map.capture.owner_cleanup_failed", cleanup);
                throw new IOException(error.Message + Environment.NewLine + "EXE 照合用セッションの停止にも失敗しました。", error);
            }
            throw;
        }
    }

    private static async Task<IMapCaptureSession> StartPackets(MapCaptureMethod method, ICommandRunner runner,
        string directory, PacketCaptureOptions options) => method switch
    {
        MapCaptureMethod.Netsh => await MapCommandCapture.StartNetsh(runner, directory, options, owners: false).ConfigureAwait(false),
        MapCaptureMethod.Pktmon => await TrialPacketCapture.Start(runner, directory,
            CancellationToken.None, options, recordOwners: false).ConfigureAwait(false),
        MapCaptureMethod.Wfp => await MapWfpCapture.Start(runner, directory, options, owners: false).ConfigureAwait(false),
        MapCaptureMethod.Npcap => await MapNpcapCapture.Start(directory, options).ConfigureAwait(false),
        _ => throw new ArgumentOutOfRangeException(nameof(method))
    };

    private static async Task<IMapCaptureSession> StartOwners(MapOwnerCapture method, ICommandRunner runner,
        string directory, PacketCaptureOptions options) => method switch
    {
        MapOwnerCapture.Netsh => await MapCommandCapture.StartNetsh(runner, directory, options,
            owners: true, packets: false).ConfigureAwait(false),
        MapOwnerCapture.Logman => await MapCommandCapture.StartLogman(runner, directory, options).ConfigureAwait(false),
        _ => throw new ArgumentOutOfRangeException(nameof(method))
    };

    private static bool IsRecordError(Exception error) =>
        error is IOException or UnauthorizedAccessException or TimeoutException or Win32Exception;

    /// @brief 先に終了した側に合わせて停止し、片方の保存が失敗しても残りの原本を保全する。
    private sealed class ParallelCapture : IMapCaptureSession
    {
        private readonly IMapCaptureSession _owners;
        private readonly IMapCaptureSession _packets;
        private readonly string _pending;

        internal ParallelCapture(IMapCaptureSession owners, IMapCaptureSession packets, string pending, long? totalLimit)
        {
            _owners = owners;
            _packets = packets;
            _pending = pending;
            Completion = EndTogether(totalLimit);
        }

        public string Method => $"{_packets.Method} ＋ {_owners.Method}";
        public bool HasPackets => _packets.HasPackets;
        public bool CanReplay => _packets.CanReplay;
        public Task Completion { get; }

        private async Task EndTogether(long? totalLimit)
        {
            var finished = Task.WhenAny(_packets.Completion, _owners.Completion);
            try
            {
                if (totalLimit is not long maximum)
                {
                    await finished.ConfigureAwait(false);
                    return;
                }
                while (await Task.WhenAny(finished, Task.Delay(1000)).ConfigureAwait(false) != finished)
                {
                    // 2つの原本が合計容量の上限に達したら、両方を終了する。
                    if (ReachedCombinedLimit(maximum))
                    {
                        AppLog.Info("map.capture.combined_size_limit");
                        return;
                    }
                }
            }
            catch (Exception error) when (IsRecordError(error))
            {
                AppLog.Warning("map.capture.combined_size_failed", error);
            }
            finally { RequestStop(); }
        }

        private bool ReachedCombinedLimit(long remaining)
        {
            foreach (string child in new[] { "packets", "owners" })
            {
                var folder = new DirectoryInfo(Path.Combine(_pending, child));
                foreach (var file in folder.EnumerateFiles())
                {
                    // Pktmonのローテートで消えたファイルは容量に含めない。
                    if (file.Exists)
                    {
                        remaining -= file.Length;
                    }
                    if (remaining <= 0)
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        public void RequestStop()
        {
            _packets.RequestStop();
            _owners.RequestStop();
        }

        public async Task<TrialArtifact[]> Save(string directory)
        {
            RequestStop();
            var owners = await TrySave(_owners, directory, "EXE 照合用イベント").ConfigureAwait(false);
            var packets = await TrySave(_packets, directory, "パケット").ConfigureAwait(false);
            try { Directory.Delete(_pending, recursive: false); }
            catch (Exception error) when (IsRecordError(error))
            {
                AppLog.Warning("map.capture.pending_preserved", error);
            }
            return [.. packets, .. owners];
        }

        private static async Task<TrialArtifact[]> TrySave(IMapCaptureSession session, string directory, string label)
        {
            try
            {
                return await session.Save(directory).ConfigureAwait(false);
            }
            catch (Exception error) when (IsRecordError(error))
            {
                AppLog.Warning("map.capture.save_failed", error);
                return [new(label, "", "収集失敗", error.Message)];
            }
        }
    }
}
