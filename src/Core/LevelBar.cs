using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace NotchIsland.Core;

// The thin rounded track with a filled part used for CPU, RAM, battery, transfers and live activities.
public sealed class LevelBar : Border
{
    readonly Border _fill;
    double _level;

    public LevelBar(double width, double height = 6)
    {
        Width = width;
        Height = height;
        CornerRadius = new CornerRadius(height / 2);
        VerticalAlignment = VerticalAlignment.Center;
        SetResourceReference(BackgroundProperty, "Track");
        _fill = new Border
        {
            Width = 0,
            Height = height,
            CornerRadius = new CornerRadius(height / 2),
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        _fill.SetResourceReference(BackgroundProperty, "Accent");
        Child = _fill;
    }

    public double Level => _level;

    // A brush here beats the accent (warning orange, critical red, charging green); null goes back to the accent.
    public void SetFillBrush(Brush brush)
    {
        if (brush == null)
            _fill.SetResourceReference(BackgroundProperty, "Accent");
        else
            _fill.Background = brush;
    }

    public void SetLevel(double level, bool animate = false, double milliseconds = 120)
    {
        _level = Math.Clamp(double.IsFinite(level) ? level : 0, 0, 1);
        double width = Math.Round(Width * _level);
        if (animate)
        {
            _fill.BeginAnimation(WidthProperty, new DoubleAnimation(width, TimeSpan.FromMilliseconds(milliseconds))
            {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut },
            });
        }
        else
        {
            _fill.BeginAnimation(WidthProperty, null);
            _fill.Width = width;
        }
    }

    // CPU, RAM and AI usage bars, as on Linux: green, yellow from 50%, orange from 65%, red from 80%.
    public static Brush PercentBrush(int percent) =>
        percent >= 80 ? StateColors.Critical : percent >= 65 ? StateColors.Waiting : percent >= 50 ? StateColors.Warning : StateColors.Idle;
}
