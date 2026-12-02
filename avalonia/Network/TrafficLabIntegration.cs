using System.Diagnostics;

namespace ShareFileWatch;

/// @brief 通信模擬の作業プロセスとは、実行環境と明示登録した定義ファイルだけを共有する。
internal static class TrafficLabIntegration
{
    internal const string DirectoryVariable = "KAWATTAYO_TRAFFICLAB_REGISTRATIONS";
    internal static string RegistrationDirectory => Path.Combine(AppContext.BaseDirectory, "traffic-definitions");

    internal static ProcessStartInfo PrepareLaunch(string baseDirectory)
    {
        string directory = Path.Combine(baseDirectory, "tools", "TrafficLab");
        string executable = Path.Combine(directory, "TrafficLab.exe");
        if (!File.Exists(executable))
            throw new FileNotFoundException("通信模擬の付属ファイルがありません。通信模擬付きパッケージを使用してください。", executable);
        // キャプチャや定義ファイルから、実行ファイルや作業ディレクトリを指定させない。
        var start = new ProcessStartInfo(executable) { WorkingDirectory = directory, UseShellExecute = false };
        start.Environment[DirectoryVariable] = Path.Combine(baseDirectory, "traffic-definitions");
        return start;
    }
}
