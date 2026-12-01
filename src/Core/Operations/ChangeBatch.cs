namespace ShareFileWatch;

// 通知先を知らずに更新をまとめる。Drain後に来た通知は次のバッチに残す。
internal sealed class ChangeBatch<T>
{
    private bool pending, changed, needsSave;
    private readonly List<T> notifications = [];

    internal void Record(bool change, bool save)
    {
        pending = true;
        changed |= change;
        needsSave |= save;
    }

    internal void Add(T notification) => notifications.Add(notification);

    internal (bool Changed, bool NeedsSave, T[] Notifications)? Drain()
    {
        if (!pending) return null;
        var result = (changed, needsSave, notifications.ToArray());
        pending = changed = needsSave = false;
        notifications.Clear();
        return result;
    }
}
