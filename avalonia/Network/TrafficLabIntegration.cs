namespace ShareFileWatch;

/// @brief 通信模擬エディターは本体内で開き、送受信ノードだけを従来どおり独立させる。
internal sealed class TrafficLabIntegration
{
    internal static string RegistrationDirectory => Path.Combine(AppContext.BaseDirectory, "traffic-definitions");

#if KAWATTAYO_TRAFFICLAB
    internal static bool Available => true;
    private readonly TrafficLab.EmbeddedLauncher _launcher = new();
    private string? _worker;

    internal void Open(Action<Exception> failed)
    {
        _worker ??= PrepareWorker();
        _launcher.Open(_worker, RegistrationDirectory, failed);
    }

    internal async Task Close()
    {
        await _launcher.CloseAsync();
        if (_worker is { } worker)
        {
            _worker = null;
            RemoveWorker(worker);
        }
    }

    /// @brief 実行に使うのは本体に格納した既知のノードだけ。独立した一時フォルダーで準備する。
    private static string PrepareWorker()
    {
        using var resource = typeof(TrafficLabIntegration).Assembly.GetManifestResourceStream("Kawattayo.TrafficNode.exe")
            ?? throw new InvalidDataException("内蔵の模擬ノードが見つかりません。");
        string destination = Path.Combine(Directory.CreateTempSubdirectory("KawattayoTrafficLab-").FullName, "TrafficNode.exe");
        try
        {
            using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            resource.CopyTo(output);
            return destination;
        }
        catch
        {
            RemoveWorker(destination);
            throw;
        }
    }

    private static void RemoveWorker(string worker)
    {
        try
        {
            File.Delete(worker);
            Directory.Delete(Path.GetDirectoryName(worker)!);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            AppLog.Warning("traffic_lab.temp_cleanup_failed", error);
        }
    }
#else
    internal static bool Available => false;
    internal void Open(Action<Exception> failed) => throw new NotSupportedException("このビルドには通信模擬が含まれていません。");
    internal Task Close() => Task.CompletedTask;
#endif
}
