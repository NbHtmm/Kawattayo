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

        var backup = path + ".bak";
        if (exists)
        {
            DurableFile.Publish(path, DurableFile.WriteMode.ReplaceWithBackup, output => output.Write(bytes), backup);
        }
        else
        {
            // 初回から復元ファイルを置く。前回の起動で同一のバックアップまで作成していれば再開できる。
            if (!File.Exists(backup))
                DurableFile.Publish(backup, DurableFile.WriteMode.New, output => output.Write(bytes));
            else if (!ReadBytes(backup).AsSpan().SequenceEqual(bytes))
                throw new IOException("既存のバックアップは上書きしません。");
            DurableFile.Publish(path, DurableFile.WriteMode.New, output => output.Write(bytes));
        }
    }
}
