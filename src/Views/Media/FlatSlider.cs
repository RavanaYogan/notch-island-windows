using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace NotchIsland.Views.Media;

// A flat 4px bar with no knob: faint track, white fill. Click or drag anywhere on it to set the value.
public sealed class FlatSlider : Border
{
    readonly Border _fill;
    double _value;
    bool _dragging;

    public FlatSlider(double width, double barHeight = 4)
    {
        Width = width;
        Height = 14;
        Background = Brushes.Transparent;
        Cursor = Cursors.Hand;
        var track = new Border
        {
            Height = barHeight,
            CornerRadius = new CornerRadius(barHeight / 2),
            Background = new SolidColorBrush(Color.FromArgb(64, 255, 255, 255)),
            VerticalAlignment = VerticalAlignment.Center,
        };
        _fill = new Border
        {
            Height = barHeight,
            Width = 0,
            CornerRadius = new CornerRadius(barHeight / 2),
            Background = Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Child = new Grid { Children = { track, _fill } };
    }

    // Raised while the user drags, with the new 0..1 value.
    public event Action<double> ValueChanged;

    public bool IsDragging => _dragging;

    public double Value
    {
        get => _value;
        set
        {
            if (_dragging)
                return;
            Show(value);
        }
    }

    void Show(double value)
    {
        _value = Math.Clamp(double.IsFinite(value) ? value : 0, 0, 1);
        _fill.Width = Math.Round(Width * _value);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        _dragging = true;
        CaptureMouse();
        Track(e);
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_dragging)
            Track(e);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (!_dragging)
            return;
        Track(e);
        _dragging = false;
        ReleaseMouseCapture();
        e.Handled = true;
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        Show(_value + Math.Sign(e.Delta) * 0.04);
        ValueChanged?.Invoke(_value);
        e.Handled = true;
    }

    void Track(MouseEventArgs e)
    {
        Show(e.GetPosition(this).X / Width);
        ValueChanged?.Invoke(_value);
    }
}
