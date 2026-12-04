using System;
using System.Collections.Generic;
using System.IO;

namespace TrafficLab;

/// @brief 一回の起動で生成した設定だけを、ノードごとのフォルダーで管理する。
internal sealed class NodeSessionProfiles : IDisposable
{
    private readonly string _sessionDirectory;
    private readonly List<string> _nodeDirectories = new();

    internal NodeSessionProfiles(string baseDirectory)
    {
        _sessionDirectory = Path.Combine(baseDirectory, "traffic-node-sessions", Guid.NewGuid().ToString("N"));
    }

    internal string Create(int nodeId, NodeConfiguration draft)
    {
        string directory = Path.Combine(_sessionDirectory, $"node-{nodeId:000}");
        Directory.CreateDirectory(directory);
        _nodeDirectories.Add(directory);
        draft.Save(NodeConfiguration.InDirectory(directory), preparing: true);
        return directory;
    }

    public void Dispose()
    {
        // 別セッションや利用者側のファイルを巻き込まない。作成した既知のファイル・空フォルダーだけを除く。
        foreach (string directory in _nodeDirectories)
        {
            TryRemove(() => File.Delete(NodeConfiguration.InDirectory(directory)));
            TryRemove(() => Directory.Delete(directory));
        }
        TryRemove(() => Directory.Delete(_sessionDirectory));
    }

    private static void TryRemove(Action remove)
    {
        try { remove(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // 保存先を他のアプリが開いていた場合は残す。停止や元の起動エラーを妨げない。
        }
    }
}
