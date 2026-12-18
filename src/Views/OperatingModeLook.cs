using System.Windows;
using System.Windows.Media;
using System.Windows.Shapes;
using NotchIsland.Core;
using NotchIsland.Services;

namespace NotchIsland.Views;

// How the ASUS operating modes look in the notch: each mode's icon in its own colour (as Armoury Crate colours them)
// and a line on what it does.
public static class OperatingModeLook
{
    public static Brush ColorOf(PerformanceMode mode) => mode switch
    {
        PerformanceMode.Windows => WindowsBrush,
        PerformanceMode.Silent => SilentBrush,
        PerformanceMode.Turbo => TurboBrush,
        _ => PerformanceBrush,
    };

    static readonly Brush WindowsBrush = Icons.BrushOf("#5e5ce6");
    static readonly Brush SilentBrush = Icons.BrushOf("#30d158");
    static readonly Brush PerformanceBrush = Icons.BrushOf("#0a84ff");
    static readonly Brush TurboBrush = Icons.BrushOf("#ff453a");

    public static string GlyphOf(PerformanceMode mode) => mode switch
    {
        PerformanceMode.Silent => Icons.Leaf,
        PerformanceMode.Turbo => Icons.Lightning,
        PerformanceMode.Performance => Icons.Speed,
        _ => null,
    };

    // The mode's icon in one colour: a glyph, or the four Windows panes drawn as a path.
    public static FrameworkElement IconOf(PerformanceMode mode, double size, Brush brush)
    {
        if (GlyphOf(mode) is string glyph)
            return Icons.Glyph(glyph, size, brush);
        return new Path
        {
            Data = Icons.WindowsPanes,
            Stretch = Stretch.Uniform,
            Width = size - 2,
            Height = size - 2,
            Fill = brush,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
    }

    public static string Description(PerformanceMode mode) => mode switch
    {
        PerformanceMode.Windows => "Follows Windows' power mode",
        PerformanceMode.Silent => "Quiet fans, longest battery",
        PerformanceMode.Turbo => "Full power, loudest fans",
        _ => "Balanced speed and fans",
    };
}
