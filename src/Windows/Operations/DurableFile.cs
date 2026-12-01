namespace ShareFileWatch;

internal static class DurableFile
{
    internal enum WriteMode { New, Overwrite, ReplaceWithBackup }

    // 同じディレクトリで書き終えてから名前を切り替える。元ファイルに直接書き込まない。
    internal static void Publish(string path, WriteMode mode, Action<Stream> write, string? backup = null)
    {
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                write(output);
                output.Flush(flushToDisk: true);
            }
            if (mode == WriteMode.ReplaceWithBackup) File.Replace(temporary, path, backup);
            else File.Move(temporary, path, overwrite: mode == WriteMode.Overwrite);
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
}
