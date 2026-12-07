using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace TrafficLab;

/// <summary>サンプル値で組み立てたメッセージと、各フィールドのビット位置。編集画面のプレビューで共用する。</summary>
internal sealed record SampleField(string Name, int Start, int Width, string Value, bool Automatic)
{
    public bool ContainsBit(int bit) => Start <= bit && bit - Start < Width;
}

internal sealed record FormatSample(byte[] Bytes, SampleField[] Fields)
{
    public static FormatSample Build(MessageFormat format, IReadOnlyList<string> inputs, bool sharedPreview = false)
    {
        // Use the same encoder and decoder as the worker; the UI never has its own wire rules.
        var codec = new MessageCodec(format, allowPartialByteForPreview: sharedPreview);
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = 0; i < format.Fields.Count; i++)
        {
            var f = format.Fields[i];
            if (f.Kind == "UInt" && !codec.IsAutomatic(f.Name))
                values.Add(f.Name, inputs[i] ?? InitialValue(f));
        }
        var active = codec.ActiveFields(values, tolerant: false);
        codec.CheckPreviewSize(active);
        var activeNames = active.Select(field => field.Name).ToHashSet(StringComparer.Ordinal);
        for (int i = 0; i < format.Fields.Count; i++)
        {
            var f = format.Fields[i];
            if (codec.IsAutomatic(f.Name) || f.Kind == "UInt" || !activeNames.Contains(f.Name)) continue;
            string input = inputs[i] ?? InitialValue(f);
            values.Add(f.Name, f.Kind == "Hex" ? string.Concat(input.Where(c => !char.IsWhiteSpace(c))) : input);
        }
        var data = codec.Encode(values);
        using var stream = new MemoryStream(data, writable: false);
        var actual = codec.Read(stream, datagram: true).Values;
        var ranges = new List<SampleField>();
        int bit = 0;
        foreach (var f in format.Fields)
        {
            if (!activeNames.Contains(f.Name)) continue;
            if (f.Kind == "Padding")
            {
                int padding = MessageCodec.PaddingBits(f, bit);
                if (padding != 0) ranges.Add(new(f.Name, bit, padding, "0", true));
                bit += padding;
                continue;
            }
            if (!actual.TryGetValue(f.Name, out string value)) continue;
            int size = f.Kind == "UInt" ? f.Bits :
                ((f.Kind == "Hex" ? value.Length / 2 : Format.Utf8.GetByteCount(value)) +
                    (f.TerminatorHex?.Length ?? 0) / 2) * 8;
            ranges.Add(new(f.Name, bit, size, value, codec.IsAutomatic(f.Name)));
            bit += size;
        }
        return new(data, ranges.ToArray());
    }

    /// <summary>
    /// 入力がないときに使う値。初期値があれば使い、固定長より短い初期値は文字列なら空白、バイト列なら 00 で埋める。
    /// 初期値のない繰り返しの回数は、要素の形が見えるよう 1 にする。
    /// </summary>
    public static string InitialValue(MessageField f)
    {
        bool fixedSize = string.IsNullOrEmpty(f.LengthFrom) && f.TerminatorHex is null;
        if (f.Kind == "Padding") return "";
        string value = f.Default ?? (f.Kind == "UInt" && f.RepeatLimit > 0 ? "1" : f.Kind == "UInt" ? "0" : "");
        // 可変長や数値は、初期値をそのまま使う。
        if (f.Kind == "UInt")
        {
            if (f.Default is not null || !MessageCodec.HasNumericRange(f)) return value;
            var (min, max) = MessageCodec.NumericBounds(f);
            return System.Numerics.BigInteger.Clamp(f.RepeatLimit > 0 ? 1 : 0, min, max)
                .ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        if (!fixedSize)
        {
            if (f.Default is not null || f.MinBytes is not > 0) return value;
            if (f.MinBytes.Value > Format.MaxMessageBytes)
                throw new InvalidDataException($"「{f.Name}」の最小バイト数がプレビュー上限を超えます。");
            byte first = f.TerminatorHex is null ? (byte)0 : FormatSchema.Terminator(f)[0];
            // Make the generated sample distinguishable from the delimiter, even at its boundary.
            return f.Kind == "Hex"
                ? new string(first == 255 ? '0' : 'F', (int)f.MinBytes.Value * 2)
                : new string(first == (byte)' ' ? '_' : ' ', (int)f.MinBytes.Value);
        }
        return f.Kind == "Hex" ? value.PadRight(f.Bytes * 2, '0')
            : value + new string(' ', Math.Max(0, f.Bytes - Format.Utf8.GetByteCount(value)));
    }
}
