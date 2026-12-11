using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using NotchIsland.Core;
using NotchIsland.Services;

namespace NotchIsland.Views;

// The battery at the right end of the open notch's header, like a phone's status bar: the percentage beside a small
// battery that fills to the level. It turns green with a bolt inside while charging and red at 20% and under. Hidden
// on PCs without a battery.
public sealed class BatteryBadge : StackPanel
{
    const double BodyWidth = 24;
    const double BodyHeight = 12;
    const double Edge = 1.2;
    const double Gap = 1;
    static readonly Brush ChargingBrush = Icons.BrushOf("#30d158");
    static readonly Brush LowBrush = Icons.BrushOf("#ff453a");

    readonly PowerService _power;
    readonly TextBlock _percent = new() { FontSize = 12, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 5, 0) };
    readonly TextBlock _bolt = Icons.Glyph(Icons.Lightning, 8);
    readonly Border _fill = new() { HorizontalAlignment = HorizontalAlignment.Left, CornerRadius = new CornerRadius(1.8) };

    public BatteryBadge(PowerService power)
    {
        _power = power;
        Orientation = Orientation.Horizontal;
        VerticalAlignment = VerticalAlignment.Center;
        _percent.SetResourceReference(TextBlock.ForegroundProperty, "Fg");
        System.Windows.Documents.Typography.SetNumeralAlignment(_percent, FontNumeralAlignment.Tabular);
        _bolt.SetResourceReference(TextBlock.ForegroundProperty, "Fg");
        _fill.Margin = new Thickness(Gap);
        var body = new Border
        {
            Width = BodyWidth,
            Height = BodyHeight,
            CornerRadius = new CornerRadius(3.5),
            BorderThickness = new Thickness(Edge),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new Grid { Children = { _fill, _bolt } },
        };
        body.SetResourceReference(Border.BorderBrushProperty, "Fg3");
        var cap = new Border { Width = 1.8, Height = 4, CornerRadius = new CornerRadius(0, 1, 1, 0), Margin = new Thickness(1, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        cap.SetResourceReference(Border.BackgroundProperty, "Fg3");
        Children.Add(_percent);
        Children.Add(body);
        Children.Add(cap);
        _power.Changed += Sync;
        Sync();
    }

    public void Sync()
    {
        if (!_power.HasBattery)
        {
            Visibility = Visibility.Collapsed;
            return;
        }
        Visibility = Visibility.Visible;
        int percent = (int)System.Math.Round(_power.Level * 100);
        _percent.Text = $"{percent}%";
        double inner = BodyWidth - 2 * (Edge + Gap);
        _fill.Width = System.Math.Max(1.5, System.Math.Round(inner * _power.Level, 1));
        _bolt.Visibility = _power.IsPluggedIn ? Visibility.Visible : Visibility.Collapsed;
        if (_power.IsPluggedIn)
            _fill.Background = ChargingBrush;
        else if (percent <= 20)
            _fill.Background = LowBrush;
        else
            _fill.SetResourceReference(Border.BackgroundProperty, "Fg");
        ToolTip = _power.IsPluggedIn ? $"Battery {percent}%, charging" : $"Battery {percent}%";
    }
}
