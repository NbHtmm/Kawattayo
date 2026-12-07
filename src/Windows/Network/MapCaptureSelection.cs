using System.ComponentModel;

namespace ShareFileWatch;

internal enum MapCaptureMethod { Netsh, Pktmon, Wfp, Npcap, None }
internal enum MapOwnerCapture { None, Netsh, Logman }

/// @brief パケットとEXE照合用イベントの指定。netsh 同士はひとつの ETL にまとめる。
/// Loopback は、外部との通信を記録する方式と同時に PC 内（localhost）の通信を Npcap で記録する指定。
internal readonly record struct MapCapturePlan(MapCaptureMethod Packets, MapOwnerCapture Owners, bool Loopback = false)
{
    internal bool HasSelection => Packets != MapCaptureMethod.None || Owners != MapOwnerCapture.None;
    /// @brief PC 内の同時記録を加えられるのは、外部との通信を記録する方式を選んだときだけ。
    internal bool CanAddLoopback => Packets is MapCaptureMethod.Netsh or MapCaptureMethod.Pktmon;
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
    /// @brief 記録中の作業ファイルを置く、記録フォルダー内のサブフォルダー名。保存後に削除する。
    /// 記録ごとのフォルダーを1つにし、一時フォルダーを記録フォルダーと並べて作らない。
    internal const string RecordingFolderName = ".recording";

    /// @brief 記録フォルダーと、その中の作業用フォルダーを返す。
    internal static (string Saved, string Working) CaptureFolders(string root, string id)
    {
        string saved = Path.Combine(root, id);
        return (saved, Path.Combine(saved, RecordingFolderName));
    }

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
        string directory, PacketCaptureOptions options, Func<string, PacketCaptureOptions, Task<IMapCaptureSession>>? startLoopback = null)
    {
        if (!plan.HasSelection)
        {
            throw new IOException("少なくとも一方の取得方式を選択してください。");
        }
        // PC内の通信は、外部との通信を記録する方式と組み合わせたときだけ同時に記録する。
        if (plan.Loopback && !plan.CanAddLoopback)
        {
            throw new IOException("PC内（localhost）の同時記録は、netsh trace または Pktmon と組み合わせて選んでください。");
        }
        var steps = new List<(string Folder, Func<string, Task<IMapCaptureSession>> Start)>();
        // netsh 同士はひとつのセッションにまとめる。
        if (plan.UsesSharedNetsh)
        {
            steps.Add(("netsh", async folder => await MapCommandCapture.StartNetsh(runner, folder, options, owners: true).ConfigureAwait(false)));
        }
        else
        {
            // 最初のパケットと照合できるように、EXE のイベント記録を先に開く。
            if (plan.Owners != MapOwnerCapture.None)
            {
                steps.Add(("owners", folder => StartOwners(plan.Owners, runner, folder, options)));
            }
            if (plan.Packets != MapCaptureMethod.None)
            {
                steps.Add(("packets", folder => StartPackets(plan.Packets, runner, folder, options)));
            }
        }
        if (plan.Loopback)
        {
            startLoopback ??= MapNpcapCapture.Start;
            steps.Add(("loopback", folder => startLoopback(folder, options)));
        }
        // 1方式だけなら作業フォルダーをそのまま使い、複数なら方式ごとのサブフォルダーに分ける。
        if (steps.Count == 1)
        {
            return await steps[0].Start(directory).ConfigureAwait(false);
        }
        var started = new List<(IMapCaptureSession Session, string Folder)>();
        try
        {
            foreach (var (folder, start) in steps)
            {
                string path = Path.Combine(directory, folder);
                started.Add((await start(path).ConfigureAwait(false), path));
            }
        }
        catch (Exception error)
        {
            await StopStarted(started.Select(part => part.Session), error).ConfigureAwait(false);
            throw;
        }
        AppLog.Debug("map.capture.parallel_started", $"sessions={started.Count} loopback={plan.Loopback}");
        return new ParallelCapture(started, directory, options.SizeBytes);
    }

    /// @brief 途中の方式で開始に失敗したとき、先に開始したセッションを残さない。
    internal static async Task StopStarted(IEnumerable<IMapCaptureSession> sessions, Exception error)
    {
        var started = sessions.ToArray();
        var failures = new List<string>();
        // 停止完了の待機や失敗で、後続セッションへの停止要求を止めない。
        foreach (var session in started)
        {
            try { session.RequestStop(); }
            catch (Exception cleanup) when (IsRecordError(cleanup)) { ReportFailure(session, cleanup); }
        }

        foreach (var session in started)
        {
            try { await session.Completion.ConfigureAwait(false); }
            catch (Exception cleanup) when (IsRecordError(cleanup)) { ReportFailure(session, cleanup); }
        }

        if (failures.Count != 0)
        {
            throw new IOException(error.Message + Environment.NewLine + string.Join(Environment.NewLine, failures), error);
        }

        void ReportFailure(IMapCaptureSession session, Exception cleanup)
        {
            AppLog.Failure("map.capture.start_cleanup_failed", cleanup);
            string message = $"{session.Method} の停止にも失敗しました。";
            if (!failures.Contains(message))
            {
                failures.Add(message);
            }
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

    /// @brief 先に終了した方式に合わせて全体を停止し、一部の保存が失敗しても残りの原本を保全する。
    private sealed class ParallelCapture : IMapCaptureSession
    {
        private readonly IReadOnlyList<(IMapCaptureSession Session, string Folder)> _parts;
        private readonly string _pending;

        internal ParallelCapture(IReadOnlyList<(IMapCaptureSession Session, string Folder)> parts, string pending, long? totalLimit)
        {
            _parts = parts;
            _pending = pending;
            Completion = EndTogether(totalLimit);
        }

        public string Method => string.Join(" ＋ ", _parts.Select(part => part.Session.Method));
        public bool HasPackets => _parts.Any(part => part.Session.HasPackets);
        public bool CanReplay => _parts.Any(part => part.Session.CanReplay);
        public Task Completion { get; }

        private async Task EndTogether(long? totalLimit)
        {
            var finished = Task.WhenAny(_parts.Select(part => part.Session.Completion));
            try
            {
                if (totalLimit is not long maximum)
                {
                    await finished.ConfigureAwait(false);
                    return;
                }
                while (await Task.WhenAny(finished, Task.Delay(1000)).ConfigureAwait(false) != finished)
                {
                    // すべての原本の合計が容量の上限に達したら、全体を終了する。
                    if (ReachedCombinedLimit(maximum))
                    {
                        AppLog.Info("map.capture.combined_size_limit");
                        return;
                    }
                }
            }
            catch (Exception error) when (IsRecordError(error))
            {
                AppLog.Failure("map.capture.combined_size_failed", error);
            }
            finally { RequestStop(); }
        }

        private bool ReachedCombinedLimit(long remaining)
        {
            foreach (var (_, folder) in _parts)
            {
                // 開始直後でまだフォルダーがない方式は数えない。
                if (!Directory.Exists(folder))
                {
                    continue;
                }
                foreach (var file in new DirectoryInfo(folder).EnumerateFiles())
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
            foreach (var (session, _) in _parts)
            {
                session.RequestStop();
            }
        }

        public async Task<TrialArtifact[]> Save(string directory)
        {
            RequestStop();
            var artifacts = new List<TrialArtifact>();
            foreach (var (session, _) in _parts)
            {
                artifacts.AddRange(await TrySave(session, directory).ConfigureAwait(false));
            }
            try { Directory.Delete(_pending, recursive: false); }
            catch (Exception error) when (IsRecordError(error))
            {
                AppLog.Failure("map.capture.pending_preserved", error);
            }
            return [.. artifacts];
        }

        private static async Task<TrialArtifact[]> TrySave(IMapCaptureSession session, string directory)
        {
            try
            {
                return await session.Save(directory).ConfigureAwait(false);
            }
            catch (Exception error) when (IsRecordError(error))
            {
                AppLog.Failure("map.capture.save_failed", error);
                return [new(session.Method, "", "収集失敗", error.Message)];
            }
        }
    }
}
