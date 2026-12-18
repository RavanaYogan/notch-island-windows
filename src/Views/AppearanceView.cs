using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using NotchIsland.Core;
using NotchIsland.Views.Media;

namespace NotchIsland.Views;

// Appearance, laid out like a Mac's settings: a rounded group per choice, its name and a line on what it does,
// and a picture of each option to click. The picked one wears an accent ring. Choices are saved at once.
public sealed class AppearanceView : Grid, IPanelView
{
    const double PreviewHeight = 40;
    const double FrameRadius = 9;
    const double FrameBorder = 2;
    const double InnerRadius = FrameRadius - FrameBorder;
    static readonly Color SampleTint = Color.FromRgb(0xff, 0x7a, 0x59);
    static readonly Brush PreviewBack = Icons.BrushOf("#1c1c1e");

    readonly NotchSettings _settings;
    readonly List<(string Key, string Value, Border Frame, TextBlock Label)> _choices = new();
    readonly ToggleSwitch _startup;
    readonly ToggleSwitch _updates;
    readonly ScrollViewer _scroller;
    readonly ToggleSwitch _alertIcons;
    readonly ToggleSwitch _alertDynamic;
    readonly ToggleSwitch _slimStrip;
    // The pop-up animation previews play on a loop while this tab is on screen.
    readonly List<Action<bool>> _loops = new();
    bool _looping;

    public AppearanceView(NotchSettings settings)
    {
        _settings = settings;

        var shape = Group("Shape", "A floating island under the top edge, or a notch that hangs from it.", 2,
            Choice("shape", "island", "Island", ShapePreview(island: true)),
            Choice("shape", "notch", "Notch", ShapePreview(island: false)));

        _slimStrip = new ToggleSwitch(_settings.GetBool("slimStrip"));
        _slimStrip.Toggled += on => _settings.Set("slimStrip", on);
        var slimStrip = SwitchRow("Thin strip", "Rest as a thin strip along the top edge and open when you hover over it. Pop-ups and volume still show.", _slimStrip);
        slimStrip.Margin = new Thickness(0, 8, 0, 0);

        var progress = Group("Progress bar", "How the card shows how far the song has played.", 6,
            Choice("progressStyle", "wave", "Wave", ProgressPreview("wave")),
            Choice("progressStyle", "pixels", "Pixels", ProgressPreview("pixels")),
            Choice("progressStyle", "comet", "Comet", ProgressPreview("comet")),
            Choice("progressStyle", "shape", "Song shape", ProgressPreview("shape")),
            Choice("progressStyle", "simple", "Simple", ProgressPreview("simple")),
            Choice("progressStyle", "hearts", "Hearts", ProgressPreview("hearts")));

        var background = Group("Background", "Behind the music card: the cover’s colours, or the plain surface.", 2,
            Choice("mediaBackdrop", "cover", "Album colours", BackgroundPreview(cover: true)),
            Choice("mediaBackdrop", "plain", "Plain", BackgroundPreview(cover: false)));

        var visualizer = Group("Visualizer", "What plays beside the artwork on the pill.", 2,
            Choice("pillVisualizer", "pixels", "Pixels", VisualizerPreview("pixels")),
            Choice("pillVisualizer", "bars", "Bars", VisualizerPreview("bars")));

        var lastRow = new Grid { Margin = new Thickness(0, 8, 0, 0) };
        lastRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        lastRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        lastRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        SetColumn(visualizer, 2);
        lastRow.Children.Add(background);
        lastRow.Children.Add(visualizer);
        progress.Margin = new Thickness(0, 8, 0, 0);

        var animation = Group("Pop-up animation", "How a notification arrives in the notch.", 4,
            Choice("alertAnimation", "smooth", "Smooth", AnimationPreview("smooth")),
            Choice("alertAnimation", "slide", "Slide", AnimationPreview("slide")),
            Choice("alertAnimation", "pop", "Pop", AnimationPreview("pop")),
            Choice("alertAnimation", "bounce", "Bounce", AnimationPreview("bounce")));
        animation.Margin = new Thickness(0, 8, 0, 0);

        var closedNotch = Group("Closed notch", "What the resting notch shows for unread notifications.", 3,
            Choice("closedBadge", "number", "Number", ClosedNotchPreview("number")),
            Choice("closedBadge", "icon", "App icon", ClosedNotchPreview("icon")),
            Choice("closedBadge", "off", "Off", ClosedNotchPreview("off")));
        closedNotch.Margin = new Thickness(0, 8, 0, 0);

        _alertIcons = new ToggleSwitch(_settings.GetBool("alertIcons"));
        _alertIcons.Toggled += on => _settings.Set("alertIcons", on);
        var alertIcons = SwitchRow("App icons", "Show the app's icon on pop-ups and in the notification lists.", _alertIcons);
        alertIcons.Margin = new Thickness(0, 8, 0, 0);

        _alertDynamic = new ToggleSwitch(_settings.GetBool("alertDynamic"));
        _alertDynamic.Toggled += on => _settings.Set("alertDynamic", on);
        var alertDynamic = SwitchRow("Dynamic pop-ups", "Pop-ups grow to fit the whole message instead of one short line.", _alertDynamic);
        alertDynamic.Margin = new Thickness(0, 8, 0, 0);

        _startup = new ToggleSwitch(_settings.GetBool("startWithWindows"));
        _startup.Toggled += on => _settings.Set("startWithWindows", on);
        var startup = SwitchRow("Start with Windows", "Open the notch on its own when you sign in to Windows.", _startup);
        startup.Margin = new Thickness(0, 8, 0, 0);

        _updates = new ToggleSwitch(_settings.GetBool("updateCheck"));
        _updates.Toggled += on => _settings.Set("updateCheck", on);
        var updates = SwitchRow("Check for updates", "Once a day, ask GitHub for a newer release and show a short pill when there is one.", _updates);
        updates.Margin = new Thickness(0, 8, 0, 0);

        var stack = new StackPanel { Margin = new Thickness(0, 2, 0, 2) };
        stack.Children.Add(shape);
        stack.Children.Add(slimStrip);
        stack.Children.Add(progress);
        stack.Children.Add(lastRow);
        stack.Children.Add(animation);
        stack.Children.Add(closedNotch);
        stack.Children.Add(alertIcons);
        stack.Children.Add(alertDynamic);
        stack.Children.Add(startup);
        stack.Children.Add(updates);
        // The options are taller than most screens leave room for under the notch, so they scroll inside the panel
        // instead of running off the bottom of the screen.
        _scroller = new ScrollViewer
        {
            Style = (Style)Application.Current.FindResource("ThinScrollViewer"),
            Content = stack,
            PanningMode = PanningMode.VerticalOnly,
            // Scrolls with the wheel, the touchpad or touch; no bar is drawn.
            VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
        };
        FitHeight();
        Children.Add(_scroller);

        _settings.Changed += key =>
        {
            SyncChoices();
            // The tray menu can change it too.
            if (key == "startWithWindows")
                _startup.IsOn = _settings.GetBool("startWithWindows");
            if (key == "updateCheck")
                _updates.IsOn = _settings.GetBool("updateCheck");
            if (key == "alertIcons")
                _alertIcons.IsOn = _settings.GetBool("alertIcons");
            if (key == "alertDynamic")
                _alertDynamic.IsOn = _settings.GetBool("alertDynamic");
            if (key == "slimStrip")
                _slimStrip.IsOn = _settings.GetBool("slimStrip");
        };
        SyncChoices();
    }

    public double? PreferredWidth => null;

    public void SetActive(bool onScreen)
    {
        // The panel says so again on every change while it is open; only the first time starts the loops.
        if (onScreen != _looping)
        {
            _looping = onScreen;
            foreach (var loop in _loops)
                loop(onScreen);
        }
        if (!onScreen)
            return;
        SyncChoices();
        FitHeight();
    }

    // Leaves room for the notch's header above and a margin below, on whatever screen the notch is on now.
    void FitHeight() => _scroller.MaxHeight = Math.Clamp(SystemParameters.WorkArea.Height - 190, 260, 640);

    // A rounded group: the setting's name, what it does, and its options side by side.
    static Border Group(string title, string description, int columns, params FrameworkElement[] options)
    {
        var name = new TextBlock { Text = title, FontSize = 12.5, FontWeight = FontWeights.Bold };
        name.SetResourceReference(TextBlock.ForegroundProperty, "Fg");
        var about = new TextBlock { Text = description, FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
        about.SetResourceReference(TextBlock.ForegroundProperty, "Fg2");
        var grid = new UniformGrid { Columns = columns, Rows = 1, Margin = new Thickness(-3, 9, -3, 0) };
        foreach (var option in options)
            grid.Children.Add(option);
        var group = new Border
        {
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(12, 10, 12, 10),
            Child = new StackPanel { Children = { name, about, grid } },
        };
        group.SetResourceReference(Border.BackgroundProperty, "Card");
        return group;
    }

    // A group with an on/off switch at its right instead of pictures to pick from.
    static Border SwitchRow(string title, string description, ToggleSwitch toggle)
    {
        var name = new TextBlock { Text = title, FontSize = 12.5, FontWeight = FontWeights.Bold };
        name.SetResourceReference(TextBlock.ForegroundProperty, "Fg");
        var about = new TextBlock { Text = description, FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
        about.SetResourceReference(TextBlock.ForegroundProperty, "Fg2");
        toggle.Margin = new Thickness(12, 0, 0, 0);
        var row = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(toggle, Dock.Right);
        row.Children.Add(toggle);
        row.Children.Add(new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { name, about } });
        var group = new Border { CornerRadius = new CornerRadius(14), Padding = new Thickness(12, 10, 12, 10), Child = row };
        group.SetResourceReference(Border.BackgroundProperty, "Card");
        return group;
    }

    FrameworkElement Choice(string key, string value, string label, FrameworkElement preview)
    {
        preview.IsHitTestVisible = false;
        // WPF clips a border's children to a square, so the picture is cut to the frame's rounded inner edge here.
        var inner = new Border { Child = preview };
        inner.SizeChanged += (_, _) => inner.Clip = new RectangleGeometry(new Rect(0, 0, inner.ActualWidth, inner.ActualHeight), InnerRadius, InnerRadius);
        var frame = new Border
        {
            Height = PreviewHeight,
            CornerRadius = new CornerRadius(FrameRadius),
            BorderThickness = new Thickness(FrameBorder),
            Background = PreviewBack,
            Child = inner,
        };
        var text = new TextBlock { Text = label, FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 5, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
        // A plain clickable area, so the picture stretches to its share of the row.
        var option = new Border
        {
            Background = Brushes.Transparent,
            Child = new StackPanel { Children = { frame, text } },
            Margin = new Thickness(3, 0, 3, 0),
            Cursor = System.Windows.Input.Cursors.Hand,
            ToolTip = label,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new ScaleTransform(1, 1),
        };
        option.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            Press(option, true);
        };
        option.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            Press(option, false);
            _settings.Set(key, value);
        };
        option.MouseLeave += (_, _) => Press(option, false);
        _choices.Add((key, value, frame, text));
        return option;
    }

    static void Press(Border option, bool down)
    {
        var scale = (ScaleTransform)option.RenderTransform;
        var to = new System.Windows.Media.Animation.DoubleAnimation(down ? 0.95 : 1, System.TimeSpan.FromMilliseconds(down ? 90 : 220));
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, to);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, to);
    }

    void SyncChoices()
    {
        foreach (var (key, value, frame, label) in _choices)
        {
            bool picked = _settings.GetString(key) == value;
            frame.SetResourceReference(Border.BorderBrushProperty, picked ? "Accent" : "Separator");
            label.SetResourceReference(TextBlock.ForegroundProperty, picked ? "Fg" : "Fg2");
            label.FontWeight = picked ? FontWeights.Bold : FontWeights.Normal;
        }
    }

    // ---------------------------------------------------------------- Pictures of the options

    // The top of a screen with a wallpaper, and the notch hanging from its edge or the island floating under it.
    static FrameworkElement ShapePreview(bool island)
    {
        var wallpaper = new Border
        {
            Background = new LinearGradientBrush(Color.FromRgb(0x2f, 0x4a, 0x78), Color.FromRgb(0x7a, 0x48, 0x8a), 20),
        };
        FrameworkElement body;
        if (island)
        {
            body = new Border
            {
                Width = 56,
                Height = 14,
                CornerRadius = new CornerRadius(7),
                Background = Brushes.Black,
                Margin = new Thickness(0, 5, 0, 0),
            };
        }
        else
        {
            body = new Path
            {
                Data = Geometry.Parse("M 0,0 A 4,4 0 0 1 4,4 L 4,8 A 6,6 0 0 0 10,14 L 46,14 A 6,6 0 0 0 52,8 L 52,4 A 4,4 0 0 1 56,0 Z"),
                Fill = Brushes.Black,
            };
        }
        body.HorizontalAlignment = HorizontalAlignment.Center;
        body.VerticalAlignment = VerticalAlignment.Top;
        var time = new TextBlock { Text = "9:41", FontSize = 6.5, FontWeight = FontWeights.Bold, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top };
        time.Margin = new Thickness(0, island ? 7 : 3.5, 0, 0);
        return new Grid { Children = { wallpaper, body, time } };
    }

    static FrameworkElement ProgressPreview(string look)
    {
        var progress = new DotProgress
        {
            Look = look,
            Tint = SampleTint,
            Seed = "Notch Island",
            Margin = new Thickness(6, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center,
            IsPlaying = true,
        };
        progress.Set(0.62, true);
        return progress;
    }

    // A tiny music card: cover, title and artist lines, over the cover's colours or the plain surface.
    static FrameworkElement BackgroundPreview(bool cover)
    {
        var back = new Border
        {
            Background = cover
                ? new LinearGradientBrush(Color.FromRgb(0xc2, 0x41, 0x0c), Color.FromRgb(0x5b, 0x21, 0xb6), 30)
                : Brushes.Black,
            Opacity = cover ? 0.85 : 1,
        };
        var art = new Border
        {
            Width = 20,
            Height = 20,
            CornerRadius = new CornerRadius(5),
            Background = new LinearGradientBrush(Color.FromRgb(0xff, 0x9f, 0x0a), Color.FromRgb(0xff, 0x37, 0x5f), 45),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var lines = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
        lines.Children.Add(new Border { Width = 30, Height = 3.5, CornerRadius = new CornerRadius(2), Background = Brushes.White, HorizontalAlignment = HorizontalAlignment.Left });
        lines.Children.Add(new Border { Width = 20, Height = 3, CornerRadius = new CornerRadius(1.5), Background = new SolidColorBrush(Color.FromArgb(150, 255, 255, 255)), Margin = new Thickness(0, 3, 0, 0), HorizontalAlignment = HorizontalAlignment.Left });
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Children = { art, lines } };
        return new Grid { Children = { back, row } };
    }

    // The closed media pill: the artwork at one end and the visualizer at the other.
    static FrameworkElement VisualizerPreview(string style)
    {
        var art = new Border
        {
            Width = 14,
            Height = 14,
            CornerRadius = new CornerRadius(4),
            Background = new LinearGradientBrush(Color.FromRgb(0xff, 0x9f, 0x0a), Color.FromRgb(0xff, 0x37, 0x5f), 45),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var equalizer = new EqualizerVisual { VerticalAlignment = VerticalAlignment.Center };
        equalizer.SetLook(style, "medium", 1);
        equalizer.Tint = SampleTint;
        equalizer.IsPlaying = true;
        var inside = new DockPanel { LastChildFill = false, Margin = new Thickness(5, 0, 10, 0) };
        DockPanel.SetDock(art, Dock.Left);
        DockPanel.SetDock(equalizer, Dock.Right);
        inside.Children.Add(art);
        inside.Children.Add(equalizer);
        return new Border
        {
            Height = 22,
            CornerRadius = new CornerRadius(11),
            Margin = new Thickness(10, 0, 10, 0),
            Background = Brushes.Black,
            BorderBrush = new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)),
            BorderThickness = new Thickness(0.8),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Center,
            Child = inside,
        };
    }

    // A pop-up arriving in the notch, on a loop: it comes in the way the option makes it (a soft settle, from above,
    // growing from small, or with a bounce), holds a moment, fades and comes again. The motion follows the notch's
    // own entrances.
    const double LoopSeconds = 2.8;
    const double ArriveAt = 0.3;
    const double LeaveAt = 2.1;
    const double GoneAt = 2.4;

    FrameworkElement AnimationPreview(string animation)
    {
        var wallpaper = new Border
        {
            Background = new LinearGradientBrush(Color.FromRgb(0x2f, 0x4a, 0x78), Color.FromRgb(0x7a, 0x48, 0x8a), 20),
        };
        var art = new Border
        {
            Width = 9,
            Height = 9,
            CornerRadius = new CornerRadius(3),
            Background = new LinearGradientBrush(Color.FromRgb(0xff, 0x9f, 0x0a), Color.FromRgb(0xff, 0x37, 0x5f), 45),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var line = new Border { Width = 22, Height = 3, CornerRadius = new CornerRadius(1.5), Background = Brushes.White, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0) };
        var drift = new TranslateTransform();
        var size = new ScaleTransform(1, 1);
        var pill = new Border
        {
            Width = 50,
            Height = 16,
            CornerRadius = new CornerRadius(8),
            Background = Brushes.Black,
            BorderBrush = new SolidColorBrush(Color.FromArgb(60, 255, 255, 255)),
            BorderThickness = new Thickness(0.8),
            Padding = new Thickness(4, 0, 4, 0),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new TransformGroup { Children = { size, drift } },
            Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { art, line } },
        };

        // How far above it starts, how small, and how it moves in, as in the notch's SetEntrance.
        (double from, double scaleFrom, double seconds, IEasingFunction ease) = animation switch
        {
            "slide" => (-14.0, 1.0, 0.5, (IEasingFunction)new CubicEase { EasingMode = EasingMode.EaseOut }),
            "pop" => (0.0, 0.55, 0.45, new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.6 }),
            "bounce" => (-12.0, 0.8, 0.8, new ElasticEase { EasingMode = EasingMode.EaseOut, Oscillations = 2, Springiness = 5 }),
            _ => (-4.0, 0.9, 0.45, new CubicEase { EasingMode = EasingMode.EaseOut }),
        };
        double arrived = ArriveAt + seconds;

        DoubleAnimationUsingKeyFrames Track(params DoubleKeyFrame[] frames)
        {
            var track = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromSeconds(LoopSeconds), RepeatBehavior = RepeatBehavior.Forever };
            foreach (var frame in frames)
                track.KeyFrames.Add(frame);
            return track;
        }
        static KeyTime At(double seconds) => KeyTime.FromTimeSpan(TimeSpan.FromSeconds(seconds));

        pill.Opacity = 0;
        _loops.Add(play =>
        {
            if (!play)
            {
                drift.BeginAnimation(TranslateTransform.YProperty, null);
                size.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                size.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                pill.BeginAnimation(OpacityProperty, null);
                return;
            }
            drift.BeginAnimation(TranslateTransform.YProperty, Track(
                new DiscreteDoubleKeyFrame(from, At(0)),
                new DiscreteDoubleKeyFrame(from, At(ArriveAt)),
                new EasingDoubleKeyFrame(0, At(arrived), ease)));
            var grow = Track(
                new DiscreteDoubleKeyFrame(scaleFrom, At(0)),
                new DiscreteDoubleKeyFrame(scaleFrom, At(ArriveAt)),
                new EasingDoubleKeyFrame(1, At(arrived), ease),
                new LinearDoubleKeyFrame(1, At(LeaveAt)),
                new LinearDoubleKeyFrame(0.92, At(GoneAt)));
            size.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
            size.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
            pill.BeginAnimation(OpacityProperty, Track(
                new DiscreteDoubleKeyFrame(0, At(0)),
                new DiscreteDoubleKeyFrame(0, At(ArriveAt)),
                new LinearDoubleKeyFrame(1, At(ArriveAt + 0.15)),
                new LinearDoubleKeyFrame(1, At(LeaveAt)),
                new LinearDoubleKeyFrame(0, At(GoneAt))));
        });
        return new Grid { Children = { wallpaper, pill } };
    }

    // The resting pill with its time and, beside it, the unread number or the app's icon.
    static FrameworkElement ClosedNotchPreview(string badge)
    {
        var wallpaper = new Border
        {
            Background = new LinearGradientBrush(Color.FromRgb(0x2f, 0x4a, 0x78), Color.FromRgb(0x7a, 0x48, 0x8a), 20),
        };
        var content = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        content.Children.Add(new TextBlock { Text = "9:41", FontSize = 7, FontWeight = FontWeights.Bold, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center });
        if (badge == "number")
        {
            content.Children.Add(new Border
            {
                Background = Icons.BrushOf("#ff453a"),
                CornerRadius = new CornerRadius(5),
                MinWidth = 10,
                Height = 10,
                Margin = new Thickness(4, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = "3", FontSize = 6.5, FontWeight = FontWeights.Bold, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            });
        }
        else if (badge == "icon")
        {
            content.Children.Add(new Border
            {
                Width = 10,
                Height = 10,
                CornerRadius = new CornerRadius(3),
                Margin = new Thickness(4, 0, 0, 0),
                Background = new LinearGradientBrush(Color.FromRgb(0xff, 0x9f, 0x0a), Color.FromRgb(0xff, 0x37, 0x5f), 45),
                VerticalAlignment = VerticalAlignment.Center,
            });
        }
        var pill = new Border
        {
            Height = 18,
            CornerRadius = new CornerRadius(9),
            Background = Brushes.Black,
            Padding = new Thickness(9, 0, 9, 0),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Child = content,
        };
        return new Grid { Children = { wallpaper, pill } };
    }
}
