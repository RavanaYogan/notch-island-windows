using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace NotchIsland.Core;

// Icons are Segoe Fluent Icons glyphs (Segoe MDL2 Assets on Windows 10) plus the notch's own four symbolic
// icons, kept as 16x16 path data.
public static class Icons
{
    public const string Music = "";
    public const string Calendar = "";
    public const string Timer = "";
    public const string Clipboard = "";
    public const string Play = "";
    public const string Pause = "";
    public const string Previous = "";
    public const string Next = "";
    public const string Close = "";
    public const string ChevronLeft = "";
    public const string ChevronRight = "";
    public const string ChevronDown = "";
    public const string Wifi = "";
    public const string Bluetooth = "";
    public const string Ethernet = "";
    public const string Airplane = "";
    public const string Brightness = "";
    public const string Moon = "";
    public const string Volume = "";
    public const string VolumeLow = "";
    public const string VolumeMid = "";
    public const string VolumeHigh = "";
    public const string Mute = "";
    public const string Power = "";
    public const string Lock = "";
    public const string Settings = "";
    public const string Camera = "";
    public const string Battery = "";
    public const string BatteryCharging = "";
    public const string Headphones = "";
    public const string Download = "";
    public const string Copy = "";
    public const string Folder = "";
    public const string Delete = "";
    public const string Pin = "";
    public const string Unpin = "";
    public const string Search = "";
    public const string Link = "";
    public const string Photo = "";
    public const string Text = "";
    public const string Reset = "";
    public const string Add = "";
    public const string Remove = "";
    public const string Check = "";
    public const string Warning = "";
    public const string Info = "";
    public const string Keyboard = "";
    public const string Microphone = "";
    public const string SwitchUser = "";
    public const string SignOut = "";
    public const string Restart = "";
    public const string Sleep = "";
    public const string Phone = "";
    public const string Mouse = "";
    public const string Gamepad = "";
    public const string Devices = "";
    public const string Leaf = "";
    public const string Speed = "";
    public const string Balance = "";
    public const string Lightning = "\uE945";
    public const string Repeat = "\uE8EE";
    public const string Globe = "\uE774";
    public const string Home = "\uE80F";
    public const string Edit = "\uE70F";
    public const string Palette = "\uE790";
    public const string TaskView = "\uE7C4";
    public const string RepeatOne = "\uE8ED";
    public const string Desktop = "";
    public const string File = "";

    // The notch's own icons (from notch-island's icons folder), on a 16x16 grid.
    public static readonly Geometry ControlCentre = Freeze(Geometry.Parse(
        "F0 M4,1 H12 A3,3 0 0 1 12,7 H4 A3,3 0 0 1 4,1 Z M12,2.25 A1.75,1.75 0 1 0 12,5.75 A1.75,1.75 0 1 0 12,2.25 Z " +
        "M4,9 H12 A3,3 0 0 1 12,15 H4 A3,3 0 0 1 4,9 Z M4,10.25 H12 A1.75,1.75 0 0 1 12,13.75 H4 A1.75,1.75 0 0 1 4,10.25 Z " +
        "M2.25,12 A1.75,1.75 0 1 0 5.75,12 A1.75,1.75 0 1 0 2.25,12 Z"));
    public static readonly Geometry Customise = Freeze(Geometry.Parse(
        "F0 M13.51,6.52 L15.51,6.81 L15.51,9.19 L13.51,9.48 L12.94,10.85 L14.15,12.47 L12.47,14.15 L10.85,12.94 " +
        "L9.48,13.51 L9.19,15.51 L6.81,15.51 L6.52,13.51 L5.15,12.94 L3.53,14.15 L1.85,12.47 L3.06,10.85 L2.49,9.48 " +
        "L0.49,9.19 L0.49,6.81 L2.49,6.52 L3.06,5.15 L1.85,3.53 L3.53,1.85 L5.15,3.06 L6.52,2.49 L6.81,0.49 L9.19,0.49 " +
        "L9.48,2.49 L10.85,3.06 L12.47,1.85 L14.15,3.53 L12.94,5.15 Z M10.4,8 A2.4,2.4 0 1 0 5.6,8 A2.4,2.4 0 1 0 10.4,8 Z"));
    public static readonly Geometry Notifications = Freeze(Geometry.Parse(
        "M8,1 A1,1 0 0 0 7,2 V2.1 A4.5,4.5 0 0 0 3.5,6.5 V10 L2,12 V13 H14 V12 L12.5,10 V6.5 A4.5,4.5 0 0 0 9,2.1 V2 " +
        "A1,1 0 0 0 8,1 Z M6,14 A2,2 0 0 0 10,14 Z"));
    // A four-point sparkle, the usual mark for AI features.
    public static readonly Geometry Sparkle = Freeze(Geometry.Parse(
        "M8,0 C8.6,4.6 11.4,7.4 16,8 C11.4,8.6 8.6,11.4 8,16 C7.4,11.4 4.6,8.6 0,8 C4.6,7.4 7.4,4.6 8,0 Z"));

    // Four panes, for the laptop's Windows operating mode.
    public static readonly Geometry WindowsPanes = Freeze(Geometry.Parse(
        "M1,1 H7.3 V7.3 H1 Z M8.7,1 H15 V7.3 H8.7 Z M1,8.7 H7.3 V15 H1 Z M8.7,8.7 H15 V15 H8.7 Z"));

    // A shield with a double chevron cut out of it: the armour button for the laptop's operating modes.
    public static readonly Geometry Armour = Freeze(Geometry.Parse(
        "F0 M8,0.6 L14.4,2.9 V7.6 C14.4,11.4 11.7,14.2 8,15.5 C4.3,14.2 1.6,11.4 1.6,7.6 V2.9 Z " +
        "M4.6,4.6 L8,7.6 L11.4,4.6 V6.9 L8,9.9 L4.6,6.9 Z M4.6,8.3 L8,11.3 L11.4,8.3 V10.1 L8,13.1 L4.6,10.1 Z"));

    public static readonly Geometry Shelf =Freeze(Geometry.Parse(
        "M7,1 H9 V5 H11.5 L8,8.5 L4.5,5 H7 Z M1,9.5 H5 L6,11.5 H10 L11,9.5 H15 V14 A1,1 0 0 1 14,15 H2 A1,1 0 0 1 1,14 Z"));

    static Geometry Freeze(Geometry g)
    {
        g.Freeze();
        return g;
    }

    public static TextBlock Glyph(string glyph, double size = 16, Brush brush = null)
    {
        var block = new TextBlock
        {
            Text = glyph,
            FontFamily = (FontFamily)Application.Current.FindResource("GlyphFont"),
            FontSize = size,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (brush != null)
            block.Foreground = brush;
        TextOptions.SetTextRenderingMode(block, TextRenderingMode.Grayscale);
        return block;
    }

    // A path icon that takes its colour from the parent's Foreground.
    public static FrameworkElement PathIcon(Geometry geometry, double size = 16)
    {
        var path = new Path
        {
            Data = geometry,
            Stretch = Stretch.Uniform,
            Width = size,
            Height = size,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            SnapsToDevicePixels = true,
        };
        path.SetBinding(Shape.FillProperty, new System.Windows.Data.Binding("Foreground")
        {
            RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(Control), 1),
        });
        return path;
    }

    // An app icon inside a bordered circle: every app gets the same round badge whatever its own icon looks like.
    // The icon sits well inside so its corners never touch the ring. Without an icon the fallback sits there instead.
    public static Border AppTile(ImageSource image, double size, FrameworkElement fallback = null)
    {
        double radius = size / 2;
        double inset = Math.Round(size * 0.21);
        FrameworkElement content;
        if (image != null)
        {
            var picture = new Image { Source = image, Stretch = Stretch.Uniform };
            RenderOptions.SetBitmapScalingMode(picture, BitmapScalingMode.HighQuality);
            content = picture;
        }
        else
        {
            content = fallback ?? Glyph(Info, size * 0.45);
        }
        content.HorizontalAlignment = HorizontalAlignment.Center;
        content.VerticalAlignment = VerticalAlignment.Center;
        var tile = new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(radius),
            Padding = new Thickness(inset),
            Child = content,
            ClipToBounds = true,
        };
        tile.SetResourceReference(Border.BackgroundProperty, "Fill2");
        // A thin ring keeps the circle visible even on icons with their own dark background.
        tile.BorderThickness = new Thickness(1.2);
        tile.SetResourceReference(Border.BorderBrushProperty, "TileBorder");
        return tile;
    }

    public static Brush BrushOf(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }
}
