using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.VisualBasic.FileIO;

namespace TrafficLab;

internal sealed class NameDictionary
{
    private static readonly Regex Word = new("[A-Z]+(?=[A-Z][a-z]|[0-9]|$)|[A-Z]?[a-z]+|[A-Z]+|[0-9]+",
        RegexOptions.CultureInvariant);
    internal static readonly NameDictionary Technical = new(new[] {
        ("受信", "Receive"), ("送信", "Send"), ("データ", "Data"), ("バッファ", "Buffer"),
        ("時刻", "Time"), ("緯度", "Latitude"), ("経度", "Longitude"), ("長さ", "Length")
    });
    internal static readonly NameDictionary Abbreviations = new(new[] { ("Receive", "Rcv"), ("Send", "Snd") }, code: true);
    internal const int MaxRows = 2048;

    private readonly Dictionary<string, string> entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly string[] longestFirst;
    private readonly Dictionary<string, string> tokenAliases = new(StringComparer.OrdinalIgnoreCase);
    private int maxAliasWords;
    internal IEnumerable<(string From, string To)> Rows => entries.Select(x => (x.Key, x.Value));

    internal NameDictionary(IEnumerable<(string From, string To)> pairs, bool code = false)
    {
        foreach (var (rawFrom, rawTo) in pairs)
        {
            string from = rawFrom?.Trim(), to = rawTo?.Trim();
            if (entries.Count >= MaxRows || !IsCell(from) || !IsCell(to) ||
                (code && !ProtocolNames.IsIdentifier(to)) || !entries.TryAdd(from, to))
                throw new InvalidDataException($"辞書の用語「{from}」が重複しているか、空・長すぎる・不正です。略称は半角英数字と _ で入力してください。");
            if (code)
            {
                string[] words = Words(from);
                if (!IsEnglish(from) || !tokenAliases.TryAdd(string.Join(' ', words), to))
                    throw new InvalidDataException($"略称辞書の「{from}」が不正、または英単語に分けた後に重複しています。");
                maxAliasWords = Math.Max(maxAliasWords, words.Length);
            }
        }
        longestFirst = entries.Keys.OrderByDescending(s => s.Length).ToArray();
    }

    private static bool IsCell(string value) => value is { Length: >= 1 and <= 120 } &&
        value.All(c => !char.IsControl(c) && c is not ('\u2028' or '\u2029')) &&
        value[0] is not ('=' or '+' or '-' or '@');

    internal string Exact(string input) => entries.GetValueOrDefault(input);

    internal string TranslateKnown(string input)
    {
        if (Exact(input) is { } exact) return exact;
        if (IsEnglish(input)) return input;
        var resolved = new string[input.Length + 1];
        resolved[^1] = "";
        for (int i = input.Length - 1; i >= 0; i--)
        {
            if (char.IsWhiteSpace(input[i]) || input[i] is '・' or '_' or '-')
                resolved[i] = resolved[i + 1];
            else
                foreach (string term in longestFirst)
                    if (input.AsSpan(i).StartsWith(term, StringComparison.OrdinalIgnoreCase) &&
                        resolved[i + term.Length] is { } tail)
                    {
                        resolved[i] = entries[term] + (tail.Length == 0 ? "" : " " + tail);
                        break;
                    }
        }
        return resolved[0];
    }

    internal (int Start, int Length, string English)[] Matches(string input)
    {
        var found = new List<(int, int, string)>();
        for (int i = 0; i < input.Length;)
        {
            string term = longestFirst.FirstOrDefault(t => input.AsSpan(i).StartsWith(t, StringComparison.OrdinalIgnoreCase));
            if (term == null) { i++; continue; }
            found.Add((i, term.Length, entries[term]));
            i += term.Length;
        }
        return found.ToArray();
    }

    internal string[] PreferredTerms(string input)
    {
        var terms = new List<string>();
        for (int i = 0; i < input.Length;)
        {
            string term = longestFirst.FirstOrDefault(t => input.AsSpan(i).StartsWith(t, StringComparison.OrdinalIgnoreCase));
            if (term == null) { i++; continue; }
            terms.Add(entries[term]);
            i += term.Length;
        }
        return terms.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    internal static string VerifyTerms(string result, string[] terms)
    {
        if (result == null) return null;
        result = Regex.Replace(result.Trim(), @"[ \t]+", " ");
        if (!IsEnglish(result)) return null;
        foreach (string term in terms)
        {
            var matcher = new Regex(@"(?<![A-Za-z0-9_])" + Regex.Escape(term) + @"(?![A-Za-z0-9_])",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            if (!matcher.IsMatch(result)) return null;
            result = matcher.Replace(result, _ => term);
        }
        return result;
    }

    internal string MakeCode(string english)
    {
        if (string.IsNullOrWhiteSpace(english)) return null;
        if (Exact(english) is { } exact && ProtocolNames.IsIdentifier(exact)) return exact;
        if (!IsEnglish(english)) return null;
        string[] words = Words(english);
        var parts = new List<string>();
        for (int i = 0; i < words.Length;)
        {
            string alias = null;
            int count = Math.Min(maxAliasWords, words.Length - i);
            while (count > 0)
            {
                if (tokenAliases.TryGetValue(string.Join(" ", words, i, count), out alias)) break;
                count--;
            }
            string word = words[i];
            parts.Add(alias ?? char.ToUpperInvariant(word[0]) + word[1..]);
            i += Math.Max(count, 1);
        }
        string code = string.Concat(parts);
        if (code.Length != 0 && char.IsAsciiDigit(code[0])) code = "Field" + code;
        return ProtocolNames.IsIdentifier(code) ? code : null;
    }

    private static string[] Words(string text) => Word.Matches(text).Select(match => match.Value).ToArray();

    private static bool IsEnglish(string value) => value is { Length: >= 1 and <= 120 } &&
        value.Any(char.IsAsciiLetter) && value.All(c => char.IsAsciiLetterOrDigit(c) ||
            c is ' ' or '-' or '_' or '(' or ')' or '/' or '.' or ',' or '\'' or '&' or '%');

    internal static NameDictionary Read(string path, bool code)
    {
        const int max = 256 * 1024;
        using var file = File.OpenRead(path);
        if (file.Length > max) throw new InvalidDataException("CSVは最大256 KBです。");
        byte[] bytes = new byte[(int)file.Length];
        file.ReadExactly(bytes);
        if (file.ReadByte() != -1) throw new InvalidDataException("CSVが読込中に変更されました。");
        return Parse(Format.Utf8.GetString(bytes).TrimStart('\uFEFF'), code);
    }

    internal static NameDictionary Parse(string text, bool code)
    {
        using var parser = new TextFieldParser(new StringReader(text)) { HasFieldsEnclosedInQuotes = true };
        parser.SetDelimiters(",");
        string[] header = code ? ["english", "code"] : ["japanese", "english"];
        if (parser.EndOfData || !parser.ReadFields().SequenceEqual(header, StringComparer.OrdinalIgnoreCase))
            throw new InvalidDataException($"CSVの先頭行は {string.Join(",", header)} にしてください。");
        var pairs = new List<(string, string)>();
        while (!parser.EndOfData)
        {
            var fields = parser.ReadFields();
            if (fields.Length != 2 || pairs.Count >= MaxRows)
                throw new InvalidDataException($"CSVは2列、最大{MaxRows}行です。{parser.LineNumber - 1}行目を確認してください。");
            pairs.Add((fields[0], fields[1]));
        }
        return new NameDictionary(pairs, code);
    }

    internal string ToCsv(bool code)
    {
        static string Quote(string field) => "\"" + field.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
        return (code ? "english,code" : "japanese,english") + "\r\n" +
            string.Concat(Rows.Select(row => Quote(row.From) + "," + Quote(row.To) + "\r\n"));
    }
}
