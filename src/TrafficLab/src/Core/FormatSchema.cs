using System;
using System.Collections.Generic;
using System.IO;
using System.Globalization;
using System.Linq;

namespace TrafficLab;

internal sealed record ExpandedFormat(MessageFormat Format, int[] RootRows);

// Shared definitions are expanded to the same ordered leaf fields used by the wire codec.
// A relative length reference belongs to this particular occurrence, not to all copies of a type.
internal sealed class FormatSchema
{
    internal const int MaxDepth = 8, MaxLeaves = 192, MaxPathLength = (MaxDepth + 1) * 41 - 1;
    private readonly Dictionary<string, MessageFormat> definitions = new(StringComparer.Ordinal);

    internal FormatSchema(IEnumerable<MessageFormat> items)
    {
        foreach (var item in items)
        {
            if (item == null || !IsName(item.Name) || !definitions.TryAdd(item.Name, item))
                throw new InvalidDataException("形式名が空、長すぎる、または重複しています。");
        }
    }

    internal ExpandedFormat Expand(MessageFormat format)
    {
        ProtocolNames.Validate(format.Names, format.Name);
        var result = new MessageFormat { Name = format.Name, Names = format.Names };
        var rows = new List<int>();
        var active = new HashSet<string>(StringComparer.Ordinal);
        int visited = 0;
        void Walk(MessageFormat definition, string prefix, int rootIndex, int depth,
            (string Field, string EqualsValue)[] inherited, bool inheritedHeader)
        {
            if (depth > MaxDepth) throw new InvalidDataException($"構造体の入れ子は最大 {MaxDepth} 階層です。");
            if (!active.Add(definition.Name))
                throw new InvalidDataException($"構造体「{definition.Name}」への循環参照があります。");
            if (definition.Fields is not { Count: >= 1 and <= 48 })
                throw new InvalidDataException($"「{definition.Name}」のフィールドは 1～48 件です。");
            var prior = new Dictionary<string, MessageField>(StringComparer.Ordinal);
            var selectors = new HashSet<string>(StringComparer.Ordinal);
            var usedLengths = new HashSet<string>(StringComparer.Ordinal);
            var names = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < definition.Fields.Count; i++)
            {
                if (++visited > MaxLeaves * 3)
                    throw new InvalidDataException("展開する構造体が多すぎます。");
                var field = definition.Fields[i];
                if (field == null || !IsName(field.Name) || !names.Add(field.Name) ||
                    ((definition.IsStructure || field.Kind == "Struct") && field.Name.Contains('.')))
                    throw new InvalidDataException($"「{definition.Name}」の項目名が空、不正、または重複しています。");
                string path = prefix + field.Name;
                ProtocolNames.Validate(field.Names, path);
                int row = depth == 0 ? i : rootIndex;
                bool header = inheritedHeader || field.IsHeader;
                var conditions = inherited;
                if (!string.IsNullOrEmpty(field.WhenField) || !string.IsNullOrEmpty(field.WhenEquals))
                {
                    if (!prior.TryGetValue(field.WhenField ?? "", out var selector) ||
                        !string.IsNullOrEmpty(selector.WhenField) || usedLengths.Contains(selector.Name))
                        throw new InvalidDataException($"「{path}」の条件には同じ構造内の先行する通常の UInt を指定してください。");
                    selectors.Add(selector.Name);
                    conditions = [.. inherited, (prefix + selector.Name,
                        MessageCodec.Integer(selector, field.WhenEquals).ToString(CultureInfo.InvariantCulture))];
                }
                if (field.Kind == "Struct")
                {
                    if (field.Bytes != 0 || field.Bits != 8 || field.LittleEndian || !string.IsNullOrEmpty(field.LengthFrom))
                        throw new InvalidDataException($"「{path}」の幅・固定長・LEは参照先の項目で設定してください。");
                    if (string.IsNullOrEmpty(field.Structure) || !definitions.TryGetValue(field.Structure, out var nested) ||
                        !nested.IsStructure)
                        throw new InvalidDataException($"「{path}」の参照先に登録済みの共通構造を指定してください。");
                    Walk(nested, path + ".", row, depth + 1, conditions, header);
                    continue;
                }
                bool variable = !string.IsNullOrEmpty(field.LengthFrom);
                if (!string.IsNullOrEmpty(field.Structure) || field.Kind switch {
                    "UInt" => field.Bits is < 1 or > MessageCodec.MaxIntegerBits || field.Bytes != 0 || variable,
                    "Text" or "Hex" => field.LittleEndian || (variable
                        ? field.Bytes != 0 || !prior.TryGetValue(field.LengthFrom, out var length) ||
                            selectors.Contains(field.LengthFrom) || !usedLengths.Add(field.LengthFrom) ||
                            (length.WhenField ?? "") != (field.WhenField ?? "") ||
                            (length.WhenEquals ?? "") != (field.WhenEquals ?? "")
                        : field.Bytes is < 1 or > Format.MaxData),
                    _ => true
                }) throw new InvalidDataException($"フィールド「{path}」の型・幅・長さ参照を確認してください。");
                if (field.Kind == "UInt") prior.Add(field.Name, field);
                if (result.Fields.Count >= MaxLeaves)
                    throw new InvalidDataException($"展開後の項目は最大 {MaxLeaves} 件です。");
                result.Fields.Add(new MessageField { Name = path, Kind = field.Kind, Bits = field.Bits, Bytes = field.Bytes,
                    LengthFrom = variable ? prefix + field.LengthFrom : null, LittleEndian = field.LittleEndian,
                    Conditions = conditions, Names = field.Names, IsHeader = header });
                rows.Add(row);
            }
            active.Remove(definition.Name);
        }
        Walk(format, "", 0, 0, [], false);
        if (result.Fields.Select(f => f.Name).Distinct(StringComparer.Ordinal).Count() != result.Fields.Count)
            throw new InvalidDataException($"「{format.Name}」の展開後に同じ名前の項目があります。");
        return new(result, rows.ToArray());
    }

    private static bool IsName(string value) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= 40 && value == value.Trim() && !value.Any(char.IsControl);
}
