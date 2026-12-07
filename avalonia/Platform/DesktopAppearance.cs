using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Styling;

namespace ShareFileWatch;

// 設定をApplicationに適用して、開いている画面と後から開くダイアログに同じテーマを継承させる。
internal static class DesktopAppearance
{
    private const string WindowBackground = "Kw.WindowBackground";
    private const string FontSize = "Kw.ContentFontSize";
    internal const string PanelBorder = "Kw.PanelBorder";
    internal const string PanelHeader = "Kw.PanelHeader";
    internal const string Splitter = "Kw.Splitter";
    private const string TrialPassed = "Kw.TrialPassed";
    private const string TrialFailed = "Kw.TrialFailed";
    private const string TrialRunning = "Kw.TrialRunning";
    private const string TrialPending = "Kw.TrialPending";

    internal static void Install(Application app)
    {
        app.Resources.ThemeDictionaries[ThemeVariant.Light] = Palette(dark: false);
        app.Resources.ThemeDictionaries[ThemeVariant.Dark] = Palette(dark: true);
        app.Resources[FontSize] = ToPixels(10);
        app.Styles.Add(new Style(x => x.Is<Window>())
        {
            Setters =
            {
                new Setter(Window.BackgroundProperty, Resource(WindowBackground)),
                new Setter(Window.FontSizeProperty, Resource(FontSize))
            }
        });
    }

    internal static void Apply(Application app, AppState state)
    {
        app.RequestedThemeVariant = state.DarkMode ? ThemeVariant.Dark : ThemeVariant.Light;
        app.Resources[FontSize] = ToPixels(state.TextSizePoints);
    }

    internal static double ToPixels(int points) => Math.Clamp(points, 9, 22) * 4.0 / 3;

    /// @brief 文字サイズの設定が、既定（10pt）の何倍かを返す。固定幅の列を文字に合わせて広げるために使う。既定より小さい設定では 1 とする。
    internal static double TextScale()
    {
        // 画面を持たない試験などでは、既定の大きさとして扱う。
        if (Application.Current is not { } app || !app.Resources.TryGetResource(FontSize, null, out var value) || value is not double pixels)
        {
            return 1;
        }
        return Math.Max(1, pixels / ToPixels(10));
    }
    internal static DynamicResourceExtension Resource(string key) => new(key);

    internal static string TrialStatusResource(string? verdict) => verdict switch
    {
        "合格" => TrialPassed, "不合格" => TrialFailed, "実施中" => TrialRunning, _ => TrialPending
    };

    private static ResourceDictionary Palette(bool dark) => new()
    {
        [WindowBackground] = Brush.Parse(dark ? "#20242B" : "#F5F6F8"),
        [PanelBorder] = Brush.Parse(dark ? "#3D4653" : "#CCD6E2"),
        [PanelHeader] = Brush.Parse(dark ? "#262C35" : "#E5EDF5"),
        [Splitter] = Brush.Parse(dark ? "#454B55" : "#BCCADA"),
        [TrialPassed] = Brush.Parse(dark ? "#20382B" : "#DBEFE2"),
        [TrialFailed] = Brush.Parse(dark ? "#44272C" : "#F6DEDF"),
        [TrialRunning] = Brush.Parse(dark ? "#253958" : "#DDEBFC"),
        [TrialPending] = Brush.Parse(dark ? "#252932" : "#E8EDF3")
    };
}
