#if KAWATTAYO_SMOKE
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Styling;
using Avalonia.VisualTree;
using TrafficLab;

namespace ShareFileWatch;

internal sealed partial class MessageDefinitionView
{
    private static async Task VerifyReferenceBridgesForSmoke(string fixture)
    {
        var graph = new MessageReferenceGraph(_ => { });
        var host = new Window
        {
            Width = 650, Height = 365, Title = "参照グラフ：交差する配線",
            RequestedThemeVariant = ThemeVariant.Dark, Content = graph
        };
        MessageFormat Common(string name) => new() { Name = name, IsStructure = true, Fields = [new() { Name = "value", Bits = 8 }] };
        MessageFormat Message(string name, string target) => new() { Name = name, Fields =
            [new() { Name = "body", Kind = "Struct", Structure = target }] };
        try
        {
            host.Show();
            graph.Refresh([Common("型 A"), Common("型 B"), Common("型 C"),
                Message("要求 A", "型 C"), Message("要求 B", "型 A"), Message("要求 C", "型 B")]);
            await Settle();
            Require(graph.GetVisualDescendants().OfType<Polyline>().Any(line =>
                AutomationProperties.GetAutomationId(line) == "MessageDefinitionReferenceBridge" &&
                line.Points.Count == 9 && line.Stroke is not null), "参照グラフに交差アーチを描画する");
            Require(graph.GetVisualDescendants().OfType<Polyline>().Any(line =>
                line.StrokeThickness == 7 && line.Stroke is not null), "交差の下線をテーマの背景色で短く隠す");
            SaveDiagramScreenshot(host, fixture, "message-reference-crossings.png");
        }
        finally { host.Close(); }
    }
}
#endif
