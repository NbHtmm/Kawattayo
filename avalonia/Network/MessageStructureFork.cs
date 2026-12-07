using TrafficLab;

namespace ShareFileWatch;

/// <summary>共通型の依存先も独立させ、複製元と共有している参照を残さない。</summary>
internal static class MessageStructureFork
{
    internal static MessageFormat[] Create(IReadOnlyList<MessageFormat> definitions, MessageFormat source)
    {
        var originals = definitions.Where(item => item.IsStructure).ToDictionary(item => item.Name, StringComparer.Ordinal);
        var used = definitions.Select(item => item.Name).ToHashSet(StringComparer.Ordinal);
        var copies = new Dictionary<string, MessageFormat>(StringComparer.Ordinal);
        var active = new HashSet<string>(StringComparer.Ordinal);
        var ordered = new List<MessageFormat>();

        MessageFormat Copy(MessageFormat original)
        {
            if (active.Contains(original.Name))
                throw new InvalidDataException($"共通型「{original.Name}」に循環参照があります。先に参照を直してください。");
            if (copies.TryGetValue(original.Name, out var saved)) return saved;
            if (definitions.Count + ordered.Count >= MessageLibrary.MaxDefinitions)
                throw new InvalidDataException($"定義の上限（{MessageLibrary.MaxDefinitions} 件）を超えるため、複製できません。");

            active.Add(original.Name);
            var copy = MessageLibrary.Copy(original);
            string stem = original.Name[..Math.Min(31, original.Name.Length)] + "_copy";
            copy.Name = MessageDiagramParts.UniqueName(stem, used);
            used.Add(copy.Name);
            // 和名でも元の型と区別できるようにする。コード名は新しい定義から生成させる。
            if (copy.Names is { } names)
            {
                static string? WithCopy(string? label)
                {
                    if (string.IsNullOrWhiteSpace(label)) return null;
                    int end = Math.Min(114, label.Length);
                    if (char.IsHighSurrogate(label[end - 1])) end--;
                    return label[..end] + "（複製）";
                }
                copy.Names = ProtocolNames.Create(WithCopy(names.Japanese), WithCopy(names.English), null, names.Description);
            }
            copies.Add(original.Name, copy);
            ordered.Add(copy);
            foreach (var field in copy.Fields)
            {
                if (field.Kind is not ("Struct" or "Repeat") || string.IsNullOrEmpty(field.Structure)) continue;
                if (!originals.TryGetValue(field.Structure, out var target))
                    throw new InvalidDataException($"共通型「{field.Structure}」が見つかりません。先に参照を直してください。");
                field.Structure = Copy(target).Name;
            }
            active.Remove(original.Name);
            return copy;
        }

        if (!source.IsStructure || !originals.TryGetValue(source.Name, out var defined) || !ReferenceEquals(source, defined))
            throw new InvalidDataException("複製する共通型が見つかりません。");
        _ = Copy(source);
        return [..ordered];
    }
}
