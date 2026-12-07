using System;
using System.Collections.Generic;
using System.IO;
using System.Globalization;
using System.Linq;
using System.Numerics;

namespace TrafficLab;

internal sealed record ExpandedFormat(MessageFormat Format, int[] RootRows);

// Shared definitions are expanded to the same ordered leaf fields used by the wire codec.
// A relative length reference belongs to this particular occurrence, not to all copies of a type.
internal sealed class FormatSchema
{
    internal const int MaxDepth = 8, MaxLeaves = 128 * 1024, MaxRepeat = 2048, MaxFixedRepeat = MaxLeaves,
        MaxPathLength = (MaxDepth + 1) * (40 + 8 + 1) - 1;
    // 一括読み込み・生成で保持する展開済みの定義は、1定義あたりとは別の予算で抑える。
    internal const int MaxRetainedLeaves = 4 * MaxLeaves;
    private readonly Dictionary<string, MessageFormat> definitions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IReadOnlyDictionary<string, BigInteger>> enumValues = new(StringComparer.Ordinal);

    internal FormatSchema(IEnumerable<MessageFormat> items)
    {
        foreach (var item in items)
        {
            if (item == null || !IsName(item.Name) || !definitions.TryAdd(item.Name, item))
                throw new InvalidDataException("形式名が空、長すぎる、または重複しています。");
        }
    }

    internal static string RangeKey(string path) => path.Contains('[')
        ? System.Text.RegularExpressions.Regex.Replace(path, @"\[\d+\]", "[]") : path;

    internal ExpandedFormat Expand(MessageFormat format)
    {
        ProtocolNames.Validate(format.Names, format.Name);
        if (format.IsEnum)
        {
            _ = EnumMembers(format);
            return new(format, []);
        }
        if (format.MaxWireBytes is < 1 or > Format.MaxConfiguredMessageBytes || (format.IsStructure && format.MaxWireBytes.HasValue))
            throw new InvalidDataException($"「{format.Name}」の最大メッセージサイズは、メッセージにだけ 1～{Format.MaxConfiguredMessageBytes} バイトで指定できます。");
        var result = new MessageFormat { Name = format.Name, Names = format.Names, MaxWireBytes = format.MaxWireBytes };
        var rows = new List<int>();
        var leavesByPath = new Dictionary<string, MessageField>(StringComparer.Ordinal);
        var active = new HashSet<string>(StringComparer.Ordinal);
        // 埋め込み先で決めた値。キーは展開後の項目名。外側の定義で決めた値を優先する。
        var overrides = new Dictionary<string, string>(StringComparer.Ordinal);
        var usedOverrides = new HashSet<string>(StringComparer.Ordinal);
        var rangeScopes = new List<(string Prefix, Dictionary<string, NumericRange> Ranges, HashSet<string> Used)>();
        int visited = 0;

        void WalkNested(MessageField reference, MessageFormat nested, string prefix, int row, int depth,
            (string Field, string EqualsValue)[] conditions, bool header, (string Field, int Index)[] repeats)
        {
            if (reference.Ranges is not { Count: > 0 } ranges)
            {
                Walk(nested, prefix, row, depth, conditions, header, repeats);
                return;
            }
            var used = new HashSet<string>(StringComparer.Ordinal);
            rangeScopes.Add((prefix, ranges, used));
            Walk(nested, prefix, row, depth, conditions, header, repeats);
            rangeScopes.RemoveAt(rangeScopes.Count - 1);
            if (ranges.Keys.FirstOrDefault(key => !used.Contains(key)) is { } unused)
                throw new InvalidDataException($"値域「{prefix}{unused}」に対応する数値項目が共通型にありません。");
        }

        MessageField ApplyRange(MessageField field, string path, IReadOnlyDictionary<string, BigInteger> members)
        {
            var resultField = members is null ? field : BoundEnumField(field, members);
            if (rangeScopes.Count == 0 || field.Kind != "UInt") return resultField;
            NumericRange selected = null;
            foreach (var scope in rangeScopes)
            {
                string key = RangeKey(path[scope.Prefix.Length..]);
                if (!scope.Ranges.TryGetValue(key, out var range)) continue;
                if (selected is not null || MessageCodec.HasNumericRange(field))
                    throw new InvalidDataException($"「{path}」の値域は下位の定義で指定済みです。上位の指定を削除してください。");
                if (string.IsNullOrWhiteSpace(range?.MinValue) || string.IsNullOrWhiteSpace(range.MaxValue))
                    throw new InvalidDataException($"「{path}」の値域には最小値と最大値を両方指定してください。");
                selected = range;
                scope.Used.Add(key);
            }
            if (selected is null) return resultField;
            // この参照だけの値域。元の共通型は変更しない。
            resultField = BoundEnumField(field, members);
            resultField.MinValue = selected.MinValue;
            resultField.MaxValue = selected.MaxValue;
            _ = MessageCodec.NumericBounds(resultField);
            return resultField;
        }
        void Walk(MessageFormat definition, string prefix, int rootIndex, int depth,
            (string Field, string EqualsValue)[] inherited, bool inheritedHeader, (string Field, int Index)[] repeats)
        {
            if (depth > MaxDepth) throw new InvalidDataException($"構造体の入れ子は最大 {MaxDepth} 階層です。");
            if (!active.Add(definition.Name))
                throw new InvalidDataException($"構造体「{definition.Name}」への循環参照があります。");
            if (definition.Fields is not { Count: >= 1 and <= 48 })
                throw new InvalidDataException($"「{definition.Name}」のフィールドは 1～48 件です。");
            var prior = new Dictionary<string, MessageField>(StringComparer.Ordinal);
            var selectors = new HashSet<string>(StringComparer.Ordinal);
            var usedLengths = new HashSet<string>(StringComparer.Ordinal);
            var counters = new HashSet<string>(StringComparer.Ordinal);
            var names = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < definition.Fields.Count; i++)
            {
                if (++visited > MaxLeaves * 3)
                    throw new InvalidDataException("展開する構造体が多すぎます。");
                var field = definition.Fields[i];
                if (field == null || !IsName(field.Name) || !names.Add(field.Name) || field.Name.IndexOfAny(['[', ']']) >= 0 ||
                    ((definition.IsStructure || field.Kind is "Struct" or "Repeat") && field.Name.Contains('.')))
                    throw new InvalidDataException($"「{definition.Name}」の項目名が空、不正、または重複しています。");
                string path = prefix + field.Name;
                ProtocolNames.Validate(field.Names, path);
                IReadOnlyDictionary<string, BigInteger> members = field.EnumType is null ? null : FieldEnum(field, path);
                if (MessageCodec.HasNumericRange(field))
                {
                    if (field.Kind != "UInt" || field.Bits is < 1 or > MessageCodec.MaxIntegerBits)
                        throw new InvalidDataException($"「{path}」の値域は数値項目だけに指定できます。");
                    _ = MessageCodec.NumericBounds(members is null ? field : BoundEnumField(field, members));
                }
                int row = depth == 0 ? i : rootIndex;
                bool header = inheritedHeader || field.IsHeader;
                var conditions = inherited;
                if (!string.IsNullOrEmpty(field.WhenField) || !string.IsNullOrEmpty(field.WhenEquals))
                {
                    if (!prior.TryGetValue(field.WhenField ?? "", out var selector) ||
                        !string.IsNullOrEmpty(selector.WhenField) || usedLengths.Contains(selector.Name) || counters.Contains(selector.Name))
                        throw new InvalidDataException($"「{path}」の条件には同じ構造内の先行する通常の UInt を指定してください。");
                    selectors.Add(selector.Name);
                    conditions = [.. inherited, (prefix + selector.Name,
                        MessageCodec.Integer(selector, field.WhenEquals).ToString(CultureInfo.InvariantCulture))];
                }
                // 回数に関する指定は、繰り返しの項目だけが持つ。
                if (field.Kind != "Repeat" && (field.Count != 0 || !string.IsNullOrEmpty(field.CountFrom) || field.MaxCount != 0))
                    throw new InvalidDataException($"「{path}」の回数は繰り返しの項目だけに指定できます。");
                // 役割は数値の項目だけ、埋め込み先での値は共通型を埋め込む項目だけが持つ。
                if (!string.IsNullOrEmpty(field.Role) && (field.Kind != "UInt" || field.Role is not ("ProtocolId" or "MessageId" or "Size")))
                    throw new InvalidDataException($"「{path}」の役割は数値の項目だけに指定できます。");
                if (field.Role != "Size" && (field.SizeBody || field.SizeUnit != 0))
                    throw new InvalidDataException($"「{path}」の数え方はメッセージサイズの項目だけに指定できます。");
                if (field.Ranges != null && (field.Kind is not ("Struct" or "Repeat") ||
                    string.IsNullOrEmpty(field.Structure) || field.Ranges.Count > MaxLeaves))
                    throw new InvalidDataException($"「{path}」の参照先の値域は共通型を埋め込む項目だけに指定できます。");
                if (field.Values != null && field.Kind != "Struct")
                    throw new InvalidDataException($"「{path}」のメッセージごとの値は共通型を埋め込む項目だけに指定できます。");
                bool variable = !string.IsNullOrEmpty(field.LengthFrom);
                bool terminated = field.TerminatorHex is not null;
                if ((field.MinBytes.HasValue || field.MaxBytes.HasValue) &&
                    !(field.Kind is "Hex" or "Text" && (variable || terminated)) ||
                    terminated && field.Kind is not ("Hex" or "Text") ||
                    field.AlignmentBytes.HasValue && field.Kind != "Padding")
                    throw new InvalidDataException($"「{path}」のサイズ・終端・アラインメント指定を確認してください。");
                if (field.Kind == "Struct")
                {
                    if (field.Bytes != 0 || field.Bits != 8 || field.LittleEndian || !string.IsNullOrEmpty(field.LengthFrom) ||
                        !string.IsNullOrEmpty(field.Default))
                        throw new InvalidDataException($"「{path}」の幅・固定長・LE・初期値は参照先の項目で設定してください。");
                    if (field.Values != null)
                        foreach (var (key, value) in field.Values)
                        {
                            if (string.IsNullOrEmpty(key) || value == null || overrides.Count >= MaxLeaves * 2)
                                throw new InvalidDataException($"「{path}」のメッセージごとの値を確認してください。");
                            overrides.TryAdd(path + "." + key, value);
                        }
                    WalkNested(field, Nested(field, path), path + ".", row, depth + 1, conditions, header, repeats);
                    continue;
                }
                if (field.Kind == "Repeat")
                {
                    ExpandRepeat(field, path, prefix, row, depth, conditions, header, repeats, prior, selectors, usedLengths, counters);
                    continue;
                }
                if (!string.IsNullOrEmpty(field.Structure) || field.Kind switch {
                    "UInt" => field.Bits is < 1 or > MessageCodec.MaxIntegerBits || field.Bytes != 0 || variable,
                    "Padding" => field.LittleEndian || field.Bytes != 0 || variable || terminated ||
                        field.AlignmentBytes is not (>= 1 and <= Format.MaxMessageBytes) || field.Default is not null,
                    "Text" or "Hex" => field.LittleEndian || (terminated
                        ? field.Bytes != 0 || variable
                        : variable
                        ? field.Bytes != 0 || !prior.TryGetValue(field.LengthFrom, out var length) ||
                            length.EnumType is not null || selectors.Contains(field.LengthFrom) ||
                            counters.Contains(field.LengthFrom) || !usedLengths.Add(field.LengthFrom) ||
                            (length.WhenField ?? "") != (field.WhenField ?? "") ||
                            (length.WhenEquals ?? "") != (field.WhenEquals ?? "")
                        : field.Bytes is < 1 or > Format.MaxMessageBytes),
                    _ => true
                }) throw new InvalidDataException($"フィールド「{path}」の型・幅・長さ参照を確認してください。");
                long? maxBytes = (variable || terminated)
                    ? VariableMaxBytes(field, variable ? prior[field.LengthFrom] : null, path) : null;
                long? minBytes = variable && MessageCodec.HasNumericRange(prior[field.LengthFrom])
                    ? (long)MessageCodec.NumericBounds(prior[field.LengthFrom]).Min : field.MinBytes;
                if (terminated) _ = Terminator(field);
                bool size = field.Role == "Size";
                if (field.Identify && (field.Kind != "UInt" || size || conditions.Length != 0 || repeats.Length != 0))
                    throw new InvalidDataException($"「{path}」の識別には、常に送る固定値の数値項目を使ってください。");
                if (size && (field.SizeUnit is not (0 or 1 or 2 or 4) || !string.IsNullOrEmpty(field.Default)))
                    throw new InvalidDataException($"「{path}」のメッセージサイズは 1・2・4 バイト単位で、初期値は持てません（送信時に自動で入ります）。");
                // 自動で入るメッセージサイズは、長さ・分岐・回数の判定には使わせない。
                var inputField = ApplyRange(field, path, members);
                if (field.Kind == "UInt" && !size) prior.Add(field.Name, inputField);
                string initial = CheckDefault(inputField, path, maxBytes, minBytes);
                // 埋め込み先で値を決めていれば、共通型の初期値より優先する。
                if (overrides.TryGetValue(path, out string given))
                {
                    if (size || field.Kind == "Padding") throw new InvalidDataException($"「{path}」は自動で入るため、メッセージごとの値を指定できません。");
                    usedOverrides.Add(path);
                    initial = given.Length == 0 ? initial : CheckDefault(new MessageField { Name = field.Name, Kind = field.Kind, Bits = field.Bits,
                        Bytes = field.Bytes, LengthFrom = field.LengthFrom, TerminatorHex = field.TerminatorHex,
                        MinBytes = minBytes, MinValue = inputField.MinValue, MaxValue = inputField.MaxValue,
                        EnumValues = members, Default = given }, path, maxBytes, minBytes);
                }
                if (members is not null && initial is not null)
                    initial = MessageCodec.Integer(inputField, initial).ToString(CultureInfo.InvariantCulture);
                if (field.Identify && !format.IsStructure && string.IsNullOrWhiteSpace(initial))
                    throw new InvalidDataException($"識別に使用する項目「{path}」の固定値を入力してください。");
                AddLeaf(new MessageField { Name = path, Kind = field.Kind, Bits = field.Bits, Bytes = field.Bytes,
                    LengthFrom = variable ? prefix + field.LengthFrom : null, MinBytes = minBytes,
                    MinValue = inputField.MinValue, MaxValue = inputField.MaxValue, EnumType = field.EnumType, EnumValues = members,
                    MaxBytes = maxBytes, TerminatorHex = field.TerminatorHex, AlignmentBytes = field.AlignmentBytes,
                    LittleEndian = field.LittleEndian,
                    Conditions = conditions, Repeats = repeats, Names = field.Names,
                    // 役割のある項目は、通信マップの一覧と識別に使うヘッダとして扱う。
                    IsHeader = header || field.Identify || !string.IsNullOrEmpty(field.Role), Identify = field.Identify,
                    Role = string.IsNullOrEmpty(field.Role) ? null : field.Role, SizeBody = size && field.SizeBody,
                    SizeUnit = size ? Math.Max(1, field.SizeUnit) : 0, Default = initial }, row);
            }
            active.Remove(definition.Name);
        }

        void AddLeaf(MessageField leaf, int row)
        {
            if (result.Fields.Count >= MaxLeaves)
                throw new InvalidDataException($"展開後の項目は最大 {MaxLeaves} 件です。");
            if (!leavesByPath.TryAdd(leaf.Name, leaf))
                throw new InvalidDataException($"「{format.Name}」の展開後に同じ名前「{leaf.Name}」の項目があります。");
            result.Fields.Add(leaf);
            rows.Add(row);
        }

        // 繰り返しは最大回数まで要素を展開し、回数を数値項目で決めるときは「回数 > 要素番号」の条件を付ける。
        void ExpandRepeat(MessageField field, string path, string prefix, int row, int depth,
            (string Field, string EqualsValue)[] conditions, bool header, (string Field, int Index)[] repeats,
            Dictionary<string, MessageField> prior, HashSet<string> selectors, HashSet<string> usedLengths, HashSet<string> counters)
        {
            bool counted = !string.IsNullOrEmpty(field.CountFrom);
            if (field.Bytes != 0 || !string.IsNullOrEmpty(field.LengthFrom) || !string.IsNullOrEmpty(field.Default) ||
                (counted ? field.Count != 0 || field.MaxCount is < 1 or > MaxRepeat : field.Count is < 1 or > MaxFixedRepeat || field.MaxCount != 0))
                throw new InvalidDataException($"「{path}」の固定回数は 1～{MaxFixedRepeat}、数値項目で回数を指定する場合の最大回数は 1～{MaxRepeat} です。");
            MessageField counter = null;
            if (counted && (!prior.TryGetValue(field.CountFrom, out counter) || counter.Kind != "UInt" || counter.EnumType is not null || selectors.Contains(field.CountFrom) ||
                usedLengths.Contains(field.CountFrom) || !counters.Add(field.CountFrom) ||
                (counter.WhenField ?? "") != (field.WhenField ?? "") || (counter.WhenEquals ?? "") != (field.WhenEquals ?? "")))
                throw new InvalidDataException($"「{path}」の回数には、同じ構造内の先行する数値項目を1つの繰り返しにだけ指定してください。");
            bool embedded = !string.IsNullOrEmpty(field.Structure);
            if (!embedded && (field.Bits is < 1 or > MessageCodec.MaxIntegerBits))
                throw new InvalidDataException($"「{path}」の要素は共通型か、1～{MessageCodec.MaxIntegerBits} ビットの数値にしてください。");
            if (embedded && (field.Bits != 8 || field.LittleEndian))
                throw new InvalidDataException($"「{path}」の要素の幅・LEは共通型の項目で設定してください。");
            int count = counted ? field.MaxCount : field.Count;
            string countPath = counted ? prefix + field.CountFrom : null;
            // 回数の項目には上限を持たせ、範囲外の値で要素の位置がずれないようにする。
            if (counted)
            {
                leavesByPath[countPath].RepeatLimit = count;
            }
            var nested = embedded ? Nested(field, path) : null;
            for (int index = 0; index < count; index++)
            {
                string item = $"{path}[{index}]";
                (string Field, int Index)[] itemRepeats = counted ? [.. repeats, (countPath, index)] : repeats;
                if (embedded)
                {
                    WalkNested(field, nested, item + ".", row, depth + 1, conditions, header, itemRepeats);
                    continue;
                }
                var element = ApplyRange(new MessageField { Name = item, Kind = "UInt", Bits = field.Bits, LittleEndian = field.LittleEndian,
                    Conditions = conditions, Repeats = itemRepeats, Names = field.Names, IsHeader = header }, item, null);
                element.Conditions = conditions;
                element.Repeats = itemRepeats;
                element.Names = field.Names;
                element.IsHeader = header;
                element.LittleEndian = field.LittleEndian;
                AddLeaf(element, row);
            }
        }

        Walk(format, "", 0, 0, [], false, []);
        var lengths = result.Fields.Select(field => field.LengthFrom).OfType<string>().ToHashSet(StringComparer.Ordinal);
        if (result.Fields.FirstOrDefault(field => field.Identify && (lengths.Contains(field.Name) || field.RepeatLimit > 0)) is { } bad)
            throw new InvalidDataException($"「{bad.Name}」は可変長や繰り返しの数なので、識別の固定値には使えません。");
        string unused = overrides.Keys.FirstOrDefault(key => !usedOverrides.Contains(key));
        if (unused != null)
            throw new InvalidDataException($"メッセージごとの値「{unused}」に当たる項目が、埋め込んだ共通型にありません。");
        // メッセージサイズが数え始める位置を決める。ヘッダを含めないときは、その項目を含む最上位の項目より後ろから数える。
        int rowEnd = rows.Count;
        for (int i = rowEnd - 1; i >= 0; i--)
        {
            if (i + 1 < rows.Count && rows[i + 1] != rows[i]) rowEnd = i + 1;
            var leaf = result.Fields[i];
            if (leaf.Role == "Size") leaf.SizeStart = leaf.SizeBody ? rowEnd : 0;
        }
        return new(result, rows.ToArray());
    }

    private IReadOnlyDictionary<string, BigInteger> FieldEnum(MessageField field, string path)
    {
        if (field.Kind != "UInt" || field.Role == "Size" || !definitions.TryGetValue(field.EnumType, out var type) || !type.IsEnum)
            throw new InvalidDataException($"「{path}」の列挙型参照を確認してください。列挙型は通常の数値項目に指定できます。");
        var members = EnumMembers(type);
        if (members.Values.Any(value => value.GetBitLength() > field.Bits))
            throw new InvalidDataException($"列挙型「{type.Name}」の値が「{path}」の {field.Bits} ビットに収まりません。");
        return members;
    }

    private IReadOnlyDictionary<string, BigInteger> EnumMembers(MessageFormat type)
    {
        if (enumValues.TryGetValue(type.Name, out var cached)) return cached;
        ProtocolNames.Validate(type.Names, type.Name);
        if (!type.IsStructure || type.MaxWireBytes.HasValue || type.Fields is not { Count: >= 1 and <= 48 })
            throw new InvalidDataException($"列挙型「{type.Name}」の項目は1～48件必要です。");
        var members = new Dictionary<string, BigInteger>(StringComparer.Ordinal);
        var usedNumbers = new HashSet<BigInteger>();
        foreach (var member in type.Fields)
        {
            if (member is null || member.Kind != "UInt" || !IsEnumMemberName(member.Name) ||
                member.EnumType is not null || member.Ranges is not null || member.IsHeader || member.LittleEndian || member.Bytes != 0 ||
                member.AlignmentBytes.HasValue || member.TerminatorHex is not null || member.MinBytes.HasValue || member.MaxBytes.HasValue ||
                member.LengthFrom is { Length: > 0 } || member.Structure is { Length: > 0 } ||
                member.WhenField is { Length: > 0 } || member.WhenEquals is { Length: > 0 } || member.CountFrom is { Length: > 0 } ||
                member.Count != 0 || member.MaxCount != 0 || member.Role is { Length: > 0 } || member.SizeBody ||
                member.SizeUnit != 0 || member.Values is not null || MessageCodec.HasNumericRange(member))
                throw new InvalidDataException($"列挙型「{type.Name}」の項目「{member?.Name}」は名前と符号なし整数値を確認してください。");
            ProtocolNames.Validate(member.Names, $"{type.Name}.{member.Name}");
            // A member is width-independent until a wire field references it.
            BigInteger value = MessageCodec.Integer(new MessageField { Name = member.Name, Bits = MessageCodec.MaxIntegerBits }, member.Default);
            if (!members.TryAdd(member.Name, value) || !usedNumbers.Add(value))
                throw new InvalidDataException($"列挙型「{type.Name}」のメンバー「{member.Name}」の名前または値が重複しています。");
        }
        enumValues[type.Name] = members;
        return members;
    }

    internal static bool IsEnumMemberName(string name) =>
        IsName(name) && (name[0] == '_' || char.IsLetter(name[0])) &&
        name.All(c => c == '_' || char.IsLetterOrDigit(c));

    private static MessageField BoundEnumField(MessageField field, IReadOnlyDictionary<string, BigInteger> members) => new()
    {
        Name = field.Name, Kind = field.Kind, Bits = field.Bits, EnumType = field.EnumType, EnumValues = members,
        MinValue = field.MinValue, MaxValue = field.MaxValue, Default = field.Default, WhenField = field.WhenField, WhenEquals = field.WhenEquals
    };

    private MessageFormat Nested(MessageField field, string path)
    {
        if (string.IsNullOrEmpty(field.Structure) || !definitions.TryGetValue(field.Structure, out var nested) || (!nested.IsStructure || nested.IsEnum))
            throw new InvalidDataException($"「{path}」の参照先に登録済みの共通構造を指定してください。");
        return nested;
    }

    /// <summary>
    /// 初期値が項目に収まるかを確かめる。文字列は固定長より短ければ空白で、バイト列は 00 で埋めて使うため、短い値も受け付ける。
    /// </summary>
    internal static long LegacyMaxBytes(MessageField length) =>
        Math.Max(1, Math.Min(Format.MaxMessageBytes, UnsignedCapacity(length.Bits)));

    internal static long VariableMaxBytes(MessageField field, MessageField length, string path)
    {
        if (length is not null && MessageCodec.HasNumericRange(length))
        {
            // 数値項目側に移した値域を唯一の設定とする。実装のフレーム上限は別に適用する。
            if (string.IsNullOrWhiteSpace(length.MinValue) || string.IsNullOrWhiteSpace(length.MaxValue))
                throw new InvalidDataException($"長さ項目「{length.Name}」の最小値と最大値は必須です。");
            var bounds = MessageCodec.NumericBounds(length);
            if (bounds.Min > Format.MaxConfiguredMessageBytes)
                throw new InvalidDataException($"長さ項目「{length.Name}」の最小値が扱える最大バイト数を超えています。");
            return (long)BigInteger.Min(bounds.Max, Format.MaxConfiguredMessageBytes);
        }
        if (length is null && !field.MaxBytes.HasValue)
            throw new InvalidDataException($"終端付き項目「{path}」には最大バイト数が必要です。");
        long max = field.MaxBytes ?? LegacyMaxBytes(length);
        long min = field.MinBytes ?? 0;
        if (min < 0 || max < min || max > Format.MaxConfiguredMessageBytes)
            throw new InvalidDataException($"可変長項目「{path}」の最小・最大バイト数を 0～{Format.MaxConfiguredMessageBytes:N0} の範囲で指定してください。");
        if (length is not null && max > UnsignedCapacity(length.Bits))
            throw new InvalidDataException($"可変長項目「{path}」の最大 {max:N0} バイトは、長さ項目「{length.Name}」の {length.Bits} ビットに入りません。");
        return max;
    }

    internal static byte[] Terminator(MessageField field)
    {
        string text = field.TerminatorHex;
        if (string.IsNullOrEmpty(text) || text.Length % 2 != 0 ||
            text.Length / 2 > Format.MaxMessageBytes || !text.All(Uri.IsHexDigit))
            throw new InvalidDataException($"「{field.Name}」の終端を1バイト以上の16進数で指定してください。");
        return Convert.FromHexString(text);
    }

    private static long UnsignedCapacity(int bits) => bits >= 63 ? long.MaxValue : (1L << Math.Max(0, bits)) - 1;

    internal static string CheckDefault(MessageField field, string path, long? resolvedMaxBytes = null, long? resolvedMinBytes = null)
    {
        if (string.IsNullOrEmpty(field.Default)) return null;
        string value = field.Default;
        bool variable = field.LengthFrom is not null || field.TerminatorHex is not null;
        long max = variable ? resolvedMaxBytes ?? field.MaxBytes ?? Format.MaxMessageBytes : field.Bytes;
        long min = resolvedMinBytes ?? field.MinBytes ?? 0;
        bool valid = field.Kind switch {
            "UInt" => TryInteger(field, value),
            "Hex" => value.Length % 2 == 0 && value.All(Uri.IsHexDigit) &&
                value.Length / 2 >= min && value.Length / 2 <= max,
            "Text" => !value.Any(char.IsControl) &&
                Format.Utf8.GetByteCount(value) >= min && Format.Utf8.GetByteCount(value) <= max,
            _ => false
        };
        if (!valid) throw new InvalidDataException($"「{path}」の初期値が項目の種類・大きさに合いません。");
        if (field.TerminatorHex is not null)
        {
            var payload = field.Kind == "Hex" ? Convert.FromHexString(value) : Format.Utf8.GetBytes(value);
            MessageCodec.CheckTerminatorPayload(field, payload, Terminator(field));
        }
        return value;
    }

    private static bool TryInteger(MessageField field, string value)
    {
        try { _ = MessageCodec.Integer(field, value); return true; }
        catch (InvalidDataException) { return false; }
    }

    internal static bool IsName(string value) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= 40 && value == value.Trim() && !value.Any(char.IsControl);
}
