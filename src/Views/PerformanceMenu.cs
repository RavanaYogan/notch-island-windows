using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using NotchIsland.Core;
using NotchIsland.Services;

namespace NotchIsland.Views;

// The ASUS operating modes, dropped down from the armour button in the header: Windows, Silent, Performance and
// Turbo (those the machine has), each with its icon in its own colour (as Armoury Crate colours them) and a line on what it does. A tick
// marks the mode in use; picking one switches to it and folds the menu away.
public sealed class PerformanceMenu : Border
{
    readonly PerformanceModeService _service;
    readonly StackPanel _rows = new();
    readonly ScaleTransform _scale = new(1, 1);

    public PerformanceMenu(PerformanceModeService service)
    {
        _service = service;
        Width = 250;
        Padding = new Thickness(6);
        CornerRadius = new CornerRadius(14);
        BorderThickness = new Thickness(1);
        HorizontalAlignment = HorizontalAlignment.Right;
        VerticalAlignment = VerticalAlignment.Top;
        Visibility = Visibility.Collapsed;
        RenderTransformOrigin = new Point(1, 0);
        RenderTransform = _scale;
        SetResourceReference(BackgroundProperty, "Card");
        SetResourceReference(BorderBrushProperty, "Separator");
        Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 18, ShadowDepth = 4, Direction = 270, Opacity = 0.45 };
        var title = new TextBlock { Text = "OPERATING MODE", Style = (Style)Application.Current.FindResource("SectionTitle"), Padding = new Thickness(0), Margin = new Thickness(8, 4, 0, 6) };
        Child = new StackPanel { Children = { title, _rows } };
        // Clicks inside the menu stay in it.
        MouseLeftButtonDown += (_, e) => e.Handled = true;
        _service.Changed += _ =>
        {
            if (IsOpen)
                Build();
        };
    }

    public bool IsOpen => Visibility == Visibility.Visible;

    public event Action OpenChanged;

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

    static string Description(PerformanceMode mode) => mode switch
    {
        PerformanceMode.Windows => "Follows Windows' power mode",
        PerformanceMode.Silent => "Quiet fans, longest battery",
        PerformanceMode.Turbo => "Full power, loudest fans",
        _ => "Balanced speed and fans",
    };

    public void Toggle()
    {
        if (IsOpen)
            Close();
        else
            Open();
    }

    // It grows out of the top right corner, under the armour button.
    public void Open()
    {
        if (IsOpen || !_service.IsAvailable)
            return;
        Build();
        Visibility = Visibility.Visible;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var grow = new DoubleAnimation(0.92, 1, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease };
        _scale.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
        _scale.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
        BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(140)));
        OpenChanged?.Invoke();
    }

    public void Close()
    {
        if (!IsOpen)
            return;
        BeginAnimation(OpacityProperty, null);
        Visibility = Visibility.Collapsed;
        OpenChanged?.Invoke();
    }

    void Build()
    {
        _rows.Children.Clear();
        foreach (var mode in _service.Modes)
            _rows.Children.Add(Row(mode, mode == _service.Mode));
    }

    // A round badge with the mode's icon (filled with its colour when in use), the name and what it does, and a tick.
    FrameworkElement Row(PerformanceMode mode, bool current)
    {
        var color = ColorOf(mode);
        var badge = new Border
        {
            Width = 28,
            Height = 28,
            CornerRadius = new CornerRadius(14),
            Child = IconOf(mode, 13, current ? Brushes.White : color),
            Margin = new Thickness(0, 0, 10, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (current)
            badge.Background = color;
        else
            badge.SetResourceReference(BackgroundProperty, "Fill2");
        var name = new TextBlock { Text = PerformanceModeService.NameOf(mode), FontSize = 12.5, FontWeight = FontWeights.Bold };
        name.SetResourceReference(TextBlock.ForegroundProperty, "Fg");
        var about = new TextBlock { Text = Description(mode), FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis };
        about.SetResourceReference(TextBlock.ForegroundProperty, "Fg2");
        var tick = Icons.Glyph(Icons.Check, 11, color);
        tick.Margin = new Thickness(8, 0, 2, 0);
        tick.Visibility = current ? Visibility.Visible : Visibility.Hidden;
        var line = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(badge, Dock.Left);
        DockPanel.SetDock(tick, Dock.Right);
        line.Children.Add(badge);
        line.Children.Add(tick);
        line.Children.Add(new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { name, about } });

        var row = new Border
        {
            Padding = new Thickness(6, 5, 8, 5),
            CornerRadius = new CornerRadius(10),
            Background = Brushes.Transparent,
            Cursor = Cursors.Hand,
            Child = line,
        };
        row.MouseEnter += (_, _) => row.SetResourceReference(BackgroundProperty, "CardHover");
        row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;
        row.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            _service.Set(mode);
            Close();
        };
        return row;
    }
}
