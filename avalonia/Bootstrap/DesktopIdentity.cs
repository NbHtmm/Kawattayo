using System.Reflection;

namespace ShareFileWatch;

/// @brief 実行中の GUI ビルドを識別する。
internal static class DesktopIdentity
{
    internal static string WindowTitle => $"{AppDefaults.AppName} v{DisplayVersion}";

    private static string DisplayVersion
    {
        get
        {
            var assembly = typeof(DesktopIdentity).Assembly;
            return FormatVersion(assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion,
                assembly.GetName().Version!.ToString(3));
        }
    }

    /// @brief リリース候補の接尾辞は残し、SDK が付けるコミット情報は表示しない。
    internal static string FormatVersion(string? informationalVersion, string fallback)
    {
        string? releaseVersion = informationalVersion?.Split('+', 2)[0];
        // 情報が得られないビルドでも、従来の数値バージョンを表示する。
        if (string.IsNullOrWhiteSpace(releaseVersion))
        {
            return fallback;
        }
        return releaseVersion;
    }
}
