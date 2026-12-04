using System;
using System.IO;
using System.IO.Compression;

namespace TrafficLab;

internal static class NodeBundle
{
    internal static void Write(string path, string workerPath, NodeConfiguration config)
    {
        // 完成後にだけ置き換える。失敗した書き出しで既存 ZIP を壊さない。
        string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var output = new FileStream(tmp, FileMode.CreateNew))
            using (var zip = new ZipArchive(output, ZipArchiveMode.Create))
            {
                zip.CreateEntryFromFile(workerPath, "TrafficNode.exe");
                using (var writer = new StreamWriter(zip.CreateEntry("node.json").Open(), Format.Utf8))
                    writer.Write(config.ToJson());
                CopyResource(zip, "使い方.md", "guide");
                CopyResource(zip, "licenses/Kawattayo-MIT.txt", "kawattayo");
                foreach (var name in new[] { "SharpSnmpLib-MIT.txt", "dotnet-runtime-LICENSE.txt", "dotnet-runtime-NOTICES.txt", "dotnet-windowsdesktop-LICENSE.txt" })
                    CopyResource(zip, "licenses/" + name, name);
            }
            File.Move(tmp, path, true);
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }

    private static void CopyResource(ZipArchive zip, string path, string resource)
    {
        using var source = typeof(NodeBundle).Assembly.GetManifestResourceStream("TrafficLab.NodeBundle." + resource)
            ?? throw new InvalidDataException("ノードの同梱文書を読み込めません: " + resource);
        using var entry = zip.CreateEntry(path).Open();
        source.CopyTo(entry);
    }
}
