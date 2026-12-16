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
    // The unfilled part of the ring; a faint white unless set.
    public Color? TrackColor { get; set; }

    protected override void OnRender(DrawingContext dc)
    {
        double size = Math.Min(ActualWidth, ActualHeight);
        double r = (size - Thickness) / 2;
        var center = new Point(ActualWidth / 2, ActualHeight / 2);
        dc.DrawEllipse(null, new Pen(new SolidColorBrush(TrackColor ?? Color.FromArgb(50, 255, 255, 255)), Thickness), center, r, r);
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
    public const double DeviceWidth = 400;
    public const double DeviceHeight = 80;
    public const double UpdateWidth = 330;
    public const double UpdateHeight = 42;

    // "Update 2.3.0 available" with a button that opens the release page. Nothing is downloaded here.
    public static FrameworkElement UpdateAvailable(string version, Action open)
    {
        var icon = Icons.Glyph(Icons.Download, 15, new SolidColorBrush(Green));
        icon.VerticalAlignment = VerticalAlignment.Center;
        var label = new TextBlock
        {
            Text = $"Update {version} available",
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(9, 0, 10, 0),
        };
        var button = new Button
        {
            Content = "Get it",
            Padding = new Thickness(14, 4, 14, 4),
            FontSize = 12.5,
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = "Open the release page",
        };
        button.SetResourceReference(FrameworkElement.StyleProperty, "AccentButton");
        button.Click += (_, _) => open();
        var row = new DockPanel { LastChildFill = true, Margin = new Thickness(18, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(icon, Dock.Left);
        DockPanel.SetDock(button, Dock.Right);
        row.Children.Add(icon);
        row.Children.Add(button);
        row.Children.Add(label);
        SlideIn(label, -10, 80);
        return row;
    }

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
        // Earbuds get a drawing of a pair of buds, anything else (headphones, a speaker) the headphones glyph.
        var badgeScale = new ScaleTransform(0, 0);
        var badgeTurn = new RotateTransform(-18);
        FrameworkElement badge = LooksLikeEarbuds(name) ? EarbudsArt() : HeadphonesArt();
        badge.VerticalAlignment = VerticalAlignment.Center;
        badge.RenderTransformOrigin = new Point(0.5, 0.5);
        badge.RenderTransform = new TransformGroup { Children = { badgeScale, badgeTurn } };

        // "Connected" small and grey above the device's name, like the phone's pop-up.
        var status = new TextBlock { Text = "Connected", FontSize = 12.5, Foreground = new SolidColorBrush(Color.FromRgb(0x8e, 0x8e, 0x93)) };
        var title = new TextBlock { Text = name, FontSize = 16, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 1, 0, 0) };
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 12, 0) };
        texts.Children.Add(status);
        texts.Children.Add(title);

        // The battery ring: green, or red at 20% and below, over a dim track of the same colour, with the number in it.
        bool known = battery.HasValue;
        double level = known ? battery.Value / 100.0 : 1;
        var color = !known ? Color.FromRgb(0x0a, 0x84, 0xff) : level <= 0.2 ? Red : Green;
        var ring = new RingGauge
        {
            Width = 46,
            Height = 46,
            Thickness = 4.5,
            RingColor = color,
            TrackColor = Color.FromArgb(80, color.R, color.G, color.B),
        };
        FrameworkElement centre = known
            ? new TextBlock { Text = $"{battery}", FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(color) }
            : Icons.Glyph(Icons.Check, 15, new SolidColorBrush(color));
        centre.HorizontalAlignment = HorizontalAlignment.Center;
        centre.VerticalAlignment = VerticalAlignment.Center;
        var gauge = new Grid { Width = 46, Height = 46, VerticalAlignment = VerticalAlignment.Center, Children = { ring, centre } };

        var row = new DockPanel { LastChildFill = true, Margin = new Thickness(22, 4, 20, 8), VerticalAlignment = VerticalAlignment.Center };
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

    static bool LooksLikeEarbuds(string name)
    {
        string n = (name ?? "").ToLowerInvariant();
        foreach (var word in new[] { "bud", "pod", "earbud", "tws", "earphone", "in-ear", "airdopes", "freebuds" })
        {
            if (n.Contains(word))
                return true;
        }
        return false;
    }

    // A pair of white earbuds, the right one a mirror of the left, each a round head with a soft tip and a stem.
    static FrameworkElement EarbudsArt()
    {
        var pair = new Grid { Width = 54, Height = 46 };
        var left = Earbud();
        left.HorizontalAlignment = HorizontalAlignment.Left;
        var right = Earbud();
        right.HorizontalAlignment = HorizontalAlignment.Right;
        right.RenderTransformOrigin = new Point(0.5, 0.5);
        right.RenderTransform = new ScaleTransform(-1, 1);
        pair.Children.Add(left);
        pair.Children.Add(right);
        return pair;
    }

    static FrameworkElement Earbud()
    {
        var shell = new LinearGradientBrush(Color.FromRgb(0xff, 0xff, 0xff), Color.FromRgb(0xc9, 0xc9, 0xce), 70);
        var bud = new Canvas { Width = 26, Height = 46 };
        var tip = new System.Windows.Shapes.Ellipse { Width = 11, Height = 10, Fill = new SolidColorBrush(Color.FromRgb(0x9a, 0x9a, 0xa0)) };
        Canvas.SetLeft(tip, 0);
        Canvas.SetTop(tip, 6);
        var head = new System.Windows.Shapes.Ellipse { Width = 19, Height = 18, Fill = shell };
        Canvas.SetLeft(head, 5);
        Canvas.SetTop(head, 2);
        var grille = new System.Windows.Shapes.Ellipse { Width = 6, Height = 4.5, Fill = new SolidColorBrush(Color.FromRgb(0x2c, 0x2c, 0x2e)) };
        Canvas.SetLeft(grille, 14);
        Canvas.SetTop(grille, 6);
        var stem = new Border { Width = 7, Height = 27, CornerRadius = new CornerRadius(3.5), Background = shell };
        Canvas.SetLeft(stem, 15);
        Canvas.SetTop(stem, 15);
        bud.Children.Add(stem);
        bud.Children.Add(tip);
        bud.Children.Add(head);
        bud.Children.Add(grille);
        return bud;
    }

    static FrameworkElement HeadphonesArt()
    {
        var glyph = Icons.Glyph(Icons.Headphones, 30, Brushes.White);
        glyph.HorizontalAlignment = HorizontalAlignment.Center;
        glyph.VerticalAlignment = VerticalAlignment.Center;
        return new Grid { Width = 46, Height = 46, Children = { glyph } };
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
