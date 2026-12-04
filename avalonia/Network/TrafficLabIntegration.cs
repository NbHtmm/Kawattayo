namespace ShareFileWatch;

/// @brief 通信模擬の編集画面は本体内、ノードの実行ファイルは配布フォルダーに分離する。
internal sealed class TrafficLabIntegration
{
    internal static string RegistrationDirectory => Path.Combine(AppContext.BaseDirectory, "traffic-definitions");

#if KAWATTAYO_TRAFFICLAB
    internal static bool Available => true;
    private readonly TrafficLab.EmbeddedLauncher _launcher = new();

    internal void Open(Action<Exception> failed)
    {
        var worker = Path.Combine(AppContext.BaseDirectory, "TrafficNode.exe");
        if (!File.Exists(worker))
            throw new FileNotFoundException("通信模擬には、かわったよと同じフォルダーに配布版の TrafficNode.exe が必要です。");
        _launcher.Open(worker, RegistrationDirectory, failed);
    }

    internal Task Close() => _launcher.CloseAsync();
#else
    internal static bool Available => false;
    internal void Open(Action<Exception> failed) => throw new NotSupportedException("このビルドには通信模擬が含まれていません。");
    internal Task Close() => Task.CompletedTask;
#endif
}
