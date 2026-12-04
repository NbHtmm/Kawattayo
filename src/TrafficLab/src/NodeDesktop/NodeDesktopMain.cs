using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Threading;
using System.Windows.Forms;

namespace TrafficLab;

/// @brief 設定ファイル単位で単体ノードを開き、すでに起動済みなら制御パイプに委ねる。
internal static class NodeDesktopMain
{
    [STAThread]
    public static int Main(string[] args)
    {
        // 既存ランチャーの管理下では、従来の標準入出力プロトコルを変えない。
        if (args.Length == 3 && (int.TryParse(args[0], out _) || args[2] == "--control-stdin") ||
            args is ["--config-dir", _, "--control-stdin", "--prepare"] or ["--headless", ..] or ["--help"] or ["-h"])
        {
            AttachParentConsole();
            if (args is ["--help"] or ["-h"])
            {
                Console.WriteLine("TrafficNode.exe [--gui [node.json] | --nogui] [--config-dir <folder>]");
                return 0;
            }
            return WorkerMain.Main(args[0] == "--headless" ? args.Skip(1).ToArray() : args);
        }

        bool withoutGui = args is ["--nogui", ..] or ["--config", ..] or ["--config-dir", ..];
        try
        {
            ApplicationConfiguration.Initialize();
            if (!TryGetProfile(args, withoutGui, out string profile))
            {
                return 0;
            }
            return OpenProfile(profile, withoutGui);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or System.ComponentModel.Win32Exception
            or InvalidOperationException or TimeoutException or System.Text.Json.JsonException)
        {
            if (withoutGui)
            {
                AttachParentConsole();
                Console.Error.WriteLine(error.Message);
            }
            else
            {
                MessageBox.Show(error.Message, "模擬ノード", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            return 1;
        }
    }

    /// @brief GUI 初回起動時だけ設定ピッカーを出す。明示指定したファイルの誤りはそのまま通知する。
    private static bool TryGetProfile(string[] args, bool withoutGui, out string profile)
    {
        string selected = args switch
        {
            [] or ["--gui"] or ["--nogui"] => null,
            ["--gui", var filename] => filename,
            ["--config", var filename] => filename,
            ["--nogui", "--config", var filename] => filename,
            ["--config-dir", var directory] => NodeConfiguration.InDirectory(directory),
            ["--nogui", "--config-dir", var directory] => NodeConfiguration.InDirectory(directory),
            ["--gui", "--config-dir", var directory] => NodeConfiguration.InDirectory(directory),
            _ => throw new ArgumentException("使い方: TrafficNode.exe [--gui [node.json] | --nogui] [--config-dir <folder>]")
        };
        profile = Path.GetFullPath(selected ?? Path.Combine(AppContext.BaseDirectory, "node.json"));
        if (selected != null || withoutGui || File.Exists(profile))
        {
            return true;
        }

        using var picker = new OpenFileDialog { Title = "単体ノード設定を開く", Filter = "ノード設定 (*.json)|*.json" };
        if (picker.ShowDialog() != DialogResult.OK)
        {
            return false;
        }
        profile = Path.GetFullPath(picker.FileName);
        return true;
    }

    /// @brief 同じ設定の通信を多重起動しない。同一ユーザー・デスクトップのインスタンスに限る。
    private static int OpenProfile(string profile, bool withoutGui)
    {
        using var user = WindowsIdentity.GetCurrent();
        using var process = Process.GetCurrentProcess();
        string key = $"{user.User?.Value}\n{process.SessionId}\n{profile.ToUpperInvariant()}";
        string channel = "TrafficNode-" + Convert.ToHexString(SHA256.HashData(Format.Utf8.GetBytes(key)));
        using var lease = new Mutex(false, @"Local\" + channel);
        bool acquired;
        try { acquired = lease.WaitOne(0); }
        catch (AbandonedMutexException) { acquired = true; }

        // 起動中・権限差で接続できないときも、新しい通信ノードを勝手に起動しない。
        if (!acquired)
        {
            NodeGuiPipe.RequestAsync(channel, withoutGui ? "start" : "showGui").GetAwaiter().GetResult();
            return 0;
        }
        try
        {
            if (withoutGui)
            {
                AttachParentConsole();
            }
            using var host = new NodeDesktopHost(profile, channel, withoutGui);
            Application.Run(host);
            return host.ExitCode;
        }
        finally { lease.ReleaseMutex(); }
    }

    private static void AttachParentConsole()
    {
        // パイプやファイルにリダイレクトされた出力は置き換えない。
        uint outputType = GetFileType(GetStdHandle(-11));
        if (outputType is not (1 or 3))
        {
            AttachConsole(uint.MaxValue);
        }
    }

    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(uint processId);
    [DllImport("kernel32.dll")]
    private static extern IntPtr GetStdHandle(int id);
    [DllImport("kernel32.dll")]
    private static extern uint GetFileType(IntPtr handle);
}
