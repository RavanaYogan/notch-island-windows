using System;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using NotchIsland.Core;
using NotchIsland.Services;

namespace NotchIsland.Views;

// One notification: a card that opens the app when clicked, and an x that dismisses it. Shared by the home panel
// and the bell dropdown.
public static class NotificationRow
{
    public static FrameworkElement Create(NotificationItem item, NotificationFeed feed, IIslandHost host)
    {
        var row = new DockPanel { Margin = new Thickness(0, 0, 0, 4), LastChildFill = true };

        var dismiss = new Button
        {
            Style = (Style)Application.Current.FindResource("DismissButton"),
            Content = Icons.Glyph(Icons.Close, 10),
            Margin = new Thickness(6, 0, 0, 0),
            ToolTip = "Dismiss",
        };
        dismiss.Click += (_, _) => feed.Dismiss(item);
        DockPanel.SetDock(dismiss, Dock.Right);
        row.Children.Add(dismiss);

        var content = new DockPanel();
        FrameworkElement icon = item.AppIcon != null
            ? new Image { Source = item.AppIcon, Width = 24, Height = 24 }
            : Icons.PathIcon(Icons.Notifications, 20);
        if (icon is FrameworkElement fe)
        {
            fe.Margin = new Thickness(0, 0, 10, 0);
            fe.VerticalAlignment = VerticalAlignment.Center;
        }
        RenderOptions.SetBitmapScalingMode(icon, BitmapScalingMode.HighQuality);
        content.Children.Add(icon);

        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var titleLine = new DockPanel();
        var meta = new TextBlock
        {
            Text = string.Join("  ·  ", new[] { item.AppName, AgeText(item.Time) }).Trim(' ', '·'),
            FontSize = 11.33,
            Margin = new Thickness(8, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        meta.SetResourceReference(TextBlock.ForegroundProperty, "Fg2");
        DockPanel.SetDock(meta, Dock.Right);
        titleLine.Children.Add(meta);
        titleLine.Children.Add(new TextBlock
        {
            Text = PlainText(item.Title) is { Length: > 0 } title ? title : item.AppName,
            FontSize = 12.67,
            FontWeight = FontWeights.Bold,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        texts.Children.Add(titleLine);
        string body = PlainText(item.Body);
        if (body.Length > 0)
        {
            var bodyText = new TextBlock { Text = body, FontSize = 11.33, TextTrimming = TextTrimming.CharacterEllipsis };
            bodyText.SetResourceReference(TextBlock.ForegroundProperty, "Fg2");
            texts.Children.Add(bodyText);
        }
        content.Children.Add(texts);

        var open = new Button { Style = (Style)Application.Current.FindResource("CardButton"), Content = content };
        open.Click += (_, _) =>
        {
            host.Collapse();
            feed.Activate(item);
        };
        row.Children.Add(open);
        return row;
    }

    // Notification text may carry markup; the notch shows it as one plain line.
    public static string PlainText(string text)
    {
        if (string.IsNullOrEmpty(text))
            return "";
        text = Regex.Replace(text, "<[^>]*>", "");
        text = text.Replace("&lt;", "<").Replace("&gt;", ">").Replace("&quot;", "\"").Replace("&apos;", "'").Replace("&amp;", "&");
        return Regex.Replace(text, @"\s+", " ").Trim();
    }

    public static string AgeText(DateTime time)
    {
        var age = DateTime.Now - time;
        if (age.TotalSeconds < 60)
            return "now";
        if (age.TotalSeconds < 3600)
            return $"{(int)age.TotalMinutes}m";
        if (age.TotalSeconds < 86400)
            return $"{(int)age.TotalHours}h";
        return time.ToString("d MMM");
    }
}
