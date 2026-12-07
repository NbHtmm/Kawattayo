using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;

namespace TrafficLab;

internal sealed class MessageCodec
{
    internal const int MaxIntegerBits = 1200 * 8;
    private const long MaxLayoutChecks = 64L * 1024 * 1024;
    private readonly long maxWireBytes;
    private readonly int maxBufferedBytes;
    private readonly bool explicitWireLimit;
    private readonly MessageField[] fields;
    private readonly MessageField[] sizeFields;
    private readonly Dictionary<string, MessageField> byName = new(StringComparer.Ordinal);
    private readonly Dictionary<string, MessageField> lengthTargets = new(StringComparer.Ordinal);
    private readonly HashSet<string> selectorNames = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> order = new(StringComparer.Ordinal);
    private readonly Dictionary<string, byte[]> terminators = new(StringComparer.Ordinal);

    internal IReadOnlyList<MessageField> Fields => fields;

    /// <summary>バイト列・文字列が、バイト境界の途中（前の項目の残りのビットの直後）から始まる並びを含むか。</summary>
    internal bool UnalignedBytes { get; private set; }

    public MessageCodec(MessageFormat format, bool allowPartialByteForPreview = false)
    {
        if (format.Fields is not { Count: >= 1 and <= FormatSchema.MaxLeaves })
            throw new InvalidDataException($"形式「{format.Name}」の展開後のフィールドは 1～{FormatSchema.MaxLeaves} 件です。");
        explicitWireLimit = format.MaxWireBytes.HasValue;
        maxWireBytes = format.MaxWireBytes ?? Format.MaxMessageBytes;
        if (maxWireBytes is < 1 or > Format.MaxConfiguredMessageBytes)
            throw new InvalidDataException($"最大メッセージサイズは 1～{Format.MaxConfiguredMessageBytes} バイトで指定してください。");
        maxBufferedBytes = (int)Math.Min(maxWireBytes, Format.MaxMessageBytes);
        fields = format.Fields.ToArray();
        foreach (var f in fields)
        {
            if (f == null || string.IsNullOrWhiteSpace(f.Name) || f.Name.Length > FormatSchema.MaxPathLength ||
                f.Name.Any(char.IsControl) || byName.ContainsKey(f.Name) || !string.IsNullOrEmpty(f.Structure)) throw Invalid(f);
            // 繰り返しの条件は、先行する上限付きの数値項目（回数）だけを参照できる。
            if ((f.RepeatLimit > 0 && f.Kind != "UInt") || (f.Repeats ?? []).Any(r => r.Index < 0 ||
                !byName.TryGetValue(r.Field, out var counter) || counter.RepeatLimit <= r.Index))
                throw Invalid(f);
            if (f.Kind == "Padding")
            {
                if (f.AlignmentBytes is not (>= 1 and <= Format.MaxMessageBytes) || f.Bytes != 0 || f.LittleEndian ||
                    f.LengthFrom is not null || f.TerminatorHex is not null || f.MinBytes.HasValue || f.MaxBytes.HasValue ||
                    f.Default is not null) throw Invalid(f);
            }
            else if (f.Kind == "UInt")
            {
                if (f.AlignmentBytes.HasValue || f.TerminatorHex is not null || f.MinBytes.HasValue || f.MaxBytes.HasValue ||
                    f.Bits is < 1 or > MaxIntegerBits || f.Bytes != 0 || !string.IsNullOrEmpty(f.LengthFrom) ||
                    (f.LittleEndian && (f.Bits & 7) != 0)) throw Invalid(f);
            }
            else
            {
                if (f.Kind is not ("Hex" or "Text") || f.LittleEndian || f.AlignmentBytes.HasValue) throw Invalid(f);
                if (f.TerminatorHex is not null)
                {
                    if (f.Bytes != 0 || f.LengthFrom is not null) throw Invalid(f);
                    _ = FormatSchema.VariableMaxBytes(f, null, f.Name);
                    terminators.Add(f.Name, FormatSchema.Terminator(f));
                }
                else if (!string.IsNullOrEmpty(f.LengthFrom))
                {
                    if (f.Bytes != 0 || !byName.TryGetValue(f.LengthFrom, out var length) || length.Kind != "UInt" ||
                        !lengthTargets.TryAdd(f.LengthFrom, f)) throw Invalid(f);
                    _ = FormatSchema.VariableMaxBytes(f, length, f.Name);
                }
                else if (f.Bytes is < 1 or > Format.MaxMessageBytes || f.MinBytes.HasValue || f.MaxBytes.HasValue) throw Invalid(f);
            }
            // メッセージサイズは、1・2・4 バイト単位の数値で、数え始める位置が項目の範囲にあること。
            if (f.SizeStart >= 0 && (f.Kind != "UInt" || f.SizeUnit is not (1 or 2 or 4) || f.SizeStart > fields.Length)) throw Invalid(f);
            if (HasNumericRange(f))
            {
                if (f.Kind != "UInt") throw Invalid(f);
                _ = NumericBounds(f);
            }
            order.Add(f.Name, byName.Count);
            byName.Add(f.Name, f);
        }
        if (fields.Any(f => f.SizeStart >= 0 && (lengthTargets.ContainsKey(f.Name) || f.RepeatLimit > 0)))
            throw new InvalidDataException("自動で入るメッセージサイズは、長さや繰り返しの回数に使えません。");
        sizeFields = fields.Where(f => f.SizeStart >= 0).ToArray();
        ValidateLayouts(format.Name, allowPartialByteForPreview);
    }

    // 条件値の全通りを検査する。列挙の予算を超えるときは、全レイアウトに共通の上限と境界から判定する。
    private void ValidateLayouts(string name, bool partial)
    {
        Dictionary<string, HashSet<string>> choices = new(StringComparer.Ordinal);
        foreach (var f in fields)
            foreach (var (key, value) in f.Conditions)
            {
                if (!byName.TryGetValue(key, out var selector) || selector.Kind != "UInt" || lengthTargets.ContainsKey(key) ||
                    selector.SizeStart >= 0)
                    throw Invalid(f);
                if (!choices.TryGetValue(key, out var set)) choices.Add(key, set = new(StringComparer.Ordinal));
                _ = Integer(selector, value);
                set.Add(value);
            }
        var counters = fields.Where(f => f.RepeatLimit > 0).ToArray();
        if (counters.Any(f => lengthTargets.ContainsKey(f.Name) || choices.ContainsKey(f.Name)))
            throw new InvalidDataException("繰り返しの回数に使う項目は、長さや分岐の判定に使えません。");
        selectorNames.UnionWith(choices.Keys);
        selectorNames.UnionWith(counters.Select(f => f.Name));
        // 先に候補の個数だけ積算し、総当たりしない場合は候補値の配列を作らない。
        var dimensionCounts = choices.Select(pair => SelectorValueCount(byName[pair.Key], pair.Value.Count))
            .Concat(counters.Select(f => ReachableCounterLimit(f) - ReachableCounterMinimum(f) + 1));
        long combinations = 1;
        foreach (int dimensionCount in dimensionCounts)
        {
            combinations *= dimensionCount;
            // 上限だけでは判定できない並びは、全通りの確認にかかる時間を制限する。
            if (combinations > 4096)
            {
                if (TryValidateLayoutBounds(partial))
                {
                    return;
                }

                throw new InvalidDataException($"形式「{name}」は、条件によって変わる配置を検証しきれません（総当たりは最大4096通り）。"
                    + "分岐・可変回数を減らすか、条件付きの項目をバイト単位にそろえてください。");
            }
        }
        // 組み合わせが少なくても、項目が大きい定義は安全性を上限からまとめて確認する。
        if (combinations * fields.Length > MaxLayoutChecks)
        {
            if (TryValidateLayoutBounds(partial))
            {
                return;
            }

            throw new InvalidDataException($"形式「{name}」は展開後 {fields.Length} 項目 × {combinations} 通りの条件で、"
                + "検証できる量を超えました。固定回数にするか、分岐・可変回数を減らしてください。");
        }
        var dimensions = choices.Select(pair => (pair.Key, Values:
            SelectorValueCount(byName[pair.Key], pair.Value.Count) == pair.Value.Count
                ? pair.Value.ToArray() : pair.Value.Append("").ToArray()))
            // 回数は、カウンタの型・値域と繰り返しの上限を同時に満たすものだけを候補にする。
            .Concat(counters.Select(f => (f.Name, Values: Enumerable.Range(ReachableCounterMinimum(f),
                ReachableCounterLimit(f) - ReachableCounterMinimum(f) + 1)
                .Select(n => n.ToString(CultureInfo.InvariantCulture)).ToArray()))).ToArray();
        var selected = new Dictionary<string, string>(StringComparer.Ordinal);
        // サイズ欄が数え始める位置を各レイアウトで再利用する。回数が多い場合も1欄ごとに全項目を走査しない。
        var fixedBefore = sizeFields.Length == 0 ? null : new long[fields.Length + 1];
        // 上限を明示した新しい定義では、固定部分だけでなく、可変長が最大のときに必要な幅も調べる。
        var variableBefore = fixedBefore is not null && explicitWireLimit ? new long[fields.Length + 1] : null;
        void Check(int index)
        {
            if (index < dimensions.Length)
            {
                var (key, values) = dimensions[index];
                foreach (string value in values) { selected[key] = value; Check(index + 1); }
                return;
            }
            long bits = 0, variableBytes = 0;
            for (int i = 0; i < fields.Length; i++)
            {
                if (fixedBefore is not null) fixedBefore[i] = bits;
                if (variableBefore is not null) variableBefore[i] = variableBytes;
                var field = fields[i];
                if (!Active(field, selected)) continue;
                if (field.Kind == "Padding")
                {
                    int padding = PaddingBits(field, bits);
                    if (variableBefore is not null && variableBytes != 0)
                        variableBytes += field.AlignmentBytes.Value - 1L - padding / 8;
                    bits += padding;
                    if (bits > maxWireBytes * 8) throw Invalid(field);
                    continue;
                }
                long minimum = field.MinBytes ?? 0;
                int delimiter = terminators.TryGetValue(field.Name, out var ending) ? ending.Length : 0;
                if (variableBefore is not null && (field.LengthFrom is not null || delimiter != 0))
                    variableBytes += (field.MaxBytes ?? FormatSchema.VariableMaxBytes(field, byName[field.LengthFrom], field.Name)) - minimum;
                // 下位バイトから送る数値だけは、バイトの並びを入れ替えるためバイト境界から始める。
                if (field.Kind == "UInt" && field.LittleEndian && (bits & 7) != 0)
                    throw new InvalidDataException($"フィールド「{field.Name}」は LE（下位バイトから送る）のため、バイト境界から始めてください。");
                // バイト列・文字列は、前の項目の残りのビットの直後から詰めて送れる。
                if (field.Kind != "UInt" && (bits & 7) != 0) UnalignedBytes = true;
                bits += field.Kind == "UInt" ? field.Bits : (field.Bytes + minimum + delimiter) * 8;
                if (bits > maxWireBytes * 8)
                    throw new InvalidDataException($"形式「{name}」は各条件で固定部分が1～{maxWireBytes}バイトになるようにしてください。");
            }
            // 半端なビットで終わる形は、大きさの範囲とは別の理由なので、そろえ方が分かるように伝える。
            if (!partial && (bits & 7) != 0)
                throw new InvalidDataException($"形式「{name}」はバイトの区切りで終わっていません（あと {8 - (bits & 7)} ビット）。予備の項目を入れて、バイト境界にそろえてください。");
            if (bits < 1)
                throw new InvalidDataException($"形式「{name}」は各条件で固定部分が1～{Format.MaxMessageBytes}バイトになるようにしてください。");

            if (fixedBefore is null) return;
            fixedBefore[^1] = bits;
            if (variableBefore is not null) variableBefore[^1] = variableBytes;
            foreach (var size in sizeFields)
            {
                if (!Active(size, selected)) continue;
                long bytes = (bits - fixedBefore[size.SizeStart] + 7) / 8;
                CheckSizeWidth(size, bytes);
                if (variableBefore is not null)
                {
                    long countedVariable = variableBytes - variableBefore[size.SizeStart];
                    long remainingBytes = maxWireBytes - (bits + 7) / 8;
                    long largest = bytes + Math.Min(countedVariable, remainingBytes);
                    // 単位で割り切れない値は送れない。割り切れる最大値を検査する。
                    CheckSizeWidth(size, largest - largest % size.SizeUnit);
                }
            }
        }
        Check(0);
    }

    /// @brief 条件が付く項目の有無にかかわらず、境界とサイズが有効なら総当たりを省く。
    private bool TryValidateLayoutBounds(bool partial)
    {
        // Dynamic placement requires checking each reachable layout, not grouping it as fixed-width.
        if (fields.Any(f => f.Kind == "Padding")) return false;
        long possibleBits = 0, requiredBits = 0;
        bool unaligned = false;
        for (int start = 0; start < fields.Length;)
        {
            var first = fields[start];
            bool optional = first.Conditions.Length != 0 || (first.Repeats?.Length ?? 0) != 0;
            // 同じ条件で出入りする連続項目を一組にする。3 + 5 ビットなどの構造体も組全体が1バイトなら扱える。
            var group = MeasureBoundsGroup(start, requiredBits);
            // 条件の有無で後続のビット位置がずれるか、LEが途中から始まる疑いがあれば正確な列挙に任せる。
            if (group.InvalidLittleEndian || (optional && (group.Bits & 7) != 0))
            {
                return false;
            }

            unaligned |= group.UnalignedBytes;
            possibleBits += group.Bits;
            requiredBits += optional ? 0 : group.Bits;
            start = group.Next;
        }

        // 固定部分が空の並び、末尾の端数、またはサイズ超過の可能性が残る場合は省かない。
        if (requiredBits == 0 || (!partial && (requiredBits & 7) != 0) ||
            possibleBits > maxWireBytes * 8 || !SizeFieldsFitUpperBounds())
        {
            return false;
        }

        UnalignedBytes = unaligned;
        return true;
    }

    /// @brief 同時に送る連続区間の幅と、その区間が現れたときの境界を確かめる。
    private (int Next, long Bits, bool InvalidLittleEndian, bool UnalignedBytes) MeasureBoundsGroup(int start, long requiredBits)
    {
        var first = fields[start];
        long bits = 0;
        bool invalidLittleEndian = false, unalignedBytes = false;
        int next = start;
        do
        {
            var field = fields[next++];
            bool midByte = ((requiredBits + bits) & 7) != 0;
            invalidLittleEndian |= midByte && field.LittleEndian;
            unalignedBytes |= midByte && field.Kind != "UInt";
            bits += FixedWidth(field);
        }
        while (next < fields.Length && first.Conditions.AsSpan().SequenceEqual(fields[next].Conditions) &&
            (first.Repeats ?? []).AsSpan().SequenceEqual(fields[next].Repeats ?? []));

        return (next, bits, invalidLittleEndian, unalignedBytes);
    }

    /// @brief 条件付きの項目も含めた上界で、サイズ欄の幅が足りるかを確かめる。
    private bool SizeFieldsFitUpperBounds()
    {
        // サイズ欄がなければ、数える範囲ごとの集計は不要。
        if (sizeFields.Length == 0)
        {
            return true;
        }

        var suffixBytes = new long[fields.Length + 1];
        long fixedBits = 0, variableBytes = 0;
        for (int i = fields.Length - 1; i >= 0; i--)
        {
            var field = fields[i];
            fixedBits += FixedWidth(field);
            // 上限を指定した定義では、固定部分だけでなく実際に収まる可変長部分も含める。
            if (explicitWireLimit && (!string.IsNullOrEmpty(field.LengthFrom) || terminators.ContainsKey(field.Name)))
            {
                variableBytes += (field.MaxBytes ?? FormatSchema.VariableMaxBytes(field, byName[field.LengthFrom], field.Name))
                    - (field.MinBytes ?? 0);
            }

            suffixBytes[i] = Math.Min(maxWireBytes, (fixedBits + 7) / 8 + variableBytes);
        }

        foreach (var size in sizeFields)
        {
            // 上界でも幅に収まることを確認する。収まらない場合も、列挙すれば有効と分かることがある。
            if (RequiredSizeBits(size, suffixBytes[size.SizeStart]) > size.Bits)
            {
                return false;
            }
        }

        return true;
    }

    private long FixedWidth(MessageField field) =>
        field.Kind == "UInt" ? field.Bits :
            (field.Bytes + (field.MinBytes ?? 0) + (terminators.GetValueOrDefault(field.Name)?.Length ?? 0)) * 8L;

    // 明示された選択値だけで型の範囲を使い切らない場合は「どれにも当てはまらない」を足す。
    private static int SelectorValueCount(MessageField selector, int count)
    {
        if (!HasNumericRange(selector))
            return selector.Bits < 31 && (1 << selector.Bits) == count ? count : count + 1;
        var (min, max) = NumericBounds(selector);
        return max - min + 1 == count ? count : count + 1;
    }

    private static int ReachableCounterMinimum(MessageField counter)
    {
        if (!HasNumericRange(counter)) return 0;
        var bounds = NumericBounds(counter);
        if (bounds.Min > counter.RepeatLimit)
            throw new InvalidDataException($"繰り返しの回数「{counter.Name}」の最小値が最大回数を超えています。");
        return (int)bounds.Min;
    }

    private static int ReachableCounterLimit(MessageField counter)
    {
        int limit = counter.Bits < 31 ? Math.Min(counter.RepeatLimit, (1 << counter.Bits) - 1) : counter.RepeatLimit;
        return HasNumericRange(counter) ? (int)BigInteger.Min(limit, NumericBounds(counter).Max) : limit;
    }

    private static bool Active(MessageField field, Dictionary<string, string> selectors)
    {
        foreach (var (key, value) in field.Conditions)
            if (!selectors.TryGetValue(key, out string actual) || actual != value) return false;
        foreach (var (key, index) in field.Repeats ?? [])
            if (!selectors.TryGetValue(key, out string actual) ||
                !int.TryParse(actual, NumberStyles.None, CultureInfo.InvariantCulture, out int count) || count <= index) return false;
        return true;
    }

    private MessageField[] ActiveFields(Dictionary<string, string> values) => ActiveFields(values, tolerant: false);

    /// <summary>
    /// 値に応じて送受信する項目を返す。tolerant では、分岐・回数の値が不正でも例外にせず、その値に依存する項目を外す
    /// （お試し入力の欄を作るため）。
    /// </summary>
    internal MessageField[] ActiveFields(Dictionary<string, string> values, bool tolerant)
    {
        if (selectorNames.Count == 0) return fields;
        var selectors = new Dictionary<string, string>(StringComparer.Ordinal);
        var result = new List<MessageField>(fields.Length);
        foreach (var field in fields)
        {
            if (!Active(field, selectors)) continue;
            result.Add(field);
            if (!selectorNames.Contains(field.Name)) continue;
            try { selectors.Add(field.Name, Selector(field, values.GetValueOrDefault(field.Name)).ToString(CultureInfo.InvariantCulture)); }
            catch (InvalidDataException) when (tolerant) { }
        }
        return result.ToArray();
    }

    private static BigInteger Selector(MessageField field, string text)
    {
        var n = Integer(field, text);
        if (field.RepeatLimit > 0 && n > field.RepeatLimit)
            throw new InvalidDataException($"フィールド「{field.Name}」は繰り返しの回数です。0～{field.RepeatLimit} を指定してください。");
        return n;
    }

    private static InvalidDataException Invalid(MessageField f) =>
        new($"フィールド「{f?.Name}」の名前・型・幅・長さ参照を確認してください。");

    internal static BigInteger Integer(MessageField f, string text) => CheckNumericValue(f, ReadUnsigned(f, text));

    internal static bool HasNumericRange(MessageField f) => f.MinValue is not null || f.MaxValue is not null;

    /// @brief ビット幅とは別の値域を読み取る。片側を省略した通常の数値は、型の端まで許容する。
    internal static (BigInteger Min, BigInteger Max) NumericBounds(MessageField field)
    {
        try
        {
            BigInteger min = field.MinValue is null ? BigInteger.Zero : ReadUnsigned(field, field.MinValue);
            BigInteger max = field.MaxValue is null ? (BigInteger.One << field.Bits) - 1 : ReadUnsigned(field, field.MaxValue);
            if (min <= max) return (min, max);
        }
        catch (InvalidDataException) { }
        throw new InvalidDataException($"数値項目「{field.Name}」の値域を確認してください。最小・最大は {field.Bits} ビットで表せる範囲とし、最小値は最大値以下にしてください。");
    }

    private static BigInteger CheckNumericValue(MessageField field, BigInteger value)
    {
        if (!HasNumericRange(field)) return value;
        var (min, max) = NumericBounds(field);
        if (value < min || value > max)
            throw new InvalidDataException($"数値項目「{field.Name}」の値が、設定された値域 {min}～{max} の外です。");
        return value;
    }

    private static BigInteger ReadUnsigned(MessageField f, string text)
    {
        if (string.IsNullOrEmpty(text) || text.Length > MaxIntegerBits + 2) throw Invalid(f);
        if (f.EnumValues is not null && f.EnumValues.TryGetValue(text, out var member) && member.GetBitLength() <= f.Bits)
            return member;
        bool hex = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
        // A leading zero makes hex parsing unsigned even when the high digit is 8–F.
        string digits = hex && text.Length > 2 ? "0" + text[2..] : text;
        if ((hex && text.Length == 2) || !BigInteger.TryParse(digits,
            hex ? NumberStyles.AllowHexSpecifier : NumberStyles.None, CultureInfo.InvariantCulture, out var n) ||
            n.Sign < 0 || n.GetBitLength() > f.Bits)
            throw new InvalidDataException($"フィールド「{f.Name}」には {f.Bits} ビット以内の符号なし整数を指定してください。");
        return n;
    }

    // Bit position within a little-endian magnitude, not an offset in the message.
    private static int MagnitudeBit(MessageField f, int wireBit) => f.LittleEndian
        ? (wireBit / 8) * 8 + (7 - wireBit % 8) : f.Bits - 1 - wireBit;

    private static byte[] Bytes(MessageField f, string text)
    {
        if (text == null || (f.Kind == "Hex" ? text.Length > Format.MaxMessageBytes * 2 :
            text.Length > Format.MaxMessageBytes)) throw Invalid(f);
        byte[] bytes;
        try
        {
            if (f.Kind == "Text" && Format.Utf8.GetByteCount(text) > Format.MaxMessageBytes) throw Invalid(f);
            bytes = f.Kind == "Hex" ? Convert.FromHexString(text) : Format.Utf8.GetBytes(text);
        }
        catch (FormatException) { throw Invalid(f); }
        catch (System.Text.EncoderFallbackException) { throw Invalid(f); }
        bool variable = f.LengthFrom is not null || f.TerminatorHex is not null;
        if (bytes.Length > Format.MaxMessageBytes || (!variable && f.Bytes != bytes.Length)) throw Invalid(f);
        if (variable) CheckVariableLength(f, bytes.Length);
        return bytes;
    }

    private static void CheckVariableLength(MessageField field, long bytes)
    {
        long min = field.MinBytes ?? 0;
        if (bytes < min)
            throw new InvalidDataException($"可変長項目「{field.Name}」は最小 {min:N0} バイトですが、{bytes:N0} バイトしかありません。");
        long max = field.MaxBytes ?? Format.MaxMessageBytes;
        if (bytes > max)
            throw new InvalidDataException($"可変長項目「{field.Name}」は最大 {max:N0} バイトですが、{bytes:N0} バイトが指定されています。");
    }

    internal static int PaddingBits(MessageField field, long bits)
    {
        int alignment = field.AlignmentBytes.Value * 8;
        return (int)((alignment - bits % alignment) % alignment);
    }

    // KMP prefix table: delimiter searches remain linear, including repeated prefixes.
    private static int[] TerminatorPrefix(ReadOnlySpan<byte> delimiter)
    {
        var prefix = new int[delimiter.Length];
        for (int i = 1, matched = 0; i < delimiter.Length; i++)
        {
            matched = NextTerminator(delimiter, prefix, matched, delimiter[i]);
            prefix[i] = matched;
        }
        return prefix;
    }

    private static int NextTerminator(ReadOnlySpan<byte> delimiter, ReadOnlySpan<int> prefix, int matched, byte value)
    {
        while (matched != 0 && delimiter[matched] != value) matched = prefix[matched - 1];
        if (delimiter[matched] == value) matched++;
        return matched;
    }

    internal static void CheckTerminatorPayload(MessageField field, ReadOnlySpan<byte> payload, ReadOnlySpan<byte> delimiter)
    {
        int[] prefix = TerminatorPrefix(delimiter);
        int matched = 0;
        foreach (byte value in payload)
        {
            matched = NextTerminator(delimiter, prefix, matched, value);
            if (matched == delimiter.Length)
                throw new InvalidDataException($"「{field.Name}」のデータ内または終端との境界に終端パターンが含まれています。");
        }
        // Reject an earlier delimiter that straddles the end of payload and the appended delimiter.
        for (int i = 0; matched != 0 && i < delimiter.Length - 1; i++)
        {
            matched = NextTerminator(delimiter, prefix, matched, delimiter[i]);
            if (matched == delimiter.Length)
                throw new InvalidDataException($"「{field.Name}」のデータ内または終端との境界に終端パターンが含まれています。");
        }
    }

    public void Normalize(Dictionary<string, string> values, bool allowLength = false)
    {
        foreach (string key in values.Keys.ToArray())
        {
            if (!byName.TryGetValue(key, out var f) || (f.Kind == "Padding" || !allowLength && (lengthTargets.ContainsKey(key) || f.SizeStart >= 0)))
                throw new InvalidDataException($"フィールド「{key}」が存在しないか、自動計算される長さです。");
            values[key] = f.Kind == "UInt" ? Integer(f, values[key]).ToString(CultureInfo.InvariantCulture)
                : f.Kind == "Hex" ? Convert.ToHexString(Bytes(f, values[key])) : Format.Utf8.GetString(Bytes(f, values[key]));
            if (terminators.TryGetValue(key, out var ending)) CheckTerminatorPayload(f, Bytes(f, values[key]), ending);
        }
    }

    /// <summary>送信時に自動で値が入る項目（可変長の長さ、メッセージサイズ）か。</summary>
    internal bool IsAutomatic(string name) =>
        lengthTargets.ContainsKey(name) || (byName.TryGetValue(name, out var field) && (field.SizeStart >= 0 || field.Kind == "Padding"));

    /// <summary>数える範囲のバイト数を格納するには最低何ビット必要かを調べる。</summary>
    private static void CheckSizeWidth(MessageField size, long bytes)
    {
        int requiredBits = RequiredSizeBits(size, bytes);
        if (requiredBits > size.Bits)
            throw new InvalidDataException($"メッセージサイズ「{size.Name}」の範囲は {bytes} バイトです。"
                + $"{size.SizeUnit} バイト単位で表すには {requiredBits} ビット以上が必要ですが、{size.Bits} ビットしかありません。");
    }

    private static int RequiredSizeBits(MessageField size, long bytes)
    {
        ulong units = (ulong)((bytes + size.SizeUnit - 1) / size.SizeUnit);
        return units == 0 ? 0 : BitOperations.Log2(units) + 1;
    }

    /// <summary>項目ごとのビット数を、その項目から末尾までのビット数に置き換える。</summary>
    private static void SumSuffixes(int[] sizes)
    {
        for (int i = sizes.Length - 2; i >= 0; i--) sizes[i] += sizes[i + 1];
    }

    /// <summary>メッセージサイズ欄に入れる値を求める。</summary>
    private static int SizeValue(MessageField size, int bits)
    {
        int bytes = (bits + 7) / 8;
        if (bytes % size.SizeUnit != 0)
            throw new InvalidDataException(
                $"メッセージサイズ「{size.Name}」は {size.SizeUnit} バイト単位ですが、数える範囲が {bytes} バイトです。予備の項目で大きさをそろえてください。");
        CheckSizeWidth(size, bytes);
        return bytes / size.SizeUnit;
    }

    private void CheckBufferedSize(long bytes)
    {
        if (bytes > maxWireBytes)
            throw new InvalidDataException($"メッセージが上限の {maxWireBytes} バイトを超えました。");
        if (bytes > maxBufferedBytes)
            throw new InvalidDataException($"一括変換では最大 {maxBufferedBytes} バイトまで扱えます。");
    }

    /// <summary>プレビューの固定長部分を、初期値の大きな文字列を作る前に確認する。</summary>
    internal void CheckPreviewSize(IEnumerable<MessageField> active)
    {
        long bits = 0;
        foreach (var field in active)
        {
            bits += field.Kind == "Padding" ? PaddingBits(field, bits) : field.Kind == "UInt" ? field.Bits :
                (field.Bytes + (field.MinBytes ?? 0) + (terminators.GetValueOrDefault(field.Name)?.Length ?? 0)) * 8L;
            CheckBufferedSize((bits + 7) / 8);
        }
    }

    public byte[] Encode(Dictionary<string, string> values)
    {
        var prepared = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var active = ActiveFields(values);
        CheckPreviewSize(active);
        var sizes = sizeFields.Length == 0 ? null : new int[fields.Length + 1];
        long totalBits = 0;
        foreach (var f in active)
        {
            int width = f.Bits;
            if (f.Kind == "Padding") width = PaddingBits(f, totalBits);
            else if (f.Kind != "UInt")
            {
                var bytes = Bytes(f, values.GetValueOrDefault(f.Name));
                if (terminators.TryGetValue(f.Name, out var ending))
                {
                    CheckTerminatorPayload(f, bytes, ending);
                    CheckBufferedSize((totalBits + 7) / 8 + bytes.Length + ending.Length);
                    int payloadLength = bytes.Length;
                    Array.Resize(ref bytes, payloadLength + ending.Length);
                    ending.CopyTo(bytes, payloadLength);
                }
                width = bytes.Length * 8;
                prepared.Add(f.Name, bytes);
            }
            totalBits += width;
            CheckBufferedSize((totalBits + 7) / 8);
            if (sizes is not null) sizes[order[f.Name]] = width;
        }
        if (sizes is not null) SumSuffixes(sizes);
        var data = new byte[(int)((totalBits + 7) / 8)];
        Span<byte> magnitude = stackalloc byte[MaxIntegerBits / 8];
        int bits = 0;
        foreach (var f in active)
        {
            if (f.Kind == "Padding")
            {
                bits += PaddingBits(f, bits);
                continue;
            }
            if (f.Kind != "UInt")
            {
                var bytes = prepared[f.Name];
                if ((bits + bytes.Length * 8 + 7) / 8 > data.Length) throw Invalid(f);
                int offset = bits & 7, at = bits / 8;
                if (offset == 0) bytes.CopyTo(data, at);
                // バイト境界の途中から始まるときは、前の項目の残りのビットに続けて詰める。
                else
                    foreach (byte value in bytes)
                    {
                        data[at] |= (byte)(value >> offset);
                        data[++at] |= (byte)(value << (8 - offset));
                    }
                bits += bytes.Length * 8;
                continue;
            }
            BigInteger n = f.SizeStart >= 0 ? SizeValue(f, sizes[f.SizeStart]) : lengthTargets.TryGetValue(f.Name, out var target) ?
                prepared[target.Name].Length : Integer(f, values.GetValueOrDefault(f.Name));
            if (bits + f.Bits > data.Length * 8 || n.GetBitLength() > f.Bits) throw Invalid(f);
            _ = CheckNumericValue(f, n);
            if (!n.TryWriteBytes(magnitude, out int written, isUnsigned: true)) throw Invalid(f);
            for (int i = 0; i < f.Bits; i++, bits++)
            {
                int shift = MagnitudeBit(f, i);
                if (shift / 8 < written && (magnitude[shift / 8] & (1 << (shift % 8))) != 0)
                    data[bits / 8] |= (byte)(0x80 >> (bits % 8));
            }
        }
        return data;
    }

    public DecodedFrame Read(Stream stream, bool datagram = false)
    {
        // A TCP read may contain less or more than one logical message. Read exactly the fields
        // in the registered format; never interpret a Read() return value as a frame boundary.
        byte[] raw = [];
        int read = 0, bits = 0;
        long started = 0;
        bool Fill(int count)
        {
            CheckBufferedSize(count);
            if (count > raw.Length)
                Array.Resize(ref raw, Math.Min(maxBufferedBytes, Math.Max(count, Math.Max(256, raw.Length * 2))));
            while (read < count)
            {
                if (started != 0)
                {
                    int remaining = 5000 - (int)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                    if (remaining <= 0) throw new IOException("メッセージの受信期限を超えました。");
                    if (stream.CanTimeout) stream.ReadTimeout = Math.Min(stream.ReadTimeout, remaining);
                }
                int received = stream.Read(raw, read, count - read);
                if (received == 0)
                {
                    if (read == 0) return false;
                    throw new EndOfStreamException("メッセージが途中で終了しました。");
                }
                if (started == 0) started = Stopwatch.GetTimestamp();
                read += received;
            }
            return true;
        }

        byte LogicalByte(int bit)
        {
            int at = bit / 8, offset = bit & 7;
            return offset == 0 ? raw[at] : (byte)((raw[at] << offset) | (raw[at + 1] >> (8 - offset)));
        }

        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        var sizes = sizeFields.Length == 0 ? null : new int[fields.Length + 1];
        Span<byte> magnitude = stackalloc byte[MaxIntegerBits / 8];
        for (int index = 0; index < fields.Length; index++)
        {
            var f = fields[index];
            if (!Active(f, values)) continue;
            if (f.Kind == "Padding")
            {
                int padding = PaddingBits(f, bits);
                if (padding != 0 && !Fill((bits + padding) / 8)) return null;
                for (int end = bits + padding; bits < end; bits++)
                    if ((raw[bits / 8] & (0x80 >> (bits & 7))) != 0) throw Invalid(f);
                if (sizes is not null) sizes[index] = padding;
                continue;
            }
            if (f.Kind == "UInt")
            {
                if (sizes is not null) sizes[index] = f.Bits;
                if (!Fill((bits + f.Bits + 7) / 8)) return null;
                var numberBytes = magnitude[..((f.Bits + 7) / 8)];
                numberBytes.Clear();
                for (int i = 0; i < f.Bits; i++, bits++)
                {
                    int shift = MagnitudeBit(f, i);
                    if ((raw[bits / 8] & (0x80 >> (bits % 8))) != 0)
                        numberBytes[shift / 8] |= (byte)(1 << (shift % 8));
                }
                var n = CheckNumericValue(f, new BigInteger(numberBytes, isUnsigned: true));
                // 上限を超える回数は、要素の位置を決められないため形式外として扱う。
                if (f.RepeatLimit > 0 && n > f.RepeatLimit) throw Invalid(f);
                values.Add(f.Name, n.ToString(CultureInfo.InvariantCulture));
            }
            else
            {
                int count = f.Bytes, delimiterLength = 0;
                if (terminators.TryGetValue(f.Name, out var delimiter))
                {
                    delimiterLength = delimiter.Length;
                    var prefix = TerminatorPrefix(delimiter);
                    int scanned = 0, matched = 0;
                    do
                    {
                        if (!Fill((bits + (scanned + 1) * 8 + 7) / 8)) return null;
                        matched = NextTerminator(delimiter, prefix, matched, LogicalByte(bits + scanned++ * 8));
                        // Only the prefix still eligible to be a delimiter is excluded from this interim limit.
                        if (scanned - matched > f.MaxBytes.Value) throw Invalid(f);
                    }
                    while (matched != delimiterLength);
                    count = scanned - delimiterLength;
                    CheckVariableLength(f, count);
                }
                else if (!string.IsNullOrEmpty(f.LengthFrom))
                {
                    if (!long.TryParse(values[f.LengthFrom], NumberStyles.None, CultureInfo.InvariantCulture, out long length))
                        throw Invalid(f);
                    CheckVariableLength(f, length);
                    // バイト上限を確認した後にだけ整数へ縮める。
                    CheckBufferedSize((bits + 7L) / 8 + length);
                    count = (int)length;
                }
                if (!Fill((bits + count * 8 + 7) / 8)) return null;
                try
                {
                    int offset = bits & 7, at = bits / 8;
                    Span<byte> bytes = raw.AsSpan(at, count);
                    // バイト境界の途中から始まるときは、ずれた分を詰め直して取り出す。
                    if (offset != 0)
                    {
                        bytes = new byte[count];
                        for (int i = 0; i < count; i++)
                            bytes[i] = (byte)((raw[at + i] << offset) | (raw[at + i + 1] >> (8 - offset)));
                    }
                    values.Add(f.Name, f.Kind == "Hex" ? Convert.ToHexString(bytes) : Format.Utf8.GetString(bytes));
                }
                catch (System.Text.DecoderFallbackException) { throw Invalid(f); }
                int width = (count + delimiterLength) * 8;
                bits += width;
                if (sizes is not null) sizes[index] = width;
            }
        }
        // メッセージサイズが実際の大きさと合わないデータは、この形式のメッセージではない。
        if (sizes is not null)
        {
            SumSuffixes(sizes);
            foreach (var f in sizeFields)
            {
                if (!values.TryGetValue(f.Name, out string stated)) continue;
                if (stated != SizeValue(f, sizes[f.SizeStart]).ToString(CultureInfo.InvariantCulture))
                    throw new InvalidDataException($"フィールド「{f.Name}」のメッセージサイズが、実際の大きさと合いません。");
            }
        }
        if (datagram && stream.Position != stream.Length)
            throw new InvalidDataException("データグラムに形式外の余分なバイトがあります。");
        return new DecodedFrame(values, raw.AsSpan(0, (bits + 7) / 8).ToArray());
    }
}

internal sealed record DecodedFrame(Dictionary<string, string> Values, byte[] Bytes);
