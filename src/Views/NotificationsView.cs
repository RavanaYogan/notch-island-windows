using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using NotchIsland.Core;
using NotchIsland.Services;

namespace NotchIsland.Views;

// The notification centre in the open notch: newest first, each row with the sending app's icon, name and time,
// the title and up to two lines of text. Click a row, or swipe it right, to open the app; the x or a swipe to the
// left dismisses it. The list scrolls with the wheel or the touchpad and draws no scrollbar; while there is more
// below, its bottom edge fades into the panel.
public sealed class NotificationsView : Grid, IPanelView
{
    const double ListHeight = 300;
    // How much of the list's height the bottom fade covers, and how long it takes to come and go.
    const double FadeShare = 0.22;
    static readonly TimeSpan FadeTime = TimeSpan.FromMilliseconds(220);

    readonly IIslandHost _host;
    readonly NotificationService _feed;
    readonly StackPanel _list = new();
    readonly ScrollViewer _scroller;
    // The fade is the list's opacity mask: opaque down to the fade, then the bottom stop's alpha. That stop is
    // animated, fully opaque when the end of the list is in view (no fade) and clear while there is more below.
    readonly GradientStop _fadeEnd = new(Colors.Black, 1);
    bool _fadeShown;
    readonly Button _clearAll;
    readonly FrameworkElement _empty;
    readonly FrameworkElement _noAccess;
    bool _active;

    public NotificationsView(IIslandHost host, NotificationService feed)
    {
        _host = host;
        _feed = feed;

        var title = new TextBlock { Text = "Notifications", FontSize = 14, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center };
        _clearAll = new Button { Style = Style("TextButton"), Content = "Clear all", VerticalAlignment = VerticalAlignment.Center };
        _clearAll.Click += (_, _) => _feed.ClearAll();
        var header = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 0, 0, 8) };
        DockPanel.SetDock(_clearAll, Dock.Right);
        header.Children.Add(title);
        header.Children.Add(_clearAll);

        _scroller = new ScrollViewer
        {
            Style = Style("ThinScrollViewer"),
            MaxHeight = ListHeight,
            Content = _list,
            VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
            PanningMode = PanningMode.VerticalOnly,
            OpacityMask = new LinearGradientBrush(new GradientStopCollection
            {
                new GradientStop(Colors.Black, 0),
                new GradientStop(Colors.Black, 1 - FadeShare),
                _fadeEnd,
            }, new Point(0, 0), new Point(0, 1)),
        };
        _scroller.ScrollChanged += (_, _) => SyncFade();
        _empty = Message(Icons.PathIcon(Icons.Notifications, 22), "No notifications", null);
        var settingsButton = new Button { Style = Style("AccentButton"), Content = "Open settings", Margin = new Thickness(0, 10, 0, 0), HorizontalAlignment = HorizontalAlignment.Center };
        settingsButton.Click += (_, _) => NotificationService.OpenSettings();
        _noAccess = Message(Icons.PathIcon(Icons.Notifications, 22), "Allow Notch Island to read your notifications", settingsButton);

        var stack = new StackPanel { Margin = new Thickness(0, 2, 0, 0) };
        stack.Children.Add(header);
        stack.Children.Add(_scroller);
        stack.Children.Add(_empty);
        stack.Children.Add(_noAccess);
        Children.Add(stack);

        _feed.Changed += Rebuild;
        _host.Settings.Changed += key =>
        {
            if (key == "alertIcons")
                Rebuild();
        };
        Rebuild();
    }

    public double? PreferredWidth => null;

    public void SetActive(bool onScreen)
    {
        _active = onScreen;
        if (onScreen)
        {
            _feed.Retry();
            _feed.MarkAllRead();
            _scroller.ScrollToTop();
            SyncFade();
        }
    }

    // Faded while more of the list waits below; the fade eases away as the last row comes into view.
    void SyncFade()
    {
        bool show = _scroller.ScrollableHeight - _scroller.VerticalOffset > 1;
        if (show == _fadeShown)
            return;
        _fadeShown = show;
        var alpha = show ? Color.FromArgb(0, 0, 0, 0) : Colors.Black;
        _fadeEnd.BeginAnimation(GradientStop.ColorProperty, new ColorAnimation(alpha, FadeTime) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
    }

    static Style Style(string key) => (Style)Application.Current.FindResource(key);

    static FrameworkElement Message(FrameworkElement icon, string text, FrameworkElement extra)
    {
        var panel = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 14, 0, 18) };
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        icon.Opacity = 0.6;
        panel.Children.Add(icon);
        var label = new TextBlock { Text = text, FontSize = 13, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 0) };
        label.SetResourceReference(TextBlock.ForegroundProperty, "Fg2");
        panel.Children.Add(label);
        if (extra != null)
            panel.Children.Add(extra);
        return panel;
    }

    void Rebuild()
    {
        bool allowed = _feed.Access is NotificationAccess.Allowed or NotificationAccess.Unknown;
        var items = _feed.Items;
        _noAccess.Visibility = allowed ? Visibility.Collapsed : Visibility.Visible;
        _empty.Visibility = allowed && items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        _scroller.Visibility = items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _clearAll.Visibility = items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _list.Children.Clear();
        for (int i = 0; i < items.Count; i++)
        {
            var row = Row(items[i]);
            row.Margin = new Thickness(0, i == 0 ? 0 : 6, 0, 0);
            _list.Children.Add(row);
        }
        // The scroller measures the new rows on its next layout pass; the fade follows from there.
        Dispatcher.BeginInvoke(SyncFade, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    FrameworkElement Row(NotificationItem item)
    {
        // Every app's icon sits on the same rounded tile; the bell stands in when the app has none.
        FrameworkElement icon = Icons.AppTile(item.AppIcon, 36, Icons.PathIcon(Icons.Notifications, 15));
        icon.VerticalAlignment = VerticalAlignment.Top;
        icon.Margin = new Thickness(0, 2, 12, 0);
        if (!_host.Settings.GetBool("alertIcons"))
            icon.Visibility = Visibility.Collapsed;

        var app = new TextBlock { FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis };
        app.Text = $"{item.AppName}  ·  {Ago(item.Time)}";
        app.SetResourceReference(TextBlock.ForegroundProperty, "Fg2");
        var title = new TextBlock { Text = item.Title, FontSize = 13, FontWeight = FontWeights.Bold, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 1, 0, 0) };
        var texts = new StackPanel();
        texts.Children.Add(app);
        texts.Children.Add(title);
        if (!string.IsNullOrWhiteSpace(item.Body))
        {
            var body = new TextBlock
            {
                Text = item.Body,
                FontSize = 12.5,
                TextWrapping = TextWrapping.Wrap,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxHeight = 34,
                Margin = new Thickness(0, 1, 0, 0),
            };
            body.SetResourceReference(TextBlock.ForegroundProperty, "Fg2");
            texts.Children.Add(body);
        }

        var dismiss = new Button { Style = Style("DismissButton"), Content = Icons.Glyph(Icons.Close, 9), ToolTip = "Dismiss", VerticalAlignment = VerticalAlignment.Top, Opacity = 0, Margin = new Thickness(8, 0, 0, 0) };
        dismiss.Click += (_, e) =>
        {
            e.Handled = true;
            _feed.Dismiss(item);
        };

        var content = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(icon, Dock.Left);
        DockPanel.SetDock(dismiss, Dock.Right);
        content.Children.Add(icon);
        content.Children.Add(dismiss);
        content.Children.Add(texts);

        var row = new Button { Style = Style("CardButton"), Content = content, Padding = new Thickness(12, 10, 10, 10), ToolTip = $"Open {item.AppName}" };
        void Open()
        {
            _feed.Open(item);
            _host.Collapse();
        }
        row.Click += (_, _) => Open();
        row.MouseEnter += (_, _) => dismiss.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(120)));
        row.MouseLeave += (_, _) => dismiss.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(160)));
        return Swipe.Wrap(row, Open, () => _feed.Dismiss(item));
    }

    public static string Ago(DateTime time)
    {
        var span = DateTime.Now - time;
        if (span.TotalMinutes < 1)
            return "now";
        if (span.TotalHours < 1)
            return $"{(int)span.TotalMinutes}m";
        if (span.TotalDays < 1)
            return $"{(int)span.TotalHours}h";
        return time.ToString("d MMM");
    }
}
