namespace ShareFileWatch;

// 同じキーの処理は重ねず、利用可能なキーを先に予約する。
// 予約と解放は呼び出し元の同じコンテキストで行う。
internal static class KeyedWork
{
    internal static IGrouping<TKey, T>[] Claim<T, TKey>(IEnumerable<T> items, Func<T, TKey> key, HashSet<TKey> active)
        where TKey : notnull =>
        items.GroupBy(key, active.Comparer).Where(group => active.Add(group.Key)).ToArray();
}
