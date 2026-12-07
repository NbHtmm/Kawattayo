using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;
using TrafficLab;

namespace ShareFileWatch;

/// @brief 指摘の重さ。Error は保存できない誤り、Warning は直したほうがよい点、Info は改善の提案。
internal enum DesignLevel { Error, Warning, Info }

/// @brief 検査の決まり 1 件。Basis は、もとにした一般的な決まり・慣習。
internal sealed record DesignRule(string Code, DesignLevel Level, string Title, string Basis);

/// @brief 指摘 1 件。Field は定義の直下の項目名（項目に結び付かない指摘は null）。
internal sealed record DesignFinding(DesignRule Rule, string Definition, string? Field, string Text)
{
    internal DesignLevel Level => Rule.Level;
    internal string Code => Rule.Code;
}

/// @brief メッセージの設計を、コンパイラの警告のように調べる。画面の部品には依存しない。
/// 送受信できる形か（エラー）に加えて、予備の入れ忘れ・バイト境界のずれ・むだのある並びを指摘する。
internal static partial class MessageDesignCheck
{
    internal static readonly DesignRule Invalid = new("MD001", DesignLevel.Error, "定義として成り立たない（保存できない）",
        "送受信できる形であることは、保存の条件です。この検査は外せません。");

    private static readonly DesignRule MidByte = new("MD101", DesignLevel.Warning, "バイト単位の項目が、バイトの途中から始まる（予備の入れ忘れ）",
        "多くのプロトコルは、バイト単位の欄をバイト（オクテット）境界に置き、足りないビットを予備（Reserved／Padding）で埋めます（RFC 791 の IPv4 ヘッダなど）。");
    private static readonly DesignRule SizeUnit = new("MD102", DesignLevel.Warning, "メッセージサイズの単位で割り切れない",
        "長さをワード数で持つヘッダ（IPv4 の IHL、TCP の Data Offset）は、数える範囲を単位の倍数にそろえます。");
    private static readonly DesignRule ScatteredBits = new("MD103", DesignLevel.Warning, "ビット単位の項目が分かれていて、すき間を埋める予備が多い",
        "C の構造体と同じで、小さい欄をまとめて並べると、すき間（パディング）が減ります。");
    private static readonly DesignRule SmallCounter = new("MD104", DesignLevel.Warning, "回数の項目が、最大回数を表せない",
        "個数の欄は、取りうる最大の値を表せる幅にします。");
    private static readonly DesignRule SameId = new("MD105", DesignLevel.Warning, "プロトコルID・メッセージID が、ほかのメッセージと同じ",
        "種別を表す値は、メッセージごとに一意に割り当てます（IANA の番号の割り当てと同じ考え方）。");
    private static readonly DesignRule NoId = new("MD106", DesignLevel.Warning, "プロトコルID・メッセージID の値が決まっていない",
        "種別を表す値は、定義の時点で決めておきます。");
    private static readonly DesignRule PaddingValue = new("MD107", DesignLevel.Warning, "予備の初期値が 0 でない",
        "予備（Reserved）は 0 で送り、受信側は無視するのが通例です（RFC 791 の予備ビットなど）。");
    private static readonly DesignRule MixedOrder = new("MD108", DesignLevel.Warning, "数値のバイト順（LE と上位バイトから）が混ざっている",
        "通信では、上位バイトから送るネットワークバイトオーダーにそろえるのが通例です（RFC 1700）。");

    private static readonly DesignRule NaturalBoundary = new("MD201", DesignLevel.Info, "2・4・8 バイトの数値が、その大きさの境界にない",
        "XDR（RFC 4506）は 4 バイト単位、CDR（OMG）と C の構造体は各欄をその大きさの境界に置きます。IPv6 の拡張ヘッダ（RFC 8200）も同じ考え方です。");
    private static readonly DesignRule WordTotal = new("MD202", DesignLevel.Info, "全体の大きさが 4 バイトの倍数でない",
        "IPv4 ヘッダ（RFC 791）や XDR（RFC 4506）は、全体を 32 ビットの倍数にそろえます。");
    private static readonly DesignRule OddStructure = new("MD203", DesignLevel.Info, "共通型の大きさがバイト単位でない",
        "部品として埋め込む型は、バイト単位にしておくと、埋め込み先の後ろの欄がずれません。");
    private static readonly DesignRule AdjacentPadding = new("MD204", DesignLevel.Info, "予備が続いている",
        "続いている予備は、1 つの欄にまとめられます。");
    private static readonly DesignRule WideCounter = new("MD205", DesignLevel.Info, "長さ・回数の項目が必要以上に大きい",
        "長さ・個数の欄は、取りうる最大の値に合う幅で足ります。");
    private static readonly DesignRule RepeatedShape = new("MD206", DesignLevel.Info, "同じ形の項目が続く（繰り返しにできる）",
        "同じ形の並びは、配列（繰り返し）として定義すると、定義も生成コードも短くなります。");
    private static readonly DesignRule SharedPrefix = new("MD207", DesignLevel.Info, "ほかのメッセージと先頭の並びが同じ（共通型にできる）",
        "複数のメッセージに共通するヘッダは、1 か所で定義して使い回します。");
    private static readonly DesignRule UnusedStructure = new("MD208", DesignLevel.Info, "使われていない共通型",
        "使われていない定義は、消すか、使う予定を確かめます（コンパイラの「未使用」の警告と同じ考え方）。");
    private static readonly DesignRule FixedAfterVariable = new("MD209", DesignLevel.Info, "可変長の項目の後ろに、固定の項目がある",
        "固定長の欄を前に、可変長の欄を後ろに置くと、受信側が決まった位置で読めます。");

    /// @brief 検査の決まりの一覧（表示と設定の順）。先頭の MD001 だけは外せない。
    internal static IReadOnlyList<DesignRule> Rules { get; } =
    [
        Invalid, MidByte, SizeUnit, ScatteredBits, SmallCounter, SameId, NoId, PaddingValue, MixedOrder,
        NaturalBoundary, WordTotal, OddStructure, AdjacentPadding, WideCounter, RepeatedShape, SharedPrefix, UnusedStructure, FixedAfterVariable
    ];

    /// @brief 設定で外せる決まりか。保存できない誤りは外せない。
    internal static bool CanTurnOff(DesignRule rule) => rule.Level != DesignLevel.Error;

    // 条件（分岐の値・回数）の組み合わせがこれを超える定義は、並びの検査を省く（コーデックも受け付けない）。
    private const int MaxCombinations = 4096;

    [GeneratedRegex(@"^(reserved?|rsvd?|pad(ding)?|spare|unused|dummy|yobi)[\d_]*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PaddingName();

    /// @brief 予備（すき間を埋めるだけの数値）とみなす項目か。名前（reserved・pad など）か、和名の「予備」で見分ける。
    internal static bool IsPadding(MessageField field)
    {
        // 役割のある数値や、数値でない項目は予備ではない。
        if (field.Kind != "UInt" || !string.IsNullOrEmpty(field.Role))
        {
            return false;
        }
        string name = field.Name ?? "";
        int dot = name.LastIndexOf('.');
        string leaf = dot < 0 ? name : name[(dot + 1)..];
        int bracket = leaf.IndexOf('[');
        return PaddingName().IsMatch(bracket < 0 ? leaf : leaf[..bracket]) || (field.Names?.Japanese ?? "").Contains("予備", StringComparison.Ordinal);
    }

    /// @brief 定義 1 件を調べる。off は外した決まりの番号。
    internal static IReadOnlyList<DesignFinding> Check(MessageFormat definition, IReadOnlyList<MessageFormat> all, IReadOnlySet<string>? off = null) =>
        new Run(all, off).Check(definition);

    /// @brief すべての定義を調べる（定義の並び順）。
    internal static IReadOnlyList<DesignFinding> CheckAll(IReadOnlyList<MessageFormat> all, IReadOnlySet<string>? off = null)
    {
        var run = new Run(all, off);
        return [.. all.SelectMany(run.Check)];
    }

    /// @brief 指摘の数を「エラー 1・警告 2・情報 1」のようにまとめる。指摘がなければ空文字。
    internal static string Summary(IReadOnlyCollection<DesignFinding> findings)
    {
        var parts = new List<string>();
        foreach (var (level, label) in new[] { (DesignLevel.Error, "エラー"), (DesignLevel.Warning, "警告"), (DesignLevel.Info, "情報") })
        {
            int count = findings.Count(finding => finding.Level == level);
            // ない重さは書かない。
            if (count > 0)
            {
                parts.Add($"{label} {count}");
            }
        }
        return string.Join("・", parts);
    }

    /// @brief 重さの表示名。
    internal static string LevelName(DesignLevel level) => level switch
    {
        DesignLevel.Error => "エラー",
        DesignLevel.Warning => "警告",
        _ => "情報"
    };

    /// @brief 10 進または 0x 付き 16 進の値を数値にする。数値でなければ null。
    internal static BigInteger? Number(string? text)
    {
        string value = (text ?? "").Trim();
        // 16 進は、符号が付かないように先頭へ 0 を足して読む。
        if (value.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            return BigInteger.TryParse("0" + value[2..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var hex) && value.Length > 2 ? hex : null;
        }
        return BigInteger.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : null;
    }

    /// @brief 展開後の項目（葉）の置き場所を、条件のすべての組み合わせで調べた結果。
    /// Phases はバイトの中の開始位置（ビット n から始まることがあれば、n 番目のビットが立つ）。Start は先頭からの位置（決まらなければ -1）。
    private sealed class Placement
    {
        internal int Phases;
        internal long Start = Unset;
    }

    private const long Unset = -2;

    /// @brief 並びを調べた結果の全体。Totals は可変長を含まない組み合わせの全体の大きさ（ビット）。
    private sealed record Layout(Placement[] Leaves, int EndPhases, HashSet<long> Totals, bool Variable, bool Conditional, Dictionary<int, HashSet<long>> SizeRanges);

    /// @brief 1 回の検査。定義の展開と ID の一覧を使い回す。
    private sealed class Run(IReadOnlyList<MessageFormat> all, IReadOnlySet<string>? off)
    {
        private readonly Dictionary<MessageFormat, ExpandedFormat?> _expanded = new(ReferenceEqualityComparer.Instance);
        private readonly List<DesignFinding> _found = [];
        private MessageFormat _definition = null!;

        internal IReadOnlyList<DesignFinding> Check(MessageFormat definition)
        {
            // 列挙型の値は保存時に検証する。列挙表そのものに通信のビット配置はない。
            if (definition.IsEnum) return [];
            _definition = definition;
            _found.Clear();
            var expanded = Expand(definition, report: true);
            // 展開できた定義だけ、ビット単位の並びを調べる。
            if (expanded is not null)
            {
                CheckLayout(expanded);
                CheckLeaves(expanded);
            }
            CheckFields();
            CheckAcrossDefinitions(expanded);
            return [.. _found.Where(finding => off is null || finding.Level == DesignLevel.Error || !off.Contains(finding.Code))
                .OrderBy(finding => finding.Level).ThenBy(finding => finding.Code, StringComparer.Ordinal)];
        }

        private void Add(DesignRule rule, string? field, string text) => _found.Add(new(rule, _definition.Name ?? "", field, text));

        /// @brief 定義を展開する。report のときは、保存できない理由をエラーとして控える。
        private ExpandedFormat? Expand(MessageFormat definition, bool report)
        {
            // 同じ検査の中では、展開の結果を使い回す。
            if (!report && _expanded.TryGetValue(definition, out var known))
            {
                return known;
            }
            ExpandedFormat? expanded = null;
            try
            {
                expanded = new FormatSchema(all).Expand(definition);
                // 共通型は単独では送らないため、バイトの区切りで終わっていなくてもよい。
                _ = new MessageCodec(expanded.Format, allowPartialByteForPreview: definition.IsStructure);
            }
            catch (Exception e) when (e is InvalidDataException or ArgumentException or FormatException or OverflowException or InvalidOperationException)
            {
                // 理由は、いま調べている定義のものだけを出す。
                if (report)
                {
                    Add(Invalid, null, e.Message);
                }
            }
            _expanded[definition] = expanded;
            return expanded;
        }

        private static string Quote(string name) => $"「{name}」";

        private string? Root(ExpandedFormat expanded, int leaf)
        {
            int row = leaf < expanded.RootRows.Length ? expanded.RootRows[leaf] : -1;
            return row >= 0 && row < _definition.Fields.Count ? _definition.Fields[row].Name : null;
        }

        /// @brief 条件のすべての組み合わせで、項目の開始位置と全体の大きさを求める。組み合わせが多すぎるときは null。
        private static Layout? Measure(IReadOnlyList<MessageField> leaves)
        {
            var choices = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            foreach (var (key, value) in leaves.SelectMany(leaf => leaf.Conditions))
            {
                // 選択項目ごとに、分岐に使っている値を集める。
                if (!choices.TryGetValue(key, out var set))
                {
                    choices.Add(key, set = new(StringComparer.Ordinal));
                }
                set.Add(value);
            }
            // 分岐は「使っている値」と「どれでもない値」、回数は 0 ～ 最大のすべてを調べる。
            var dimensions = choices.Select(pair => (pair.Key, Values: pair.Value.Append("").ToArray()))
                .Concat(leaves.Where(leaf => leaf.RepeatLimit > 0).Select(leaf => (Key: leaf.Name,
                    Values: Enumerable.Range(0, leaf.RepeatLimit + 1).Select(count => count.ToString(CultureInfo.InvariantCulture)).ToArray())))
                .ToArray();
            long combinations = 1;
            foreach (var dimension in dimensions)
            {
                combinations *= dimension.Values.Length;
                // 多すぎる組み合わせは調べない。
                if (combinations > MaxCombinations)
                {
                    return null;
                }
            }
            var placements = leaves.Select(_ => new Placement()).ToArray();
            var layout = new Layout(placements, 0, [], false, dimensions.Length > 0, []);
            var selected = new Dictionary<string, string>(StringComparer.Ordinal);
            int endPhases = 0;
            bool anyVariable = false;
            void Walk(int depth)
            {
                // まだ決めていない条件があれば、その値を順に試す。
                if (depth < dimensions.Length)
                {
                    foreach (string value in dimensions[depth].Values)
                    {
                        selected[dimensions[depth].Key] = value;
                        Walk(depth + 1);
                    }
                    return;
                }
                long bits = 0;
                bool variable = false;
                var starts = new long[leaves.Count];
                for (int i = 0; i < leaves.Count; i++)
                {
                    var leaf = leaves[i];
                    starts[i] = -1;
                    // この組み合わせで送らない項目は数えない。
                    if (!Active(leaf, selected))
                    {
                        continue;
                    }
                    starts[i] = bits;
                    var placement = placements[i];
                    placement.Phases |= 1 << (int)(bits & 7);
                    // 手前に可変長があるか、組み合わせによって位置が違う項目は、先頭からの位置が決まらない。
                    placement.Start = variable || (placement.Start != Unset && placement.Start != bits) ? -1 : bits;
                    // 自動予備はデータの開始位置ではなく、次の項目の開始位置を境界にそろえる。
                    if (leaf.Kind == "Padding")
                    {
                        bits += MessageCodec.PaddingBits(leaf, bits);
                        continue;
                    }
                    bits += leaf.Kind == "UInt" ? Math.Max(0, leaf.Bits) :
                        (Math.Max(0, leaf.Bytes) + (leaf.MinBytes ?? 0) + (leaf.TerminatorHex?.Length ?? 0) / 2) * 8L;
                    variable |= leaf.Kind != "UInt" && (leaf.LengthFrom is not null || leaf.TerminatorHex is not null);
                }
                endPhases |= 1 << (int)(bits & 7);
                anyVariable |= variable;
                // 可変長を含まない組み合わせだけ、全体の大きさが決まる。
                if (!variable)
                {
                    layout.Totals.Add(bits);
                }
                for (int i = 0; i < leaves.Count; i++)
                {
                    int from = leaves[i].SizeStart;
                    // メッセージサイズの項目だけ、数える範囲の大きさを控える（可変長を含む範囲は決まらない）。
                    if (from < 0 || starts[i] < 0 || variable)
                    {
                        continue;
                    }
                    long begin = bits;
                    for (int j = Math.Min(from, leaves.Count); j < leaves.Count; j++)
                    {
                        // 範囲の中で最初に送る項目の位置が、数え始める位置。
                        if (starts[j] >= 0)
                        {
                            begin = starts[j];
                            break;
                        }
                    }
                    // 範囲ごとの大きさをためる。
                    if (!layout.SizeRanges.TryGetValue(i, out var ranges))
                    {
                        layout.SizeRanges.Add(i, ranges = []);
                    }
                    ranges.Add(bits - begin);
                }
            }
            Walk(0);
            return layout with { EndPhases = endPhases, Variable = anyVariable };
        }

        private static bool Active(MessageField leaf, Dictionary<string, string> selected)
        {
            foreach (var (key, value) in leaf.Conditions)
            {
                // 分岐の値が合わない項目は送らない。
                if (!selected.TryGetValue(key, out string? actual) || actual != value)
                {
                    return false;
                }
            }
            foreach (var (key, index) in leaf.Repeats ?? [])
            {
                // 回数に届かない要素は送らない。
                if (!selected.TryGetValue(key, out string? actual) || int.Parse(actual, CultureInfo.InvariantCulture) <= index)
                {
                    return false;
                }
            }
            return true;
        }

        /// @brief ビット単位の並びを調べる：バイトの途中から始まる項目、境界、全体の大きさ、メッセージサイズの単位。
        private void CheckLayout(ExpandedFormat expanded)
        {
            var leaves = expanded.Format.Fields;
            // 組み合わせが多すぎる定義は、並びを調べない。
            if (Measure(leaves) is not { } layout)
            {
                return;
            }
            var reported = new HashSet<(string Code, string? Field)>();
            for (int i = 0; i < leaves.Count; i++)
            {
                var leaf = leaves[i];
                var placement = layout.Leaves[i];
                string? root = Root(expanded, i);
                bool byteUnit = leaf.Kind != "Padding" && (leaf.Kind != "UInt" || (leaf.Bits >= 8 && leaf.Bits % 8 == 0));
                // バイト単位の項目が、バイトの途中から始まることがあるか（LE の数値はエラーとして別に知らせる）。
                if (byteUnit && (placement.Phases & ~1) != 0 && !leaf.LittleEndian && reported.Add((MidByte.Code, root)))
                {
                    int phase = BitOperations.TrailingZeroCount(placement.Phases);
                    Add(MidByte, root, BitOperations.PopCount((uint)placement.Phases) == 1
                        ? $"{Quote(leaf.Name)}は、バイトの途中（{phase} ビット目）から始まります。手前に {8 - phase} ビットの予備を入れると、バイト境界から始まります。"
                        : $"{Quote(leaf.Name)}は、分岐や回数によって、バイトの途中から始まることがあります。手前の項目の大きさを、予備でバイト単位にそろえてください。");
                    continue;
                }
                int size = leaf.Bits / 8;
                long offset = placement.Start / 8;
                // 2・4・8 バイトの数値が、位置の決まるバイト境界にあって、その大きさの境界にないとき。
                if (leaf.Kind == "UInt" && leaf.Bits is 16 or 32 or 64 && placement.Phases == 1 && placement.Start >= 0 && offset % size != 0 &&
                    reported.Add((NaturalBoundary.Code, root)))
                {
                    Add(NaturalBoundary, root, $"{Quote(leaf.Name)}（{leaf.Bits} ビット）は、{size} バイト境界にありません（先頭から {offset} バイト目）。"
                        + $"手前に {size - offset % size} バイトの予備を入れると、境界にそろいます。");
                }
            }
            CheckTotals(layout);
            CheckSizeUnits(expanded, layout);
        }

        private void CheckTotals(Layout layout)
        {
            // 共通型は、単独の大きさがバイト単位かどうかだけを見る。
            if (_definition.IsStructure)
            {
                // ビットの途中で終わる共通型は、埋め込み先の後ろの項目をずらす。
                if ((layout.EndPhases & ~1) != 0)
                {
                    string size = layout.Totals.Count == 1 && !layout.Variable ? $"{layout.Totals.Single()} ビット" : "条件によって半端なビット数";
                    Add(OddStructure, null, $"共通型の大きさが {size}で、バイト単位ではありません。埋め込み先では、後ろの項目がバイトの途中から始まります。");
                }
                return;
            }
            // 可変長を含むメッセージや、バイト単位で終わらないメッセージ（エラー）は、4 バイトの倍数かどうかを見ない。
            if (layout.Variable || layout.EndPhases != 1 || layout.Totals.All(total => total % 32 == 0))
            {
                return;
            }
            long odd = layout.Totals.First(total => total % 32 != 0);
            Add(WordTotal, null, (layout.Totals.Count == 1 ? "全体の大きさが" : "分岐や回数によって、全体の大きさが")
                + $" {odd / 8} バイトになり、4 バイトの倍数ではありません（あと {4 - odd / 8 % 4} バイト）。");
        }

        private void CheckSizeUnits(ExpandedFormat expanded, Layout layout)
        {
            var leaves = expanded.Format.Fields;
            foreach (var (index, ranges) in layout.SizeRanges)
            {
                var leaf = leaves[index];
                int unit = leaf.SizeUnit <= 1 ? 1 : leaf.SizeUnit;
                // 1 バイト単位と、バイト単位で終わらない範囲（別の指摘になる）は対象外。
                if (unit == 1 || ranges.Any(bits => bits % 8 != 0) || ranges.All(bits => bits / 8 % unit == 0))
                {
                    continue;
                }
                long odd = ranges.First(bits => bits / 8 % unit != 0) / 8;
                Add(SizeUnit, Root(expanded, index), $"メッセージサイズ{Quote(leaf.Name)}は {unit} バイト単位ですが、"
                    + (ranges.Count == 1 ? "数える範囲が" : "分岐や回数によって、数える範囲が")
                    + $" {odd} バイトになり、割り切れません（あと {unit - odd % unit} バイト）。予備でそろえてください。");
            }
        }

        /// @brief 展開後の項目を調べる：回数・長さの幅、予備の量、バイト順、ID の値。
        private void CheckLeaves(ExpandedFormat expanded)
        {
            var leaves = expanded.Format.Fields;
            var lengths = leaves.Where(leaf => !string.IsNullOrEmpty(leaf.LengthFrom))
                .ToDictionary(leaf => leaf.LengthFrom, leaf => leaf.MaxBytes ?? Format.MaxMessageBytes, StringComparer.Ordinal);
            for (int i = 0; i < leaves.Count; i++)
            {
                var leaf = leaves[i];
                string? root = Root(expanded, i);
                // 回数の項目：最大回数を表せるか、必要以上に大きくないか。
                if (leaf.RepeatLimit > 0 && leaf.Kind == "UInt")
                {
                    int need = (int)BigInteger.Log2(leaf.RepeatLimit) + 1;
                    int fit = Math.Max(8, (need + 7) / 8 * 8);
                    // 幅が足りないと、最大回数まで送れない。
                    if (leaf.Bits < need)
                    {
                        Add(SmallCounter, root, $"回数{Quote(leaf.Name)}（{leaf.Bits} ビット）は {(BigInteger.One << leaf.Bits) - 1} までしか表せませんが、最大回数は {leaf.RepeatLimit} 回です。");
                    }
                    else if (leaf.Bits > fit)
                    {
                        Add(WideCounter, root, $"回数{Quote(leaf.Name)}は {leaf.Bits} ビットありますが、最大 {leaf.RepeatLimit} 回なので、{fit} ビットで足ります。");
                    }
                }
                // 長さの項目：1 メッセージの上限より大きな値は使わない。
                if (lengths.TryGetValue(leaf.Name, out long maximum))
                {
                    int lengthBits = (int)BigInteger.Log2(maximum) + 1;
                    int lengthWidth = (lengthBits + 7) / 8 * 8;
                    if (leaf.Bits > lengthWidth)
                        Add(WideCounter, root, $"長さ{Quote(leaf.Name)}は {leaf.Bits} ビットありますが、対象の上限は {maximum} バイトなので、{lengthWidth} ビットで足ります。");
                }
                // 見分けるための値が決まっていない ID。
                if (!_definition.IsStructure && leaf.Role is "ProtocolId" or "MessageId" && string.IsNullOrWhiteSpace(leaf.Default))
                {
                    Add(NoId, root, $"{MessageDiagramLayout.RoleName(leaf.Role)}{Quote(leaf.Name)}の値が決まっていません。"
                        + "初期値（共通型の中の項目なら、埋め込み先の「中の値」）で決めます。");
                }
            }
            CheckByteOrder(expanded);
            CheckScatteredBits(expanded);
        }

        private void CheckByteOrder(ExpandedFormat expanded)
        {
            var leaves = expanded.Format.Fields;
            var wide = Enumerable.Range(0, leaves.Count).Where(i => leaves[i].Kind == "UInt" && leaves[i].Bits >= 16 && leaves[i].Bits % 8 == 0).ToArray();
            int little = wide.Count(i => leaves[i].LittleEndian);
            // どちらかにそろっていれば問題ない。
            if (little == 0 || little == wide.Length)
            {
                return;
            }
            // 少ないほうを、直す候補として示す。
            bool minorityIsLittle = little * 2 <= wide.Length;
            int first = wide.First(i => leaves[i].LittleEndian == minorityIsLittle);
            Add(MixedOrder, Root(expanded, first), $"数値のバイト順が混ざっています（LE：{little} 個、上位バイトから：{wide.Length - little} 個）。"
                + $"{Quote(leaves[first].Name)}などを確かめてください。");
        }

        private void CheckScatteredBits(ExpandedFormat expanded)
        {
            var leaves = expanded.Format.Fields;
            // 分岐や値で決まる回数がある定義は、並べ替えたときの大きさを一意に決められない。
            if (leaves.Any(leaf => leaf.Conditions.Length > 0 || (leaf.Repeats ?? []).Length > 0))
            {
                return;
            }
            var gaps = Enumerable.Range(0, leaves.Count).Where(i => IsPadding(leaves[i]) && leaves[i].Bits % 8 != 0).ToArray();
            // すき間を埋める予備が 1 か所なら、まとめようがない。
            if (gaps.Length < 2)
            {
                return;
            }
            long padding = gaps.Sum(i => (long)leaves[i].Bits);
            long others = leaves.Sum(leaf => leaf.Kind == "UInt" ? (long)leaf.Bits : leaf.Bytes * 8L) - padding;
            long saving = (padding - (8 - others % 8) % 8) / 8;
            // 1 バイト以上減らせるときだけ知らせる。
            if (saving >= 1)
            {
                Add(ScatteredBits, Root(expanded, gaps[0]), $"ビット単位の項目が {gaps.Length} か所に分かれていて、すき間を埋める予備が合計 {padding} ビットあります。"
                    + $"ビット単位の項目を 1 か所にまとめると、{saving} バイト減らせます。");
            }
        }

        /// @brief 定義の直下の項目を調べる：予備の値と並び、同じ形の連続、可変長の後ろの項目。
        private void CheckFields()
        {
            var fields = _definition.Fields;
            var referenced = fields.SelectMany(field => new[] { field.LengthFrom, field.CountFrom, field.WhenField })
                .Where(name => !string.IsNullOrEmpty(name)).ToHashSet(StringComparer.Ordinal);
            for (int i = 0; i < fields.Count; i++)
            {
                var field = fields[i];
                bool padding = IsPadding(field);
                // 予備は 0 で送る。
                if (padding && Number(field.Default) is { } value && !value.IsZero)
                {
                    Add(PaddingValue, field.Name, $"予備{Quote(field.Name)}の初期値が {field.Default} です。予備は 0 で送るのが通例です。");
                }
                // 同じ条件の予備が続いていれば、まとめられる（続きの先頭だけで知らせる）。
                if (padding && i + 1 < fields.Count && IsPadding(fields[i + 1]) && SameBranch(field, fields[i + 1]) &&
                    (i == 0 || !IsPadding(fields[i - 1]) || !SameBranch(fields[i - 1], field)))
                {
                    Add(AdjacentPadding, field.Name, $"予備{Quote(field.Name)}と{Quote(fields[i + 1].Name)}が続いています。1 つにまとめられます。");
                }
            }
            CheckRepeatedShapes(fields, referenced);
            CheckFixedAfterVariable(fields);
        }

        private static bool SameBranch(MessageField a, MessageField b) =>
            (a.WhenField ?? "") == (b.WhenField ?? "") && (a.WhenEquals ?? "") == (b.WhenEquals ?? "");

        /// @brief 繰り返しにまとめられる形か。まとめられなければ null、まとめられれば形を表す文字列。
        private static string? Shape(MessageField field, HashSet<string> referenced)
        {
            // 長さ・回数・分岐を決める項目、役割のある数値、予備、1 バイト未満の数値は、並んでいても別々の意味を持つ。
            if (referenced.Contains(field.Name ?? "") || !string.IsNullOrEmpty(field.Role) || IsPadding(field) || field.IsHeader)
            {
                return null;
            }
            return field.Kind switch
            {
                "UInt" when field.Bits >= 8 => $"U{field.Bits}{(field.LittleEndian ? "L" : "")}",
                "Hex" or "Text" when string.IsNullOrEmpty(field.LengthFrom) && field.TerminatorHex is null => $"{field.Kind}{field.Bytes}",
                "Struct" when !string.IsNullOrEmpty(field.Structure) && field.Values is not { Count: > 0 } => "S" + field.Structure,
                _ => null
            };
        }

        private void CheckRepeatedShapes(List<MessageField> fields, HashSet<string> referenced)
        {
            int start = 0;
            while (start < fields.Count)
            {
                string? shape = Shape(fields[start], referenced);
                int end = start + 1;
                while (shape is not null && end < fields.Count && Shape(fields[end], referenced) == shape && SameBranch(fields[start], fields[end]))
                {
                    end++;
                }
                // 3 個以上続くときだけ知らせる（2 個は、対になる値であることが多い）。
                if (end - start >= 3)
                {
                    Add(RepeatedShape, fields[start].Name, $"{Quote(fields[start].Name)}から{Quote(fields[end - 1].Name)}まで、同じ形の項目が {end - start} 個続いています。"
                        + "「繰り返し」にすると、1 項目にまとめられます。");
                }
                start = end;
            }
        }

        private void CheckFixedAfterVariable(List<MessageField> fields)
        {
            int variable = fields.FindIndex(field => field.Kind is "Hex" or "Text" &&
                (field.LengthFrom is not null || field.TerminatorHex is not null) && string.IsNullOrEmpty(field.WhenField));
            // 可変長の項目がなければ対象外。
            if (variable < 0)
            {
                return;
            }
            var later = fields.Skip(variable + 1).FirstOrDefault(field => !IsPadding(field));
            // 後ろが予備だけなら、区切りをそろえているだけ。
            if (later is null)
            {
                return;
            }
            Add(FixedAfterVariable, later.Name, $"可変長の{Quote(fields[variable].Name)}の後ろに{Quote(later.Name)}があります。可変長より後ろは位置が毎回変わるので、"
                + "固定の項目を前に、可変長を後ろにまとめると、決まった位置で読めます。");
        }

        /// @brief ほかの定義と比べる：使われていない共通型、同じ ID、同じ先頭の並び。
        private void CheckAcrossDefinitions(ExpandedFormat? expanded)
        {
            // 共通型は、どこかに埋め込まれているかだけを見る。
            if (_definition.IsStructure)
            {
                // 埋め込み（共通型・繰り返しの要素）のどちらにも使われていない。
                if (!all.Any(item => item.Fields.Any(field => field.Kind is "Struct" or "Repeat" && field.Structure == _definition.Name)))
                {
                    Add(UnusedStructure, null, "この共通型は、どのメッセージ・共通型にも埋め込まれていません。");
                }
                return;
            }
            var others = all.Where(item => !item.IsStructure && !ReferenceEquals(item, _definition)).ToArray();
            string? ids = expanded is null ? null : Ids(expanded);
            // ID がすべて決まっているメッセージだけ、ほかのメッセージと比べる。
            if (ids is not null)
            {
                var same = others.Where(item => Expand(item, report: false) is { } other && Ids(other) == ids).Select(item => item.Name).ToArray();
                // 同じ値のメッセージがあると、受け取った側で見分けられない。
                if (same.Length > 0)
                {
                    Add(SameId, null, $"{string.Join("", same.Take(3).Select(Quote))}{(same.Length > 3 ? "など" : "")}と、ID が同じです（{ids}）。受け取った側で見分けられません。");
                }
            }
            CheckSharedPrefix(others);
        }

        /// @brief プロトコルID・メッセージID の値を「メッセージID=33」のように並べる。ID がない、または値が決まっていなければ null。
        private static string? Ids(ExpandedFormat expanded)
        {
            var parts = new List<string>();
            foreach (var leaf in expanded.Format.Fields.Where(leaf => leaf.Role is "ProtocolId" or "MessageId"))
            {
                // 値が決まっていない ID があるメッセージは比べない。
                if (Number(leaf.Default) is not { } value)
                {
                    return null;
                }
                parts.Add($"{MessageDiagramLayout.RoleName(leaf.Role)}={value}");
            }
            return parts.Count == 0 ? null : string.Join("・", parts);
        }

        private static string Signature(MessageField field) =>
            $"{field.Name}|{field.Kind}|{field.Bits}|{field.Bytes}|{field.LengthFrom}|{field.Structure}|{field.Role}|{field.LittleEndian}|{field.Count}|{field.CountFrom}|{field.MaxCount}|{field.MinBytes}|{field.MaxBytes}|{field.TerminatorHex}|{field.AlignmentBytes}";

        private static int SharedLength(MessageFormat a, MessageFormat b)
        {
            int length = 0;
            // 条件のない項目が、名前も形も同じ間だけ数える。
            while (length < a.Fields.Count && length < b.Fields.Count && string.IsNullOrEmpty(a.Fields[length].WhenField) &&
                string.IsNullOrEmpty(b.Fields[length].WhenField) && Signature(a.Fields[length]) == Signature(b.Fields[length]))
            {
                length++;
            }
            return length;
        }

        private void CheckSharedPrefix(MessageFormat[] others)
        {
            var shared = others.Select(item => (item.Name, Length: SharedLength(_definition, item))).Where(pair => pair.Length >= 2).ToArray();
            // 2 項目以上そろうメッセージがなければ対象外。
            if (shared.Length == 0)
            {
                return;
            }
            int length = shared.Max(pair => pair.Length);
            var partners = shared.Where(pair => pair.Length == length).Select(pair => pair.Name).ToArray();
            var names = _definition.Fields.Take(length).Select(field => field.Name).ToArray();
            Add(SharedPrefix, names[0], $"{string.Join("", partners.Take(3).Select(Quote))}{(partners.Length > 3 ? "など" : "")}と、先頭の {length} 項目"
                + $"（{string.Join("・", names.Take(4))}{(names.Length > 4 ? " ほか" : "")}）が同じです。共通型にまとめると、1 か所で直せます。");
        }
    }
}
