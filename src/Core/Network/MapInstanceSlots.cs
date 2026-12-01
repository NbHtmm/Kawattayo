namespace ShareFileWatch;

/// @brief プロセスが生きている間、表示セットの配置番号を詰め直さない。
internal sealed class MapInstanceSlots
{
    private readonly Dictionary<string, Dictionary<(int Pid, long Started), int>> _byPath = new(StringComparer.OrdinalIgnoreCase);

    internal void Update(IEnumerable<string> paths, IReadOnlyDictionary<int, MapProcess> processes)
    {
        var registered = paths.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (string path in _byPath.Keys.Where(path => !registered.Contains(path)).ToArray())
            _byPath.Remove(path);
        if (registered.Count == 0) return;

        var running = processes.Values.ToLookup(process => process.Path, StringComparer.OrdinalIgnoreCase);
        foreach (string path in registered)
        {
            if (!_byPath.TryGetValue(path, out var slots))
                _byPath.Add(path, slots = new());
            foreach (var key in slots.Keys.Where(key => !processes.TryGetValue(key.Pid, out var process) ||
                         process.Started != key.Started).ToArray())
                slots.Remove(key);

            var claimed = slots.Values.ToHashSet();
            int available = 0;
            foreach (var process in running[path].OrderBy(process => process.Started).ThenBy(process => process.Pid))
            {
                var key = (process.Pid, process.Started);
                if (slots.ContainsKey(key)) continue;
                // 空いた番号は新規起動だけが使う。同じPIDの再利用は開始時刻で区別する。
                while (!claimed.Add(available)) available++;
                slots.Add(key, available);
            }
        }
    }

    internal int GetSlot(string path, MapProcess process) => _byPath[path][(process.Pid, process.Started)];
}
