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
    internal const int MaxIntegerBits = Format.MaxData * 8;
    private readonly MessageField[] fields;
    private readonly Dictionary<string, MessageField> byName = new(StringComparer.Ordinal);
    private readonly Dictionary<string, MessageField> lengthTargets = new(StringComparer.Ordinal);
    private readonly HashSet<string> selectorNames = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> order = new(StringComparer.Ordinal);

    internal IReadOnlyList<MessageField> Fields => fields;

    /// <summary>バイト列・文字列が、バイト境界の途中（前の項目の残りのビットの直後）から始まる並びを含むか。</summary>
    internal bool UnalignedBytes { get; private set; }

    public MessageCodec(MessageFormat format, bool allowPartialByteForPreview = false)
    {
        if (format.Fields is not { Count: >= 1 and <= FormatSchema.MaxLeaves })
            throw new InvalidDataException($"形式「{format.Name}」の展開後のフィールドは 1～{FormatSchema.MaxLeaves} 件です。");
        fields = format.Fields.ToArray();
        foreach (var f in fields)
        {
            if (f == null || string.IsNullOrWhiteSpace(f.Name) || f.Name.Length > FormatSchema.MaxPathLength ||
                f.Name.Any(char.IsControl) || byName.ContainsKey(f.Name) || !string.IsNullOrEmpty(f.Structure)) throw Invalid(f);
            // 繰り返しの条件は、先行する上限付きの数値項目（回数）だけを参照できる。
            if ((f.RepeatLimit > 0 && f.Kind != "UInt") || (f.Repeats ?? []).Any(r => r.Index < 0 ||
                !byName.TryGetValue(r.Field, out var counter) || counter.RepeatLimit <= r.Index))
                throw Invalid(f);
            if (f.Kind == "UInt")
            {
                if (f.Bits is < 1 or > MaxIntegerBits || f.Bytes != 0 || !string.IsNullOrEmpty(f.LengthFrom) ||
                    (f.LittleEndian && (f.Bits & 7) != 0)) throw Invalid(f);
            }
            else
            {
                if ((f.Kind != "Hex" && f.Kind != "Text") || f.LittleEndian)
                    throw Invalid(f);
                if (!string.IsNullOrEmpty(f.LengthFrom))
                {
                    if (f.Bytes != 0 || !byName.TryGetValue(f.LengthFrom, out var length) || length.Kind != "UInt" ||
                        !lengthTargets.TryAdd(f.LengthFrom, f)) throw Invalid(f);
                }
                else if (f.Bytes is < 1 or > Format.MaxData) throw Invalid(f);
            }
            // メッセージサイズは、1・2・4 バイト単位の数値で、数え始める位置が項目の範囲にあること。
            if (f.SizeStart >= 0 && (f.Kind != "UInt" || f.SizeUnit is not (1 or 2 or 4) || f.SizeStart > fields.Length)) throw Invalid(f);
            order.Add(f.Name, byName.Count);
            byName.Add(f.Name, f);
        }
        if (fields.Any(f => f.SizeStart >= 0 && (lengthTargets.ContainsKey(f.Name) || f.RepeatLimit > 0)))
            throw new InvalidDataException("自動で入るメッセージサイズは、長さや繰り返しの回数に使えません。");
        ValidateLayouts(format.Name, allowPartialByteForPreview);
    }

    // Each selector has finitely many relevant values: explicit comparisons and "anything else".
    // Limit the product to keep imports and the live preview responsive.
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
                set.Add(value);
            }
        var counters = fields.Where(f => f.RepeatLimit > 0).ToArray();
        if (counters.Any(f => lengthTargets.ContainsKey(f.Name) || choices.ContainsKey(f.Name)))
            throw new InvalidDataException("繰り返しの回数に使う項目は、長さや分岐の判定に使えません。");
        selectorNames.UnionWith(choices.Keys);
        selectorNames.UnionWith(counters.Select(f => f.Name));
        var dimensions = choices.Select(pair => (pair.Key, Values:
            byName[pair.Key].Bits < 31 && (1 << byName[pair.Key].Bits) == pair.Value.Count
                ? pair.Value.ToArray() : pair.Value.Append("").ToArray()))
            // 回数は 0～上限のすべての値で、送受信する要素の並びが成り立つかを確かめる。
            .Concat(counters.Select(f => (f.Name, Values: Enumerable.Range(0, f.RepeatLimit + 1)
                .Select(n => n.ToString(CultureInfo.InvariantCulture)).ToArray()))).ToArray();
        int combinations = 1;
        foreach (var dimension in dimensions)
        {
            combinations *= dimension.Values.Length;
            if (combinations > 4096) throw new InvalidDataException("条件の組み合わせは最大4096通りです。");
        }
        var selected = new Dictionary<string, string>(StringComparer.Ordinal);
        void Check(int index)
        {
            if (index < dimensions.Length)
            {
                var (key, values) = dimensions[index];
                foreach (string value in values) { selected[key] = value; Check(index + 1); }
                return;
            }
            int bits = 0;
            foreach (var field in fields)
            {
                if (!Active(field, selected)) continue;
                // 下位バイトから送る数値だけは、バイトの並びを入れ替えるためバイト境界から始める。
                if (field.Kind == "UInt" && field.LittleEndian && (bits & 7) != 0)
                    throw new InvalidDataException($"フィールド「{field.Name}」は LE（下位バイトから送る）のため、バイト境界から始めてください。");
                // バイト列・文字列は、前の項目の残りのビットの直後から詰めて送れる。
                if (field.Kind != "UInt" && (bits & 7) != 0) UnalignedBytes = true;
                bits += field.Kind == "UInt" ? field.Bits : field.Bytes * 8;
            }
            // 半端なビットで終わる形は、大きさの範囲とは別の理由なので、そろえ方が分かるように伝える。
            if (!partial && (bits & 7) != 0)
                throw new InvalidDataException($"形式「{name}」はバイトの区切りで終わっていません（あと {8 - (bits & 7)} ビット）。予備の項目を入れて、バイト境界にそろえてください。");
            if (bits < 1 || bits > Format.MaxData * 8)
                throw new InvalidDataException($"形式「{name}」は各条件で固定部分が1～{Format.MaxData}バイトになるようにしてください。");
        }
        Check(0);
    }

    private static bool Active(MessageField field, Dictionary<string, string> selectors)
    {
        foreach (var (key, value) in field.Conditions)
            if (!selectors.TryGetValue(key, out string actual) || actual != value) return false;
        foreach (var (key, index) in field.Repeats ?? [])
            if (!selectors.TryGetValue(key, out string actual) ||
                !BigInteger.TryParse(actual, NumberStyles.None, CultureInfo.InvariantCulture, out var count) || count <= index) return false;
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

    internal static BigInteger Integer(MessageField f, string text)
    {
        if (string.IsNullOrEmpty(text) || text.Length > Format.MaxData * 3 + 2) throw Invalid(f);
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
        if (text == null) throw Invalid(f);
        byte[] bytes;
        try { bytes = f.Kind == "Hex" ? Convert.FromHexString(text) : Format.Utf8.GetBytes(text); }
        catch (FormatException) { throw Invalid(f); }
        catch (System.Text.EncoderFallbackException) { throw Invalid(f); }
        if (bytes.Length > Format.MaxData || (string.IsNullOrEmpty(f.LengthFrom) && f.Bytes != bytes.Length)) throw Invalid(f);
        return bytes;
    }

    public void Normalize(Dictionary<string, string> values, bool allowLength = false)
    {
        foreach (string key in values.Keys.ToArray())
        {
            if (!byName.TryGetValue(key, out var f) || (!allowLength && (lengthTargets.ContainsKey(key) || f.SizeStart >= 0)))
                throw new InvalidDataException($"フィールド「{key}」が存在しないか、自動計算される長さです。");
            values[key] = f.Kind == "UInt" ? Integer(f, values[key]).ToString(CultureInfo.InvariantCulture)
                : f.Kind == "Hex" ? Convert.ToHexString(Bytes(f, values[key])) : Format.Utf8.GetString(Bytes(f, values[key]));
        }
    }

    /// <summary>送信時に自動で値が入る項目（可変長の長さ、メッセージサイズ）か。</summary>
    internal bool IsAutomatic(string name) =>
        lengthTargets.ContainsKey(name) || (byName.TryGetValue(name, out var field) && field.SizeStart >= 0);

    /// <summary>メッセージサイズの値を求める。sizes は項目ごとのビット数（送らない項目は 0）。</summary>
    private static BigInteger SizeValue(MessageField size, int[] sizes)
    {
        int bits = 0;
        for (int i = size.SizeStart; i < sizes.Length; i++) bits += sizes[i];
        int bytes = (bits + 7) / 8;
        if (bytes % size.SizeUnit != 0)
            throw new InvalidDataException(
                $"メッセージサイズ「{size.Name}」は {size.SizeUnit} バイト単位ですが、数える範囲が {bytes} バイトです。予備の項目で大きさをそろえてください。");
        return bytes / size.SizeUnit;
    }

    public byte[] Encode(Dictionary<string, string> values)
    {
        var prepared = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var active = ActiveFields(values);
        foreach (var f in active.Where(f => f.Kind != "UInt"))
            prepared.Add(f.Name, Bytes(f, values.GetValueOrDefault(f.Name)));
        var sizes = new int[fields.Length];
        foreach (var f in active)
            sizes[order[f.Name]] = f.Kind == "UInt" ? f.Bits : prepared[f.Name].Length * 8;
        var data = new byte[Format.MaxData];
        Span<byte> magnitude = stackalloc byte[Format.MaxData];
        int bits = 0;
        foreach (var f in active)
        {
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
            BigInteger n = f.SizeStart >= 0 ? SizeValue(f, sizes) : lengthTargets.TryGetValue(f.Name, out var target) ?
                prepared[target.Name].Length : Integer(f, values.GetValueOrDefault(f.Name));
            if (bits + f.Bits > data.Length * 8 || n.GetBitLength() > f.Bits) throw Invalid(f);
            if (!n.TryWriteBytes(magnitude, out int written, isUnsigned: true)) throw Invalid(f);
            for (int i = 0; i < f.Bits; i++, bits++)
            {
                int shift = MagnitudeBit(f, i);
                if (shift / 8 < written && (magnitude[shift / 8] & (1 << (shift % 8))) != 0)
                    data[bits / 8] |= (byte)(0x80 >> (bits % 8));
            }
        }
        return data.AsSpan(0, (bits + 7) / 8).ToArray();
    }

    public DecodedFrame Read(Stream stream, bool datagram = false)
    {
        // A TCP read may contain less or more than one logical message. Read exactly the fields
        // in the registered format; never interpret a Read() return value as a frame boundary.
        var raw = new byte[Format.MaxData];
        int read = 0, bits = 0;
        long started = 0;
        bool Fill(int count)
        {
            if (count > raw.Length) throw new InvalidDataException("メッセージが上限を超えました。");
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

        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        var sizes = new int[fields.Length];
        Span<byte> magnitude = stackalloc byte[Format.MaxData];
        for (int index = 0; index < fields.Length; index++)
        {
            var f = fields[index];
            if (!Active(f, values)) continue;
            if (f.Kind == "UInt")
            {
                sizes[index] = f.Bits;
                if (!Fill((bits + f.Bits + 7) / 8)) return null;
                var numberBytes = magnitude[..((f.Bits + 7) / 8)];
                numberBytes.Clear();
                for (int i = 0; i < f.Bits; i++, bits++)
                {
                    int shift = MagnitudeBit(f, i);
                    if ((raw[bits / 8] & (0x80 >> (bits % 8))) != 0)
                        numberBytes[shift / 8] |= (byte)(1 << (shift % 8));
                }
                var n = new BigInteger(numberBytes, isUnsigned: true);
                // 上限を超える回数は、要素の位置を決められないため形式外として扱う。
                if (f.RepeatLimit > 0 && n > f.RepeatLimit) throw Invalid(f);
                values.Add(f.Name, n.ToString(CultureInfo.InvariantCulture));
            }
            else
            {
                int count = f.Bytes;
                if (!string.IsNullOrEmpty(f.LengthFrom) &&
                    (!int.TryParse(values[f.LengthFrom], NumberStyles.None, CultureInfo.InvariantCulture, out count) ||
                        count > Format.MaxData)) throw Invalid(f);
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
                bits += count * 8;
                sizes[index] = count * 8;
            }
        }
        // メッセージサイズが実際の大きさと合わないデータは、この形式のメッセージではない。
        foreach (var f in fields)
        {
            if (f.SizeStart < 0 || !values.TryGetValue(f.Name, out string stated)) continue;
            int counted = (sizes.Skip(f.SizeStart).Sum() + 7) / 8;
            if (counted % f.SizeUnit != 0 || stated != (counted / f.SizeUnit).ToString(CultureInfo.InvariantCulture))
                throw new InvalidDataException($"フィールド「{f.Name}」のメッセージサイズが、実際の大きさと合いません。");
        }
        if (datagram && stream.Position != stream.Length)
            throw new InvalidDataException("データグラムに形式外の余分なバイトがあります。");
        return new DecodedFrame(values, raw.AsSpan(0, (bits + 7) / 8).ToArray());
    }
}

internal sealed record DecodedFrame(Dictionary<string, string> Values, byte[] Bytes);
