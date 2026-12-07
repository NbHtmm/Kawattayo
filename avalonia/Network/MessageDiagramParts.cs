using TrafficLab;

namespace ShareFileWatch;

/// @brief 図に入れられる部品。Structure は共通型の部品だけ、Align（そろえる境界のビット数）は予備の部品だけが持つ。
internal sealed record DiagramPart(string Id, string Label, string Tip, string? Structure = null, int Align = 0);

/// @brief 図での編集（部品の追加・並べ替え・大きさの変更）を、項目の並びに反映する。画面の部品には依存しない。
internal static class MessageDiagramParts
{
    internal static readonly IReadOnlyList<DiagramPart> Basic =
    [
        new("uint8", "数値　8 ビット", "0～255 の数値（1 バイト）。種別やフラグの集まりに使います。"),
        new("uint16", "数値　16 ビット", "0～65,535 の数値（2 バイト）。長さや番号に使います。"),
        new("uint32", "数値　32 ビット", "0～4,294,967,295 の数値（4 バイト）。"),
        new("bit", "フラグ　1 ビット", "1 ビットの数値。続けて並べると 1 バイトを分けて使えます。"),
        new("hex", "バイト列　4 バイト", "決まった長さのバイト列。大きさは図の右端をドラッグして変えます。"),
        new("text", "文字列　8 バイト", "決まった長さの文字列（UTF-8）。"),
        new("lenhex", "長さ＋バイト列（可変長）", "長さを表す 16 ビットの数値と、その長さのバイト列を続けて入れます。"),
        new("lentext", "長さ＋文字列（可変長）", "長さを表す 16 ビットの数値と、その長さの文字列を続けて入れます。"),
        new("repeat", "繰り返し（数値 ×2）", "同じ大きさの数値を決まった回数だけ並べます。右端をドラッグすると回数が変わります。"),
        new("countrepeat", "回数＋繰り返し", "回数を表す 8 ビットの数値と、その回数だけ並ぶ数値を続けて入れます。")
    ];

    /// @brief 値によって送る項目を変える「条件分岐」の部品。種別の数値と、値が 1・2 のときだけ送る項目をまとめて入れる。
    internal static readonly IReadOnlyList<DiagramPart> Branch =
    [
        new("branch", "条件分岐（種別＋場合 1・2）", "種別を表す 8 ビットの数値と、その値が 1 のとき・2 のときだけ送る項目を入れます。"
            + "場合を増やすときは種別のブロックを右クリックして「この値で分岐する」を、値を変えるときは分岐の見出しをダブルクリックします。")
    ];

    /// @brief ヘッダによく入れる項目の部品。値はメッセージごとに決められ、メッセージサイズは送信時に自動で入る。
    internal static readonly IReadOnlyList<DiagramPart> Header =
    [
        new("protocolid", "プロトコルID", "プロトコルを見分ける数値（8 ビット）。通信マップの一覧に出し、識別条件に使えます。"),
        new("messageid", "メッセージID", "メッセージを見分ける数値（16 ビット）。共通型に入れたときは、値を埋め込み先のメッセージごとに決められます。"),
        new("size", "メッセージサイズ（自動）", "メッセージの大きさを表す数値（16 ビット）。送信時に自動で入ります。ヘッダを含めるか、何バイト単位で数えるかを選べます。")
    ];

    /// @brief 区切りにそろえるための予備の部品。入れる場所から区切りまでの大きさで作る。
    internal static readonly IReadOnlyList<DiagramPart> Padding =
    [
        new("autopad", "自動予備　バイト境界まで", "実際の送受信位置から、次のバイト境界までの予備ビットを自動で決めます。境界にそろっていれば 0 ビットです。"),
        new("pad8", "予備　バイト境界まで", "バイトの区切りまでの残りのビットを、予備の項目で埋めます。クリックすると、区切りがずれている場所に入ります。", Align: 8),
        new("pad16", "予備　2 バイト境界まで", "2 バイト（ワード）の区切りまでを、予備の項目で埋めます。", Align: 16),
        new("pad32", "予備　4 バイト境界まで", "4 バイトの区切りまでを、予備の項目で埋めます。", Align: 32)
    ];

    /// @brief 基本・条件分岐・ヘッダ用・予備の部品に、埋め込める共通型（編集中の定義自身を除く）を加えた一覧を返す。
    internal static IReadOnlyList<DiagramPart> For(IEnumerable<MessageFormat> definitions, MessageFormat? current) =>
    [
        .. Basic,
        .. Branch,
        .. Header,
        .. Padding,
        .. definitions.Where(item => item.IsStructure && !item.IsEnum && !ReferenceEquals(item, current) && !string.IsNullOrEmpty(item.Name))
            .Select(item => new DiagramPart("struct:" + item.Name, "共通型　" + item.Name, $"共通型「{item.Name}」を埋め込みます。", item.Name))
    ];

    /// @brief 部品から項目を作る。長さや回数を伴う部品は、数値の項目と本体の 2 つを返す（最後が本体）。
    /// 条件分岐の部品は、種別の数値（先頭）と、場合ごとの項目（条件つき）を返す。
    internal static List<MessageField> Create(DiagramPart part, IEnumerable<string> usedNames)
    {
        var used = usedNames.ToHashSet(StringComparer.Ordinal);
        string Name(string stem, bool numbered = false)
        {
            string name = UniqueName(stem, used, numbered);
            used.Add(name);
            return name;
        }
        // 予備の部品は、入れる場所が決まっていないときは、区切りいっぱいの大きさで作る。
        if (part.Align > 0)
        {
            return CreatePadding(part.Align, used);
        }
        // 共通型は、型の名前をそのまま項目名の候補にする。
        if (part.Structure is { } structure)
        {
            return [new() { Name = Name(NameStem(structure)), Kind = "Struct", Structure = structure, Bits = 8 }];
        }
        switch (part.Id)
        {
            case "autopad":
                return [new() { Name = Name("padding"), Kind = "Padding", AlignmentBytes = 1,
                    Names = ProtocolNames.Create("自動予備", "Padding", null, null) }];
            case "uint16":
                return [new() { Name = Name("field", numbered: true), Bits = 16 }];
            case "uint32":
                return [new() { Name = Name("field", numbered: true), Bits = 32 }];
            case "bit":
                return [new() { Name = Name("flag", numbered: true), Bits = 1 }];
            case "hex":
                return [new() { Name = Name("data"), Kind = "Hex", Bytes = 4 }];
            case "text":
                return [new() { Name = Name("text"), Kind = "Text", Bytes = 8 }];
            case "lenhex" or "lentext":
            {
                string body = Name(part.Id == "lenhex" ? "data" : "text");
                string length = Name(body + "_len");
                return
                [
                    new() { Name = length, Bits = 16, MinValue = "0", MaxValue = "65535" },
                    new() { Name = body, Kind = part.Id == "lenhex" ? "Hex" : "Text", LengthFrom = length }
                ];
            }
            case "repeat":
                return [new() { Name = Name("items"), Kind = "Repeat", Bits = 8, Count = 2 }];
            case "protocolid":
                return [new() { Name = Name("protocol_id"), Names = ProtocolNames.Create("プロトコルID", "Protocol ID", null, null), Bits = 8, Role = "ProtocolId" }];
            case "messageid":
                return [new() { Name = Name("message_id"), Names = ProtocolNames.Create("メッセージID", "Message ID", null, null), Bits = 16, Role = "MessageId" }];
            case "size":
                return [new() { Name = Name("message_size"), Names = ProtocolNames.Create("メッセージサイズ", "Message size", null, null), Bits = 16, Role = "Size" }];
            case "countrepeat":
            {
                string body = Name("items");
                string count = Name(body + "_count");
                return
                [
                    new() { Name = count, Bits = 8 },
                    new() { Name = body, Kind = "Repeat", Bits = 8, CountFrom = count, MaxCount = 4 }
                ];
            }
            case "branch":
            {
                string selector = Name("kind");
                return
                [
                    new() { Name = selector, Bits = 8 },
                    new() { Name = Name("case", numbered: true), Bits = 8, WhenField = selector, WhenEquals = "1" },
                    new() { Name = Name("case", numbered: true), Bits = 8, WhenField = selector, WhenEquals = "2" }
                ];
            }
            default:
                return [new() { Name = Name("field", numbered: true), Bits = 8 }];
        }
    }

    /// @brief 区切りまでの残りを埋める予備の項目を作る。
    internal static List<MessageField> CreatePadding(int bits, IEnumerable<string> usedNames) =>
    [
        new()
        {
            Name = UniqueName("reserved", usedNames.ToHashSet(StringComparer.Ordinal)),
            Names = ProtocolNames.Create("予備", "Reserved", null, null), Bits = bits
        }
    ];

    /// @brief index の位置に、条件（whenField・whenEquals）の項目を入れるときの開始位置（ビット）。
    /// 可変長の項目や分岐の後ろは、そこから数え直した位置を返す。
    internal static int OffsetAt(List<MessageField> fields, IReadOnlyDictionary<string, MessageFormat> definitions, int index,
        string? whenField, string? whenEquals)
    {
        int position = 0, branchStart = 0;
        MessageField? previous = null;
        for (int i = 0; i < Math.Min(index, fields.Count); i++)
        {
            var field = fields[i];
            position = Enter(position, ref branchStart, previous, field.WhenField, field.WhenEquals);
            // 大きさが決まらない項目の後ろは、そこから数え直す（大きさはバイト単位なので、バイトの中の位置は引き継ぐ）。
            position = MessageDiagramLayout.FixedBits(field, definitions) is { } bits ? position + bits : position % 8;
            previous = field;
        }
        return Enter(position, ref branchStart, previous, whenField, whenEquals);
    }

    /// @brief 手前の項目から、次の項目（条件つき）へ進むときの開始位置。どの分岐も、分岐の手前と同じ位置から始まる。
    private static int Enter(int position, ref int branchStart, MessageField? previous, string? whenField, string? whenEquals)
    {
        bool inBranch = !string.IsNullOrEmpty(whenField);
        bool wasInBranch = previous is not null && !string.IsNullOrEmpty(previous.WhenField);
        // 分岐の外：分岐の後ろは、どの場合を送ったかで位置が変わるため数え直す。
        if (!inBranch)
        {
            return wasInBranch ? 0 : position;
        }
        // 分岐の始まり：手前の位置を覚える。
        if (!wasInBranch)
        {
            branchStart = position;
            return position;
        }
        return previous!.WhenField == whenField && previous.WhenEquals == whenEquals ? position : branchStart;
    }

    /// @brief 区切り（align ビット）までに足りないビット数。そろっていれば 0。
    internal static int PaddingBits(int offset, int align) => (align - offset % align) % align;

    /// @brief 予備を入れる位置を決める。選んだ項目の後ろがそろっていなければそこ、そうでなければ最初にずれている場所。
    /// バイト境界にそろえるとき、選んだ項目の直後がビットの続きから詰めて送るバイト列・文字列なら、間には入れず、その先でそろえる。
    /// @return 挿入位置。どこもそろっていれば -1。
    internal static int PaddingIndex(List<MessageField> fields, IReadOnlyDictionary<string, MessageFormat> definitions, MessageField? selected, int align)
    {
        int After(int i) => OffsetAt(fields, definitions, i + 1, fields[i].WhenField, fields[i].WhenEquals);
        int chosen = selected is null ? -1 : fields.IndexOf(selected);
        bool off = chosen >= 0 && After(chosen) % align != 0;
        // 長さの直後の文字列のように、詰めて送る並びの途中を選んでいるときは、割って入らない。
        bool packed = off && align == 8 && chosen + 1 < fields.Count && !EndsBitRun(fields[chosen], fields[chosen + 1]) && fields[chosen + 1].Kind != "UInt";
        // 選んだ項目の後ろがそろっていなければ、そこへ入れる。
        if (off && !packed)
        {
            return chosen + 1;
        }
        // 詰めて送る並びの途中を選んでいたときは、その並びの終わりを探す。それ以外は先頭から探す。
        for (int i = packed ? chosen + 1 : 0; i < fields.Count; i++)
        {
            // そろっている場所には入れない。
            if (After(i) % align == 0)
            {
                continue;
            }
            // 末尾、またはビット単位の並びが途切れる場所（バイト境界のときだけ。バイト列・文字列の手前では途切れない）へ入れる。
            if (i == fields.Count - 1 || (align == 8 && EndsBitRun(fields[i], fields[i + 1])))
            {
                return i + 1;
            }
        }
        return -1;
    }

    /// @brief ビット単位の項目の並びが、field で終わるか。次がバイト単位の数値・共通型・繰り返しや別の分岐なら終わりとみなす。
    /// バイト列・文字列は、ビットの続きから詰めて送れるため、並びの終わりとはみなさない（末尾でそろえる）。
    private static bool EndsBitRun(MessageField field, MessageField next) =>
        next.Kind is not ("UInt" or "Hex" or "Text") || (next.Kind == "UInt" && next.Bits % 8 == 0) ||
        next.WhenField != field.WhenField || next.WhenEquals != field.WhenEquals;

    /// @brief まだ使っていない名前を返す。numbered のときは 1 から番号を付け、そうでなければ重なったときだけ 2 から付ける。
    internal static string UniqueName(string stem, ICollection<string> used, bool numbered = false)
    {
        // 番号なしの名前が空いていれば、そのまま使う。
        if (!numbered && !used.Contains(stem))
        {
            return stem;
        }
        for (int i = numbered ? 1 : 2; ; i++)
        {
            string name = stem + i;
            // 最初に空いている番号を使う。
            if (!used.Contains(name))
            {
                return name;
            }
        }
    }

    /// @brief 共通型の名前を、項目名に使える形（区切り文字なし・番号を付けても 40 文字以内）にする。
    private static string NameStem(string structure)
    {
        string stem = string.Concat(structure.Trim().Select(c => c is '.' or '[' or ']' ? '_' : c));
        return stem.Length > 36 ? stem[..36] : stem;
    }

    /// @brief 項目を指定の位置へ入れ、その場所の分岐の条件を付ける。
    /// keepOwnConditions のとき（条件分岐の部品）は、自分の条件を持つ項目（場合ごとの項目）の条件を変えない。
    internal static void Insert(List<MessageField> fields, IReadOnlyList<MessageField> added, int index, string? whenField, string? whenEquals,
        bool keepOwnConditions = false)
    {
        foreach (var field in added.Where(field => !keepOwnConditions || string.IsNullOrEmpty(field.WhenField)))
        {
            field.WhenField = string.IsNullOrEmpty(whenField) ? null : whenField;
            field.WhenEquals = string.IsNullOrEmpty(whenField) ? null : whenEquals;
        }
        fields.InsertRange(Math.Clamp(index, 0, fields.Count), added);
    }

    /// @brief 条件分岐の部品か（自分の条件を持つ項目を含むため、分岐の中へは入れられない）。
    internal static bool IsBranch(DiagramPart part) => part.Id == "branch";

    /// @brief index 以降で、分岐の外になる最初の位置を返す。分岐の中に別の分岐は作れないため、続いている分岐の後ろへ送る。
    internal static int AfterBranches(List<MessageField> fields, int index)
    {
        int target = Math.Clamp(index, 0, fields.Count);
        while (target < fields.Count && !string.IsNullOrEmpty(fields[target].WhenField))
        {
            target++;
        }
        return target;
    }

    /// @brief 項目を指定の位置へ動かす。keepCondition のとき（分岐ごと動かすとき）は条件を変えず、そうでなければ動かした先の条件にする。
    /// @return 並びか条件が変わったとき true。
    internal static bool Move(List<MessageField> fields, IReadOnlyList<MessageField> moved, int index, string? whenField, string? whenEquals,
        bool keepCondition = false)
    {
        // 動かす項目がない、または定義にない項目は動かさない。
        if (moved.Count == 0 || moved.Any(field => !fields.Contains(field)))
        {
            return false;
        }
        string Signature() => string.Join("\n", fields.Select(field => $"{field.Name}\t{field.WhenField}\t{field.WhenEquals}"));
        string before = Signature();
        int target = Math.Clamp(index, 0, fields.Count);
        // 取り除く項目の分だけ、後ろの挿入位置を前へ詰める。
        target -= fields.Take(target).Count(moved.Contains);
        fields.RemoveAll(moved.Contains);
        fields.InsertRange(target, moved);
        // 1 つだけ動かしたときは、動かした先（分岐の中か外か）に合わせる。
        if (!keepCondition)
        {
            foreach (var field in moved)
            {
                field.WhenField = string.IsNullOrEmpty(whenField) ? null : whenField;
                field.WhenEquals = string.IsNullOrEmpty(whenField) ? null : whenEquals;
            }
        }
        return Signature() != before;
    }

    /// @brief 図の右端をドラッグして大きさを変えられる項目か。可変長と共通型の埋め込みは、図からは変えられない。
    internal static bool CanResize(MessageField field, IReadOnlyDictionary<string, MessageFormat> definitions) => field.Kind switch
    {
        "UInt" => true,
        "Hex" or "Text" => string.IsNullOrEmpty(field.LengthFrom),
        "Repeat" => string.IsNullOrEmpty(field.CountFrom) && ElementBits(field, definitions) is not null,
        _ => false
    };

    /// @brief 大きさを 1 段階変えるときのビット数。数値は 1 ビット、バイト列・文字列は 1 バイト、繰り返しは 1 回分。
    internal static int StepBits(MessageField field, IReadOnlyDictionary<string, MessageFormat> definitions) => field.Kind switch
    {
        "Hex" or "Text" => 8,
        "Repeat" => ElementBits(field, definitions) ?? 8,
        _ => 1
    };

    /// @brief 項目の大きさを、指定のビット数に最も近い値にする。数値はビット数、バイト列・文字列はバイト数、繰り返しは回数が変わる。
    /// @return 大きさが変わったとき true。
    internal static bool Resize(MessageField field, int bits, IReadOnlyDictionary<string, MessageFormat> definitions)
    {
        // 図から大きさを変えられない項目は、そのままにする。
        if (!CanResize(field, definitions))
        {
            return false;
        }
        switch (field.Kind)
        {
            case "UInt":
            {
                int next = Math.Clamp(bits, 1, MessageCodec.MaxIntegerBits);
                bool changed = field.Bits != next;
                field.Bits = next;
                return changed;
            }
            case "Repeat":
            {
                int element = ElementBits(field, definitions)!.Value;
                int next = Math.Clamp((int)Math.Round(bits / (double)element, MidpointRounding.AwayFromZero), 1, FormatSchema.MaxFixedRepeat);
                bool changed = field.Count != next;
                field.Count = next;
                return changed;
            }
            default:
            {
                int next = Math.Clamp((int)Math.Round(bits / 8.0, MidpointRounding.AwayFromZero), 1, Format.MaxMessageBytes);
                bool changed = field.Bytes != next;
                field.Bytes = next;
                return changed;
            }
        }
    }

    /// @brief 繰り返しの 1 回分の大きさ。数値ならその幅、共通型なら型全体の大きさ（決まらなければ null）。
    private static int? ElementBits(MessageField field, IReadOnlyDictionary<string, MessageFormat> definitions)
    {
        // 数値を並べる繰り返しは、数値の幅が 1 回分。
        if (string.IsNullOrEmpty(field.Structure))
        {
            return field.Bits is >= 1 and <= MessageCodec.MaxIntegerBits ? field.Bits : null;
        }
        return MessageDiagramLayout.FixedBits(new MessageField { Kind = "Struct", Structure = field.Structure }, definitions);
    }
}
