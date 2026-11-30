using System.Security.Cryptography;

namespace ShareFileWatch;

internal static class TrialResultFiles
{
    internal static string ResultPath(string input) => Path.Combine(Path.GetDirectoryName(input)!,
        Path.GetFileNameWithoutExtension(input) + "_result.csv");

    private const int MaxCsvBytes = 64 * 1024 * 1024;

    internal static byte[] ReadBytes(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (file.Length > MaxCsvBytes) throw new IOException("試験CSVは64 MBまで読み込めます。");
        var bytes = new byte[(int)file.Length];
        file.ReadExactly(bytes);
        if (file.ReadByte() != -1) throw new IOException("読み込み中にCSVが変更されました。開き直してください。");
        return bytes;
    }

    internal static string Revision(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    internal static (TrialProject Project, string Revision) Read(string path)
    {
        var bytes = ReadBytes(path);
        return (TrialResultCsv.Parse(bytes, path), Revision(bytes));
    }

    internal static string Save(TrialProject project, string? expectedRevision)
    {
        var bytes = TrialResultCsv.Serialize(project);
        Write(project.ResultPath, bytes, expectedRevision);
        return Revision(bytes);
    }

    internal static void Write(string path, byte[] bytes, string? expectedRevision = null)
    {
        if (bytes.Length > MaxCsvBytes) throw new IOException("結果CSVが64 MBを超えています。");
        // 複数のワークスペースが同じ結果を保存するときは、照合と置換をまとめて直列化する。
        // DeleteOnCloseで正常終了・プロセス終了ともにロックファイルを残さない。
        using var gate = new FileStream(path + ".lock", FileMode.CreateNew, FileAccess.ReadWrite,
            FileShare.None, bufferSize: 1, FileOptions.DeleteOnClose);
        bool exists = File.Exists(path);
        if (exists != (expectedRevision is not null) ||
            exists && !string.Equals(expectedRevision, Revision(ReadBytes(path)), StringComparison.Ordinal))
            throw new IOException("CSVが別の操作で更新されたか、既に存在します。上書きせず保存を中止しました。");

        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            WriteDurably(temp, bytes);
            if (exists)
            {
                // 直接切り詰めず、完全な新ファイルと直前の世代をOSに入れ替えさせる。
                File.Replace(temp, path, path + ".bak");
            }
            else
            {
                // 初回から復元用ファイルを用意する。既存のバックアップは上書きしない。
                WriteDurably(path + ".bak", bytes);
                File.Move(temp, path);
            }
        }
        finally { File.Delete(temp); }
    }

    private static void WriteDurably(string path, byte[] bytes)
    {
        using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        output.Write(bytes);
        output.Flush(flushToDisk: true);
    }
}
