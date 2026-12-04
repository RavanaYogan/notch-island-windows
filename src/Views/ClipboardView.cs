using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using NotchIsland.Core;
using NotchIsland.Services;

namespace NotchIsland.Views;

// Clipboard history in the open notch as a row of cards, newest first, filtered by kind: everything, text, links,
// images, files or snippets (copied code and commands). Each card wears its kind's colour in a header with when it
// was copied; click a card to copy it again, ready to paste, and the x on hover removes it. The arrows (or the
// wheel) move along the row.
public sealed class ClipboardView : Grid, IPanelView
{
    const double CardWidth = 110;
    const double CardHeight = 118;
    const double CardGap = 8;
    const double CardRadius = 13;

    enum Filter { All, Text, Links, Images, Files, Snippets }

    static readonly Color FileColor = Color.FromRgb(0xff, 0x9f, 0x0a);
    static readonly Color ImageColor = Color.FromRgb(0x30, 0xd1, 0x58);
    static readonly Color LinkColor = Color.FromRgb(0x0a, 0x84, 0xff);
    static readonly Color TextColor = Color.FromRgb(0xc7, 0xc7, 0xcc);
    static readonly Color SnippetColor = Color.FromRgb(0xbf, 0x5a, 0xf2);

    readonly ClipboardService _clipboard;
    readonly StackPanel _row = new() { Orientation = Orientation.Horizontal };
    readonly ScrollViewer _scroller;
    readonly Button _back, _forward;
    readonly TextBlock _empty;
    readonly Button _clear;
    readonly List<ToggleButton> _filterButtons = new();
    Filter _filter;
    bool _active;
    bool _dirty = true;

    public ClipboardView(ClipboardService clipboard)
    {
        _clipboard = clipboard;

        var chips = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        foreach (Filter filter in Enum.GetValues(typeof(Filter)))
        {
            var chip = new ToggleButton
            {
                Style = Style("TabButton"),
                Content = filter.ToString(),
                Padding = new Thickness(10, 5, 10, 5),
                Margin = new Thickness(_filterButtons.Count == 0 ? 0 : 5, 0, 0, 0),
                IsChecked = filter == Filter.All,
            };
            chip.Click += (_, _) =>
            {
                _filter = filter;
                foreach (var other in _filterButtons)
                    other.IsChecked = other == chip;
                Rebuild();
                _scroller.ScrollToHorizontalOffset(0);
            };
            _filterButtons.Add(chip);
            chips.Children.Add(chip);
        }
        _clear = new Button { Style = Style("TextButton"), Content = "Clear", VerticalAlignment = VerticalAlignment.Center };
        _clear.Click += (_, _) => _clipboard.Clear();
        var header = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 0, 0, 10) };
        DockPanel.SetDock(_clear, Dock.Right);
        header.Children.Add(chips);
        header.Children.Add(_clear);

        _scroller = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = _row,
            Height = CardHeight,
        };
        _scroller.ScrollChanged += (_, _) => SyncArrows();
        // The wheel moves along the row.
        _scroller.PreviewMouseWheel += (_, e) =>
        {
            e.Handled = true;
            ScrollBy(e.Delta < 0 ? CardWidth + CardGap : -(CardWidth + CardGap));
        };
        _back = Arrow(Icons.ChevronLeft, HorizontalAlignment.Left, "Newer");
        _forward = Arrow(Icons.ChevronRight, HorizontalAlignment.Right, "Older");
        _back.Click += (_, _) => ScrollBy(-2 * (CardWidth + CardGap));
        _forward.Click += (_, _) => ScrollBy(2 * (CardWidth + CardGap));
        var strip = new Grid { Children = { _scroller, _back, _forward } };

        _empty = new TextBlock { FontSize = 13, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 28, 0, 34) };
        _empty.SetResourceReference(TextBlock.ForegroundProperty, "Fg2");

        var stack = new StackPanel { Margin = new Thickness(0, 2, 0, 2) };
        stack.Children.Add(header);
        stack.Children.Add(strip);
        stack.Children.Add(_empty);
        Children.Add(stack);

        // Rebuilding while hidden is wasted work; it happens when the tab comes on screen.
        _clipboard.Changed += () =>
        {
            _dirty = true;
            if (_active)
                Rebuild();
        };
        Rebuild();
    }

    public double? PreferredWidth => null;

    public void SetActive(bool onScreen)
    {
        _active = onScreen;
        if (onScreen && _dirty)
            Rebuild();
        if (onScreen)
            _scroller.ScrollToHorizontalOffset(0);
    }

    static Style Style(string key) => (Style)Application.Current.FindResource(key);

    void Rebuild()
    {
        _dirty = false;
        var items = _clipboard.Items.Where(Matches).ToList();
        _row.Children.Clear();
        for (int i = 0; i < items.Count; i++)
        {
            var card = Card(items[i]);
            card.Margin = new Thickness(i == 0 ? 0 : CardGap, 0, 0, 0);
            _row.Children.Add(card);
        }
        ((FrameworkElement)_scroller.Parent).Visibility = items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _empty.Visibility = items.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
        _empty.Text = _filter switch
        {
            Filter.Text => "No copied text yet",
            Filter.Links => "No copied links yet",
            Filter.Images => "No copied images yet",
            Filter.Files => "No copied files yet",
            Filter.Snippets => "No copied code or commands yet",
            _ => "Copy something and it shows up here",
        };
        _clear.Visibility = _clipboard.Items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        Dispatcher.BeginInvoke(SyncArrows, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    bool Matches(ClipItem item) => _filter switch
    {
        Filter.Text => item.Kind == ClipKind.Text && !IsSnippet(item.Text),
        Filter.Links => item.Kind == ClipKind.Link,
        Filter.Images => item.Kind == ClipKind.Image,
        Filter.Files => item.Kind == ClipKind.Files,
        Filter.Snippets => item.Kind == ClipKind.Text && IsSnippet(item.Text),
        _ => true,
    };

    // Copied code or a command line: several lines with code punctuation or indentation, or one line that starts
    // like a command.
    static readonly Regex CodeMarks = new(@"[{};]|=>|\(\)|</?\w+[^>]*>|^\s*(def|class|import|from|using|const|let|var|function|return|if|for|while|public|private|#include)\b", RegexOptions.Multiline | RegexOptions.Compiled);
    static readonly Regex Command = new(@"^\s*(\$ |> |PS> |git|npm|npx|pnpm|yarn|dotnet|pip|python|cd|ls|dir|sudo|winget|choco|docker|kubectl|ssh|curl|gh|node|cargo|go)\s", RegexOptions.Compiled);

    static bool IsSnippet(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return false;
        var lines = text.Replace("\r", "").Split('\n').Where(l => l.Trim().Length > 0).ToList();
        if (lines.Count == 1)
            return Command.IsMatch(lines[0]) || (CodeMarks.Matches(lines[0]).Count >= 2 && !lines[0].Contains(". "));
        int indented = lines.Count(l => l.StartsWith("    ") || l.StartsWith("\t"));
        return CodeMarks.Matches(text).Count >= 2 || indented >= 2;
    }

    // ---------------------------------------------------------------- Moving along the row

    static readonly DependencyProperty OffsetProperty = DependencyProperty.Register(
        "Offset", typeof(double), typeof(ClipboardView),
        new PropertyMetadata(0.0, (d, e) => ((ClipboardView)d)._scroller.ScrollToHorizontalOffset((double)e.NewValue)));

    double _offsetTarget;

    void ScrollBy(double delta)
    {
        double from = _scroller.HorizontalOffset;
        double start = IsAnimating ? _offsetTarget : from;
        _offsetTarget = Math.Clamp(start + delta, 0, _scroller.ScrollableWidth);
        BeginAnimation(OffsetProperty, new DoubleAnimation(from, _offsetTarget, TimeSpan.FromMilliseconds(320))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        });
    }

    bool IsAnimating => Math.Abs(_scroller.HorizontalOffset - _offsetTarget) > 0.5;

    Button Arrow(string glyph, HorizontalAlignment side, string tip)
    {
        var face = new Border
        {
            Width = 26,
            Height = 26,
            CornerRadius = new CornerRadius(13),
            Background = new SolidColorBrush(Color.FromArgb(0xe6, 0x2c, 0x2c, 0x2e)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x30, 0xff, 0xff, 0xff)),
            BorderThickness = new Thickness(1),
            Child = new TextBlock
            {
                Text = glyph,
                FontSize = 10,
                Foreground = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                FontFamily = (FontFamily)Application.Current.FindResource("GlyphFont"),
            },
        };
        var button = new Button
        {
            Style = Style("BareButton"),
            Content = face,
            HorizontalAlignment = side,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(side == HorizontalAlignment.Left ? 6 : 0, 0, side == HorizontalAlignment.Right ? 6 : 0, 0),
            ToolTip = tip,
            Visibility = Visibility.Collapsed,
        };
        return button;
    }

    void SyncArrows()
    {
        _back.Visibility = _scroller.HorizontalOffset > 2 ? Visibility.Visible : Visibility.Collapsed;
        _forward.Visibility = _scroller.HorizontalOffset < _scroller.ScrollableWidth - 2 ? Visibility.Visible : Visibility.Collapsed;
    }

    // ---------------------------------------------------------------- Cards

    FrameworkElement Card(ClipItem item)
    {
        bool snippet = item.Kind == ClipKind.Text && IsSnippet(item.Text);
        var (color, glyph, label) = item.Kind switch
        {
            ClipKind.Files => (FileColor, item.Files.Count == 1 ? Icons.File : Icons.Copy, item.Files.Count == 1 ? "File" : "Files"),
            ClipKind.Image => (ImageColor, Icons.Photo, "Image"),
            ClipKind.Link => (LinkColor, Icons.Link, "Link"),
            _ when snippet => (SnippetColor, "", "Snippet"),
            _ => (TextColor, Icons.Text, "Text"),
        };
        var tint = new SolidColorBrush(color);

        // Header: the kind in its colour, and when it was copied (an x in its place on hover).
        var kindGlyph = Icons.Glyph(glyph, 10, tint);
        var kindLabel = new TextBlock { Text = label, FontSize = 11, FontWeight = FontWeights.Bold, Foreground = tint, Margin = new Thickness(5, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        var when = new TextBlock { Text = NotificationsView.Ago(item.Time), FontSize = 10.5, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center };
        when.SetResourceReference(TextBlock.ForegroundProperty, "Fg2");
        var remove = new Button { Style = Style("DismissButton"), Content = Icons.Glyph(Icons.Close, 7), ToolTip = "Remove", Visibility = Visibility.Collapsed, VerticalAlignment = VerticalAlignment.Center, Width = 18, Height = 18 };
        remove.Click += (_, e) =>
        {
            e.Handled = true;
            _clipboard.Remove(item);
        };
        var corner = new Grid { Children = { when, remove } };
        var top = new DockPanel { LastChildFill = false, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(corner, Dock.Right);
        top.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { kindGlyph, kindLabel } });
        top.Children.Add(corner);
        var head = new Border
        {
            Height = 24,
            Padding = new Thickness(9, 0, 6, 0),
            Background = new SolidColorBrush(Color.FromArgb(0x38, color.R, color.G, color.B)),
            Child = top,
        };

        var footer = new TextBlock { FontSize = 10.5, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(9, 0, 9, 7), VerticalAlignment = VerticalAlignment.Bottom };
        footer.SetResourceReference(TextBlock.ForegroundProperty, "Fg");

        var body = new Grid();
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.Children.Add(head);

        FrameworkElement content;
        switch (item.Kind)
        {
            case ClipKind.Image:
                // The picture fills the card under the header, its size written over its foot.
                var picture = new Border { Background = new ImageBrush(item.Image) { Stretch = Stretch.UniformToFill } };
                SetRow(picture, 1);
                SetRowSpan(picture, 2);
                body.Children.Add(picture);
                var shade = new Border
                {
                    Height = 30,
                    VerticalAlignment = VerticalAlignment.Bottom,
                    Background = new LinearGradientBrush(Color.FromArgb(0, 0, 0, 0), Color.FromArgb(0xa0, 0, 0, 0), 90),
                };
                SetRow(shade, 2);
                body.Children.Add(shade);
                footer.Text = item.Text;
                footer.Foreground = Brushes.White;
                content = null;
                break;
            case ClipKind.Files:
                content = FilesContent(item);
                footer.Text = FolderOf(item.Files[0]);
                break;
            case ClipKind.Link:
                content = LinkContent(item);
                footer.Text = item.SourceApp;
                break;
            default:
                content = snippet ? SnippetContent(item) : TextContent(item);
                footer.Text = item.SourceApp;
                break;
        }
        if (content != null)
        {
            content.Margin = new Thickness(9, 6, 9, 3);
            SetRow(content, 1);
            body.Children.Add(content);
        }
        SetRow(footer, 2);
        body.Children.Add(footer);

        var clip = new RectangleGeometry(new Rect(0, 0, CardWidth, CardHeight), CardRadius, CardRadius);
        var card = new Border
        {
            Width = CardWidth,
            Height = CardHeight,
            CornerRadius = new CornerRadius(CardRadius),
            Clip = clip,
            Child = body,
            Cursor = Cursors.Hand,
            ToolTip = "Copy again",
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new ScaleTransform(1, 1),
        };
        card.SetResourceReference(Border.BackgroundProperty, "Card");
        card.MouseEnter += (_, _) =>
        {
            card.SetResourceReference(Border.BackgroundProperty, "CardHover");
            when.Visibility = Visibility.Hidden;
            remove.Visibility = Visibility.Visible;
        };
        card.MouseLeave += (_, _) =>
        {
            card.SetResourceReference(Border.BackgroundProperty, "Card");
            when.Visibility = Visibility.Visible;
            remove.Visibility = Visibility.Collapsed;
            Press(card, false);
        };
        card.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            Press(card, true);
        };
        card.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            Press(card, false);
            if (!_clipboard.CopyBack(item))
                return;
            // The rebuilt row puts the card first; its header says it was copied.
            if (_row.Children.Count > 0 && _row.Children[0] is Border first && first.Child is Grid grid &&
                grid.Children[0] is Border firstHead && firstHead.Child is DockPanel line && line.Children[1] is Grid firstCorner &&
                firstCorner.Children[0] is TextBlock firstWhen)
            {
                firstWhen.Text = "Copied";
                firstWhen.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
            }
            _scroller.ScrollToHorizontalOffset(0);
        };
        return card;
    }

    static void Press(Border card, bool down)
    {
        var scale = (ScaleTransform)card.RenderTransform;
        var to = new DoubleAnimation(down ? 0.96 : 1, TimeSpan.FromMilliseconds(down ? 90 : 240))
        {
            EasingFunction = down ? null : new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.5 },
        };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, to);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, to);
    }

    static string FolderOf(string path)
    {
        string folder = Path.GetFileName(Path.GetDirectoryName(path)?.TrimEnd('\\') ?? "");
        return string.IsNullOrEmpty(folder) ? path : folder;
    }

    static FrameworkElement TextContent(ClipItem item)
    {
        var text = new TextBlock
        {
            Text = item.Text.Trim(),
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            LineHeight = 15,
        };
        text.SetResourceReference(TextBlock.ForegroundProperty, "Fg");
        return text;
    }

    static FrameworkElement SnippetContent(ClipItem item)
    {
        var lines = item.Text.Replace("\r", "").Split('\n').Take(6);
        var text = new TextBlock
        {
            Text = string.Join("\n", lines).TrimEnd(),
            FontSize = 10,
            FontFamily = new FontFamily("Cascadia Mono, Consolas"),
            TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            LineHeight = 13,
        };
        text.SetResourceReference(TextBlock.ForegroundProperty, "Fg");
        return text;
    }

    static FrameworkElement LinkContent(ClipItem item)
    {
        string url = item.Text.Trim();
        string host = Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.Host.Replace("www.", "") : url;
        var name = new TextBlock { Text = host, FontSize = 12.5, FontWeight = FontWeights.Bold, TextTrimming = TextTrimming.CharacterEllipsis };
        name.SetResourceReference(TextBlock.ForegroundProperty, "Fg");
        var address = new TextBlock { Text = url, FontSize = 10.5, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis, MaxHeight = 42, Margin = new Thickness(0, 2, 0, 0) };
        address.SetResourceReference(TextBlock.ForegroundProperty, "Fg2");
        return new StackPanel { Children = { name, address } };
    }

    // One file: its tile and its name. Several: up to three tiles fanned out, the count and the first name.
    static FrameworkElement FilesContent(ClipItem item)
    {
        if (item.Files.Count == 1)
        {
            var tile = FileTile(item.Files[0], 30);
            tile.HorizontalAlignment = HorizontalAlignment.Left;
            var name = new TextBlock
            {
                Text = Path.GetFileName(item.Files[0]),
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxHeight = 30,
                Margin = new Thickness(0, 6, 0, 0),
            };
            name.SetResourceReference(TextBlock.ForegroundProperty, "Fg");
            return new StackPanel { Children = { tile, name } };
        }
        var fan = new Canvas { Width = 72, Height = 30, HorizontalAlignment = HorizontalAlignment.Left };
        var shown = item.Files.Take(3).ToList();
        for (int i = shown.Count - 1; i >= 0; i--)
        {
            var tile = FileTile(shown[i], 30);
            Canvas.SetLeft(tile, i * 17);
            tile.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 6, ShadowDepth = 0, Opacity = 0.5 };
            fan.Children.Add(tile);
        }
        var count = new TextBlock { Text = $"{item.Files.Count} files", FontSize = 12.5, Margin = new Thickness(0, 6, 0, 0) };
        count.SetResourceReference(TextBlock.ForegroundProperty, "Fg");
        var first = new TextBlock { Text = Path.GetFileName(item.Files[0]), FontSize = 11, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        first.SetResourceReference(TextBlock.ForegroundProperty, "Fg");
        return new StackPanel { Children = { fan, count, first } };
    }

    static readonly HashSet<string> PictureTypes = new(StringComparer.OrdinalIgnoreCase) { ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp" };

    // A rounded tile per file: a small preview for pictures, otherwise a document mark in a colour for its type.
    static Border FileTile(string path, double size)
    {
        var tile = new Border { Width = size, Height = size, CornerRadius = new CornerRadius(size * 0.24), ClipToBounds = true };
        if (PictureTypes.Contains(Path.GetExtension(path)) && Thumbnail(path, (int)(size * 2)) is ImageSource preview)
        {
            tile.Background = new ImageBrush(preview) { Stretch = Stretch.UniformToFill };
            return tile;
        }
        bool folder = Directory.Exists(path);
        var (from, to) = folder ? (Color.FromRgb(0xff, 0xb3, 0x40), Color.FromRgb(0xd9, 0x8a, 0x1c)) : Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".pdf" or ".doc" or ".docx" or ".ppt" or ".pptx" => (Color.FromRgb(0xf0, 0x56, 0x5c), Color.FromRgb(0xc9, 0x2f, 0x5a)),
            ".xls" or ".xlsx" or ".csv" => (Color.FromRgb(0x34, 0xc7, 0x59), Color.FromRgb(0x1f, 0x8f, 0x45)),
            ".zip" or ".7z" or ".rar" => (Color.FromRgb(0xc8, 0x8a, 0x3a), Color.FromRgb(0x9a, 0x62, 0x22)),
            ".mp3" or ".wav" or ".flac" or ".mp4" or ".mkv" or ".mov" => (Color.FromRgb(0xbf, 0x5a, 0xf2), Color.FromRgb(0x8e, 0x3b, 0xc4)),
            ".exe" or ".msi" => (Color.FromRgb(0x64, 0xd2, 0xff), Color.FromRgb(0x2a, 0x8f, 0xd4)),
            _ => (Color.FromRgb(0x8e, 0x8e, 0x93), Color.FromRgb(0x63, 0x63, 0x66)),
        };
        tile.Background = new LinearGradientBrush(from, to, 90);
        tile.Child = Icons.Glyph(folder ? Icons.Folder : Icons.File, size * 0.42, Brushes.White);
        ((TextBlock)tile.Child).HorizontalAlignment = HorizontalAlignment.Center;
        ((TextBlock)tile.Child).VerticalAlignment = VerticalAlignment.Center;
        return tile;
    }

    static ImageSource Thumbnail(string path, int pixels)
    {
        try
        {
            if (!File.Exists(path) || new FileInfo(path).Length > 40 * 1024 * 1024)
                return null;
            var image = new BitmapImage();
            image.BeginInit();
            image.UriSource = new Uri(path);
            image.DecodePixelWidth = pixels;
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch
        {
            return null;
        }
    }
}
