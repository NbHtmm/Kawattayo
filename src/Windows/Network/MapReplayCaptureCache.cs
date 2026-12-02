using System.Security.Cryptography;

namespace ShareFileWatch;

/// @brief 機器フォルダの原本から再生成できる PCAPNG だけを保存する。
internal static class MapReplayCaptureCache
{
    internal const string FolderName = ".kawattayo-cache";
    private const long MaxBytes = 512L * 1024 * 1024;
    private const string CacheVersion = "v1";

    internal static string? GetPath(string source, MapReplayEtlOwners.PacketKind kind, CancellationToken token)
    {
        try
        {
            using var file = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
                64 * 1024, FileOptions.SequentialScan);
            if (file.Length > MaxBytes) return null;
            string parent = Path.GetDirectoryName(source)!;
            if (!IsDirectory(parent)) return null;
            string folder = Path.Combine(parent, FolderName);
            if (Directory.Exists(folder) && !IsDirectory(folder)) return null;
            long length = file.Length;
            var time = File.GetLastWriteTimeUtc(source);
            using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            byte[] buffer = new byte[64 * 1024];
            long consumed = 0;
            while (consumed < length)
            {
                token.ThrowIfCancellationRequested();
                int n = file.Read(buffer, 0, (int)Math.Min(buffer.Length, length - consumed));
                if (n == 0) return null;
                digest.AppendData(buffer.AsSpan(0, n));
                consumed += n;
            }
            if (file.Length != length || File.GetLastWriteTimeUtc(source) != time) return null;
            string hash = Convert.ToHexString(digest.GetHashAndReset());
            return Path.Combine(folder, $"{CacheVersion}-{(int)kind}-{hash}.pcapng");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null; // キャッシュなしでも原本は開ける。
        }
    }

    internal static bool IsUsable(string? path)
    {
        if (path is null) return false;
        try
        {
            if (!IsDirectory(Path.GetDirectoryName(path)!) ||
                (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return false;
            using var file = File.OpenRead(path);
            if (file.Length is < 28 or > MaxBytes) return false;
            using var reader = new BinaryReader(file);
            return reader.ReadUInt32() == 0x0a0d0d0a;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    internal static void TryStore(string? path, string converted)
    {
        if (path is null || IsUsable(path)) return;
        string folder = Path.GetDirectoryName(path)!;
        string temp = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".tmp");
        bool created = false;
        try
        {
            Directory.CreateDirectory(folder);
            if (!IsDirectory(folder)) return;
            long length = new FileInfo(converted).Length;
            long used = Directory.EnumerateFiles(folder, "*.pcapng").Take(129).Sum(file => new FileInfo(file).Length);
            if (length <= 0 || length > MaxBytes || used > MaxBytes - length) return;
            using (var source = File.OpenRead(converted))
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                source.CopyTo(output);
            }
            if (File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return;
            File.Move(temp, path, overwrite: true);
            created = false;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // 読み取り専用の顧客データなどは一時領域だけで再生する。
        }
        finally
        {
            if (created)
            {
                try { File.Delete(temp); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    private static bool IsDirectory(string path) => (File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Directory))
        == FileAttributes.Directory;
}
