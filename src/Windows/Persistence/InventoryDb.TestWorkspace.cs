namespace ShareFileWatch;

internal sealed partial class InventoryDb
{
    // 監視キャッシュの世代整理に巻き込まれない独立した表に保存する。
    internal string? ReadTestWorkspace(string key)
    {
        EnsureTestWorkspace();
        using var row = new Statement(this, "SELECT payload FROM test_workspace WHERE id=?");
        row.Text(1, key);
        return row.Next() ? row.Text(0) : null;
    }

    internal void WriteTestWorkspace(string key, string payload)
    {
        EnsureTestWorkspace();
        using var row = new Statement(this, "INSERT OR REPLACE INTO test_workspace VALUES(?,?)");
        row.Text(1, key);
        row.Text(2, payload);
        row.Run();
    }

    private void EnsureTestWorkspace() =>
        Exec("CREATE TABLE IF NOT EXISTS test_workspace(id TEXT PRIMARY KEY,payload TEXT NOT NULL)");
}