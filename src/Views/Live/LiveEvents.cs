using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;
using NotchIsland.Core;

namespace NotchIsland.Views.Live;

// A battery outline whose fill (and the percentage next to it) animates up to the level, with a charging bolt.
public sealed class BatteryGlyph : FrameworkElement
{
    public static readonly DependencyProperty LevelProperty = DependencyProperty.Register(
        nameof(Level), typeof(double), typeof(BatteryGlyph),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender, (d, _) => ((BatteryGlyph)d).LevelChanged?.Invoke()));

    public static readonly DependencyProperty BoltProperty = DependencyProperty.Register(
        nameof(Bolt), typeof(double), typeof(BatteryGlyph), new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    static readonly Geometry BoltShape = Freeze(Geometry.Parse("M 1.2,0 L -2.6,5.6 L -0.2,5.6 L -1.2,10 L 2.6,4.2 L 0.2,4.2 Z"));

    public double Level { get => (double)GetValue(LevelProperty); set => SetValue(LevelProperty, value); }
    public double Bolt { get => (double)GetValue(BoltProperty); set => SetValue(BoltProperty, value); }
    public Color FillColor { get; set; } = Color.FromRgb(0x30, 0xd1, 0x58);
    public event Action LevelChanged;

    public BatteryGlyph()
    {
        Width = 31;
        Height = 15;
    }

    static Geometry Freeze(Geometry g)
    {
        g.Freeze();
        return g;
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth - 3, h = ActualHeight;
        var outline = new Pen(new SolidColorBrush(Color.FromArgb(110, 255, 255, 255)), 1.3);
        dc.DrawRoundedRectangle(null, outline, new Rect(0.65, 0.65, w - 1.3, h - 1.3), 4, 4);
        dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(110, 255, 255, 255)), null, new Rect(w + 0.6, h / 2 - 2.5, 2, 5), 1, 1);
        double inner = w - 5;
        double fill = Math.Clamp(Level, 0, 1) * inner;
        if (fill > 0.5)
            dc.DrawRoundedRectangle(new SolidColorBrush(FillColor), null, new Rect(2.5, 2.5, fill, h - 5), 2.2, 2.2);
        double bolt = Bolt;
        if (bolt > 0.01)
        {
            dc.PushTransform(new TranslateTransform(w / 2, h / 2 - 5 * bolt));
            dc.PushTransform(new ScaleTransform(bolt, bolt));
            dc.DrawGeometry(Brushes.White, new Pen(Brushes.Black, 0.8), BoltShape);
            dc.Pop();
            dc.Pop();
        }
    }
}

// A circular gauge that sweeps from the top clockwise up to its progress.
public sealed class RingGauge : FrameworkElement
{
    public static readonly DependencyProperty ProgressProperty = DependencyProperty.Register(
        nameof(Progress), typeof(double), typeof(RingGauge), new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public double Progress { get => (double)GetValue(ProgressProperty); set => SetValue(ProgressProperty, value); }
    public Color RingColor { get; set; } = Color.FromRgb(0x30, 0xd1, 0x58);
    public double Thickness { get; set; } = 3.5;

    protected override void OnRender(DrawingContext dc)
    {
        double size = Math.Min(ActualWidth, ActualHeight);
        double r = (size - Thickness) / 2;
        var center = new Point(ActualWidth / 2, ActualHeight / 2);
        dc.DrawEllipse(null, new Pen(new SolidColorBrush(Color.FromArgb(50, 255, 255, 255)), Thickness), center, r, r);
        double p = Math.Clamp(Progress, 0, 1);
        if (p <= 0.001)
            return;
        var pen = new Pen(new SolidColorBrush(RingColor), Thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        if (p >= 0.999)
        {
            dc.DrawEllipse(null, pen, center, r, r);
            return;
        }
        double angle = p * 2 * Math.PI;
        var start = new Point(center.X, center.Y - r);
        var end = new Point(center.X + r * Math.Sin(angle), center.Y - r * Math.Cos(angle));
        var arc = new StreamGeometry();
        using (var ctx = arc.Open())
        {
            ctx.BeginFigure(start, false, false);
            ctx.ArcTo(end, new Size(r, r), 0, p > 0.5, SweepDirection.Clockwise, true, false);
        }
        arc.Freeze();
        dc.DrawGeometry(null, pen, arc);
    }
}

// The content of the notch's one-off live events, each with its own entrance.
public static class LiveEvents
{
    static readonly Color Green = Color.FromRgb(0x30, 0xd1, 0x58);
    static readonly Color Red = Color.FromRgb(0xff, 0x45, 0x3a);
    static readonly IEasingFunction Out = new CubicEase { EasingMode = EasingMode.EaseOut };

    public const double ChargeWidth = 300;
    public const double ChargeHeight = 34;
    public const double DeviceWidth = 360;
    public const double DeviceHeight = 72;

    // "Charging" on the left; on the right the percentage counts up as the green battery fills and the bolt pops.
    public static FrameworkElement Charging(bool plugged, double level)
    {
        var battery = new BatteryGlyph
        {
            FillColor = plugged ? Green : level < 0.2 ? Red : Colors.White,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0),
        };
        var percent = new TextBlock
        {
            FontSize = 13.5,
            FontWeight = FontWeights.Bold,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = new SolidColorBrush(plugged ? Green : Colors.White),
            Text = "0%",
        };
        Typography.SetNumeralAlignment(percent, FontNumeralAlignment.Tabular);
        battery.LevelChanged += () => percent.Text = $"{Math.Round(battery.Level * 100)}%";
        var label = new TextBlock
        {
            Text = plugged ? "Charging" : "On battery",
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        right.Children.Add(percent);
        right.Children.Add(battery);
        var row = new DockPanel { LastChildFill = false, Margin = new Thickness(20, 0, 18, 0), VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(right, Dock.Right);
        row.Children.Add(label);
        row.Children.Add(right);

        battery.BeginAnimation(BatteryGlyph.LevelProperty, new DoubleAnimation(0, level, TimeSpan.FromMilliseconds(900))
        {
            BeginTime = TimeSpan.FromMilliseconds(160),
            EasingFunction = Out,
        });
        if (plugged)
        {
            battery.BeginAnimation(BatteryGlyph.BoltProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(480))
            {
                BeginTime = TimeSpan.FromMilliseconds(260),
                EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.7 },
            });
        }
        SlideIn(label, -10, 80);
        return row;
    }

    // Headphones connecting: the device badge bounces in, its name slides in, and the battery ring sweeps up.
    public static FrameworkElement DeviceConnected(string name, int? battery)
    {
        var badgeScale = new ScaleTransform(0, 0);
        var badgeTurn = new RotateTransform(-18);
        var badge = new Border
        {
            Width = 46,
            Height = 46,
            CornerRadius = new CornerRadius(23),
            Background = new LinearGradientBrush(Color.FromRgb(0x3a, 0x3a, 0x3e), Color.FromRgb(0x1c, 0x1c, 0x1e), 90),
            Child = Icons.Glyph(Icons.Headphones, 22, Brushes.White),
            VerticalAlignment = VerticalAlignment.Center,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new TransformGroup { Children = { badgeScale, badgeTurn } },
        };
        ((TextBlock)badge.Child).HorizontalAlignment = HorizontalAlignment.Center;
        ((TextBlock)badge.Child).VerticalAlignment = VerticalAlignment.Center;

        var title = new TextBlock { Text = name, FontSize = 14.5, FontWeight = FontWeights.Bold, TextTrimming = TextTrimming.CharacterEllipsis };
        var status = new TextBlock { Text = "Connected", FontSize = 12.5, Foreground = new SolidColorBrush(Color.FromRgb(0xa1, 0xa1, 0xa6)), Margin = new Thickness(0, 2, 0, 0) };
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 12, 0) };
        texts.Children.Add(title);
        texts.Children.Add(status);

        bool known = battery.HasValue;
        double level = known ? battery.Value / 100.0 : 1;
        var ring = new RingGauge
        {
            Width = 40,
            Height = 40,
            RingColor = !known ? Color.FromRgb(0x0a, 0x84, 0xff) : level <= 0.2 ? Red : Green,
        };
        FrameworkElement centre = known
            ? new TextBlock { Text = $"{battery}", FontSize = 12, FontWeight = FontWeights.Bold }
            : Icons.Glyph(Icons.Check, 14, Brushes.White);
        centre.HorizontalAlignment = HorizontalAlignment.Center;
        centre.VerticalAlignment = VerticalAlignment.Center;
        var gauge = new Grid { Width = 40, Height = 40, VerticalAlignment = VerticalAlignment.Center, Children = { ring, centre } };

        var row = new DockPanel { LastChildFill = true, Margin = new Thickness(16, 4, 18, 8), VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(badge, Dock.Left);
        DockPanel.SetDock(gauge, Dock.Right);
        row.Children.Add(badge);
        row.Children.Add(gauge);
        row.Children.Add(texts);

        var pop = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(620))
        {
            BeginTime = TimeSpan.FromMilliseconds(120),
            EasingFunction = new ElasticEase { EasingMode = EasingMode.EaseOut, Oscillations = 1, Springiness = 5 },
        };
        badgeScale.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
        badgeScale.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
        badgeTurn.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(-18, 0, TimeSpan.FromMilliseconds(700))
        {
            BeginTime = TimeSpan.FromMilliseconds(120),
            EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.8 },
        });
        SlideIn(texts, -12, 220);
        ring.BeginAnimation(RingGauge.ProgressProperty, new DoubleAnimation(0, level, TimeSpan.FromMilliseconds(1000))
        {
            BeginTime = TimeSpan.FromMilliseconds(300),
            EasingFunction = Out,
        });
        centre.Opacity = 0;
        centre.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(300)) { BeginTime = TimeSpan.FromMilliseconds(700) });
        return row;
    }

    public const double NotificationWidth = 440;
    public const double NotificationHeight = 80;

    // A new notification, the way a phone's island shows one: the app's tile pops in on the left, the app name and
    // time sit above the title and one line of text, which slide in after it.
    public static FrameworkElement Notification(string appName, ImageSource appIcon, string title, string body)
    {
        var tileScale = new ScaleTransform(0.4, 0.4);
        var tile = Icons.AppTile(appIcon, 46, Icons.Glyph(Icons.Info, 20, Brushes.White));
        tile.VerticalAlignment = VerticalAlignment.Center;
        tile.RenderTransformOrigin = new Point(0.5, 0.5);
        tile.RenderTransform = tileScale;
        tile.Opacity = 0;

        var grey = new SolidColorBrush(Color.FromRgb(0xa1, 0xa1, 0xa6));
        var app = new TextBlock { Text = appName, FontSize = 11.5, Foreground = grey, TextTrimming = TextTrimming.CharacterEllipsis };
        var now = new TextBlock { Text = "now", FontSize = 11.5, Foreground = grey, Margin = new Thickness(8, 0, 0, 0) };
        var top = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(now, Dock.Right);
        top.Children.Add(now);
        top.Children.Add(app);
        var heading = new TextBlock { Text = title, FontSize = 14, FontWeight = FontWeights.Bold, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 1, 0, 0) };
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 0, 0) };
        texts.Children.Add(top);
        texts.Children.Add(heading);
        if (!string.IsNullOrWhiteSpace(body))
        {
            texts.Children.Add(new TextBlock
            {
                Text = body.Replace('\n', ' '),
                FontSize = 12.5,
                Foreground = new SolidColorBrush(Color.FromRgb(0xd1, 0xd1, 0xd6)),
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 1, 0, 0),
            });
        }

        var row = new DockPanel { LastChildFill = true, Margin = new Thickness(18, 4, 22, 10), VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(tile, Dock.Left);
        row.Children.Add(tile);
        row.Children.Add(texts);

        var pop = new DoubleAnimation(0.4, 1, TimeSpan.FromMilliseconds(520))
        {
            BeginTime = TimeSpan.FromMilliseconds(90),
            EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.6 },
        };
        tileScale.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
        tileScale.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
        tile.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200)) { BeginTime = TimeSpan.FromMilliseconds(90) });
        SlideIn(texts, -12, 180);
        return row;
    }

    static void SlideIn(FrameworkElement element, double from, double delayMs)
    {
        var shift = new TranslateTransform(from, 0);
        element.RenderTransform = shift;
        element.Opacity = 0;
        var begin = TimeSpan.FromMilliseconds(delayMs);
        shift.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(from, 0, TimeSpan.FromMilliseconds(380)) { BeginTime = begin, EasingFunction = Out });
        element.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(300)) { BeginTime = begin });
    }
}
