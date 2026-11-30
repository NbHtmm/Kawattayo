namespace ShareFileWatch;

internal sealed partial class InventoryDb
{
    private void EnsureTrialSheet() => Exec("""
        PRAGMA foreign_keys=ON;
        CREATE TABLE IF NOT EXISTS trial_sheet(id INTEGER PRIMARY KEY CHECK(id=1), generation INTEGER NOT NULL, payload TEXT NOT NULL);
        CREATE TABLE IF NOT EXISTS trial_items(item_id TEXT PRIMARY KEY, position INTEGER NOT NULL, archived INTEGER NOT NULL, payload TEXT NOT NULL);
        CREATE TABLE IF NOT EXISTS trial_runs(run_id TEXT PRIMARY KEY, item_id TEXT NOT NULL REFERENCES trial_items(item_id),
            run_number INTEGER NOT NULL, payload TEXT NOT NULL, UNIQUE(item_id,run_number));
        """);

    internal long ReadTrialGeneration()
    {
        using var sheet = new Statement(this, "SELECT generation FROM trial_sheet WHERE id=1");
        return sheet.Next() ? sheet.Number(0) : 0;
    }

    internal (string Header, string[] Items, (string Key, string Run)[] Runs)? ReadTrialSheet()
    {
        EnsureTrialSheet();
        Exec("BEGIN");
        try
        {
            using var sheet = new Statement(this, "SELECT payload FROM trial_sheet WHERE id=1");
            if (!sheet.Next()) { Exec("COMMIT"); return null; }
            string header = sheet.Text(0);
            List<string> items = [];
            using var list = new Statement(this, "SELECT payload FROM trial_items ORDER BY archived, position");
            while (list.Next()) items.Add(list.Text(0));
            List<(string, string)> runs = [];
            using var attempts = new Statement(this, "SELECT item_id,payload FROM trial_runs ORDER BY item_id,run_number");
            while (attempts.Next()) runs.Add((attempts.Text(0), attempts.Text(1)));
            Exec("COMMIT");
            return (header, items.ToArray(), runs.ToArray());
        }
        catch { Exec("ROLLBACK"); throw; }
    }

    internal void WriteTrialSheet(long expected, long generation, string header,
        IEnumerable<(string Key, int Position, bool Archived, string Item)> items,
        IEnumerable<(string Key, string RunId, int Number, string Run)> runs)
    {
        EnsureTrialSheet();
        Exec("BEGIN IMMEDIATE");
        try
        {
            using var existing = new Statement(this, "SELECT generation FROM trial_sheet WHERE id=1");
            if ((existing.Next() ? existing.Number(0) : 0) != expected)
                throw new IOException("試験票は別の操作で更新されました。開き直してください。");
            existing.Reset();
            using var item = new Statement(this, """
                INSERT INTO trial_items VALUES(?,?,?,?) ON CONFLICT(item_id) DO UPDATE
                SET position=excluded.position,archived=excluded.archived,payload=excluded.payload
                WHERE trial_items.position<>excluded.position OR trial_items.archived<>excluded.archived OR trial_items.payload<>excluded.payload
                """);
            foreach (var row in items)
            {
                item.Text(1, row.Key); item.Number(2, row.Position); item.Number(3, row.Archived ? 1 : 0); item.Text(4, row.Item); item.Run();
            }
            using var run = new Statement(this, """
                INSERT INTO trial_runs VALUES(?,?,?,?) ON CONFLICT(run_id) DO UPDATE SET payload=excluded.payload
                WHERE trial_runs.payload<>excluded.payload
                """);
            foreach (var row in runs)
            {
                run.Text(1, row.RunId); run.Text(2, row.Key); run.Number(3, row.Number); run.Text(4, row.Run); run.Run();
            }
            using var sheet = new Statement(this, "INSERT OR REPLACE INTO trial_sheet VALUES(1,?,?)");
            sheet.Number(1, generation); sheet.Text(2, header); sheet.Run();
            Exec("COMMIT");
        }
        catch { Exec("ROLLBACK"); throw; }
    }
}
