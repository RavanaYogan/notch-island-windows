using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using NotchIsland.Core;
using NotchIsland.Services;

namespace NotchIsland.Views;

// The web tab: desktop apps on top (started, or brought to the front when running), then a tile per site, opened in
// Brave as its own app window with the profile's sign-ins. A right-click on a site offers to remove it; the dashed
// tile adds a site by its address.
public sealed class WebSitesView : Grid, IPanelView
{
    static readonly Color[] LetterColors =
    {
        Color.FromRgb(0x0a, 0x84, 0xff), Color.FromRgb(0xbf, 0x5a, 0xf2), Color.FromRgb(0xff, 0x9f, 0x0a),
        Color.FromRgb(0x30, 0xd1, 0x58), Color.FromRgb(0xff, 0x37, 0x5f), Color.FromRgb(0x64, 0xd2, 0xff),
    };

    readonly IIslandHost _host;
    readonly WebSites _sites;
    readonly UniformGrid _grid = new() { Columns = 3 };
    readonly UniformGrid _appGrid = new() { Columns = 3, Margin = new Thickness(0, 0, 0, 14) };
    readonly StackPanel _form = new() { Margin = new Thickness(0, 10, 0, 0) };
    readonly TextBlock _footer = new() { FontSize = 11.5, Margin = new Thickness(2, 12, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
    bool _adding, _hasFocus;
    string _error;

    public WebSitesView(IIslandHost host, WebSites sites)
    {
        _host = host;
        _sites = sites;
        var appsTitle = new TextBlock { Text = "APPS", Style = (Style)Application.Current.FindResource("SectionTitle"), Margin = new Thickness(2, 0, 0, 8) };
        var title = new TextBlock { Text = "SITES", Style = (Style)Application.Current.FindResource("SectionTitle"), Margin = new Thickness(2, 0, 0, 8) };
        _footer.SetResourceReference(TextBlock.ForegroundProperty, "Fg2");
        _footer.Text = WebSites.HasBrave
            ? "Opens in Brave as its own window, already signed in."
            : "Opens in your default browser.";
        var stack = new StackPanel { Margin = new Thickness(0, 2, 0, 2) };
        stack.Children.Add(appsTitle);
        stack.Children.Add(_appGrid);
        stack.Children.Add(title);
        stack.Children.Add(_grid);
        stack.Children.Add(_form);
        stack.Children.Add(_footer);
        Children.Add(stack);
        _sites.Changed += Render;
        Render();
        RenderApps();
    }

    public double? PreferredWidth => null;

    public void SetActive(bool onScreen)
    {
        // Installed and running change while the notch is closed.
        if (onScreen)
            RenderApps();
        if (!onScreen && _adding)
        {
            _adding = false;
            _error = null;
            GiveBackFocus();
            Render();
        }
    }

    void Render()
    {
        _grid.Children.Clear();
        int count = _sites.Sites.Count + 1;
        int i = 0;
        foreach (var site in _sites.Sites)
            _grid.Children.Add(Place(SiteTile(site), i++, count));
        _grid.Children.Add(Place(AddTile(), i, count));
        RenderForm();
    }

    // Gaps only between tiles, so the outer edges line up with the title and the footer.
    static FrameworkElement Place(FrameworkElement tile, int index, int count)
    {
        int column = index % 3;
        int row = index / 3;
        int rows = (count + 2) / 3;
        tile.Margin = new Thickness(column == 0 ? 0 : 4, row == 0 ? 0 : 4, column == 2 ? 0 : 4, row == rows - 1 ? 0 : 4);
        return tile;
    }

    void RenderApps()
    {
        _appGrid.Children.Clear();
        var apps = DesktopApps.All();
        int i = 0;
        foreach (var app in apps)
            _appGrid.Children.Add(Place(AppTile(app), i++, apps.Count));
    }

    // ---------------------------------------------------------------- Tiles

    // A card with the logo, a name and a line under it, washed in the brand's colour from the left.
    static (Border Tile, ScaleTransform Press, TextBlock Line) Card(WebSite look, string line)
    {
        Color tint = TintOf(look);
        var name = new TextBlock { Text = look.Name, FontSize = 12.5, FontWeight = FontWeights.Bold, TextTrimming = TextTrimming.CharacterEllipsis };
        name.SetResourceReference(TextBlock.ForegroundProperty, "Fg");
        var sub = new TextBlock { Text = line, FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis };
        sub.SetResourceReference(TextBlock.ForegroundProperty, "Fg2");
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 8, 0), Children = { name, sub } };
        var logo = Logo(look, 32);
        logo.Margin = new Thickness(10, 0, 0, 0);
        var row = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(logo, Dock.Left);
        row.Children.Add(logo);
        row.Children.Add(texts);
        var wash = new Border
        {
            CornerRadius = new CornerRadius(14),
            Background = new LinearGradientBrush(Color.FromArgb(0x48, tint.R, tint.G, tint.B), Color.FromArgb(0x10, tint.R, tint.G, tint.B), 0),
            Child = row,
        };
        var press = new ScaleTransform(1, 1);
        var tile = new Border
        {
            Height = 54,
            CornerRadius = new CornerRadius(14),
            Child = wash,
            Cursor = Cursors.Hand,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = press,
        };
        tile.SetResourceReference(Border.BackgroundProperty, "Card");
        return (tile, press, sub);
    }

    FrameworkElement AppTile(DesktopApp app)
    {
        bool running = app.Installed && DesktopApps.IsRunning(app);
        var (tile, press, _) = Card(new WebSite(app.Name, "", app.Kind), !app.Installed ? "Get the app" : running ? "Running" : "Desktop app");
        tile.ToolTip = app.Installed ? $"Open the {app.Name} app" : $"{app.Name} is not installed: opens its download page";
        tile.MouseEnter += (_, _) => tile.SetResourceReference(Border.BackgroundProperty, "CardHover");
        tile.MouseLeave += (_, _) =>
        {
            tile.SetResourceReference(Border.BackgroundProperty, "Card");
            Press(press, false);
        };
        tile.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            Press(press, true);
        };
        tile.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            Press(press, false);
            DesktopApps.Open(app);
            _host.Collapse();
        };
        return tile;
    }

    FrameworkElement SiteTile(WebSite site)
    {
        var (tile, press, host) = Card(site, site.Host);
        tile.ToolTip = site.Url;
        bool removing = false;
        void Paint(bool hover)
        {
            tile.SetResourceReference(Border.BackgroundProperty, hover ? "CardHover" : "Card");
            host.Text = removing ? "Click to remove" : site.Host;
            if (removing)
                host.Foreground = StateColors.Critical;
            else
                host.SetResourceReference(TextBlock.ForegroundProperty, "Fg2");
        }
        tile.MouseEnter += (_, _) => Paint(true);
        tile.MouseLeave += (_, _) =>
        {
            removing = false;
            Paint(false);
            Press(press, false);
        };
        tile.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            Press(press, true);
        };
        tile.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            Press(press, false);
            if (removing)
            {
                _sites.Remove(site);
                return;
            }
            _sites.Open(site);
            _host.Collapse();
        };
        tile.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            removing = !removing;
            Paint(true);
        };
        return tile;
    }

    FrameworkElement AddTile()
    {
        var outline = new Rectangle { RadiusX = 14, RadiusY = 14, StrokeThickness = 1.2, StrokeDashArray = new DoubleCollection { 4, 3 } };
        outline.SetResourceReference(Shape.StrokeProperty, "Fg3");
        var plus = Icons.Glyph(Icons.Add, 12);
        plus.SetResourceReference(TextBlock.ForegroundProperty, "Fg2");
        var label = new TextBlock { Text = "Add a site", FontSize = 12.5, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        label.SetResourceReference(TextBlock.ForegroundProperty, "Fg2");
        var content = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Children = { plus, label } };
        var tile = new Grid { Height = 54, Background = Brushes.Transparent, Cursor = Cursors.Hand, Children = { outline, content } };
        tile.MouseEnter += (_, _) => outline.SetResourceReference(Shape.StrokeProperty, "Fg2");
        tile.MouseLeave += (_, _) => outline.SetResourceReference(Shape.StrokeProperty, "Fg3");
        tile.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            _adding = !_adding;
            _error = null;
            if (!_adding)
                GiveBackFocus();
            RenderForm();
        };
        return tile;
    }

    static void Press(ScaleTransform scale, bool down)
    {
        var to = new DoubleAnimation(down ? 0.95 : 1, TimeSpan.FromMilliseconds(down ? 90 : 260))
        {
            EasingFunction = down ? null : new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.5 },
        };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, to);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, to);
    }

    // ---------------------------------------------------------------- Adding a site

    void RenderForm()
    {
        _form.Children.Clear();
        _form.Visibility = _adding ? Visibility.Visible : Visibility.Collapsed;
        if (!_adding)
            return;
        var box = new TextBox
        {
            FontSize = 12.5,
            Padding = new Thickness(8, 5, 8, 5),
            BorderThickness = new Thickness(0),
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        box.SetResourceReference(Control.BackgroundProperty, "InputBg");
        box.SetResourceReference(Control.ForegroundProperty, "Fg");
        box.SetResourceReference(TextBoxBase.CaretBrushProperty, "Fg");
        var hint = new TextBlock { Text = "Address, like github.com", FontSize = 12.5, Margin = new Thickness(11, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
        hint.SetResourceReference(TextBlock.ForegroundProperty, "Fg3");
        box.TextChanged += (_, _) => hint.Visibility = box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var add = new Button { Style = (Style)Application.Current.FindResource("AccentButton"), Content = "Add", Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        void Submit()
        {
            if (WebSites.Parse(box.Text) is not Uri uri)
            {
                _error = "That is not a web address";
                RenderForm();
                return;
            }
            if (!_sites.Add(uri))
            {
                _error = "That site is already here";
                RenderForm();
                return;
            }
            _adding = false;
            _error = null;
            GiveBackFocus();
            Render();
        }
        add.Click += (_, _) => Submit();
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
                Submit();
            else if (e.Key == Key.Escape)
            {
                _adding = false;
                _error = null;
                GiveBackFocus();
                RenderForm();
            }
        };
        var line = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(add, Dock.Right);
        line.Children.Add(add);
        line.Children.Add(new Border { CornerRadius = new CornerRadius(8), ClipToBounds = true, Child = new Grid { Children = { box, hint } } });
        _form.Children.Add(line);
        if (_error != null)
            _form.Children.Add(new TextBlock { Text = _error, FontSize = 11, Foreground = StateColors.Critical, Margin = new Thickness(2, 4, 0, 0) });
        // Typing needs the keyboard, which the notch normally never takes.
        box.Loaded += (_, _) =>
        {
            if (!_hasFocus)
            {
                _hasFocus = true;
                _host.TakeKeyboardFocus();
            }
            box.Focus();
            Keyboard.Focus(box);
        };
    }

    void GiveBackFocus()
    {
        if (!_hasFocus)
            return;
        _hasFocus = false;
        _host.ReturnFocus();
    }

    // ---------------------------------------------------------------- Logos

    static Color TintOf(WebSite site) => site.Kind switch
    {
        "ytmusic" or "youtube" => Color.FromRgb(0xff, 0x00, 0x33),
        "spotify" => Color.FromRgb(0x1e, 0xd7, 0x60),
        _ => LetterColors[Math.Abs(StableHash(site.Host)) % LetterColors.Length],
    };

    // string.GetHashCode changes between runs; a site keeps its colour.
    static int StableHash(string text)
    {
        int hash = 17;
        foreach (char c in text)
            hash = unchecked(hash * 31 + c);
        return hash;
    }

    // The known sites get their mark drawn here, the rest a letter; no icon is downloaded.
    static FrameworkElement Logo(WebSite site, double size)
    {
        FrameworkElement mark = site.Kind switch
        {
            "ytmusic" => YtMusicMark(),
            "youtube" => YouTubeMark(),
            "spotify" => SpotifyMark(),
            _ => null,
        };
        if (mark == null)
        {
            var letter = new TextBlock
            {
                Text = site.Name.Length > 0 ? site.Name[..1].ToUpperInvariant() : "?",
                FontSize = 15,
                FontWeight = FontWeights.Bold,
                Foreground = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            return new Border
            {
                Width = size,
                Height = size,
                CornerRadius = new CornerRadius(9),
                Background = new SolidColorBrush(TintOf(site)),
                Child = letter,
                VerticalAlignment = VerticalAlignment.Center,
            };
        }
        mark.HorizontalAlignment = HorizontalAlignment.Center;
        mark.VerticalAlignment = VerticalAlignment.Center;
        return new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(9),
            Background = new SolidColorBrush(Color.FromRgb(0x16, 0x16, 0x18)),
            Child = mark,
            VerticalAlignment = VerticalAlignment.Center,
        };
    }

    static readonly Brush Red = new SolidColorBrush(Color.FromRgb(0xff, 0x00, 0x33));
    static readonly Brush Green = new SolidColorBrush(Color.FromRgb(0x1e, 0xd7, 0x60));

    static Path Triangle(double x, double y, double width, double height) => new()
    {
        Data = Geometry.Parse($"M{x},{y} L{x + width},{y + height / 2} L{x},{y + height} Z"),
        Fill = Brushes.White,
    };

    static FrameworkElement YouTubeMark()
    {
        var canvas = new Canvas { Width = 20, Height = 14 };
        canvas.Children.Add(new Rectangle { Width = 20, Height = 14, RadiusX = 4, RadiusY = 4, Fill = Red });
        canvas.Children.Add(Triangle(8, 4, 5.5, 6));
        return canvas;
    }

    static FrameworkElement YtMusicMark()
    {
        var canvas = new Canvas { Width = 20, Height = 20 };
        canvas.Children.Add(new Ellipse { Width = 20, Height = 20, Fill = Red });
        var ring = new Ellipse { Width = 11, Height = 11, Stroke = Brushes.White, StrokeThickness = 1.3 };
        Canvas.SetLeft(ring, 4.5);
        Canvas.SetTop(ring, 4.5);
        canvas.Children.Add(ring);
        canvas.Children.Add(Triangle(8.6, 7.6, 3.8, 4.8));
        return canvas;
    }

    static FrameworkElement SpotifyMark()
    {
        var canvas = new Canvas { Width = 20, Height = 20 };
        canvas.Children.Add(new Ellipse { Width = 20, Height = 20, Fill = Green });
        var dark = new SolidColorBrush(Color.FromRgb(0x12, 0x12, 0x12));
        foreach (var (data, thickness) in new[]
        {
            ("M4.6,7.6 Q10,5.4 15.6,8.4", 2.0),
            ("M5.4,10.7 Q10,9 14.6,11.4", 1.7),
            ("M6.2,13.6 Q10,12.4 13.6,14.2", 1.4),
        })
        {
            canvas.Children.Add(new Path
            {
                Data = Geometry.Parse(data),
                Stroke = dark,
                StrokeThickness = thickness,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
            });
        }
        return canvas;
    }
}
