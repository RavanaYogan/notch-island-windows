using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using NotchIsland.Core;

namespace NotchIsland.Views.Media;

// The little visualiser beside a playing track. The default wave is the island's own (see WaveVisualizer): slim
// bars that follow the music. The other looks are four small columns: bars that stretch, pixel stacks that light
// up, or dots that bounce, each gliding to a new random level every step with a sine ease.
public sealed class EqualizerVisual : StackPanel
{
    const int Columns = 4;
    const double StepMs = 450;
    const double RestScale = 0.2;
    const int PixelRows = 4;
    const double PixelGap = 1;
    const double DimOpacity = 50 / 255.0;

    readonly Random _random = new();
    readonly DispatcherTimer _timer = new();
    readonly List<Action<bool>> _steps = new();
    readonly SolidColorBrush _brush = new(Colors.White);
    readonly WaveVisualizer _wave = new();
    string _style = "wave";
    double _speed = 1;
    bool _playing;

    public EqualizerVisual()
    {
        Orientation = Orientation.Horizontal;
        VerticalAlignment = VerticalAlignment.Center;
        IsHitTestVisible = false;
        _timer.Tick += (_, _) => Step(animate: true);
        IsVisibleChanged += (_, _) => Sync();
        SetLook("wave", "medium", 1);
    }

    // Colour of every mark: the cover tint, or white.
    public Color Tint
    {
        get => _brush.Color;
        set
        {
            _brush.Color = value;
            _wave.Tint = value;
        }
    }

    public bool IsPlaying
    {
        get => _playing;
        set
        {
            if (_playing == value)
                return;
            _playing = value;
            Sync();
        }
    }

    public void SetLook(string style, string size, double speed)
    {
        _style = style is "bars" or "pixels" or "dots" or "wave" ? style : "wave";
        _speed = speed > 0 ? speed : 1;
        var look = NotchSettings.EqualizerSizes.TryGetValue(size ?? "", out var s) ? s : NotchSettings.EqualizerSizes["medium"];
        double width = look.Width, height = look.Height, gap = look.Gap, pixel = look.Pixel;
        _timer.Stop();
        _wave.Active = false;
        Children.Clear();
        _steps.Clear();
        if (_style == "wave")
        {
            _wave.SetScale(size switch { "small" => 0.8, "large" => 1.2, _ => 1 });
            Children.Add(_wave);
            Height = _wave.Height;
            Sync();
            return;
        }
        for (int i = 0; i < Columns; i++)
        {
            var (column, step) = _style switch
            {
                "bars" => Bar(width, height),
                "dots" => Dot(width, height),
                _ => Pixels(pixel),
            };
            column.Margin = new Thickness(i == 0 ? 0 : gap, 0, 0, 0);
            column.VerticalAlignment = VerticalAlignment.Bottom;
            Children.Add(column);
            _steps.Add(step);
        }
        Height = _style == "pixels" ? PixelRows * pixel + (PixelRows - 1) * PixelGap : height;
        _timer.Interval = TimeSpan.FromMilliseconds(Math.Round(StepMs * _speed));
        Sync();
    }

    void Sync()
    {
        bool run = _playing && IsVisible;
        if (_style == "wave")
        {
            _wave.IsPlaying = _playing;
            _wave.Active = IsVisible;
            return;
        }
        if (run && !_timer.IsEnabled)
        {
            Step(animate: true);
            _timer.Start();
        }
        else if (!run)
        {
            _timer.Stop();
            foreach (var step in _steps)
                step(false);
        }
    }

    void Step(bool animate)
    {
        foreach (var step in _steps)
            step(animate);
    }

    Duration Glide => new(TimeSpan.FromMilliseconds(Math.Round(StepMs * _speed)));
    static readonly IEasingFunction Sine = new SineEase { EasingMode = EasingMode.EaseInOut };

    // The glides are slow, so 30 frames a second look the same as 60 and cost half as much to draw.
    DoubleAnimation GlideTo(double value)
    {
        var animation = new DoubleAnimation(value, Glide) { EasingFunction = Sine };
        Timeline.SetDesiredFrameRate(animation, 30);
        return animation;
    }

    void To(Animatable target, DependencyProperty property, double value, bool animate)
    {
        if (animate)
            target.BeginAnimation(property, GlideTo(value));
        else
        {
            target.BeginAnimation(property, null);
            target.SetValue(property, value);
        }
    }

    void To(UIElement target, DependencyProperty property, double value, bool animate)
    {
        if (animate)
            target.BeginAnimation(property, GlideTo(value));
        else
        {
            target.BeginAnimation(property, null);
            target.SetValue(property, value);
        }
    }

    (FrameworkElement, Action<bool>) Bar(double width, double height)
    {
        var scale = new ScaleTransform(1, RestScale);
        var bar = new Rectangle
        {
            Width = width,
            Height = height,
            RadiusX = Math.Min(2, width / 2),
            RadiusY = Math.Min(2, width / 2),
            Fill = _brush,
            RenderTransformOrigin = new Point(0.5, 1),
            RenderTransform = scale,
        };
        return (bar, animate => To(scale, ScaleTransform.ScaleYProperty,
            animate ? RestScale + _random.NextDouble() * (1 - RestScale) : RestScale, animate));
    }

    (FrameworkElement, Action<bool>) Pixels(double pixel)
    {
        var column = new StackPanel();
        var squares = new Rectangle[PixelRows];
        for (int row = 0; row < PixelRows; row++)
        {
            squares[row] = new Rectangle
            {
                Width = pixel,
                Height = pixel,
                RadiusX = 1,
                RadiusY = 1,
                Fill = _brush,
                Margin = new Thickness(0, row == 0 ? 0 : PixelGap, 0, 0),
                Opacity = row == PixelRows - 1 ? 1 : DimOpacity,
            };
            column.Children.Add(squares[row]);
        }
        return (column, animate =>
        {
            int level = animate ? 1 + _random.Next(PixelRows) : 1;
            for (int row = 0; row < PixelRows; row++)
            {
                bool lit = PixelRows - row <= level;
                To(squares[row], OpacityProperty, lit ? 1 : DimOpacity, animate);
            }
        });
    }

    (FrameworkElement, Action<bool>) Dot(double width, double height)
    {
        double d = width + 2, lowest = height - d;
        var shift = new TranslateTransform(0, lowest);
        var column = new Canvas { Width = d, Height = height };
        column.Children.Add(new Ellipse { Width = d, Height = d, Fill = _brush, RenderTransform = shift });
        return (column, animate => To(shift, TranslateTransform.YProperty,
            animate ? Math.Round(_random.NextDouble() * lowest) : lowest, animate));
    }
}
