using ShareFileWatch;
using Xunit;

public sealed class EmbeddedLicensesTests
{
    [Fact]
    public void List_LooksUpReadableFullNoticesForAppAndWindowsDependencies()
    {
        var entries = EmbeddedLicenses.List().ToDictionary(x => x.Title, x => x.Read());
        Assert.Contains("Kawattayo contributors", entries["かわったよ — MIT"]);
        Assert.Contains("Avalonia", entries["Avalonia — MIT"]);
        Assert.Contains(".NET Foundation", entries[".NET — MIT"]);
        Assert.Contains("Nikita Tsukanov", entries["MicroCom.Runtime — MIT"]);
        Assert.Contains("The ANGLE Project Authors", entries["ANGLE — BSD-3-Clause"]);
        Assert.True(entries["SkiaSharp — MIT"].Length > 500);
        Assert.Contains("FreeType", entries["SkiaSharp — 第三者通知"], StringComparison.OrdinalIgnoreCase);
        Assert.True(entries["HarfBuzzSharp — MIT"].Length > 500);
        Assert.Contains("HarfBuzz", entries["HarfBuzzSharp — 第三者通知"]);
    }
}
