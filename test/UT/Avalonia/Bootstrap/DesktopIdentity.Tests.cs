using System.Reflection;
using Xunit;

namespace ShareFileWatch;

public sealed class DesktopIdentityTests
{
    [Fact]
    public void WindowTitle_ReportsTheRunningGuiAssemblyVersion()
    {
        var assembly = typeof(DesktopIdentity).Assembly;
        var version = Assert.IsType<AssemblyInformationalVersionAttribute>(
            assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>());
        Assert.Equal("Kawattayo.Avalonia", assembly.GetName().Name);
        Assert.Equal($"かわったよ v{version.InformationalVersion.Split('+')[0]}", DesktopIdentity.WindowTitle);
    }

    [Theory]
    [InlineData("0.3.0-rc.1+abc", "0.3.0-rc.1")]
    [InlineData("0.3.0-rc.1", "0.3.0-rc.1")]
    [InlineData("0.3.0+abc", "0.3.0")]
    [InlineData(null, "0.2.6")]
    [InlineData("+abc", "0.2.6")]
    public void FormatVersion_BuildMetadataIsHiddenButReleaseSuffixStays(string? version, string expected)
    {
        Assert.Equal(expected, DesktopIdentity.FormatVersion(version, "0.2.6"));
    }
}
