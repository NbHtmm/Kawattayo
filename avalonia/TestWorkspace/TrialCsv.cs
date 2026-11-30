using System.Text;
using System.Text.RegularExpressions;

namespace ShareFileWatch;

internal static class TrialCsv
{
    private static readonly string[] Headers = ["試験番号", "試験大", "試験中", "試験小", "詳細項目", "試験手順", "試験規格"];

    internal static TrialCase[] Parse(byte[] bytes)
    {
        var rows = ReadRows(Decode(bytes)).ToArray();
        if (rows.Length < 2) throw new IOException("CSVに試験項目がありません。");
        var header = rows[0];
        foreach (string name in Headers)
        {
            int count = header.Count(value => value.Trim() == name);
            if (count != 1) throw new IOException($"CSV 1行目：列「{name}」が{(count == 0 ? "ありません" : "重複しています")}。");
        }
        var columns = Headers.Select(name => Array.FindIndex(header, value => value.Trim() == name)).ToArray();
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<TrialCase>();
        for (int index = 1; index < rows.Length; index++)
        {
            var row = rows[index];
            if (row.All(string.IsNullOrWhiteSpace)) continue;
            if (row.Length <= columns.Max())
                throw new IOException($"CSV レコード {index + 1}：{row.Length + 1}列目以降が不足しています。");
            var v = columns.Select(i => row[i]).ToArray();
            var id = v[0].Trim();
            if (!Regex.IsMatch(id, @"^[^-]+-[^-]+-[^-]+-[^-]+$", RegexOptions.CultureInvariant) ||
                id.Any(char.IsControl) || !ids.Add(id))
                throw new IOException($"CSV レコード {index + 1}、{columns[0] + 1}列目：試験番号の形式または重複を確認してください：{id}");
            result.Add(new(id, v[1], v[2], v[3], v[4], v[5], v[6]));
        }
        return result.Count > 0 ? result.ToArray() : throw new IOException("CSVに試験項目がありません。");
    }

    internal static string Decode(byte[] bytes)
    {
        if (bytes.AsSpan().StartsWith(new byte[] { 255, 254 })) return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes.AsSpan().StartsWith(new byte[] { 254, 255 })) return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        int start = bytes.AsSpan().StartsWith(new byte[] { 239, 187, 191 }) ? 3 : 0;
        try { return new UTF8Encoding(false, true).GetString(bytes, start, bytes.Length - start); }
        catch (DecoderFallbackException) when (start == 0)
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding(932, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback).GetString(bytes);
        }
    }

    // 引用中の改行・空行は、Excelのセル内の表示と対応するようそのまま残す。
    private static IEnumerable<string[]> ReadRows(string text)
    {
        var row = new List<string>();
        var cell = new StringBuilder();
        var inQuotes = false;
        var closed = false;
        int record = 1;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (inQuotes)
            {
                if (c != '"') cell.Append(c);
                else if (i + 1 < text.Length && text[i + 1] == '"') { cell.Append('"'); i++; }
                else { inQuotes = false; closed = true; }
                continue;
            }
            if (closed && c is not (',' or '\r' or '\n')) throw new IOException($"CSV レコード {record}、{row.Count + 1}列目：引用符の後に不正な文字があります。");
            if (c == '"')
            {
                if (cell.Length != 0) throw new IOException($"CSV レコード {record}、{row.Count + 1}列目：引用符がセルの途中にあります。");
                inQuotes = true; continue;
            }
            if (c is not (',' or '\r' or '\n')) { cell.Append(c); continue; }
            row.Add(cell.ToString()); cell.Clear(); closed = false;
            if (c == ',') continue;
            if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
            yield return row.ToArray();
            record++; row.Clear();
        }
        if (inQuotes) throw new IOException($"CSV レコード {record}、{row.Count + 1}列目：引用符が閉じていません。");
        if (row.Count > 0 || cell.Length > 0 || closed) { row.Add(cell.ToString()); yield return row.ToArray(); }
    }
}