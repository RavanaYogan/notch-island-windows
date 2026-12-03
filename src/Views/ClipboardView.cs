using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using NotchIsland.Core;
using NotchIsland.Services;

namespace NotchIsland.Views;

// Clipboard history in the open notch, filtered by kind: everything, text, images, links or other (files). Click an
// entry to copy it again, ready to paste; the x removes it.
public sealed class ClipboardView : Grid, IPanelView
{
    const double ListHeight = 300;

    static readonly (string Label, ClipKind? Kind)[] Filters =
    {
        ("All", null), ("Text", ClipKind.Text), ("Images", ClipKind.Image), ("Links", ClipKind.Link), ("Other", ClipKind.Files),
    };

    readonly ClipboardService _clipboard;
    readonly StackPanel _list = new() { Margin = new Thickness(0, 0, 10, 0) };
    readonly ScrollViewer _scroller;
    readonly TextBlock _empty;
    readonly Button _clear;
    readonly ToggleButton[] _filterButtons;
    ClipKind? _filter;
    bool _active;
    bool _dirty = true;

    public ClipboardView(ClipboardService clipboard)
    {
        _clipboard = clipboard;

        var chips = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        _filterButtons = new ToggleButton[Filters.Length];
        for (int i = 0; i < Filters.Length; i++)
        {
            var (label, kind) = Filters[i];
            var chip = new ToggleButton
            {
                Style = Style("TabButton"),
                Content = label,
                Padding = new Thickness(11, 5, 11, 5),
                Margin = new Thickness(i == 0 ? 0 : 6, 0, 0, 0),
                IsChecked = i == 0,
            };
            chip.Click += (_, _) =>
            {
                _filter = kind;
                foreach (var other in _filterButtons)
                    other.IsChecked = other == chip;
                Rebuild();
                _scroller.ScrollToTop();
            };
            _filterButtons[i] = chip;
            chips.Children.Add(chip);
        }
        _clear = new Button { Style = Style("TextButton"), Content = "Clear", VerticalAlignment = VerticalAlignment.Center };
        _clear.Click += (_, _) => _clipboard.Clear();
        var header = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 0, 10, 10) };
        DockPanel.SetDock(_clear, Dock.Right);
        header.Children.Add(chips);
        header.Children.Add(_clear);

        _scroller = new ScrollViewer { Style = Style("ThinScrollViewer"), MaxHeight = ListHeight, Content = _list };
        _empty = new TextBlock { FontSize = 13, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 16, 0, 20) };
        _empty.SetResourceReference(TextBlock.ForegroundProperty, "Fg2");

        var stack = new StackPanel { Margin = new Thickness(0, 2, 0, 0) };
        stack.Children.Add(header);
        stack.Children.Add(_scroller);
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
            _scroller.ScrollToTop();
    }

    static Style Style(string key) => (Style)Application.Current.FindResource(key);

    void Rebuild()
    {
        _dirty = false;
        var items = _clipboard.Items.Where(i => _filter == null || i.Kind == _filter).ToList();
        _list.Children.Clear();
        for (int i = 0; i < items.Count; i++)
        {
            var row = Row(items[i]);
            row.Margin = new Thickness(0, i == 0 ? 0 : 6, 0, 0);
            _list.Children.Add(row);
        }
        _scroller.Visibility = items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _empty.Visibility = items.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
        _empty.Text = _filter switch
        {
            ClipKind.Text => "No copied text yet",
            ClipKind.Image => "No copied images yet",
            ClipKind.Link => "No copied links yet",
            ClipKind.Files => "No copied files yet",
            _ => "Copy something and it shows up here",
        };
        _clear.Visibility = _clipboard.Items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    FrameworkElement Row(ClipItem item)
    {
        FrameworkElement leading = item.Kind switch
        {
            ClipKind.Image => Picture(item),
            ClipKind.Link => Icons.AppTile(null, 36, Icons.Glyph(Icons.Link, 15)),
            ClipKind.Files => Icons.AppTile(null, 36, Icons.Glyph(Icons.Folder, 15)),
            _ => Icons.AppTile(item.SourceIcon, 36, Icons.Glyph(Icons.Text, 15)),
        };
        leading.VerticalAlignment = VerticalAlignment.Top;
        leading.Margin = new Thickness(0, 1, 12, 0);

        var main = new TextBlock
        {
            FontSize = 13,
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxHeight = 36,
        };
        switch (item.Kind)
        {
            case ClipKind.Link:
                main.Text = item.Text.Trim();
                main.TextWrapping = TextWrapping.NoWrap;
                main.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
                break;
            case ClipKind.Image:
                main.Text = "Image";
                main.FontWeight = FontWeights.Bold;
                break;
            case ClipKind.Files:
                main.Text = item.Files.Count == 1
                    ? Path.GetFileName(item.Files[0])
                    : $"{Path.GetFileName(item.Files[0])} and {item.Files.Count - 1} more";
                main.FontWeight = FontWeights.Bold;
                break;
            default:
                main.Text = item.Text.Trim().Replace("\r", "").Replace('\n', ' ');
                break;
        }

        string kind = item.Kind switch { ClipKind.Link => "Link", ClipKind.Image => item.Text, ClipKind.Files => item.Files.Count == 1 ? "File" : $"{item.Files.Count} files", _ => "Text" };
        string source = string.IsNullOrEmpty(item.SourceApp) ? "" : $"  ·  {item.SourceApp}";
        var meta = new TextBlock { Text = $"{kind}{source}  ·  {NotificationsView.Ago(item.Time)}", FontSize = 11.5, Margin = new Thickness(0, 3, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
        meta.SetResourceReference(TextBlock.ForegroundProperty, "Fg2");
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(main);
        texts.Children.Add(meta);

        var remove = new Button { Style = Style("DismissButton"), Content = Icons.Glyph(Icons.Close, 9), ToolTip = "Remove", VerticalAlignment = VerticalAlignment.Top, Opacity = 0, Margin = new Thickness(8, 0, 0, 0) };
        remove.Click += (_, e) =>
        {
            e.Handled = true;
            _clipboard.Remove(item);
        };

        var content = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(leading, Dock.Left);
        DockPanel.SetDock(remove, Dock.Right);
        content.Children.Add(leading);
        content.Children.Add(remove);
        content.Children.Add(texts);

        var row = new Button { Style = Style("CardButton"), Content = content, Padding = new Thickness(10, 9, 10, 9), ToolTip = "Copy again" };
        row.Click += (_, _) =>
        {
            if (!_clipboard.CopyBack(item))
                return;
            // The rebuilt list puts the entry on top; its meta line says it was copied.
            if (_list.Children.Count > 0 && _list.Children[0] is Button top && top.Content is DockPanel dock &&
                dock.Children[2] is StackPanel lines && lines.Children[1] is TextBlock line)
            {
                line.Text = "Copied, ready to paste";
                line.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
            }
        };
        row.MouseEnter += (_, _) => remove.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(120)));
        row.MouseLeave += (_, _) => remove.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(160)));
        return row;
    }

    static FrameworkElement Picture(ClipItem item)
    {
        double aspect = Math.Clamp((double)item.Image.PixelWidth / Math.Max(1, item.Image.PixelHeight), 0.75, 2.2);
        return new Border
        {
            Height = 40,
            Width = Math.Round(40 * aspect),
            CornerRadius = new CornerRadius(9),
            Background = new ImageBrush(item.Image) { Stretch = Stretch.UniformToFill },
        };
    }
}
