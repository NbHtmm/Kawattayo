using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Globalization;

namespace TrafficLab;

// One naming and nesting plan shared by source emitters. The named types wrap the
// tested codecs; their in-memory shape is never treated as the on-the-wire layout.
internal sealed class NamedCodeGenerator
{
    private sealed record Member(MessageField Field, string Symbol, NamedType Child)
    {
        // 繰り返しなら要素数（回数を数値項目で決めるときは最大回数）。繰り返しでなければ 0。
        internal int Repeat => Field.Kind == "Repeat" ? Math.Max(Field.Count, Field.MaxCount) : 0;
    }
    private sealed record Leaf(string Key, string[] Access, bool Automatic);
    private sealed record NamedType(MessageFormat Definition, string Symbol, Member[] Members);
    private static readonly NameDictionary DefaultNames = new([]);
    private readonly NamedType[] sorted;
    internal bool HasNames => sorted.Length != 0;
    private readonly (NamedType Type, Leaf[] Leaves, int Id)[] messages;

    private static readonly HashSet<string> Reserved = new(
        ("alignas alignof and and_eq asm assert async auto await bitand bitor bool break case catch char char8_t " +
         "char16_t char32_t class co_await co_return co_yield compl concept const const_cast constexpr continue " +
         "debugger def default del delete do double elif else enum except explicit export extern false finally float " +
         "for friend from global goto if import inline int is lambda long mutable namespace new noexcept nonlocal " +
         "not not_eq nullptr operator or or_eq pass private protected public raise register reinterpret_cast " +
         "requires restrict return short signed sizeof static static_assert static_cast struct super switch " +
         "template this thread_local throw true try typedef typeid typename union unsigned using virtual void " +
         "volatile wchar_t while with xor xor_eq yield NULL None True False ProtocolMessages Codec " +
         "Equals Finalize GetHashCode GetType MemberwiseClone ReferenceEquals ToString").Split(' '),
        StringComparer.OrdinalIgnoreCase);

    internal NamedCodeGenerator(IReadOnlyList<MessageFormat> definitions, MessageFormat[] layouts)
    {
        if (!definitions.Any(d => d.IsEnum || d.Names != null || d.Fields.Any(f => f.Names != null)))
        {
            sorted = [];
            messages = [];
            return;
        }

        var byName = definitions.ToDictionary(d => d.Name, StringComparer.Ordinal);
        var names = definitions.Select((d, i) => (d.Name, Symbol(d.Names, d.Name, "Type", i, null)))
            .ToDictionary(x => x.Name, x => x.Item2, StringComparer.Ordinal);
        CheckUnique(names.Select(x => (x.Key, x.Value)), "型");
        var visited = new Dictionary<string, NamedType>(StringComparer.Ordinal);
        var result = new List<NamedType>();
        NamedType Visit(MessageFormat format)
        {
            if (visited.TryGetValue(format.Name, out var known)) return known;
            string symbol = names[format.Name];
            // Padding occupies the wire but has no value in a named data object.
            var members = format.Fields.Select((Field, Index) => (Field, Index))
                .Where(entry => entry.Field.Kind != "Padding")
                .Select(entry => {
                    var f = entry.Field;
                    return new Member(f, Symbol(f.Names, f.Name, "Field", entry.Index, symbol),
                        f.Kind is "Struct" or "Repeat" && !string.IsNullOrEmpty(f.Structure) ? Visit(byName[f.Structure]) : null);
                }).ToArray();
            CheckUnique(members.Select(m => (format.Name + "." + m.Field.Name, m.Symbol)), "フィールド");
            var type = new NamedType(format, symbol, members);
            visited.Add(format.Name, type);
            result.Add(type);
            return type;
        }
        foreach (var definition in definitions) Visit(definition);
        sorted = result.ToArray();

        messages = layouts.Select((layout, i) => {
            var lengthFields = layout.Fields.Select(f => f.LengthFrom).Where(s => !string.IsNullOrEmpty(s)).ToHashSet(StringComparer.Ordinal);
            // メッセージサイズも、長さと同じく送信時に自動で入る。
            lengthFields.UnionWith(layout.Fields.Where(f => f.SizeStart >= 0).Select(f => f.Name));
            var type = visited[layout.Name];
            var leaves = new List<Leaf>();
            void Flatten(NamedType node, string prefix, string[] access)
            {
                foreach (var child in node.Members)
                {
                    // 繰り返しは要素ごとに [番号] を付けた名前とアクセスで並べる。
                    var items = child.Repeat == 0 ? [("", "")]
                        : Enumerable.Range(0, child.Repeat).Select(n => ($"[{Format.Num(n)}]", $"[{Format.Num(n)}]")).ToArray();
                    foreach (var (suffix, index) in items)
                    {
                        string key = prefix + child.Field.Name + suffix;
                        string[] path = [.. access, child.Symbol + index];
                        if (child.Child == null) leaves.Add(new(key, path, lengthFields.Contains(key)));
                        else Flatten(child.Child, key + ".", path);
                    }
                }
            }
            Flatten(type, "", []);
            if (!leaves.Select(x => x.Key).SequenceEqual(layout.Fields.Where(x => x.Kind != "Padding").Select(x => x.Name)))
                throw new InvalidDataException($"「{layout.Name}」の名前付き構造と通信上の項目が一致しません。");
            return (type, leaves.ToArray(), i);
        }).ToArray();
    }

    internal static string BaseSymbol(ProtocolNames names, string key, string category, int index) =>
        names?.Code ?? DefaultNames.MakeCode(names?.English) ?? DefaultNames.MakeCode(key) ?? category + Format.Num(index + 1);

    private static string Symbol(ProtocolNames names, string key, string category, int index, string container)
    {
        string chosen = BaseSymbol(names, key, category, index);
        if (category == "Type") chosen = char.ToUpperInvariant(chosen[0]) + chosen[1..];
        // C and Python also consume this identifier; use a single portable spelling.
        if (Reserved.Contains(chosen) || string.Equals(container, chosen, StringComparison.OrdinalIgnoreCase))
            chosen = category + "_" + chosen;
        return chosen;
    }

    private static void CheckUnique(IEnumerable<(string Key, string Symbol)> symbols, string kind)
    {
        var lookup = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, symbol) in symbols)
            if (!lookup.TryAdd(symbol, key))
                throw new InvalidDataException($"{kind}「{lookup[symbol]}」と「{key}」のコード名「{symbol}」が衝突します。異なるコード名を指定してください。");
    }

    private static void Comments(StringBuilder code, string indent, ProtocolNames names, string key, string language)
    {
        var head = new[] { names?.Japanese, names?.English }.Where(s => !string.IsNullOrEmpty(s)).ToArray();
        var lines = new[] { head.Length == 0 ? "Key: " + key : string.Join(" / ", head) + " [key: " + key + "]" }
            .Concat((names?.Description ?? "").Split(new[] { '\r', '\n', '\u2028', '\u2029', '\u0085' },
                StringSplitOptions.RemoveEmptyEntries));
        foreach (string line in lines)
        {
            string safe = string.Concat(line.Where(c => !char.IsControl(c) && char.GetUnicodeCategory(c) != UnicodeCategory.Format));
            code.Append(indent);
            if (language == "c")
                code.Append("/* ").Append(safe.Replace("/*", "/ *").Replace("*/", "* /").Replace("??", "? ?")).AppendLine(" */");
            else code.Append(language == "python" ? "# " : "// ").AppendLine(safe);
        }
    }

    internal string CSharp()
    {
        if (sorted.Length == 0) return "";
        var code = new StringBuilder();
        code.AppendLine("/// <summary>Named data objects. Layout and serialization are handled by ProtocolCodec.</summary>");
        code.AppendLine("public static class ProtocolMessages").AppendLine("{");
        foreach (var type in sorted)
        {
            Comments(code, "    ", type.Definition.Names, type.Definition.Name, "cs");
            if (type.Definition.IsEnum)
            {
                // Use symbolic strings rather than CLR enums: TrafficLab UInts can exceed 64 bits.
                code.AppendLine($"    public static class {type.Symbol}").AppendLine("    {");
                foreach (var item in type.Members)
                {
                    Comments(code, "        ", item.Field.Names, item.Field.Name, "cs");
                    code.AppendLine($"        public const string {item.Symbol} = {CodecSourceGenerator.Literal(item.Field.Name)};");
                }
                code.AppendLine("    }").AppendLine();
                continue;
            }
            code.AppendLine($"    public sealed class {type.Symbol}").AppendLine("    {");
            foreach (var m in type.Members)
            {
                Comments(code, "        ", m.Field.Names, m.Field.Name, "cs");
                if (m.Repeat > 0 && m.Child == null)
                    code.AppendLine($"        public string[] {m.Symbol} {{ get; }} = new string[{Format.Num(m.Repeat)}];");
                else if (m.Repeat > 0)
                    code.AppendLine($"        public {m.Child.Symbol}[] {m.Symbol} {{ get; }} = [{string.Join(", ", Enumerable.Repeat("new()", m.Repeat))}];");
                else if (m.Child == null)
                    code.AppendLine($"        public string {m.Symbol} {{ get; set; }}");
                else
                    code.AppendLine($"        public {m.Child.Symbol} {m.Symbol} {{ get; }} = new();");
            }
            code.AppendLine("    }").AppendLine();
        }
        code.AppendLine("    public static class Codec").AppendLine("    {");
        foreach (var (type, leaves, _) in messages)
        {
            string symbol = type.Symbol, key = CodecSourceGenerator.Literal(type.Definition.Name);
            code.AppendLine($"        public static byte[] Encode{symbol}({symbol} value)").AppendLine("        {");
            code.AppendLine("            ArgumentNullException.ThrowIfNull(value);");
            code.AppendLine("            var fields = new Dictionary<string, string>(StringComparer.Ordinal);");
            foreach (var leaf in leaves.Where(l => !l.Automatic))
            {
                string path = "value." + string.Join(".", leaf.Access);
                code.AppendLine($"            if ({path} != null) fields.Add({CodecSourceGenerator.Literal(leaf.Key)}, {path});");
            }
            code.AppendLine($"            return ProtocolCodec.Encode({key}, fields);").AppendLine("        }").AppendLine();
            code.AppendLine($"        public static {symbol} Decode{symbol}(byte[] data)").AppendLine("        {");
            code.AppendLine($"            var fields = ProtocolCodec.Decode({key}, data);");
            code.AppendLine($"            var value = new {symbol}();");
            foreach (var leaf in leaves)
                code.AppendLine($"            value.{string.Join(".", leaf.Access)} = fields.GetValueOrDefault({CodecSourceGenerator.Literal(leaf.Key)});");
            code.AppendLine("            return value;").AppendLine("        }").AppendLine();
        }
        return code.AppendLine("    }").AppendLine("}").ToString();
    }

    internal string C()
    {
        if (sorted.Length == 0) return "";
        var code = new StringBuilder("/* Named message data. These structs are not packet overlays. */\n");
        foreach (var type in sorted)
        {
            Comments(code, "", type.Definition.Names, type.Definition.Name, "c");
            code.AppendLine($"typedef struct tl_msg_{type.Symbol} {{");
            foreach (var m in type.Members)
            {
                Comments(code, "    ", m.Field.Names, m.Field.Name, "c");
                string native = m.Child == null ? "tl_bytes" : "tl_msg_" + m.Child.Symbol;
                code.AppendLine($"    {native} {m.Symbol}{(m.Repeat > 0 ? $"[{Format.Num(m.Repeat)}]" : "")};");
            }
            code.AppendLine($"}} tl_msg_{type.Symbol};").AppendLine();
        }
        foreach (var (type, leaves, id) in messages)
        {
            string name = type.Symbol, count = $"TL_FIELDS_{Format.Num(id)}_COUNT";
            code.AppendLine($"static inline tl_status tl_encode_{name}(const tl_msg_{name} *value,")
                .AppendLine("    uint8_t *wire, size_t capacity, size_t *written)").AppendLine("{");
            code.AppendLine($"    tl_bytes fields[{count}] = {{ {{ NULL, 0 }} }};");
            code.AppendLine("    if (!value) return TL_ARGUMENT;");
            for (int i = 0; i < leaves.Length; i++)
                if (!leaves[i].Automatic) code.AppendLine($"    fields[{Format.Num(i)}] = value->{string.Join(".", leaves[i].Access)};");
            code.AppendLine($"    return tl_encode({Format.Num(id)}, fields, {count}, wire, capacity, written);");
            code.AppendLine("}").AppendLine();
            code.AppendLine($"static inline tl_status tl_decode_{name}(const uint8_t *wire, size_t size,")
                .AppendLine($"    tl_msg_{name} *value, uint8_t *storage, size_t capacity)").AppendLine("{");
            code.AppendLine($"    tl_bytes fields[{count}];");
            code.AppendLine("    tl_status result;");
            code.AppendLine("    if (!value) return TL_ARGUMENT;");
            code.AppendLine($"    result = tl_decode({Format.Num(id)}, wire, size, fields, {count}, storage, capacity);");
            code.AppendLine("    if (result != TL_OK) return result;");
            for (int i = 0; i < leaves.Length; i++)
                code.AppendLine($"    value->{string.Join(".", leaves[i].Access)} = fields[{Format.Num(i)}];");
            code.AppendLine("    return TL_OK;").AppendLine("}").AppendLine();
        }
        return code.ToString();
    }

    internal string Python()
    {
        if (sorted.Length == 0) return "";
        var code = new StringBuilder("\n\nfrom dataclasses import dataclass as _dataclass, field as _field\n");
        code.AppendLine("from typing import Optional as _Optional").AppendLine("import builtins as _types").AppendLine();
        foreach (var type in sorted)
        {
            Comments(code, "", type.Definition.Names, type.Definition.Name, "python");
            code.AppendLine("@_dataclass").AppendLine($"class {type.Symbol}:");
            foreach (var m in type.Members)
            {
                Comments(code, "    ", m.Field.Names, m.Field.Name, "python");
                if (m.Repeat > 0)
                {
                    string item = m.Child == null ? "None" : $"_type_{m.Child.Symbol}()";
                    code.AppendLine($"    {m.Symbol}: _types.list = _field(default_factory=lambda: [{item} for _ in _types.range({Format.Num(m.Repeat)})])");
                }
                else if (m.Child == null)
                {
                    string scalar = m.Field.Kind switch { "UInt" => "int", "Text" => "str", _ => "bytes" };
                    code.AppendLine($"    {m.Symbol}: _Optional[_types.{scalar}] = None");
                }
                else code.AppendLine($"    {m.Symbol}: _type_{m.Child.Symbol} = _field(default_factory=_type_{m.Child.Symbol})");
            }
            code.AppendLine().AppendLine($"_type_{type.Symbol} = {type.Symbol}").AppendLine();
        }
        foreach (var (type, leaves, _) in messages)
        {
            string symbol = type.Symbol, key = PortableCodecGenerator.PyName(type.Definition.Name);
            code.AppendLine($"def encode_{symbol}(value: {symbol}) -> bytes:");
            code.AppendLine("    values = {}");
            foreach (var leaf in leaves.Where(l => !l.Automatic))
            {
                string path = "value." + string.Join(".", leaf.Access);
                code.AppendLine($"    if {path} is not None:");
                code.AppendLine($"        values[{PortableCodecGenerator.PyName(leaf.Key)}] = {path}");
            }
            code.AppendLine($"    return encode({key}, values)").AppendLine().AppendLine();
            code.AppendLine($"def decode_{symbol}(data: bytes) -> {symbol}:");
            code.AppendLine($"    fields = decode({key}, data)");
            code.AppendLine($"    value = {symbol}()");
            foreach (var leaf in leaves)
                code.AppendLine($"    value.{string.Join(".", leaf.Access)} = fields.get({PortableCodecGenerator.PyName(leaf.Key)})");
            code.AppendLine("    return value").AppendLine().AppendLine();
        }
        return code.ToString();
    }
}
