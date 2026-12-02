using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace TrafficLab;

internal enum DictionaryKind { General, Technical, Code }

internal sealed class TranslationDictionaries
{
    private readonly NameDictionary[] dictionaries = [
        ReadStarter(DictionaryKind.General), ReadStarter(DictionaryKind.Technical), ReadStarter(DictionaryKind.Code)
    ];

    internal NameDictionary this[DictionaryKind kind] { get => dictionaries[(int)kind]; set => dictionaries[(int)kind] = value; }

    internal static string FileName(DictionaryKind kind) => kind switch {
        DictionaryKind.General => "general-ja-en.csv", DictionaryKind.Technical => "technical-ja-en.csv", _ => "english-to-code.csv"
    };

    internal static byte[] CsvBytes(NameDictionary table, DictionaryKind kind) =>
        [0xEF, 0xBB, 0xBF, .. Format.Utf8.GetBytes(table.ToCsv(kind == DictionaryKind.Code))];

    private static NameDictionary ReadStarter(DictionaryKind kind)
    {
        using var stream = typeof(TranslationDictionaries).Assembly.GetManifestResourceStream("TrafficLab.Dictionary." + FileName(kind))
            ?? throw new InvalidDataException("同梱の辞書が見つかりません。");
        using var reader = new StreamReader(stream, Format.Utf8);
        return NameDictionary.Parse(reader.ReadToEnd(), kind == DictionaryKind.Code);
    }

    // Technical spans are locked before general dictionary lookup, even when a general
    // entry could cover more characters. An approved technical phrase is not split.
    internal string Translate(string input)
    {
        if (input is not { Length: >= 1 and <= 120 }) return null;
        var general = this[DictionaryKind.General];
        var matches = this[DictionaryKind.Technical].Matches(input);
        if (matches.Length == 0) return general.TranslateKnown(input);
        var english = new List<string>();
        int offset = 0;
        foreach (var match in matches)
        {
            if (!AddGap(input[offset..match.Start], general, english)) return null;
            english.Add(match.English);
            offset = match.Start + match.Length;
        }
        if (!AddGap(input[offset..], general, english)) return null;
        string result = string.Join(' ', english);
        return result.Length <= 120 ? result : null;
    }

    internal string[] UnknownParts(string[] tokens)
    {
        // Run the Windows segmentation only on the gaps left after recognizing known terms.
        var technical = this[DictionaryKind.Technical];
        var general = this[DictionaryKind.General];
        return tokens.Where(token => token.Length > 0 && general.TranslateKnown(token) == null &&
            technical.TranslateKnown(token) == null).Distinct(StringComparer.Ordinal).ToArray();
    }

    internal string[] UntranslatedSpans(string input)
    {
        var technical = this[DictionaryKind.Technical];
        var general = this[DictionaryKind.General];
        var spans = new List<string>();
        int offset = 0;
        foreach (var known in technical.Matches(input))
        {
            Add(input[offset..known.Start]);
            offset = known.Start + known.Length;
        }
        Add(input[offset..]);
        return spans.ToArray();

        void Add(string gap)
        {
            gap = gap.Trim(' ', '\u3000', '・', '_', '-');
            if (gap.Length > 0 && general.TranslateKnown(gap) == null) spans.Add(gap);
        }
    }

    private static bool AddGap(string gap, NameDictionary general, List<string> english)
    {
        gap = gap.Trim(' ', '\u3000', '・', '_', '-');
        if (gap.Length == 0) return true;
        string translated = general.TranslateKnown(gap);
        if (translated == null) return false;
        english.Add(translated);
        return true;
    }
}
