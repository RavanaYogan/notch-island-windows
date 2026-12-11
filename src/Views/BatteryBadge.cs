using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using NotchIsland.Core;
using NotchIsland.Services;

namespace NotchIsland.Views;

// The battery at the right end of the notch, like a phone's status bar: the percentage beside a small battery that
// fills to the level. It turns green with a bolt inside while charging and red at 20% and under. Shown at the closed
// notch's right end (small); the open header shows only the time. Hidden on PCs without a battery.
public sealed class BatteryBadge : StackPanel
{
    const double Edge = 1.2;
    const double Gap = 1;
    static readonly Brush ChargingBrush = Icons.BrushOf("#30d158");
    static readonly Brush LowBrush = Icons.BrushOf("#ff453a");

    readonly PowerService _power;
    readonly double _bodyWidth;
    readonly TextBlock _percent = new() { FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock _bolt;
    readonly Border _fill = new() { HorizontalAlignment = HorizontalAlignment.Left, CornerRadius = new CornerRadius(1.8) };

    public event System.Action Synced;

    public BatteryBadge(PowerService power, bool small = false)
    {
        _power = power;
        _bodyWidth = small ? 21 : 24;
        double bodyHeight = small ? 10.5 : 12;
        _percent.FontSize = small ? 11 : 12;
        _percent.Margin = new Thickness(0, 0, small ? 4 : 5, 0);
        _bolt = Icons.Glyph(Icons.Lightning, small ? 7 : 8);
        Orientation = Orientation.Horizontal;
        VerticalAlignment = VerticalAlignment.Center;
        _percent.SetResourceReference(TextBlock.ForegroundProperty, "Fg");
        System.Windows.Documents.Typography.SetNumeralAlignment(_percent, FontNumeralAlignment.Tabular);
        _bolt.SetResourceReference(TextBlock.ForegroundProperty, "Fg");
        _fill.Margin = new Thickness(Gap);
        var body = new Border
        {
            Width = _bodyWidth,
            Height = bodyHeight,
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
            Synced?.Invoke();
            return;
        }
        Visibility = Visibility.Visible;
        int percent = (int)System.Math.Round(_power.Level * 100);
        _percent.Text = $"{percent}%";
        double inner = _bodyWidth - 2 * (Edge + Gap);
        _fill.Width = System.Math.Max(1.5, System.Math.Round(inner * _power.Level, 1));
        _bolt.Visibility = _power.IsPluggedIn ? Visibility.Visible : Visibility.Collapsed;
        if (_power.IsPluggedIn)
            _fill.Background = ChargingBrush;
        else if (percent <= 20)
            _fill.Background = LowBrush;
        else
            _fill.SetResourceReference(Border.BackgroundProperty, "Fg");
        ToolTip = _power.IsPluggedIn ? $"Battery {percent}%, charging" : $"Battery {percent}%";
        Synced?.Invoke();
    }
}
