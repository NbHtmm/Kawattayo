using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace TrafficLab;

internal static class NodeDesktopMain
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length != 0 && args[0] != "--gui")
        {
            // 親がパイプを渡した場合はそのまま使う。コンソール起動時だけ親コンソールに接続する。
            uint outputType = GetFileType(GetStdHandle(-11));
            if (outputType is not (1 or 3)) AttachConsole(uint.MaxValue);
            return WorkerMain.Main(args[0] == "--headless" ? args.Skip(1).ToArray() : args);
        }

        ApplicationConfiguration.Initialize();
        string exe = Environment.ProcessPath ?? throw new InvalidOperationException("ノードEXEの場所を特定できません。");
        string profile = args.Length == 2 ? args[1] : Path.Combine(AppContext.BaseDirectory, "node.json");
        try
        {
            if (args.Length > 2) throw new ArgumentException("使い方: TrafficNode.exe --gui [node.json]");
            if (!File.Exists(profile))
            {
                using var dialog = new OpenFileDialog { Title = "単体ノード設定を開く", Filter = "ノード設定 (*.json)|*.json" };
                if (dialog.ShowDialog() != DialogResult.OK) return 0;
                profile = dialog.FileName;
            }
            using var view = new PortableNodeRunner(exe, Path.GetFullPath(profile),
                Path.Combine(AppContext.BaseDirectory, "traffic-definitions"));
            Application.Run(view);
            return 0;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException
            or ArgumentException or System.Text.Json.JsonException)
        {
            MessageBox.Show(error.Message, "模擬ノード", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }

    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(uint processId);
    [DllImport("kernel32.dll")]
    private static extern IntPtr GetStdHandle(int id);
    [DllImport("kernel32.dll")]
    private static extern uint GetFileType(IntPtr handle);
}
