namespace ShareFileWatch;

/// <summary>試験仕様CSVに対する1始まりのレコード番号・列番号。</summary>
internal sealed record TrialCsvImportOptions
{
    // ヘッダーなしは null。開始位置の null はヘッダーの次、ヘッダーなしなら先頭を使う。
    public int? HeaderRecord { get; init; } = 1;
    public int? FirstDataRecord { get; init; }
    public int? NumberColumn { get; init; }
    public int? MajorColumn { get; init; }
    public int? MiddleColumn { get; init; }
    public int? MinorColumn { get; init; }
    public int? TitleColumn { get; init; }
    public int? ProcedureColumn { get; init; }
    public int? CriteriaColumn { get; init; }
    public int? SourceIdColumn { get; init; }

    internal int?[] Columns =>
        [NumberColumn, MajorColumn, MiddleColumn, MinorColumn, TitleColumn, ProcedureColumn, CriteriaColumn, SourceIdColumn];

    internal int DataStart => FirstDataRecord ?? (HeaderRecord is { } header ? header + 1 : 1);

    internal void Validate()
    {
        // ヘッダーとデータが重なる設定や、不正な列番号は取り込み前に拒否する。
        if (HeaderRecord is < 1 or >= int.MaxValue || FirstDataRecord is < 1 ||
            HeaderRecord is { } header && DataStart <= header)
        {
            throw new ArgumentException("レコード番号は1以上で指定し、データ開始は見出しより後にしてください。");
        }

        var columns = Columns;
        if (columns.Any(column => column is < 1))
        {
            throw new ArgumentException("列番号は1以上で指定してください。");
        }
        if (columns.OfType<int>().GroupBy(column => column).Any(group => group.Count() > 1))
        {
            throw new ArgumentException("同じCSV列を複数の項目に割り当てることはできません。");
        }
        if (HeaderRecord is null && columns.Take(7).Any(column => column is null))
        {
            throw new ArgumentException("見出しなしの場合は、項目IDを除くすべての列番号を指定してください。");
        }
    }
}
