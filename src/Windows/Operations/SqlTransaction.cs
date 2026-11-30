namespace ShareFileWatch;

// SQL文・接続の所有者は各Repository。ここは終了処理だけを共通にする。
internal static class SqlTransaction
{
    internal static T Run<T>(Action<string> execute, bool write, Func<T> work)
    {
        execute(write ? "BEGIN IMMEDIATE" : "BEGIN");
        try
        {
            T result = work();
            execute("COMMIT");
            return result;
        }
        catch
        {
            try { execute("ROLLBACK"); }
            catch (IOException) { /* SQLiteが既に自動ロールバックした場合も元の障害を返す。 */ }
            throw;
        }
    }

    internal static void Run(Action<string> execute, bool write, Action work) =>
        Run(execute, write, () => { work(); return true; });
}
