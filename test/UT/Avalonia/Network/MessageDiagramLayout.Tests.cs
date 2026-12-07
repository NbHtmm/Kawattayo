using TrafficLab;
using Xunit;

namespace ShareFileWatch.Tests;

public sealed class MessageDiagramLayoutTests
{
    private static readonly Dictionary<string, MessageFormat> None = [];

    private static MessageField Number(string name, int bits, string? whenField = null, string? whenEquals = null) =>
        new() { Name = name, Bits = bits, WhenField = whenField, WhenEquals = whenEquals };

    private static (int Field, int Row, int Start, int Bits) Place(DiagramPiece piece) => (piece.Field, piece.Row, piece.Start, piece.Bits);

    [Fact]
    public void Arrange_PutsFixedFieldsSideBySideAndWrapsEveryFourBytes()
    {
        var diagram = MessageDiagramLayout.Arrange(
            [Number("kind", 8), Number("seq", 16), Number("flags", 8), Number("id", 32), Number("value", 16)], None);

        Assert.Equal([(0, 0, 0, 8), (1, 0, 8, 16), (2, 0, 24, 8), (3, 1, 0, 32), (4, 2, 0, 16)], diagram.Pieces.Select(Place));
        Assert.All(diagram.Pieces, piece => Assert.True(piece.First && piece.Last));
        Assert.Equal([0, 32, 64], diagram.Rows.Select(row => row.OffsetBits));
        Assert.All(diagram.Rows, row => Assert.True(row.Kind == DiagramRowKind.Cells && !row.Relative));
        Assert.Equal(80, diagram.TotalBits);
        Assert.Equal(80, diagram.FixedBits);
        // 末尾に足す場所は、最後の項目の右隣。
        Assert.Equal(new DiagramGap(2, 16, 5), diagram.End);
    }

    [Fact]
    public void Arrange_SplitsAFieldThatCrossesTheRowEndAndOpensANewRowForTheEnd()
    {
        var diagram = MessageDiagramLayout.Arrange([Number("head", 24), Number("wide", 16), Number("rest", 24)], None);

        var wide = diagram.Pieces.Where(piece => piece.Field == 1).ToArray();
        Assert.Equal([(1, 0, 24, 8), (1, 1, 0, 8)], wide.Select(Place));
        Assert.True(wide[0].First && !wide[0].Last && !wide[1].First && wide[1].Last);
        // ちょうど行の端で終わったときは、次の行の左端に足す場所を用意する。
        Assert.Equal(3, diagram.Rows.Count);
        Assert.Equal(new DiagramGap(2, 0, 3), diagram.End);
        Assert.Contains(new DiagramGap(1, 32, 3), diagram.Gaps);
    }

    [Fact]
    public void Arrange_FoldsTheMiddleOfALongFieldAndKeepsItsEndVisible()
    {
        var diagram = MessageDiagramLayout.Arrange(
            [new MessageField { Name = "name", Kind = "Text", Bytes = 64 }, Number("crc", 16)], None);

        var name = diagram.Pieces.Where(piece => piece.Field == 0).ToArray();
        Assert.Equal([DiagramRowKind.Cells, DiagramRowKind.Folded, DiagramRowKind.Cells, DiagramRowKind.Cells], diagram.Rows.Select(row => row.Kind));
        Assert.Equal([(0, 0, 0, 32), (0, 1, 0, 32), (0, 2, 0, 32)], name.Select(Place));
        Assert.Equal([0, 14, 0], name.Select(piece => piece.Folded));
        Assert.True(name[0].First && name[2].Last && !name[1].Last);
        // たたんだ行の後ろも、位置は実際のバイト数で数える。
        Assert.Equal([0, 32, 480, 512], diagram.Rows.Select(row => row.OffsetBits));
        Assert.Equal((1, 3, 0, 16), Place(diagram.Pieces.Single(piece => piece.Field == 1)));
        Assert.Equal(528, diagram.TotalBits);
    }

    [Fact]
    public void Arrange_KeepsShortMultiRowFieldsUnfolded()
    {
        var diagram = MessageDiagramLayout.Arrange([new MessageField { Name = "key", Kind = "Hex", Bytes = 16 }], None);

        Assert.Equal(4, diagram.Pieces.Count);
        Assert.All(diagram.Pieces, piece => Assert.Equal(0, piece.Folded));
        Assert.DoesNotContain(diagram.Rows, row => row.Kind == DiagramRowKind.Folded);
    }

    [Fact]
    public void Arrange_ShowsVariableFieldsAsBandsAndCountsLaterRowsFromTheBand()
    {
        var diagram = MessageDiagramLayout.Arrange(
            [Number("len", 16), new MessageField { Name = "data", Kind = "Hex", LengthFrom = "len" }, Number("crc", 16)], None);

        // 長さのすぐ後ろ（同じ行の残り）から帯を始め、間に空きの升目を作らない。
        Assert.Equal([DiagramRowKind.Cells, DiagramRowKind.Cells], diagram.Rows.Select(row => row.Kind));
        Assert.Equal([(0, false), (0, true)], diagram.Rows.Select(row => (row.OffsetBits, row.Relative)));
        Assert.Equal((1, 0, 16, 16), Place(diagram.Pieces.Single(piece => piece.Field == 1)));
        Assert.Equal((2, 1, 0, 16), Place(diagram.Pieces.Single(piece => piece.Field == 2)));
        Assert.Null(diagram.TotalBits);
        Assert.Equal(16, diagram.FixedBits);
        // 帯の左右どちらへ寄せても、帯の前後に入れられる。
        Assert.Contains(new DiagramGap(0, 16, 1), diagram.Gaps);
        Assert.Contains(new DiagramGap(0, 32, 2), diagram.Gaps);
    }

    [Fact]
    public void Arrange_MaximumBandFillsTheCorrectNumberOfBitsButDoesNotShiftActualOffsets()
    {
        MessageField[] fields = [Number("len", 12), new() { Name = "body", Kind = "Hex", LengthFrom = "len" }, Number("tail", 4)];
        var diagram = MessageDiagramLayout.Arrange(fields, None, [null, new(8, 40), null]);

        var parts = diagram.Pieces.Where(piece => piece.Field == 1).ToArray();
        Assert.Equal([20, 20], parts.Select(piece => piece.Bits));
        Assert.Equal([0L, 20L], parts.Select(piece => piece.Variable!.OffsetBits));
        Assert.Equal(8, parts[0].Variable!.Extent!.MinBits);
        Assert.Contains(new DiagramGap(0, 12, 1), diagram.Gaps);
        Assert.Contains(new DiagramGap(1, 20, 2), diagram.Gaps);
        var tail = diagram.Pieces.Single(piece => piece.Field == 2);
        Assert.Equal(4, tail.Start);
        Assert.Equal(new DiagramRow(DiagramRowKind.Cells, 0, true), diagram.Rows[tail.Row]);
        Assert.Null(diagram.TotalBits);
    }

    [Fact]
    public void Arrange_CompressesAVariableSpanOfMoreThanIntMaxBitsToThreePieces()
    {
        long bound = Format.MaxConfiguredMessageBytes * 8;
        MessageField[] fields = [Number("size", 64), new() { Name = "body", Kind = "Hex", LengthFrom = "size" }];
        var diagram = MessageDiagramLayout.Arrange(fields, None, [null, new(0, bound)]);
        var parts = diagram.Pieces.Where(piece => piece.Field == 1).ToArray();

        Assert.Equal(3, parts.Length);
        Assert.Equal(bound - 64, parts[1].Variable!.OmittedBits);
        Assert.Equal(bound - 32, parts[^1].Variable!.OffsetBits);
        Assert.Equal(DiagramRowKind.Folded, diagram.Rows[parts[1].Row].Kind);
        Assert.Contains(new DiagramGap(parts[^1].Row, 32, 2), diagram.Gaps);
    }

    [Fact]
    public void Arrange_StartsABandOnItsOwnRowOnlyWhenTheRowBeforeItIsFull()
    {
        var diagram = MessageDiagramLayout.Arrange(
            [Number("id", 16), Number("len", 16), new MessageField { Name = "data", Kind = "Hex", LengthFrom = "len" },
                new MessageField { Name = "more", Kind = "Hex", LengthFrom = "id" }], None);

        Assert.Equal([DiagramRowKind.Cells, DiagramRowKind.Band, DiagramRowKind.Band, DiagramRowKind.Cells], diagram.Rows.Select(row => row.Kind));
        Assert.Equal((2, 1, 0, 32), Place(diagram.Pieces.Single(piece => piece.Field == 2)));
        // 帯の後ろに続く帯も、行の先頭から始める。
        Assert.Equal((3, 2, 0, 32), Place(diagram.Pieces.Single(piece => piece.Field == 3)));
    }

    [Fact]
    public void Arrange_StartsABandMidByteWhenItFollowsBitsAndKeepsThatPositionAfterIt()
    {
        var diagram = MessageDiagramLayout.Arrange(
            [Number("len", 12), new MessageField { Name = "text", Kind = "Text", LengthFrom = "len" }, Number("pad", 4)], None);

        Assert.Equal([(0, false), (0, true)], diagram.Rows.Select(row => (row.OffsetBits, row.Relative)));
        // 12 ビットの長さのすぐ後ろ（2 バイト目の 4 ビット目）から、同じ行で帯を始める。
        Assert.Equal((1, 0, 12, 20), Place(diagram.Pieces.Single(piece => piece.Field == 1)));
        // 帯の後ろも、バイトの中の同じ位置（4 ビット目）から続く。
        Assert.Equal((2, 1, 4, 4), Place(diagram.Pieces.Single(piece => piece.Field == 2)));
        Assert.Contains(new DiagramGap(0, 12, 1), diagram.Gaps);
        Assert.Contains(new DiagramGap(0, 32, 2), diagram.Gaps);
        // 帯のあとの帯は、行の先頭の同じ位置（4 ビット目）から右へ描く。
        var twice = MessageDiagramLayout.Arrange(
            [Number("len", 12), new MessageField { Name = "text", Kind = "Text", LengthFrom = "len" },
                new MessageField { Name = "tail", Kind = "Hex", LengthFrom = "len" }], None);
        Assert.Equal((2, 1, 4, 28), Place(twice.Pieces.Single(piece => piece.Field == 2)));
        Assert.Equal(12, diagram.FixedBits);
    }

    [Fact]
    public void Arrange_StartsEveryBranchWhereTheBranchingBeginsAndFramesItsRows()
    {
        var diagram = MessageDiagramLayout.Arrange(
        [
            Number("kind", 8), Number("a", 8, "kind", "1"), Number("b", 16, "kind", "2"), Number("c", 8, "kind", "2"), Number("tail", 8)
        ], None);

        Assert.Equal(
            [DiagramRowKind.Cells, DiagramRowKind.Branch, DiagramRowKind.Cells, DiagramRowKind.Branch, DiagramRowKind.Cells, DiagramRowKind.Cells],
            diagram.Rows.Select(row => row.Kind));
        Assert.Equal([new DiagramBranch(1, 2, 1, 1, "kind", "1"), new DiagramBranch(3, 4, 2, 3, "kind", "2")], diagram.Branches);
        // どちらの分岐も、kind の直後（1 バイト目）から始まる。
        Assert.Equal((1, 2, 8, 8), Place(diagram.Pieces.Single(piece => piece.Field == 1)));
        Assert.Equal((2, 4, 8, 16), Place(diagram.Pieces.Single(piece => piece.Field == 2)));
        Assert.Equal((3, 4, 24, 8), Place(diagram.Pieces.Single(piece => piece.Field == 3)));
        // 値によって送る項目が変わるため、後ろの項目の位置は決まらない。
        Assert.Equal((4, 5, 0, 8), Place(diagram.Pieces.Single(piece => piece.Field == 4)));
        Assert.True(diagram.Rows[5].Relative);
        Assert.Null(diagram.TotalBits);
        Assert.Equal(8, diagram.FixedBits);
        // 見出しへ入れると分岐の先頭に、分岐の最後の項目の右へ入れると分岐の末尾に入る。
        Assert.Contains(new DiagramGap(1, 0, 1, "kind", "1"), diagram.Gaps);
        Assert.Contains(new DiagramGap(2, 16, 2, "kind", "1"), diagram.Gaps);
        Assert.Contains(new DiagramGap(4, 32, 4, "kind", "2"), diagram.Gaps);
        Assert.Contains(new DiagramGap(5, 0, 4), diagram.Gaps);
    }

    [Fact]
    public void Arrange_CountsFromTheBranchesEvenWhenTheyAreTheSameSize()
    {
        var diagram = MessageDiagramLayout.Arrange(
            [Number("kind", 8), Number("a", 8, "kind", "1"), Number("b", 8, "kind", "2"), Number("tail", 8)], None);

        // どの値にも当てはまらないときは分岐の項目を送らないため、同じ大きさの分岐でも後ろの位置は決めない。
        Assert.Equal((3, 5, 0, 8), Place(diagram.Pieces.Single(piece => piece.Field == 3)));
        Assert.True(diagram.Rows[5].Relative);
        Assert.Null(diagram.TotalBits);
        Assert.Equal(8, diagram.FixedBits);
    }

    [Fact]
    public void Arrange_GivesAnEmptyDefinitionOneRowToAddTheFirstField()
    {
        var diagram = MessageDiagramLayout.Arrange([], None);

        Assert.Empty(diagram.Pieces);
        Assert.Equal(DiagramRowKind.Cells, Assert.Single(diagram.Rows).Kind);
        Assert.Equal(new DiagramGap(0, 0, 0), diagram.End);
        Assert.Equal(0, diagram.TotalBits);
    }

    [Fact]
    public void FixedBits_AddsUpEmbeddedTypesAndRepeatsAndGivesUpOnVariableOnes()
    {
        var header = new MessageFormat { Name = "header", IsStructure = true, Fields = [Number("kind", 8), Number("seq", 16)] };
        var optional = new MessageFormat { Name = "optional", IsStructure = true, Fields = [Number("kind", 8), Number("extra", 8, "kind", "1")] };
        var loop = new MessageFormat { Name = "loop", IsStructure = true, Fields = [new() { Name = "self", Kind = "Struct", Structure = "loop" }] };
        var message = new MessageFormat { Name = "message", Fields = [Number("kind", 8)] };
        var definitions = new[] { header, optional, loop, message }.ToDictionary(item => item.Name);

        Assert.Equal(12, MessageDiagramLayout.FixedBits(Number("x", 12), definitions));
        Assert.Equal(40, MessageDiagramLayout.FixedBits(new() { Name = "x", Kind = "Text", Bytes = 5 }, definitions));
        Assert.Equal(24, MessageDiagramLayout.FixedBits(new() { Name = "x", Kind = "Struct", Structure = "header" }, definitions));
        Assert.Equal(72, MessageDiagramLayout.FixedBits(new() { Name = "x", Kind = "Repeat", Structure = "header", Count = 3 }, definitions));
        Assert.Equal(48, MessageDiagramLayout.FixedBits(new() { Name = "x", Kind = "Repeat", Bits = 12, Count = 4 }, definitions));
        // 可変長・回数を値で決める繰り返し・分岐を含む共通型・循環・未登録・メッセージの参照は、大きさを決めない。
        Assert.Null(MessageDiagramLayout.FixedBits(new() { Name = "x", Kind = "Hex", LengthFrom = "len" }, definitions));
        Assert.Null(MessageDiagramLayout.FixedBits(new() { Name = "x", Kind = "Repeat", Bits = 8, CountFrom = "n", MaxCount = 4 }, definitions));
        Assert.Null(MessageDiagramLayout.FixedBits(new() { Name = "x", Kind = "Struct", Structure = "optional" }, definitions));
        Assert.Null(MessageDiagramLayout.FixedBits(new() { Name = "x", Kind = "Struct", Structure = "loop" }, definitions));
        Assert.Null(MessageDiagramLayout.FixedBits(new() { Name = "x", Kind = "Struct", Structure = "missing" }, definitions));
        Assert.Null(MessageDiagramLayout.FixedBits(new() { Name = "x", Kind = "Struct", Structure = "message" }, definitions));
        // 入力の途中の値（0 や範囲外）も、大きさを決めない。
        Assert.Null(MessageDiagramLayout.FixedBits(Number("x", 0), definitions));
        Assert.Null(MessageDiagramLayout.FixedBits(new() { Name = "x", Kind = "Hex", Bytes = 0 }, definitions));
        Assert.Equal(65536, MessageDiagramLayout.FixedBits(new() { Name = "x", Kind = "Repeat", Bits = 8, Count = 8192 }, definitions));
        Assert.Null(MessageDiagramLayout.FixedBits(new() { Name = "x", Kind = "Repeat", Bits = 8, Count = FormatSchema.MaxFixedRepeat + 1 }, definitions));
    }

    [Fact]
    public void Describe_TellsTheKindAndSizeOfEachBlock()
    {
        Assert.Equal("16 ビット・LE・ヘッダ", MessageDiagramLayout.Describe(new() { Name = "x", Bits = 16, LittleEndian = true, IsHeader = true }, 16));
        Assert.Equal("バイト列 4 バイト", MessageDiagramLayout.Describe(new() { Name = "x", Kind = "Hex", Bytes = 4 }, 32));
        Assert.Equal("文字列・長さは「len」の値", MessageDiagramLayout.Describe(new() { Name = "x", Kind = "Text", LengthFrom = "len" }, null));
        Assert.Equal("共通型 header・3 バイト", MessageDiagramLayout.Describe(new() { Name = "x", Kind = "Struct", Structure = "header" }, 24));
        Assert.Equal("共通型 flags・12 ビット", MessageDiagramLayout.Describe(new() { Name = "x", Kind = "Struct", Structure = "flags" }, 12));
        Assert.Equal("共通型 body・可変長", MessageDiagramLayout.Describe(new() { Name = "x", Kind = "Struct", Structure = "body" }, null));
        Assert.Equal("共通型（未選択）", MessageDiagramLayout.Describe(new() { Name = "x", Kind = "Struct" }, null));
        Assert.Equal("共通型 header・3 バイト・値 2 件",
            MessageDiagramLayout.Describe(new() { Name = "x", Kind = "Struct", Structure = "header", Values = new() { ["a"] = "1", ["b"] = "2" } }, 24));
        // 役割のある数値は、役割を先に示し、指定がなくてもヘッダとして示す。
        Assert.Equal("メッセージID・16 ビット・ヘッダ", MessageDiagramLayout.Describe(new() { Name = "x", Bits = 16, Role = "MessageId" }, 16));
        Assert.Equal("プロトコルID・8 ビット・ヘッダ", MessageDiagramLayout.Describe(new() { Name = "x", Bits = 8, Role = "ProtocolId", IsHeader = true }, 8));
        Assert.Equal("メッセージサイズ（自動・ヘッダを含む全体・バイト単位）・16 ビット・ヘッダ",
            MessageDiagramLayout.Describe(new() { Name = "x", Bits = 16, Role = "Size" }, 16));
        Assert.Equal("メッセージサイズ（自動・ヘッダより後ろ・2 バイト単位）・16 ビット・LE・ヘッダ",
            MessageDiagramLayout.Describe(new() { Name = "x", Bits = 16, Role = "Size", SizeBody = true, SizeUnit = 2, LittleEndian = true }, 16));
        Assert.Equal("8 ビット × 2 回", MessageDiagramLayout.Describe(new() { Name = "x", Kind = "Repeat", Bits = 8, Count = 2 }, 16));
        Assert.Equal("entry × 「n」の値（最大 4 回）",
            MessageDiagramLayout.Describe(new() { Name = "x", Kind = "Repeat", Structure = "entry", CountFrom = "n", MaxCount = 4 }, null));
    }
}
