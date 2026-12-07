using TrafficLab;

namespace ShareFileWatch;

/// @brief 項目どうしのつながり（長さ・回数・分岐）と、埋め込んだ共通型の中の項目を調べる。画面の部品には依存しない。
internal static class MessageFieldLinks
{
    /// @brief 選んだ項目とつながっている項目を返す。長さ・回数・分岐の「決める側」と「決められる側」の両方向を含む。
    internal static IReadOnlyList<MessageField> Related(IReadOnlyList<MessageField> fields, MessageField? selected)
    {
        // 選択がない、または定義にない項目には、つながりがない。
        if (selected is null || !fields.Contains(selected))
        {
            return [];
        }
        var related = new List<MessageField>();
        foreach (var field in fields)
        {
            // 自分自身は含めない。
            if (!ReferenceEquals(field, selected) && (Uses(field, selected) || Uses(selected, field)))
            {
                related.Add(field);
            }
        }
        return related;
    }

    /// @brief user が、長さ・回数・分岐の条件として source の値を使っているか。
    private static bool Uses(MessageField user, MessageField source) =>
        !string.IsNullOrEmpty(source.Name) && (user.LengthFrom == source.Name || user.CountFrom == source.Name || user.WhenField == source.Name);

    /// @brief 選んだ項目のつながりを言葉で説明する。つながりがなければ空文字。
    internal static string Describe(IReadOnlyList<MessageField> fields, MessageField selected)
    {
        var parts = new List<string>();
        // 自分の長さ・回数を決めている項目。
        if (!string.IsNullOrEmpty(selected.LengthFrom))
        {
            parts.Add($"長さは「{selected.LengthFrom}」の値で決まります");
        }
        if (!string.IsNullOrEmpty(selected.CountFrom))
        {
            parts.Add($"回数は「{selected.CountFrom}」の値で決まります");
        }
        if (!string.IsNullOrEmpty(selected.WhenField))
        {
            parts.Add($"「{selected.WhenField}」が {selected.WhenEquals} の場合だけ送ります");
        }
        var users = fields.Where(field => !ReferenceEquals(field, selected) && Uses(field, selected)).ToArray();
        string Names(Func<MessageField, bool> match) => string.Join("・", users.Where(match).Select(field => $"「{field.Name}」"));
        string lengths = Names(field => field.LengthFrom == selected.Name);
        string counts = Names(field => field.CountFrom == selected.Name);
        var branches = users.Where(field => field.WhenField == selected.Name).Select(field => field.WhenEquals ?? "").Distinct().ToArray();
        // 自分の値で決まる項目。
        if (lengths.Length > 0)
        {
            parts.Add($"{lengths}の長さを決めます");
        }
        if (counts.Length > 0)
        {
            parts.Add($"{counts}の回数を決めます");
        }
        if (branches.Length > 0)
        {
            parts.Add($"値（{string.Join("・", branches)}）で送る項目が変わります");
        }
        return string.Join("。", parts) + (parts.Count > 0 ? "。" : "");
    }

    /// @brief 共通型の中の項目を、送る順に展開して返す。名前は共通型の中での経路（「inner.id」「items[0]」など）。
    /// @return 展開できないとき（共通型が未選択・誤りがある）は null。理由を problem に入れる。
    internal static IReadOnlyList<MessageField>? InnerFields(string? structure, IReadOnlyDictionary<string, MessageFormat> definitions, out string problem)
    {
        problem = "";
        // 共通型を選んでいない、または見つからないときは、中の項目を出せない。
        if (string.IsNullOrEmpty(structure) || !definitions.TryGetValue(structure, out var nested) || !nested.IsStructure)
        {
            problem = "埋め込む共通型を選ぶと、中の項目を表示します。";
            return null;
        }
        try
        {
            return new FormatSchema(definitions.Values).Expand(nested).Format.Fields;
        }
        catch (Exception e) when (e is InvalidDataException or ArgumentException or FormatException or OverflowException)
        {
            problem = "共通型に誤りがあるため、中の項目を表示できません：" + e.Message;
            return null;
        }
    }

    /// @brief 埋め込む共通型を変えたあと、新しい共通型にない項目の「メッセージごとの値」を取り除く。
    internal static void PruneValues(MessageField field, IReadOnlyDictionary<string, MessageFormat> definitions)
    {
        // 値がない、または中の項目が分からないときは、そのままにする（検証で知らせる）。
        if ((field.Values is not { Count: > 0 } && field.Ranges is not { Count: > 0 }) ||
            InnerFields(field.Structure, definitions, out _) is not { } leaves)
        {
            return;
        }
        if (field.Values is { } values)
        {
            var known = leaves.Select(leaf => leaf.Name).ToHashSet(StringComparer.Ordinal);
            foreach (string key in values.Keys.Where(key => !known.Contains(key)).ToArray()) values.Remove(key);
            if (values.Count == 0) field.Values = null;
        }
        if (field.Ranges is { } ranges)
        {
            var known = leaves.Where(leaf => leaf.Kind == "UInt").Select(leaf => FormatSchema.RangeKey(leaf.Name)).ToHashSet(StringComparer.Ordinal);
            foreach (string key in ranges.Keys.Where(key => !known.Contains(key)).ToArray()) ranges.Remove(key);
            if (ranges.Count == 0) field.Ranges = null;
        }
    }

    /// @brief 共通型の項目名が変わった（next が null なら消えた）とき、その共通型を埋め込んでいる項目の「メッセージごとの値」を合わせる。
    /// 共通型の項目そのものは、呼ぶ前に新しい名前になっているものとする。
    /// @return 書き換えた値があったとき true。
    internal static bool RenameValueKeys(IEnumerable<MessageFormat> definitions, string structure, string previous, string? next)
    {
        var all = definitions.ToArray();
        var map = new Dictionary<string, MessageFormat>(StringComparer.Ordinal);
        foreach (var item in all.Where(item => !string.IsNullOrEmpty(item.Name)))
        {
            map.TryAdd(item.Name, item);
        }
        bool changed = false;
        foreach (var field in all.SelectMany(item => item.Fields))
        {
            if (field.Kind is not ("Struct" or "Repeat") || string.IsNullOrEmpty(field.Structure)) continue;
            field.Values = RenameKeys(field.Values, field.Structure);
            field.Ranges = RenameKeys(field.Ranges, field.Structure);
        }
        return changed;

        Dictionary<string, T>? RenameKeys<T>(Dictionary<string, T>? entries, string type)
        {
            if (entries is null) return null;
            foreach (string key in entries.Keys.ToArray())
            {
                string? renamed = RenameKey(key, type, structure, previous, next, map, 0);
                if (renamed == key) continue;
                T value = entries[key];
                entries.Remove(key);
                if (renamed is not null) entries.TryAdd(renamed, value);
                changed = true;
            }
            return entries.Count == 0 ? null : entries;
        }
    }

    /// @brief 定義 type の中の項目を指す経路（「header.message_id」など）を、共通型の項目名の変更に合わせる。
    /// 共通型の項目そのものは、呼ぶ前に新しい名前になっているものとする。
    /// @return 合わせた経路。経路の項目が消えたとき（next が null）は null。関係のない経路はそのまま返す。
    internal static string? RenamePath(string path, string type, IEnumerable<MessageFormat> definitions, string structure, string previous, string? next)
    {
        var map = new Dictionary<string, MessageFormat>(StringComparer.Ordinal);
        foreach (var item in definitions.Where(item => !string.IsNullOrEmpty(item.Name)))
        {
            map.TryAdd(item.Name, item);
        }
        return RenameKey(path, type, structure, previous, next, map, 0);
    }

    /// @brief 経路を先頭から 1 階層ずつたどり、対象の共通型の項目名に当たる階層だけを書き換える。項目が消えたときは null。
    private static string? RenameKey(string key, string type, string structure, string previous, string? next,
        Dictionary<string, MessageFormat> map, int depth)
    {
        int dot = key.IndexOf('.');
        string head = dot < 0 ? key : key[..dot];
        string rest = dot < 0 ? "" : key[(dot + 1)..];
        int bracket = head.IndexOf('[');
        string name = bracket < 0 ? head : head[..bracket];
        string index = bracket < 0 ? "" : head[bracket..];
        bool hit = type == structure && name == previous;
        // 消えた項目と、その中の項目の値は残さない。
        if (hit && next is null)
        {
            return null;
        }
        string current = hit ? next! : name;
        // 最後の階層、または次の階層の型が分からないときは、ここまでの書き換えで終える。
        if (rest.Length == 0 || depth >= FormatSchema.MaxDepth || !map.TryGetValue(type, out var definition) ||
            definition.Fields.FirstOrDefault(field => field.Name == current) is not { Structure: { Length: > 0 } inner })
        {
            return rest.Length == 0 ? current + index : current + index + "." + rest;
        }
        string? tail = RenameKey(rest, inner, structure, previous, next, map, depth + 1);
        return tail is null ? null : current + index + "." + tail;
    }
}
