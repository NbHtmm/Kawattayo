namespace ShareFileWatch;

internal sealed record TrialImportPlan(TrialCase[] Incoming, string?[] Matches, TrialCase[] Candidates);

internal static class TrialReconcile
{
    // Compare the two source sheets, not the working copy edited during testing.
    internal static TrialImportPlan Plan(TrialProject project, TrialCase[] incoming)
    {
        var source = project.Source;
        var previous = source.GroupBy(ContentKey).ToDictionary(g => g.Key, g => g.ToArray());
        var counts = incoming.GroupBy(ContentKey).ToDictionary(g => g.Key, g => g.Count());
        var active = project.Cases.Select(c => c.Key).ToHashSet(StringComparer.Ordinal);
        var byId = source.Where(r => r.SourceId.Length != 0).ToDictionary(r => r.SourceId);
        var reserved = incoming.Select(r => byId.GetValueOrDefault(r.SourceId)?.Key).OfType<string>().ToHashSet();
        var matches = incoming.Select(row =>
        {
            if (byId.GetValueOrDefault(row.SourceId) is { } identified && active.Contains(identified.Key) &&
                ContentKey(identified) == ContentKey(row)) return identified.Key;
            var content = ContentKey(row);
            return counts[content] == 1 && previous.TryGetValue(content, out var group) &&
                group.Length == 1 && active.Contains(group[0].Key) && !reserved.Contains(group[0].Key) &&
                (row.SourceId.Length == 0 || group[0].SourceId.Length == 0) ? group[0].Key : null;
        }).ToArray();
        return new(incoming, matches, project.Cases.Where(c => !matches.Contains(c.Key)).ToArray());
    }

    internal static TrialProject Apply(TrialProject project, TrialImportPlan plan, string?[] assignments,
        ISet<string> archived, ISet<int> preferIncoming, ISet<int>? editorial = null)
    {
        if (assignments.Length != plan.Incoming.Length) throw new IOException("すべての行を確認してください。");
        var current = project.Cases.ToDictionary(c => c.Key);
        var source = project.Source.ToDictionary(c => c.Key);
        var used = new HashSet<string>();
        List<TrialCase> next = [], baseline = [];
        for (int i = 0; i < assignments.Length; i++)
        {
            var incoming = plan.Incoming[i];
            string key = assignments[i] ?? throw new IOException("未確認の行があります。");
            if (plan.Matches[i] is { } automatic && key != automatic) throw new IOException("自動照合結果が変更されました。");
            if (key.Length == 0)
            {
                var added = NewItem(incoming);
                next.Add(added); baseline.Add(added);
                continue;
            }
            if (!used.Add(key) || !current.TryGetValue(key, out var existing))
                throw new IOException("同じ既存項目に複数の行を割り当てることはできません。");
            var before = source.GetValueOrDefault(key) ?? existing;
            var latest = Merge(before, existing, incoming, preferIncoming.Contains(i), editorial?.Contains(i) == true);
            next.Add(latest);
            baseline.Add(incoming with { ItemKey = key, Revision = latest.Revision });
        }

        var missing = project.Cases.Where(c => !used.Contains(c.Key)).ToArray();
        if (missing.Any(c => !archived.Contains(c.Key))) throw new IOException("対応しない旧項目の削除を確認してください。");
        return new TrialProject
        {
            CsvPath = project.CsvPath, ResultPath = project.ResultPath, Generation = project.Generation,
            CsvDigest = project.CsvDigest, RecoveryDigest = project.RecoveryDigest, Cases = next.ToArray(), Source = baseline.ToArray(),
            Archived = [..project.Archived, ..missing], Runs = project.Runs
        };
    }

    private static TrialCase Merge(TrialCase before, TrialCase local, TrialCase source, bool takeIncoming, bool editorial)
    {
        string Field(string oldValue, string localValue, string newValue) =>
            newValue == oldValue || (localValue != oldValue && localValue != newValue && !takeIncoming) ? localValue : newValue;

        var merged = local with
        {
            Id = source.Id, SourceId = source.SourceId.Length == 0 ? local.SourceId : source.SourceId, Major = Field(before.Major, local.Major, source.Major),
            Middle = Field(before.Middle, local.Middle, source.Middle),
            Minor = Field(before.Minor, local.Minor, source.Minor),
            Title = Field(before.Title, local.Title, source.Title),
            Procedure = Field(before.Procedure, local.Procedure, source.Procedure),
            Criteria = Field(before.Criteria, local.Criteria, source.Criteria)
        };
        return Revise(local, merged, editorial);
    }

    internal static TrialCase Revise(TrialCase current, TrialCase edited, bool editorial = false) => edited with
    {
        ItemKey = current.Key,
        Revision = editorial || ContentKey(current) == ContentKey(edited) ? current.Revision : checked(current.Revision + 1)
    };

    internal static TrialCase NewItem(TrialCase c) => c with { ItemKey = Guid.NewGuid().ToString("N"), Revision = 1 };

    private static (string, string, string, string, string, string) ContentKey(TrialCase c) =>
        (c.Major, c.Middle, c.Minor, c.Title, c.Procedure, c.Criteria);

    internal static TrialCase[] Renumber(IEnumerable<TrialCase> items, IEnumerable<TrialCase> before)
    {
        var first = before.GroupBy(c => c.Id[..c.Id.LastIndexOf('-')], StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().Id.Split('-')[3], StringComparer.OrdinalIgnoreCase);
        var counters = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        return items.Select(item =>
        {
            int cut = item.Id.LastIndexOf('-');
            var prefix = item.Id[..cut];
            var exemplar = first.GetValueOrDefault(prefix) ?? item.Id[(cut + 1)..];
            if (!counters.TryGetValue(prefix, out var current) &&
                !int.TryParse(exemplar, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out current))
                throw new IOException("末尾が数字でないグループを自動採番できません：" + prefix);
            counters[prefix] = checked(current + 1);
            return item with { Id = prefix + "-" + current.ToString(System.Globalization.CultureInfo.InvariantCulture)
                .PadLeft(exemplar.Length, '0') };
        }).ToArray();
    }

    internal static bool ValidSha(string text) => text.Length is 40 or 64 && text.All(Uri.IsHexDigit);

    internal static TrialRun? Latest(TrialCase item, IEnumerable<TrialRun> runs) =>
        runs.LastOrDefault(r => r.Completed is not null && r.Verdict is "合格" or "不合格" &&
            (r.Specification?.Revision ?? 1) == item.Revision);
}
