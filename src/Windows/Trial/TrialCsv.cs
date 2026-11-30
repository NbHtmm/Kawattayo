using System.Text;
using System.Text.RegularExpressions;

namespace ShareFileWatch;

internal static class TrialCsv
{
    internal static readonly string[] Headers = ["試験番号", "試験大", "試験中", "試験小", "詳細項目", "試験手順", "試験規格"];

    internal static TrialCase[] Parse(byte[] bytes, bool allowEmpty = false, TrialCsvImportOptions? options = null)
    {
        options ??= new();
        options.Validate();
        var rows = ReadRows(Decode(bytes)).ToArray();
        if (rows.Length == 0)
            throw new IOException("CSVに試験項目がありません。");

        var mapping = ResolveMapping(rows, options);
        // ファイルから大きく外れる開始位置を、差分取り込みでの全件削除候補にしない。
        if (options.DataStart - 1 > rows.Length)
            throw new IOException($"CSV レコード {options.DataStart}：データ開始位置がファイルの範囲外です。");

        int requiredIndex = mapping.Take(Headers.Length).Max();
        int sourceIdColumn = mapping[^1];
        if (options.SourceIdColumn is not null)
            requiredIndex = Math.Max(requiredIndex, sourceIdColumn);

        var sourceIds = new HashSet<string>(StringComparer.Ordinal);
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<TrialCase>();
        for (int index = options.DataStart - 1; index < rows.Length; index++)
        {
            var row = rows[index];
            if (row.All(string.IsNullOrWhiteSpace)) continue;
            if (row.Length <= requiredIndex)
                throw new IOException($"CSV レコード {index + 1}：{row.Length + 1}列目以降が不足しています。");
            string sourceId = sourceIdColumn >= 0 && sourceIdColumn < row.Length ? row[sourceIdColumn].Trim() : "";
            if (sourceId.Length != 0 && !sourceIds.Add(sourceId))
                throw new IOException($"CSV レコード {index + 1}：項目IDが重複しています：{sourceId}");
            result.Add(CreateCase(mapping.Take(Headers.Length).Select(i => row[i]).ToArray(), ids, index + 1) with { SourceId = sourceId });
        }
        return allowEmpty || result.Count > 0 ? result.ToArray() : throw new IOException("CSVに試験項目がありません。");
    }

    /// <summary>明示番号を優先し、未指定の項目だけ見出しで解決する。</summary>
    private static int[] ResolveMapping(string[][] rows, TrialCsvImportOptions options)
    {
        int?[] columns = options.Columns;
        if (options.HeaderRecord is not { } headerRecord)
            return columns.Select(number => number.GetValueOrDefault() - 1).ToArray();
        if (headerRecord > rows.Length)
            throw new IOException($"CSV レコード {headerRecord}：指定した見出しがありません。");

        var names = Headers.Append("項目ID").ToArray();
        var header = rows[headerRecord - 1];
        var result = columns.Select((number, index) =>
            number is { } specified ? specified - 1 : FindHeader(header, names[index], headerRecord, index == Headers.Length)).ToArray();
        if (result.Where(index => index >= 0).Distinct().Count() != result.Count(index => index >= 0))
            throw new IOException($"CSV レコード {headerRecord}：見出しと列番号の設定が同じ列を指しています。");
        return result;
    }

    private static int FindHeader(string[] header, string name, int record, bool optional)
    {
        int found = -1;
        for (int column = 0; column < header.Length; column++)
        {
            if (header[column].Trim() != name) continue;
            if (found >= 0)
                throw new IOException($"CSV レコード {record}：列「{name}」が重複しています。");
            found = column;
        }
        if (found < 0 && !optional)
            throw new IOException($"CSV レコード {record}：列「{name}」がありません。");
        return found;
    }

    internal static int[] ReadColumns(string[] header, string[] required)
    {
        foreach (string name in required)
        {
            int count = header.Count(value => value.Trim() == name);
            if (count != 1) throw new IOException($"CSV 1行目：列「{name}」が{(count == 0 ? "ありません" : "重複しています")}。");
        }
        return required.Select(name => Array.FindIndex(header, value => value.Trim() == name)).ToArray();
    }

    internal static TrialCase CreateCase(string[] values, HashSet<string> ids, int record)
    {
        var id = values[0].Trim();
        if (!ValidId(id) || !ids.Add(id))
            throw new IOException($"CSV レコード {record}：試験番号の形式または重複を確認してください：{id}");
        _ = TrialFolders.Segment(id);
        return new(id, values[1], values[2], values[3], values[4], values[5], values[6]);
    }

    internal static bool ValidId(string id) =>
        Regex.IsMatch(id, @"^[^-]+-[^-]+-[^-]+-[^-]+$", RegexOptions.CultureInvariant) &&
        !id.Any(char.IsControl) && id.Split('-').All(x => !string.IsNullOrWhiteSpace(x));

    internal static byte[] EncodeRows(IEnumerable<string[]> rows)
    {
        var content = new StringBuilder();
        foreach (var row in rows)
            content.AppendJoin(',', row.Select(Escape)).Append("\r\n");
        return [..Encoding.UTF8.GetPreamble(), ..Encoding.UTF8.GetBytes(content.ToString())];
    }

    private static string Escape(string field) => field.Contains(',') || field.Contains('"') || field.Contains('\r') || field.Contains('\n')
        ? "\"" + field.Replace("\"", "\"\"") + "\"" : field;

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
    internal static IEnumerable<string[]> ReadRows(string text)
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
