using TrafficLab;

namespace ShareFileWatch;

/// @brief 図の行の種類。Cells はビットの升目（大きさが決まらない項目が、前の項目の後ろから行の端までを占めることもある）、Band は行の先頭から始まる大きさが決まらない項目の帯、Folded は長い項目をたたんだ行、Branch は分岐の見出し。
internal enum DiagramRowKind { Cells, Band, Folded, Branch }

/// @brief 図の 1 行。OffsetBits は行の左端のビット位置。Relative のときは、可変長の項目の後ろからの位置（バイトの中の位置は引き継ぐ）。
internal sealed record DiagramRow(DiagramRowKind Kind, int OffsetBits, bool Relative);

/// @brief 項目のうち 1 行に載る部分。Field は定義内の項目の番号。Folded はたたんだ行数（たたんでいなければ 0）。
internal sealed record DiagramPiece(int Field, int Row, int Start, int Bits, bool First, bool Last, int Folded = 0, DiagramVariableSpan? Variable = null);

/// @brief 可変長の推定範囲。OmittedBits が正なら、その数の途中のビットを行にまとめて描く。
internal sealed record DiagramVariableExtent(long MinBits, long MaxBits, bool Estimated = false);
internal sealed record DiagramVariableSpan(DiagramVariableExtent? Extent, long OffsetBits, long OmittedBits = 0);

/// @brief 部品を入れられる場所。Index は定義内の挿入位置。分岐の中なら、その分岐の選択項目と値を持つ。
internal sealed record DiagramGap(int Row, int Bit, int Index, string? WhenField = null, string? WhenEquals = null);

/// @brief 同じ条件が続く分岐のまとまり。見出しの行から最後の項目の行までを枠で囲む。
internal sealed record DiagramBranch(int HeaderRow, int LastRow, int FirstField, int LastField, string Selector, string Value);

/// @brief 図の全体。TotalBits は全体の大きさ（可変長を含むときは null）、FixedBits は先頭から大きさが決まっている部分。
internal sealed record MessageDiagram(
    IReadOnlyList<DiagramRow> Rows, IReadOnlyList<DiagramPiece> Pieces, IReadOnlyList<DiagramGap> Gaps,
    IReadOnlyList<DiagramBranch> Branches, DiagramGap End, int? TotalBits, int FixedBits);

/// @brief メッセージの項目を「1 行 = 4 バイト」の図に割り付ける。画面の部品や座標には依存しない。
internal static class MessageDiagramLayout
{
    internal const int RowBits = 32;
    // 途中の行がこれより多い項目は、途中をまとめて 1 行で表す。
    internal const int FoldAbove = 2;
    internal const int RepeatFoldCount = 12;

    /// @brief 項目の大きさをビット数で返す。可変長・未設定・参照先が不明のときは null。
    internal static int? FixedBits(MessageField field, IReadOnlyDictionary<string, MessageFormat> definitions, int depth = 0)
    {
        bool validBits = field.Bits is >= 1 and <= MessageCodec.MaxIntegerBits;
        switch (field.Kind)
        {
            case "UInt":
                return validBits ? field.Bits : null;
            case "Hex" or "Text":
                return string.IsNullOrEmpty(field.LengthFrom) && string.IsNullOrEmpty(field.TerminatorHex) && field.Bytes is >= 1 and <= Format.MaxMessageBytes ? field.Bytes * 8 : null;
            case "Struct":
                return StructureBits(field.Structure, definitions, depth);
            case "Repeat":
                // 回数を数値項目で決める繰り返しは、送るたびに大きさが変わる。
                if (!string.IsNullOrEmpty(field.CountFrom) || field.Count is < 1 or > FormatSchema.MaxFixedRepeat)
                {
                    return null;
                }
                int? element = string.IsNullOrEmpty(field.Structure)
                    ? (validBits ? field.Bits : null)
                    : StructureBits(field.Structure, definitions, depth);
                return element is > 0 && element <= Format.MaxMessageBytes * 8 / field.Count ? element * field.Count : null;
            default:
                return null;
        }
    }

    private static int? StructureBits(string? name, IReadOnlyDictionary<string, MessageFormat> definitions, int depth)
    {
        // 参照先がない、または入れ子が深すぎる（循環を含む）ときは大きさを決めない。
        if (string.IsNullOrEmpty(name) || depth >= FormatSchema.MaxDepth || !definitions.TryGetValue(name, out var nested) || !nested.IsStructure)
        {
            return null;
        }
        int total = 0;
        foreach (var field in nested.Fields)
        {
            // 分岐を含む共通型は、値によって大きさが変わる。
            if (!string.IsNullOrEmpty(field.WhenField) || FixedBits(field, definitions, depth + 1) is not { } bits)
            {
                return null;
            }
            total += bits;
            if (total > Format.MaxMessageBytes * 8) return null;
        }
        return total;
    }

    /// @brief 図のブロックに添える説明（種類と大きさ）。bits は FixedBits の結果。
    internal static string Describe(MessageField field, int? bits)
    {
        string size = bits is not { } known ? "可変長" : known % 8 == 0 ? $"{known / 8} バイト" : $"{known} ビット";
        string text = field.Kind switch
        {
            "UInt" => RoleText(field) + $"{field.Bits} ビット" + (field.LittleEndian ? "・LE" : ""),
            "Hex" => string.IsNullOrEmpty(field.LengthFrom) ? $"バイト列 {field.Bytes} バイト" : $"バイト列・長さは「{field.LengthFrom}」の値",
            "Text" => string.IsNullOrEmpty(field.LengthFrom) ? $"文字列 {field.Bytes} バイト" : $"文字列・長さは「{field.LengthFrom}」の値",
            "Struct" => string.IsNullOrEmpty(field.Structure) ? "共通型（未選択）"
                : $"共通型 {field.Structure}・{size}" + (field.Values is { Count: > 0 } values ? $"・値 {values.Count} 件" : ""),
            "Repeat" => (string.IsNullOrEmpty(field.Structure) ? $"{field.Bits} ビット" : field.Structure) + " × " +
                (string.IsNullOrEmpty(field.CountFrom) ? $"{field.Count} 回" : $"「{field.CountFrom}」の値（最大 {field.MaxCount} 回）"),
            _ => field.Kind ?? ""
        };
        // 役割のある項目は、指定がなくてもヘッダとして扱う。
        return field.IsHeader || !string.IsNullOrEmpty(field.Role) ? text + "・ヘッダ" : text;
    }

    /// @brief 役割の表示名。役割がなければ null。
    internal static string? RoleName(string? role) => role switch
    {
        "ProtocolId" => "プロトコルID",
        "MessageId" => "メッセージID",
        "Size" => "メッセージサイズ",
        _ => null
    };

    /// @brief メッセージサイズの数え方を「ヘッダを含む全体・バイト単位」のように示す。
    internal static string SizeRule(MessageField field) =>
        (field.SizeBody ? "ヘッダより後ろ" : "ヘッダを含む全体") + "・" + (field.SizeUnit <= 1 ? "バイト単位" : $"{field.SizeUnit} バイト単位");

    private static string RoleText(MessageField field) => field.Role switch
    {
        "Size" => $"メッセージサイズ（自動・{SizeRule(field)}）・",
        { Length: > 0 } role => (RoleName(role) ?? role) + "・",
        _ => ""
    };

    /// @brief 項目を上から順に図へ割り付ける。
    internal static MessageDiagram Arrange(IReadOnlyList<MessageField> fields, IReadOnlyDictionary<string, MessageFormat> definitions,
        IReadOnlyList<DiagramVariableExtent?>? variableExtents = null)
    {
        var builder = new Builder(fields, definitions, variableExtents);
        return builder.Run();
    }

    private sealed class Builder(IReadOnlyList<MessageField> fields, IReadOnlyDictionary<string, MessageFormat> definitions,
        IReadOnlyList<DiagramVariableExtent?>? variableExtents)
    {
        private readonly List<DiagramRow> _rows = [];
        private readonly List<DiagramPiece> _pieces = [];
        private readonly List<DiagramGap> _gaps = [];
        private readonly List<DiagramBranch> _branches = [];
        // いまの位置（ビット）。_relative のときは、大きさが決まらない項目の後ろから数えた位置。
        private int _position;
        private bool _relative;
        // 途中まで埋まっている升目の行。なければ -1。
        private int _open = -1;
        private int _fixedBits;
        private bool _fixedEnded;

        internal MessageDiagram Run()
        {
            int index = 0;
            while (index < fields.Count)
            {
                // 条件のない項目は、そのまま続けて並べる。
                if (string.IsNullOrEmpty(fields[index].WhenField))
                {
                    Place(index, null, null);
                    index++;
                    continue;
                }
                index = PlaceBranches(index);
            }
            // 末尾に追加する場所として、空きのある行を必ず用意する。
            int row = OpenRow();
            var end = new DiagramGap(row, _position % RowBits, fields.Count);
            _gaps.Add(end);
            return new(_rows, _pieces, _gaps, _branches, end, _relative ? null : _position, _fixedBits);
        }

        /// @brief 続いている分岐をまとめて並べる。どの分岐も、分岐の手前と同じ位置から始まる。
        private int PlaceBranches(int index)
        {
            int start = _position;
            bool relative = _relative;
            _fixedEnded = true;
            while (index < fields.Count && !string.IsNullOrEmpty(fields[index].WhenField))
            {
                var head = fields[index];
                int first = index;
                _position = start;
                _relative = relative;
                _open = -1;
                int header = _rows.Count;
                _rows.Add(new(DiagramRowKind.Branch, start, relative));
                _gaps.Add(new(header, 0, first, head.WhenField, head.WhenEquals));
                // 同じ選択項目・同じ値が続く間を、1 つの分岐として並べる。
                while (index < fields.Count && fields[index].WhenField == head.WhenField && fields[index].WhenEquals == head.WhenEquals)
                {
                    Place(index, head.WhenField, head.WhenEquals);
                    index++;
                }
                _branches.Add(new(header, _rows.Count - 1, first, index - 1, head.WhenField, head.WhenEquals ?? ""));
            }
            // どの値にも当てはまらなければ分岐の項目は送らないため、分岐の後ろの位置は決まらない。
            _open = -1;
            _relative = true;
            _position = 0;
            return index;
        }

        private void Place(int index, string? whenField, string? whenEquals)
        {
            // 大きさが決まる項目は升目に、決まらない項目は帯にする。
            if (FixedBits(fields[index], definitions) is { } bits)
            {
                PlaceCells(index, bits, whenField, whenEquals);
                return;
            }
            PlaceBand(index, whenField, whenEquals);
        }

        private int OpenRow()
        {
            // 埋めている途中の行があれば、その続きに置く。
            if (_open >= 0)
            {
                return _open;
            }
            _rows.Add(new(DiagramRowKind.Cells, _position - _position % RowBits, _relative));
            _open = _rows.Count - 1;
            return _open;
        }

        private void PlaceCells(int index, int bits, string? whenField, string? whenEquals)
        {
            int column = _position % RowBits;
            int head = Math.Min(bits, RowBits - column);
            int middle = (bits - head) / RowBits;
            int tail = (bits - head) % RowBits;
            // 行の端でちょうど終わる項目は、最後の 1 行を「終わりの部分」として見せる（大きさを変えるつまみを置くため）。
            if (tail == 0 && middle > 0)
            {
                middle--;
                tail = RowBits;
            }
            int row = OpenRow();
            _gaps.Add(new(row, column, index, whenField, whenEquals));
            bool single = middle == 0 && tail == 0;
            _pieces.Add(new(index, row, column, head, First: true, Last: single));
            _position += head;
            // 途中の行が多い項目は、1 行にたたむ。
            bool longRepeat = fields[index].Kind == "Repeat" && fields[index].Count >= RepeatFoldCount;
            if (middle > FoldAbove || (longRepeat && middle > 0))
            {
                _rows.Add(new(DiagramRowKind.Folded, _position, _relative));
                _pieces.Add(new(index, _rows.Count - 1, 0, RowBits, First: false, Last: false, Folded: middle));
                _position += middle * RowBits;
                middle = 0;
            }
            for (int i = 0; i < middle; i++)
            {
                _rows.Add(new(DiagramRowKind.Cells, _position, _relative));
                _pieces.Add(new(index, _rows.Count - 1, 0, RowBits, First: false, Last: false));
                _position += RowBits;
            }
            // 残りがあれば、次の行の左端から置く。
            if (tail > 0)
            {
                _rows.Add(new(DiagramRowKind.Cells, _position, _relative));
                _pieces.Add(new(index, _rows.Count - 1, 0, tail, First: false, Last: true));
                _position += tail;
            }
            // 埋めている途中の行は常に最後の行なので、項目の終わりも最後の行にある。
            int last = _rows.Count - 1;
            int end = _position % RowBits;
            _open = end == 0 ? -1 : last;
            _gaps.Add(new(last, end == 0 ? RowBits : end, index + 1, whenField, whenEquals));
            // 可変長の項目や分岐より前だけを、先頭の固定部分として数える。
            if (!_fixedEnded)
            {
                _fixedBits = _position;
            }
        }

        private void PlaceBand(int index, string? whenField, string? whenEquals)
        {
            _fixedEnded = true;
            int phase = _position % 8;
            int column = _position % RowBits;
            int row = _open;
            // 行の先頭から始まるときだけ、帯の行を新しく作る（バイトの途中から続くときは、その分だけ右から始める）。
            // 埋めている途中の行があるときは、前の項目のすぐ後ろから行の端までを帯にして、間を空けずに送ることを図でも示す。
            if (row < 0)
            {
                column = phase;
                _rows.Add(new(DiagramRowKind.Band, _position - phase, _relative));
                row = _rows.Count - 1;
            }
            _open = -1;
            _gaps.Add(new(row, column, index, whenField, whenEquals));
            int end;
            if (variableExtents?[index] is { MaxBits: > 0 } extent)
            {
                (row, end) = PlaceVariableMaximum(index, row, column, extent);
            }
            else
            {
                end = RowBits;
                _pieces.Add(new(index, row, column, RowBits - column, First: true, Last: true,
                    Variable: variableExtents is null ? null : new DiagramVariableSpan(variableExtents[index], 0)));
            }
            _gaps.Add(new(row, end, index + 1, whenField, whenEquals));
            // 最大幅は表示用で実際の位置に足さない。可変長の後ろは相対位置で数え直す。
            _relative = true;
            _position = fields[index].Kind == "Padding" ? 0 : phase;
        }

        /// @brief 上限まではビットの目盛りに合わせ、長ければ途中を 1 行にまとめる。後続項目の実オフセットは変えない。
        private (int Row, int End) PlaceVariableMaximum(int index, int row, int column, DiagramVariableExtent extent)
        {
            int first = (int)Math.Min(extent.MaxBits, RowBits - column);
            long remaining = extent.MaxBits - first;
            _pieces.Add(new(index, row, column, first, First: true, Last: remaining == 0, Variable: new(extent, 0)));
            if (remaining == 0) return (row, column + first);

            long offset = first;
            long middle = (remaining - 1) / RowBits;
            if (middle > FoldAbove)
            {
                long omitted = middle * RowBits;
                _rows.Add(new(DiagramRowKind.Folded, 0, true));
                _pieces.Add(new(index, _rows.Count - 1, 0, RowBits, First: false, Last: false, Variable: new(extent, offset, omitted)));
                offset += omitted;
                remaining -= omitted;
            }
            // 先頭と末尾に加え、途中の行が 2 行以下の場合だけ、そのまま見せる。
            while (remaining > 0)
            {
                int width = (int)Math.Min(remaining, RowBits);
                _rows.Add(new(DiagramRowKind.Band, 0, true));
                row = _rows.Count - 1;
                remaining -= width;
                _pieces.Add(new(index, row, 0, width, First: false, Last: remaining == 0, Variable: new(extent, offset)));
                offset += width;
                if (remaining == 0) return (row, width);
            }
            return (row, RowBits);
        }
    }
}
