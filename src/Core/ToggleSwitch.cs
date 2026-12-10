using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace NotchIsland.Core;

// An on/off switch like the Mac's: a pill that fills with the accent colour when on, with a white knob that slides
// across. Clicking it flips it and reports the new state.
public sealed class ToggleSwitch : Border
{
    const double TrackWidth = 40, TrackHeight = 24, Knob = 20;

    readonly TranslateTransform _slide = new();
    bool _on;

    public event Action<bool> Toggled;

    public ToggleSwitch(bool on)
    {
        Width = TrackWidth;
        Height = TrackHeight;
        CornerRadius = new CornerRadius(TrackHeight / 2);
        Cursor = Cursors.Hand;
        VerticalAlignment = VerticalAlignment.Center;
        Child = new Border
        {
            Width = Knob,
            Height = Knob,
            CornerRadius = new CornerRadius(Knob / 2),
            Background = Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(2, 0, 0, 0),
            RenderTransform = _slide,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 3, ShadowDepth = 1, Opacity = 0.25 },
        };
        MouseLeftButtonDown += (_, e) => e.Handled = true;
        MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            IsOn = !IsOn;
            Toggled?.Invoke(IsOn);
        };
        _on = !on;
        Set(on, animate: false);
    }

    public bool IsOn
    {
        get => _on;
        set => Set(value, animate: true);
    }

    void Set(bool on, bool animate)
    {
        if (on == _on)
            return;
        _on = on;
        AutomationProperties.SetName(this, on ? "On" : "Off");
        if (on)
            SetResourceReference(BackgroundProperty, "Accent");
        else
            SetResourceReference(BackgroundProperty, "Fill2");
        double to = on ? TrackWidth - Knob - 4 : 0;
        if (animate)
            _slide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(180))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            });
        else
        {
            _slide.BeginAnimation(TranslateTransform.XProperty, null);
            _slide.X = to;
        }
    }
}
