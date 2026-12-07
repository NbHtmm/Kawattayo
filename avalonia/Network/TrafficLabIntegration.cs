namespace ShareFileWatch;

/// @brief 通信模擬の編集画面から、利用者が登録した外部ノードを起動する。
internal sealed class TrafficLabIntegration
{
    internal static string RegistrationDirectory => Path.Combine(AppContext.BaseDirectory, "traffic-definitions");

    internal static string ResolveExecutable(string setting)
    {
        // 名前による自動検索は行わず、連携画面で明示的に登録されたものだけを使う。
        if (string.IsNullOrWhiteSpace(setting))
        {
            throw new FileNotFoundException("先に「共通設定 → 外部プログラム連携 → TrafficNode」で実行ファイルを登録してください。");
        }
        string exe = Path.GetFullPath(setting, AppContext.BaseDirectory);
        if (!string.Equals(Path.GetFileName(exe), "TrafficNode.exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(exe))
        {
            throw new FileNotFoundException("登録先に TrafficNode.exe がありません。「共通設定 → 外部プログラム連携」で登録し直してください。", exe);
        }
        return exe;
    }

#if KAWATTAYO_TRAFFICLAB
    internal static bool Available => true;
    private readonly TrafficLab.EmbeddedLauncher _launcher = new();

    /// @brief openDefinitions は通信模擬の画面スレッドから呼ばれる。呼び出し側で本体の画面スレッドへ渡す。
    internal void Open(string setting, Action<Exception> failed, Action<string?>? openDefinitions = null) =>
        _launcher.Open(ResolveExecutable(setting), RegistrationDirectory, failed, openDefinitions is null ? null : name => openDefinitions(name));

    internal Task Close() => _launcher.CloseAsync();
#else
    internal static bool Available => false;
    internal void Open(string setting, Action<Exception> failed, Action<string?>? openDefinitions = null) => throw new NotSupportedException("このビルドには通信模擬が含まれていません。");
    internal Task Close() => Task.CompletedTask;
#endif
}
