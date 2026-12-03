using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using NotchIsland.Core;

namespace NotchIsland.Views;

// The tools dropdown: a tile for each wider tool screen (web, terminal, GitHub, phone). Picking one closes the
// menu and swaps the panel to that screen.
public sealed class ToolsMenu : UserControl, IHeaderMenu
{
    public sealed record Tool(string Id, string Glyph, string Title, string Subtitle);

    public static readonly IReadOnlyList<Tool> All = new[]
    {
        new Tool("web", "", "Web", "A small browser"),
        new Tool("terminal", "", "Terminal", "PowerShell or CMD"),
        new Tool("github", "", "GitHub", "Contributions"),
        new Tool("phone", Icons.Phone, "Phone", "Calls and Phone Link"),
    };

    public event Action<string> ToolPicked;

    public ToolsMenu()
    {
        var root = new StackPanel();
        var title = new TextBlock { Text = "TOOLS", Style = (Style)Application.Current.FindResource("SectionTitle"), Margin = new Thickness(4, 0, 0, 8) };
        root.Children.Add(title);
        var grid = new UniformGrid { Columns = 2 };
        foreach (var tool in All)
            grid.Children.Add(TileOf(tool));
        root.Children.Add(grid);
        Content = root;
    }

    FrameworkElement TileOf(Tool tool)
    {
        var icon = new Border
        {
            Width = 34,
            Height = 34,
            CornerRadius = new CornerRadius(17),
            Margin = new Thickness(0, 0, 10, 0),
            Child = Icons.Glyph(tool.Glyph, 16, Brushes.White),
        };
        icon.SetResourceReference(Border.BackgroundProperty, "Accent");
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(new TextBlock { Text = tool.Title, FontSize = 13.33, FontWeight = FontWeights.Bold, Foreground = Brushes.White });
        var subtitle = new TextBlock { Text = tool.Subtitle, FontSize = 11.33, TextTrimming = TextTrimming.CharacterEllipsis };
        subtitle.SetResourceReference(TextBlock.ForegroundProperty, "Fg2");
        texts.Children.Add(subtitle);
        var content = new DockPanel();
        content.Children.Add(icon);
        content.Children.Add(texts);
        var button = new Button
        {
            Style = (Style)Application.Current.FindResource("CardButton"),
            Content = content,
            Margin = new Thickness(3),
            Padding = new Thickness(10, 9, 10, 9),
            ToolTip = tool.Title,
        };
        button.Click += (_, _) => ToolPicked?.Invoke(tool.Id);
        return button;
    }

    public void OnOpened() { }
    public void OnClosed() { }
}
