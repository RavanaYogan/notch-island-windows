using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using NotchIsland.Core;
using NotchIsland.Services;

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
    public const double ModeWidth = 360;
    public const double ModeHeight = 34;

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

    // An operating mode switched in Armoury Crate or with Fn+F5: the mode's icon pops in its colour, its name slides
    // in, and what it does sits at the right in grey.
    public static FrameworkElement ModeChanged(PerformanceMode mode)
    {
        var brush = OperatingModeLook.ColorOf(mode);
        var icon = OperatingModeLook.IconOf(mode, 15, brush);
        var badge = new Border
        {
            Width = 24,
            Height = 24,
            CornerRadius = new CornerRadius(12),
            Background = new SolidColorBrush(Color.FromArgb(46, ((SolidColorBrush)brush).Color.R, ((SolidColorBrush)brush).Color.G, ((SolidColorBrush)brush).Color.B)),
            Child = icon,
            VerticalAlignment = VerticalAlignment.Center,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new ScaleTransform(0, 0),
        };
        var name = new TextBlock
        {
            Text = $"{PerformanceModeService.NameOf(mode)} mode",
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(9, 0, 10, 0),
        };
        var about = new TextBlock
        {
            Text = OperatingModeLook.Description(mode),
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = new SolidColorBrush(Color.FromArgb(160, 255, 255, 255)),
        };
        var row = new DockPanel { LastChildFill = false, Margin = new Thickness(14, 0, 18, 0), VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(about, Dock.Right);
        row.Children.Add(badge);
        row.Children.Add(name);
        row.Children.Add(about);

        var pop = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(420))
        {
            BeginTime = TimeSpan.FromMilliseconds(90),
            EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.6 },
        };
        ((ScaleTransform)badge.RenderTransform).BeginAnimation(ScaleTransform.ScaleXProperty, pop);
        ((ScaleTransform)badge.RenderTransform).BeginAnimation(ScaleTransform.ScaleYProperty, pop);
        SlideIn(name, -10, 120);
        SlideIn(about, 10, 200);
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
    public enum AudioKind { Earbuds, Headphones, Speaker }

    // minorClass is the Bluetooth audio minor class, -1 when unknown.
    public static FrameworkElement DeviceConnected(string name, int? battery, int minorClass = -1)
    {
        // A small three-dimensional drawing of the device: a pair of earbuds, over-ear headphones or a portable speaker.
        var badgeScale = new ScaleTransform(0, 0);
        var badgeTurn = new RotateTransform(-18);
        FrameworkElement badge = KindOf(name, minorClass) switch
        {
            AudioKind.Earbuds => EarbudsArt(),
            AudioKind.Speaker => SpeakerArt(),
            _ => HeadphonesArt(),
        };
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

    // The name decides first, since earbuds often call themselves headphones or a headset; then the device class.
    public static AudioKind KindOf(string name, int minorClass)
    {
        string n = (name ?? "").ToLowerInvariant();
        static bool Any(string text, params string[] words)
        {
            foreach (var word in words)
            {
                if (text.Contains(word))
                    return true;
            }
            return false;
        }
        if (Any(n, "speaker", "soundbar", "sound bar", "boombox", "sonos", "homepod", "echo", "soundlink", "soundcore motion", "jbl flip", "jbl go", "jbl clip", "jbl charge", "jbl xtreme", "partybox", "boom"))
            return AudioKind.Speaker;
        if (Any(n, "headphone", "airpods max", "over-ear", "on-ear", "wh-", "quietcomfort", "qc45", "qc35", "momentum"))
            return AudioKind.Headphones;
        if (Any(n, "bud", "pod", "earbud", "earphone", "tws", "in-ear", "airdopes", "freebuds", "elite"))
            return AudioKind.Earbuds;
        return minorClass switch
        {
            5 or 7 or 8 or 10 => AudioKind.Speaker,
            1 or 2 => AudioKind.Earbuds,
            _ => AudioKind.Headphones,
        };
    }

    static DropShadowEffect Lift() => new() { BlurRadius = 7, ShadowDepth = 2.5, Direction = 270, Opacity = 0.55, Color = Colors.Black };

    static Brush Glossy(Color light, Color mid, Color dark) => new RadialGradientBrush
    {
        GradientOrigin = new Point(0.32, 0.28),
        Center = new Point(0.4, 0.38),
        RadiusX = 0.75,
        RadiusY = 0.75,
        GradientStops = { new GradientStop(light, 0), new GradientStop(mid, 0.55), new GradientStop(dark, 1) },
    };

    static Brush Across(params (Color Color, double At)[] stops)
    {
        var brush = new LinearGradientBrush { StartPoint = new Point(0, 0.5), EndPoint = new Point(1, 0.5) };
        foreach (var (color, at) in stops)
            brush.GradientStops.Add(new GradientStop(color, at));
        return brush;
    }

    static Brush Down(params (Color Color, double At)[] stops)
    {
        var brush = new LinearGradientBrush { StartPoint = new Point(0.5, 0), EndPoint = new Point(0.5, 1) };
        foreach (var (color, at) in stops)
            brush.GradientStops.Add(new GradientStop(color, at));
        return brush;
    }

    static T At<T>(T element, double left, double top) where T : UIElement
    {
        Canvas.SetLeft(element, left);
        Canvas.SetTop(element, top);
        return element;
    }

    static readonly Color White = Color.FromRgb(0xff, 0xff, 0xff);

    // A pair of glossy white earbuds, the right one a mirror of the left: a round head with a grey tip, and a stem.
    static FrameworkElement EarbudsArt()
    {
        var pair = new Grid { Width = 56, Height = 50, Effect = Lift() };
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
        var bud = new Canvas { Width = 27, Height = 50 };
        var stem = new Border
        {
            Width = 7.5,
            Height = 29,
            CornerRadius = new CornerRadius(3.75),
            Background = Across((Color.FromRgb(0xb4, 0xb4, 0xbb), 0), (White, 0.42), (Color.FromRgb(0xe6, 0xe6, 0xea), 0.62), (Color.FromRgb(0x9e, 0x9e, 0xa6), 1)),
        };
        bud.Children.Add(At(stem, 15.5, 16));
        // The silver microphone cap at the stem's end.
        bud.Children.Add(At(new Border { Width = 7.5, Height = 3.5, CornerRadius = new CornerRadius(0, 0, 3.75, 3.75), Background = Across((Color.FromRgb(0x8a, 0x8a, 0x92), 0), (Color.FromRgb(0xd8, 0xd8, 0xdd), 0.5), (Color.FromRgb(0x7c, 0x7c, 0x84), 1)) }, 15.5, 41.5));
        bud.Children.Add(At(new Ellipse { Width = 12, Height = 11, Fill = Glossy(Color.FromRgb(0xc8, 0xc8, 0xcd), Color.FromRgb(0x92, 0x92, 0x99), Color.FromRgb(0x5c, 0x5c, 0x63)) }, 0, 7));
        bud.Children.Add(At(new Ellipse { Width = 20, Height = 19, Fill = Glossy(White, Color.FromRgb(0xe4, 0xe4, 0xe8), Color.FromRgb(0xa2, 0xa2, 0xaa)) }, 5, 2));
        bud.Children.Add(At(new Ellipse { Width = 5.5, Height = 2.2, Fill = new SolidColorBrush(Color.FromArgb(170, 0x48, 0x48, 0x4e)) }, 15.5, 4));
        bud.Children.Add(At(new Ellipse { Width = 6, Height = 3.5, Fill = new SolidColorBrush(Color.FromArgb(210, 255, 255, 255)) }, 8.5, 4.5));
        return bud;
    }

    // Over-ear headphones in silver: a padded band arching over two cups with dark cushions on their inner sides.
    static FrameworkElement HeadphonesArt()
    {
        var c = new Canvas { Width = 56, Height = 50, Effect = Lift() };
        var band = new Path
        {
            Data = Geometry.Parse("M 9,31 C 9,4 47,4 47,31"),
            StrokeThickness = 5.5,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            Stroke = Down((Color.FromRgb(0xf4, 0xf4, 0xf7), 0), (Color.FromRgb(0xc4, 0xc4, 0xca), 0.5), (Color.FromRgb(0x8c, 0x8c, 0x94), 1)),
        };
        var pad = new Path
        {
            Data = Geometry.Parse("M 14,20 C 17,10 39,10 42,20"),
            StrokeThickness = 3,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            Stroke = Down((Color.FromRgb(0x48, 0x48, 0x4c), 0), (Color.FromRgb(0x1c, 0x1c, 0x1e), 1)),
        };
        var sheen = new Path
        {
            Data = Geometry.Parse("M 13,17 C 17,8 30,7 36,8.5"),
            StrokeThickness = 1.2,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            Stroke = new SolidColorBrush(Color.FromArgb(200, 255, 255, 255)),
        };
        c.Children.Add(pad);
        c.Children.Add(band);
        c.Children.Add(sheen);
        // Each cup: a silver shell, its cushion towards the head, and a soft highlight.
        foreach (bool left in new[] { true, false })
        {
            double x = left ? 2.5 : 38.5;
            var shell = new Border
            {
                Width = 15,
                Height = 24,
                CornerRadius = new CornerRadius(7.5),
                Background = left
                    ? Across((White, 0), (Color.FromRgb(0xd2, 0xd2, 0xd8), 0.45), (Color.FromRgb(0x86, 0x86, 0x8e), 1))
                    : Across((Color.FromRgb(0x86, 0x86, 0x8e), 0), (Color.FromRgb(0xd2, 0xd2, 0xd8), 0.55), (White, 1)),
            };
            var cushion = new Border
            {
                Width = 6,
                Height = 21,
                CornerRadius = new CornerRadius(3),
                Background = Across((Color.FromRgb(0x3c, 0x3c, 0x40), 0), (Color.FromRgb(0x18, 0x18, 0x1a), 1)),
            };
            c.Children.Add(At(cushion, left ? 15 : 35, 25.5));
            c.Children.Add(At(shell, x, 24));
            c.Children.Add(At(new Ellipse { Width = 5, Height = 8, Fill = new SolidColorBrush(Color.FromArgb(150, 255, 255, 255)) }, x + (left ? 3 : 7), 27));
        }
        return c;
    }

    // A portable speaker on its side: a fabric-covered cylinder in graphite, a passive radiator at its end, a small
    // orange badge, and a soft shadow on the surface it stands on.
    static FrameworkElement SpeakerArt()
    {
        var c = new Canvas { Width = 56, Height = 50 };
        c.Children.Add(At(new Ellipse { Width = 46, Height = 7, Fill = new SolidColorBrush(Color.FromArgb(150, 0, 0, 0)), Effect = new BlurEffect { Radius = 4 } }, 4, 39));
        var fabric = new DrawingBrush
        {
            TileMode = TileMode.Tile,
            Viewport = new Rect(0, 0, 2.4, 2.4),
            ViewportUnits = BrushMappingMode.Absolute,
            Drawing = new GeometryDrawing(new SolidColorBrush(Color.FromArgb(70, 0, 0, 0)), null, new EllipseGeometry(new Point(1.2, 1.2), 0.55, 0.55)),
        };
        var body = new Border
        {
            Width = 44,
            Height = 26,
            CornerRadius = new CornerRadius(13),
            Background = Down((Color.FromRgb(0x6a, 0x6a, 0x72), 0), (Color.FromRgb(0x3a, 0x3a, 0x40), 0.32), (Color.FromRgb(0x22, 0x22, 0x26), 0.7), (Color.FromRgb(0x10, 0x10, 0x12), 1)),
            Child = new Border { CornerRadius = new CornerRadius(13), Background = fabric },
        };
        c.Children.Add(At(body, 3, 14));
        c.Children.Add(At(new Border { Width = 30, Height = 2, CornerRadius = new CornerRadius(1), Background = new SolidColorBrush(Color.FromArgb(70, 255, 255, 255)) }, 9, 16.5));
        c.Children.Add(At(new Border { Width = 9, Height = 4.5, CornerRadius = new CornerRadius(2.25), Background = Down((Color.FromRgb(0xff, 0x9a, 0x3c), 0), (Color.FromRgb(0xe0, 0x5a, 0x00), 1)) }, 16, 25));
        // The end cap and its passive radiator, seen a little from the side.
        c.Children.Add(At(new Ellipse
        {
            Width = 14,
            Height = 26,
            Fill = Glossy(Color.FromRgb(0x5c, 0x5c, 0x64), Color.FromRgb(0x2a, 0x2a, 0x2f), Color.FromRgb(0x12, 0x12, 0x14)),
            Stroke = new SolidColorBrush(Color.FromRgb(0x78, 0x78, 0x80)),
            StrokeThickness = 0.8,
        }, 37, 14));
        c.Children.Add(At(new Ellipse { Width = 7, Height = 14, Fill = Glossy(Color.FromRgb(0x7a, 0x7a, 0x82), Color.FromRgb(0x34, 0x34, 0x3a), Color.FromRgb(0x18, 0x18, 0x1b)) }, 40.5, 20));
        c.Children.Add(At(new Ellipse { Width = 2.5, Height = 4, Fill = new SolidColorBrush(Color.FromArgb(170, 255, 255, 255)) }, 41.5, 21.5));
        return c;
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
