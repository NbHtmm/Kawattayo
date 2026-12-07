using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Globalization;
using System.Numerics;
using System.Linq;
using System.Text;

namespace TrafficLab;

internal static class PortableCodecGenerator
{
    private const string prefix = "TrafficLab.CodeGen.";

    internal static byte[] Generate(IReadOnlyList<MessageFormat> definitions)
    {
        // All backends use the same validated layouts with local, fully qualified length references.
        var messages = ProtocolDocument.Resolve(definitions, out bool unaligned);
        if (definitions.Any(definition => definition.IsEnum ||
            definition.Fields.Any(field => !string.IsNullOrEmpty(field.EnumType))))
            throw new InvalidDataException("値と名前の対応表（列挙）を使う定義は C/C++・Python の一括書き出しに対応していません。C#（.cs）を指定してください。");
        // This bundle always includes C/C++ and Python; its codecs must agree with the C# codec.
        if (messages.SelectMany(message => message.Fields).Any(field =>
            field.Kind == "Padding" || field.TerminatorHex is not null || field.MinBytes is > 0))
            throw new InvalidDataException("パディング・終端付き項目・1バイト以上の最小長を含む定義は C/C++・Python の一括書き出しに対応していません。C#（.cs）を指定してください。");
        // 長さの上限は旧来のバイト上限に展開済み。それ以外の数値の値域は未対応。
        if (messages.Any(message =>
        {
            var lengths = message.Fields.Select(field => field.LengthFrom).OfType<string>().ToHashSet(StringComparer.Ordinal);
            return message.Fields.Any(field => MessageCodec.HasNumericRange(field) && !lengths.Contains(field.Name));
        }))
            throw new InvalidDataException("数値の値域を含む定義は C/C++・Python の一括書き出しに対応していません。C#（.cs）を指定してください。");
        // C と Python の実行部は、自動で入るメッセージサイズをまだ計算できない。誤った値を送るコードは書き出さない。
        if (messages.Any(message => message.Fields.Any(field => field.SizeStart >= 0)))
            throw new InvalidDataException("自動で入るメッセージサイズを使う定義は、C・Python を含む一括の書き出しにまだ対応していません。");
        // C と Python の実行部は、バイト列・文字列をバイト境界から読み書きする。
        if (unaligned)
            throw new InvalidDataException("バイト境界の途中から始まるバイト列・文字列を含む定義は、C・Python を含む一括の書き出しにまだ対応していません。");
        var names = new NamedCodeGenerator(definitions, messages);
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            Add(zip, "c/protocol_codec.h", (names.HasNames ? "﻿" : "") + Template("protocol_codec.h")
                .Replace("@MAX_DATA@", Format.Num(Format.MaxMessageBytes))
                .Replace("@MAX_FIELDS@", Format.Num(FormatSchema.MaxLeaves))
                .Replace("@FORMAT_CONSTANTS@", CConstants(messages))
                .Replace("@NAMED_TYPES@", names.C()));
            Add(zip, "c/protocol_codec.c", Template("protocol_codec.c").Replace("@FORMAT_TABLE@", CTable(messages)));
            Add(zip, "c/build-windows.cmd", Template("build-windows.cmd").Replace("\r\n", "\n").Replace("\n", "\r\n"));
            Add(zip, "python/protocol_codec.py", Template("protocol_codec.py")
                .Replace("@MAX_DATA@", Format.Num(Format.MaxMessageBytes)).Replace("@FORMAT_TABLE@", PythonTable(messages))
                .Replace("@LIMIT_TABLE@", PythonLimits(messages))
                .Replace("@FIELD_LIMIT_TABLE@", PythonFieldLimits(messages))
                .Replace("@WIRE_LIMIT_TABLE@", "{" + string.Join(", ", messages.Select(message =>
                    $"{PyName(message.Name)}: {Format.Num(RuntimeLimit(message.MaxWireBytes))}")) + "}")
                + names.Python());
            Add(zip, "csharp/ProtocolCodec.g.cs", CodecSourceGenerator.Emit(messages, names));
            Add(zip, "protocol.tlproto.json", ProtocolDocument.Write(definitions));
            Add(zip, "README.md", Template("README.md"));
        }
        return buffer.ToArray();
    }

    private static string Template(string name)
    {
        using var stream = typeof(PortableCodecGenerator).Assembly.GetManifestResourceStream(prefix + name)
            ?? throw new InvalidDataException($"生成用テンプレート「{name}」がありません。");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static void Add(ZipArchive zip, string path, string text)
    {
        var entry = zip.CreateEntry(path);
        entry.LastWriteTime = new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);
        using var writer = new StreamWriter(entry.Open(), Format.Utf8);
        writer.Write(text);
    }

    private static string Symbol(string name)
    {
        var result = new StringBuilder();
        foreach (char c in name)
            result.Append(char.IsAsciiLetterOrDigit(c) ? char.ToUpperInvariant(c) : '_');
        return result.ToString().Trim('_') is { Length: > 0 } token ? token : "ITEM";
    }

    private static string CConstants(MessageFormat[] items)
    {
        var code = new StringBuilder("enum {\n");
        for (int i = 0; i < items.Length; i++)
            code.AppendLine($"    TL_FORMAT_{Format.Num(i)}_{Symbol(items[i].Name)} = {Format.Num(i)},");
        code.AppendLine($"    TL_FORMAT_COUNT = {Format.Num(items.Length)}\n}};");
        for (int i = 0; i < items.Length; i++)
        {
            code.AppendLine("enum {");
            for (int j = 0; j < items[i].Fields.Count; j++)
                code.AppendLine($"    TL_FIELD_{Format.Num(i)}_{Format.Num(j)}_{Symbol(items[i].Fields[j].Name)} = {Format.Num(j)},");
            code.AppendLine($"    TL_FIELDS_{Format.Num(i)}_COUNT = {Format.Num(items[i].Fields.Count)}\n}};");
        }
        return code.ToString();
    }

    // Emit non-ASCII UTF-8 bytes with fixed-width escapes so the C compiler's current
    // source/execution encoding cannot change metadata or allow injected tokens.
    private static string CName(string value)
    {
        var code = new StringBuilder().Append('"');
        foreach (byte b in Format.Utf8.GetBytes(value))
        {
            if (b is >= 32 and <= 126 && b is not (34 or 63 or 92)) code.Append((char)b);
            else code.Append('\\').Append(Convert.ToString(b, 8).PadLeft(3, '0')).Append("\" \"");
        }
        return code.Append('"').ToString();
    }

    internal static string PyName(string value)
    {
        var code = new StringBuilder().Append('"');
        foreach (var rune in value.EnumerateRunes())
        {
            int v = rune.Value;
            if (v is >= 32 and <= 126 && v is not (34 or 92)) code.Append((char)v);
            else code.Append("\\U").Append(v.ToString("X8", System.Globalization.CultureInfo.InvariantCulture));
        }
        return code.Append('"').ToString();
    }

    /// <summary>分岐の一致条件と、繰り返し要素の「回数が番号より大きい」条件をまとめて返す。</summary>
    private static (string Field, string Value, bool Greater)[] Comparisons(MessageField f) =>
        f.Conditions.Select(c => (c.Field, c.EqualsValue, false))
            .Concat(f.Repeats.Select(r => (r.Field, r.Index.ToString(CultureInfo.InvariantCulture), true))).ToArray();

    private static int Width(MessageField f) => f.Kind == "UInt" ? f.Bits : f.Bytes;

    private static string CTable(MessageFormat[] items)
    {
        var code = new StringBuilder();
        for (int i = 0; i < items.Length; i++)
        {
            var fields = items[i].Fields;
            var indices = fields.Select((field, index) => (field, index)).ToDictionary(x => x.field.Name, x => x.index, StringComparer.Ordinal);
            var targets = fields.Select((field, index) => (field, index)).Where(x => x.field.LengthFrom is not null)
                .ToDictionary(x => x.field.LengthFrom, x => x.index, StringComparer.Ordinal);
            for (int j = 0; j < fields.Count; j++)
            {
                var conditions = Comparisons(fields[j]);
                if (conditions.Length == 0) continue;
                code.AppendLine($"static const tl_condition conditions_{i}_{j}[] = {{");
                foreach (var (key, value, greater) in conditions)
                {
                    int index = indices[key];
                    byte[] digits = BigInteger.Parse(value, CultureInfo.InvariantCulture).ToByteArray(isUnsigned: true);
                    string literal = string.Concat(digits.Select(b => "\\" + Convert.ToString(b, 8).PadLeft(3, '0')));
                    code.AppendLine($"    {{ {index}, {{ (const uint8_t *)\"{literal}\", {digits.Length} }}, {(greater ? 1 : 0)} }},");
                }
                code.AppendLine("};");
            }
            code.AppendLine($"static const tl_field_info fields_{Format.Num(i)}[] = {{");
            for (int j = 0; j < fields.Count; j++)
            {
                var f = fields[j];
                int source = f.LengthFrom is null ? -1 : indices[f.LengthFrom];
                int target = targets.GetValueOrDefault(f.Name, -1);
                code.AppendLine($"    {{ {CName(f.Name)}, TL_{f.Kind.ToUpperInvariant()}, {Format.Num(Width(f))}, " +
                    $"{Format.Num(source)}, {Format.Num(target)}, {(f.LittleEndian ? 1 : 0)}, " +
                    $"{(Comparisons(f).Length == 0 ? "NULL" : $"conditions_{i}_{j}")}, {Comparisons(f).Length}, {Format.Num(f.RepeatLimit)}, {Format.Num(RuntimeLimit(f.MaxBytes))} }},");
            }
            code.AppendLine("};");
        }
        code.AppendLine("static const tl_format_info formats[] = {");
        for (int i = 0; i < items.Length; i++)
            code.AppendLine($"    {{ {CName(items[i].Name)}, fields_{Format.Num(i)}, TL_FIELDS_{Format.Num(i)}_COUNT, {Format.Num(RuntimeLimit(items[i].MaxWireBytes))} }},");
        return code.AppendLine("};").ToString();
    }

    /// <summary>繰り返しの回数に使う項目と、その上限。</summary>
    private static string PythonLimits(MessageFormat[] items)
    {
        var code = new StringBuilder("{");
        foreach (var format in items)
        {
            var limits = format.Fields.Where(f => f.RepeatLimit > 0).Select(f => $"{PyName(f.Name)}: {Format.Num(f.RepeatLimit)}");
            code.Append($"{PyName(format.Name)}: {{{string.Join(", ", limits)}}}, ");
        }
        return code.Append('}').ToString();
    }

    private static int RuntimeLimit(long? bytes) => (int)Math.Min(bytes ?? Format.MaxMessageBytes, Format.MaxMessageBytes);

    // Kept separate from fields() to preserve the public ordered field tuple layout.
    private static string PythonFieldLimits(MessageFormat[] items)
    {
        var code = new StringBuilder("{");
        foreach (var format in items)
        {
            var limits = format.Fields.Where(field => field.MaxBytes.HasValue)
                .Select(field => $"{PyName(field.Name)}: {Format.Num(RuntimeLimit(field.MaxBytes))}");
            code.Append($"{PyName(format.Name)}: {{{string.Join(", ", limits)}}}, ");
        }
        return code.Append('}').ToString();
    }

    private static string PythonTable(MessageFormat[] items)
    {
        var code = new StringBuilder("{\n");
        foreach (var format in items)
        {
            code.AppendLine($"    {PyName(format.Name)}: (");
            var lengthTargets = format.Fields.Where(field => field.LengthFrom is not null)
                .ToDictionary(field => field.LengthFrom, field => field.Name, StringComparer.Ordinal);
            foreach (var field in format.Fields)
            {
                string predecessor = field.LengthFrom == null ? "None" : PyName(field.LengthFrom);
                string target = lengthTargets.TryGetValue(field.Name, out string dependent) ? PyName(dependent) : "None";
                string conditions = string.Concat(Comparisons(field).Select(c => $"({PyName(c.Field)}, {c.Value}, {(c.Greater ? "True" : "False")}), "));
                code.AppendLine($"        ({PyName(field.Name)}, {PyName(field.Kind)}, {Format.Num(Width(field))}, " +
                    $"{predecessor}, {target}, {(field.LittleEndian ? "True" : "False")}, ({conditions.TrimEnd()})),");
            }
            code.AppendLine("    ),");
        }
        return code.Append('}').ToString();
    }
}
