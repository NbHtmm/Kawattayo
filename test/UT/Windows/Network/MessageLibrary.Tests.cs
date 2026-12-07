using TrafficLab;
using Xunit;

namespace ShareFileWatch;

public sealed class MessageLibraryTests
{
    private static MessageFormat Header() => new()
    {
        Name = "common", IsStructure = true, Fields = [new() { Name = "kind", Bits = 8, IsHeader = true }]
    };

    private static MessageFormat Message(string name, int bodyBits = 8) => new()
    {
        Name = name, Fields =
        [
            new() { Name = "header", Kind = "Struct", Structure = "common", IsHeader = true },
            new() { Name = "body", Bits = bodyBits }
        ]
    };

    private static ProtocolScenario Scenario(params MessageFormat[] copies) => new()
    {
        Formats = [.. copies],
        States = [new() { Name = "開始", RequestFormat = "request", Rules = [new() { Name = "応答", ReplyFormat = "reply",
            Reply = new() { ["header.kind"] = "2", ["body"] = "0" } }] }]
    };

    [Fact]
    public void Validate_ReportsDefinitionForExpansionLimitAndOtherIndependentErrors()
    {
        var largeBlock = new MessageFormat { Name = "largeBlock", IsStructure = true, Fields =
            [new() { Name = "items", Kind = "Repeat", Bits = 8, Count = FormatSchema.MaxRepeat }] };
        var tooMany = new MessageFormat { Name = "tooMany", Fields =
            [new() { Name = "blocks", Kind = "Repeat", Structure = largeBlock.Name, Count = FormatSchema.MaxLeaves / FormatSchema.MaxRepeat + 1 }] };
        var other = new MessageFormat { Name = "other", Fields = [new() { Name = "value", Bits = 3 }] };
        var wrongRule = Message("wrongRule");
        var good = Message("good");
        var library = new MessageLibrary([Header(), largeBlock, tooMany, other, wrongRule, good],
            [new("wrongRule", "UDP", 7000, "GG")]);
        var issues = new Dictionary<MessageFormat, string>();
        library.Validate((item, reason) => issues.Add(item, reason));
        Assert.Equal(3, issues.Count);
        Assert.Contains("展開後の項目", issues[tooMany]);
        Assert.Contains("バイトの区切り", issues[other]);
        Assert.Contains("識別条件", issues[wrongRule]);
        Assert.DoesNotContain(good, issues.Keys);
        Assert.Contains("定義「tooMany」", Assert.Throws<InvalidDataException>(library.Validate).Message);
    }

    [Fact]
    public void SaveAndLoad_KeepsDefinitionsAndRulesAndMapCatalogUsesTheRules()
    {
        var folder = Directory.CreateTempSubdirectory("kawattayo-message-library-");
        try
        {
            var library = new MessageLibrary([Header(), Message("request"), Message("reply")],
                [new("request", "UDP", 5000, null, [new("header.kind", "1")])]);
            library.Save(folder.FullName);
            // 置き換え用の一時ファイルを残さない。
            Assert.Equal([MessageLibrary.FileName], Directory.GetFiles(folder.FullName).Select(Path.GetFileName));

            var loaded = MessageLibrary.Load(folder.FullName);
            Assert.Equal(["common", "request", "reply"], loaded.Definitions.Select(item => item.Name));
            var rule = Assert.Single(loaded.Rules);
            Assert.Equal("header.kind", Assert.Single(rule.Fields).Field);

            var catalog = CaptureMessageCatalog.Load(folder.FullName);
            Assert.Empty(catalog.Warnings);
            var match = catalog.Match("UDP", 4000, 5000, [1, 7], out bool ambiguous);
            Assert.False(ambiguous);
            Assert.Equal("request", match?.Name);
            Assert.StartsWith(MessageLibrary.FileName + ":", match!.DefinitionKey);
        }
        finally { folder.Delete(recursive: true); }
    }

    [Fact]
    public void Load_MissingFileIsEmptyButBrokenFileIsReported()
    {
        var folder = Directory.CreateTempSubdirectory("kawattayo-message-library-");
        try
        {
            Assert.Empty(MessageLibrary.Load(folder.FullName).Definitions);
            File.WriteAllText(MessageLibrary.PathIn(folder.FullName), "{\"format\":\"other\",\"version\":1}");
            // 壊れた定義を黙って空として扱わない。
            Assert.Throws<InvalidDataException>(() => MessageLibrary.Load(folder.FullName));
            var catalog = CaptureMessageCatalog.Load(folder.FullName);
            Assert.Contains(catalog.Warnings, warning => warning.StartsWith(MessageLibrary.FileName, StringComparison.Ordinal));
        }
        finally { folder.Delete(recursive: true); }
    }

    [Fact]
    public void Serialize_AllowsEmptyLibraryAndMoreThanScenarioLimit()
    {
        Assert.Empty(MessageLibrary.Parse(MessageLibrary.Empty.Serialize()).Definitions);
        var many = new MessageLibrary(Enumerable.Range(0, 40).Select(i => new MessageFormat
        {
            Name = "m" + i, Fields = [new() { Name = "value", Bits = 8 }]
        }), []);
        Assert.Equal(40, MessageLibrary.Parse(many.Serialize()).Definitions.Count);
        Assert.Throws<InvalidDataException>(() => new MessageLibrary([Header()], [new("common", "UDP", 1, null)]).Serialize());
    }

    [Fact]
    public void Refresh_UsesSharedDefinitionsByNameWithStructuresAndFallsBackToCopies()
    {
        var library = new MessageLibrary([Header(), Message("request", 16), Message("reply"), Message("unused")], []);
        var refreshed = library.Refresh(Scenario(Message("request", 8)), out string[] missing);
        Assert.Empty(missing);
        // 参照する形式と共通型だけを集め、共通型を先に並べる。
        Assert.Equal(["common", "request", "reply"], refreshed.Formats.Select(item => item.Name));
        Assert.Equal(16, refreshed.Formats[1].Fields[1].Bits);
        Assert.NotNull(refreshed.Compile(relay: false));

        var partial = new MessageLibrary([Header(), Message("reply")], []);
        var fallback = partial.Refresh(Scenario(Message("request", 4)), out missing);
        Assert.Empty(missing);
        Assert.Equal(4, fallback.Formats.Single(item => item.Name == "request").Fields[1].Bits);

        MessageLibrary.Empty.Refresh(Scenario(), out missing);
        Assert.Equal(["request", "reply"], missing);
    }

    [Fact]
    public void RefreshNodes_UpdatesOnlyNodesThatReferenceSharedDefinitions()
    {
        var library = new MessageLibrary([Header(), Message("request", 16), Message("reply")], []);
        var shared = new Node { Name = "共有", Kind = "Scenario", Scenario = Scenario(Header(), Message("request", 8), Message("reply")) };
        var local = new Node
        {
            Name = "独自", Kind = "Relay", Scenario = new()
            {
                Formats = [Message("own")], States = [new() { Name = "開始", RequestFormat = "own" }]
            }
        };
        var traffic = new Node { Name = "送信", Kind = "Traffic" };
        Assert.Equal(1, library.RefreshNodes([shared, local, traffic]));
        Assert.Equal(16, shared.Scenario.Formats.Single(item => item.Name == "request").Fields[1].Bits);
        // 移行していないノードの形式は書き換えない。
        Assert.Equal("own", Assert.Single(local.Scenario.Formats).Name);
        // 2回目は内容が同じなので、更新しない。
        Assert.Equal(0, library.RefreshNodes([shared]));

        var broken = new Node { Name = "欠落", Kind = "Scenario", Scenario = Scenario() };
        broken.Scenario.States[0].Rules[0].ReplyFormat = "absent";
        var error = Assert.Throws<InvalidDataException>(() => library.RefreshNodes([broken]));
        Assert.Contains("absent", error.Message);
    }

    [Fact]
    public void ReadFile_ReadsScenarioDefinitionsAndMapRegistrations()
    {
        var folder = Directory.CreateTempSubdirectory("kawattayo-message-library-");
        try
        {
            string proto = Path.Combine(folder.FullName, "node.tlproto");
            File.WriteAllText(proto, ProtocolDocument.Write([Header(), Message("request")]));
            var fromProto = MessageLibrary.ReadFile(proto);
            Assert.Equal(["common", "request"], fromProto.Definitions.Select(item => item.Name));
            Assert.Empty(fromProto.Rules);

            string capture = Path.Combine(folder.FullName, "map.tlcapture.json");
            File.WriteAllBytes(capture, CaptureMessageCatalog.Write([new MessageFormat { Name = "plain", Fields = [new() { Name = "kind", Bits = 8 }] }], [new("plain", "TCP", 7000, "01")]));
            var fromCapture = MessageLibrary.ReadFile(capture);
            Assert.Equal("plain", Assert.Single(fromCapture.Definitions).Name);
            Assert.Equal(7000, Assert.Single(fromCapture.Rules).Port);

            new MessageLibrary([Header(), Message("saved")], []).Save(folder.FullName);
            Assert.Equal(["common", "saved"], MessageLibrary.ReadFile(MessageLibrary.PathIn(folder.FullName)).Definitions.Select(item => item.Name));
        }
        finally { folder.Delete(recursive: true); }
    }

    [Fact]
    public void Import_AddsNewMergesSameAndReportsDifferentDefinitions()
    {
        var library = new MessageLibrary([Header(), Message("request")], []);
        var merged = library.Import([Header(), Message("request", 16), Message("reply")], out var conflicts);
        Assert.Equal(["common", "request", "reply"], merged.Definitions.Select(item => item.Name));
        var conflict = Assert.Single(conflicts);
        Assert.Equal("request", conflict.Name);
        // 上書きを選ばなければ、共有の定義を残す。
        Assert.Equal(8, merged.Find("request").Fields[1].Bits);

        var replaced = library.Import([Message("request", 16)], out conflicts, new HashSet<string> { "request" });
        Assert.Empty(conflicts);
        Assert.Equal(16, replaced.Find("request").Fields[1].Bits);
    }

    [Fact]
    public void Serialize_KeepsGroupsAndListOrderAndOmitsThemWhenUnused()
    {
        var plain = new MessageLibrary([Header(), Message("request")], []);
        Assert.Contains("\"version\": 1", System.Text.Encoding.UTF8.GetString(plain.Serialize()));
        var library = new MessageLibrary([Message("request"), Header(), Message("reply")], [],
            [new MessageGroup("受信", ["reply", "request"])]);
        var restored = MessageLibrary.Parse(library.Serialize());
        // 共通型・メッセージを分けて保存しても、一覧の並びと分類を戻す。
        Assert.Equal(["request", "common", "reply"], restored.Definitions.Select(item => item.Name));
        Assert.Equal("受信", Assert.Single(restored.Groups).Name);
        Assert.Equal(["reply", "request"], restored.Groups[0].Items);
    }

    [Fact]
    public void Validate_RejectsUnknownOrDuplicatedGroupItems()
    {
        Assert.Throws<InvalidDataException>(() => new MessageLibrary([Header(), Message("request")], [],
            [new MessageGroup("a", ["missing"])]).Validate());
        Assert.Throws<InvalidDataException>(() => new MessageLibrary([Header(), Message("request")], [],
            [new MessageGroup("a", ["request"]), new MessageGroup("b", ["request"])]).Validate());
        Assert.Throws<InvalidDataException>(() => new MessageLibrary([Header(), Message("request")], [],
            [new MessageGroup("a", []), new MessageGroup("a", [])]).Validate());
    }

    [Fact]
    public void Parse_IgnoresTheCommonHeaderWrittenByDevelopmentBuilds()
    {
        var library = new MessageLibrary([Header(), Message("request")], [], [new MessageGroup("受信", ["request"])]);
        string json = System.Text.Encoding.UTF8.GetString(library.Serialize());
        // 開発中の版が書いた commonHeader があっても読み込め、先頭の共通型は各メッセージの項目として残る。保存では書かない。
        string legacy = json.Replace("\"rules\":", "\"commonHeader\": \"common\",\n  \"rules\":", StringComparison.Ordinal);
        Assert.Contains("commonHeader", legacy);
        var restored = MessageLibrary.Parse(System.Text.Encoding.UTF8.GetBytes(legacy));
        Assert.Equal("common", restored.Find("request").Fields[0].Structure);
        Assert.DoesNotContain("commonHeader", System.Text.Encoding.UTF8.GetString(restored.Serialize()));
    }
}
