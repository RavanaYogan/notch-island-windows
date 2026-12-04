using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using NotchIsland.Core;
using NotchIsland.Services;

namespace NotchIsland.Views;

// The tab the notch opens to on hover, laid out like notch-island's home without its calendar: the time and date,
// AI usage and the system's CPU, memory and network side by side, and the two latest notifications below.
public sealed class HomeView : Grid, IPanelView
{
    const int ListedNotifications = 2;

    readonly IIslandHost _host;
    readonly NotificationService _notifications;
    readonly UsageService _usage;
    readonly SystemStats _stats = new();
    readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromSeconds(1.5) };

    readonly TextBlock _time = new() { FontSize = 30, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Bottom };
    readonly TextBlock _date = new() { FontSize = 14, Margin = new Thickness(12, 0, 0, 5), VerticalAlignment = VerticalAlignment.Bottom };
    readonly StackPanel _usageRows = new();
    readonly FrameworkElement _usageSection;
    readonly BarRow _cpu = new("CPU"), _memory = new("RAM");
    readonly TextBlock _network = new() { FontSize = 11.5, Margin = new Thickness(0, 2, 0, 0) };
    readonly StackPanel _notificationRows = new();
    readonly TextBlock _noNotifications = new() { Text = "No notifications", FontSize = 12, Margin = new Thickness(0, 2, 0, 2) };
    bool _active;

    public HomeView(IIslandHost host, NotificationService notifications, UsageService usage)
    {
        _host = host;
        _notifications = notifications;
        _usage = usage;

        _time.SetResourceReference(TextBlock.FontFamilyProperty, "DisplayFont");
        _time.SetResourceReference(TextBlock.ForegroundProperty, "Fg");
        _date.SetResourceReference(TextBlock.ForegroundProperty, "Fg2");
        System.Windows.Documents.Typography.SetNumeralAlignment(_time, FontNumeralAlignment.Tabular);
        var clock = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 12), Children = { _time, _date } };

        _usageSection = Section("AI USAGE", _usageRows);
        _network.SetResourceReference(TextBlock.ForegroundProperty, "Fg2");
        var system = Section("SYSTEM", new StackPanel { Children = { _cpu, _memory, _network } });
        var columns = new Grid();
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(20) });
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(system, 2);
        columns.Children.Add(_usageSection);
        columns.Children.Add(system);

        var seeAll = new Button { Style = (Style)Application.Current.FindResource("TextButton"), Content = "See all", VerticalAlignment = VerticalAlignment.Center };
        seeAll.Click += (_, _) => SeeAllRequested?.Invoke();
        var title = Title("NOTIFICATIONS");
        title.VerticalAlignment = VerticalAlignment.Center;
        var header = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 0, 0, 6) };
        DockPanel.SetDock(seeAll, Dock.Right);
        header.Children.Add(title);
        header.Children.Add(seeAll);
        _noNotifications.SetResourceReference(TextBlock.ForegroundProperty, "Fg2");
        var separator = new Border { Height = 1, Margin = new Thickness(0, 14, 0, 10) };
        separator.SetResourceReference(Border.BackgroundProperty, "Separator");

        var stack = new StackPanel { Margin = new Thickness(0, 0, 0, 2) };
        stack.Children.Add(clock);
        stack.Children.Add(columns);
        stack.Children.Add(separator);
        stack.Children.Add(header);
        stack.Children.Add(_notificationRows);
        stack.Children.Add(_noNotifications);
        Children.Add(stack);

        _tick.Tick += (_, _) => SyncStats();
        _usage.Changed += () => Dispatcher.BeginInvoke(SyncUsage);
        _notifications.Changed += () => Dispatcher.BeginInvoke(SyncNotifications);
        _stats.Sample();
        SyncClock();
        SyncUsage();
        SyncNotifications();
        SyncStats();
    }

    public event Action SeeAllRequested;

    public double? PreferredWidth => null;

    public void SetActive(bool onScreen)
    {
        bool cameOn = onScreen && !_active;
        _active = onScreen;
        if (cameOn)
        {
            SyncClock();
            SyncUsage();
            SyncNotifications();
            _stats.Sample();
            SyncStats();
            _usage.RefreshIfStale();
            _tick.Start();
        }
        else if (!onScreen)
        {
            _tick.Stop();
        }
    }

    static TextBlock Title(string text) => new() { Text = text, Style = (Style)Application.Current.FindResource("SectionTitle"), Padding = new Thickness(0) };

    static FrameworkElement Section(string title, FrameworkElement body)
    {
        var heading = Title(title);
        heading.Margin = new Thickness(0, 0, 0, 7);
        return new StackPanel { Children = { heading, body } };
    }

    void SyncClock()
    {
        var now = DateTime.Now;
        _time.Text = _host.Settings.GetBool("clock24h") ? now.ToString("HH:mm") : now.ToString("h:mm tt", CultureInfo.InvariantCulture);
        _date.Text = now.ToString("dddd, d MMMM", CultureInfo.InvariantCulture);
    }

    void SyncStats()
    {
        SyncClock();
        _stats.Sample();
        _cpu.Set(_stats.Cpu, $"{Math.Round(_stats.Cpu)}%");
        _memory.Set(_stats.Memory, $"{Math.Round(_stats.Memory)}%");
        _network.Text = $"Down {SystemStats.Speed(_stats.DownBytesPerSecond)}    Up {SystemStats.Speed(_stats.UpBytesPerSecond)}";
    }

    // The usage column only shows once a usage address is set; without it the system column takes its place.
    void SyncUsage()
    {
        bool shown = _usage.IsConfigured || _usage.IsSample;
        _usageSection.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
        if (_usageSection.Parent is Grid columns && columns.Children.Count > 1)
        {
            var system = columns.Children[1];
            Grid.SetColumn(system, shown ? 2 : 0);
            Grid.SetColumnSpan(system, shown ? 1 : 3);
        }
        _usageRows.Children.Clear();
        if (!shown)
            return;
        if (_usage.Limits.Count == 0 || _usage.State == UsageState.SignInExpired)
        {
            var note = new TextBlock
            {
                Text = _usage.State == UsageState.SignInExpired ? "Sign-in expired" : _usage.State == UsageState.Failed ? "Could not check" : "Checking usage…",
                FontSize = 12,
            };
            note.SetResourceReference(TextBlock.ForegroundProperty, "Fg2");
            _usageRows.Children.Add(note);
            return;
        }
        foreach (var limit in _usage.Limits)
        {
            double percent = limit.ResetsAt is DateTime at && at <= DateTime.Now ? 0 : limit.Percent;
            var row = new BarRow(limit.Label);
            row.Set(percent, $"{Math.Round(percent)}%");
            row.ToolTip = UsageView.ResetText(limit.ResetsAt, _host.Settings.GetBool("clock24h"));
            _usageRows.Children.Add(row);
        }
    }

    void SyncNotifications()
    {
        _notificationRows.Children.Clear();
        var latest = _notifications.Items.OrderByDescending(i => i.Time).Take(ListedNotifications).ToList();
        foreach (var item in latest)
            _notificationRows.Children.Add(NotificationRow(item));
        _noNotifications.Visibility = latest.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (latest.Count == 0)
        {
            _noNotifications.Text = _notifications.Access == NotificationAccess.Denied
                ? "Notification access is off in Windows settings"
                : "No notifications";
        }
    }

    // One line of the notification list: the app's icon, the title and text, the app and when, and an x on hover.
    FrameworkElement NotificationRow(NotificationItem item)
    {
        var icon = Icons.AppTile(item.AppIcon, 30, Icons.Glyph(Icons.Info, 13));
        icon.VerticalAlignment = VerticalAlignment.Center;
        icon.Margin = new Thickness(0, 0, 10, 0);
        var title = new TextBlock { Text = string.IsNullOrWhiteSpace(item.Title) ? item.AppName : item.Title, FontSize = 12.5, FontWeight = FontWeights.Bold, TextTrimming = TextTrimming.CharacterEllipsis };
        title.SetResourceReference(TextBlock.ForegroundProperty, "Fg");
        var body = new TextBlock { Text = (item.Body ?? "").Replace('\n', ' '), FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis };
        body.SetResourceReference(TextBlock.ForegroundProperty, "Fg2");
        if (body.Text.Length == 0)
            body.Visibility = Visibility.Collapsed;
        var meta = new TextBlock { Text = $"{item.AppName} · {NotificationsView.Ago(item.Time)}", FontSize = 11, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(8, 1, 0, 0) };
        meta.SetResourceReference(TextBlock.ForegroundProperty, "Fg3");
        var dismiss = new Button { Style = (Style)Application.Current.FindResource("DismissButton"), Content = Icons.Glyph(Icons.Close, 9), ToolTip = "Dismiss", Opacity = 0, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        dismiss.Click += (_, e) =>
        {
            e.Handled = true;
            _notifications.Dismiss(item);
        };
        var right = new StackPanel { Orientation = Orientation.Horizontal, Children = { meta, dismiss } };
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { title, body } };
        var content = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(icon, Dock.Left);
        DockPanel.SetDock(right, Dock.Right);
        content.Children.Add(icon);
        content.Children.Add(right);
        content.Children.Add(texts);
        var row = new Button { Style = (Style)Application.Current.FindResource("CardButton"), Content = content, Padding = new Thickness(10, 7, 8, 7), Margin = new Thickness(0, 0, 0, 6), ToolTip = "Open" };
        row.Click += (_, _) =>
        {
            _notifications.Open(item);
            _host.Collapse();
        };
        row.MouseEnter += (_, _) => dismiss.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(120)));
        row.MouseLeave += (_, _) => dismiss.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(160)));
        return row;
    }

    // A labelled bar like notch-island's stats: name, a slim track filled to the level, the value. It turns orange
    // from 80% and red from 95%.
    sealed class BarRow : Grid
    {
        static readonly Brush WarningBrush = Icons.BrushOf("#ff9f0a");
        static readonly Brush CriticalBrush = Icons.BrushOf("#ff453a");
        readonly Border _track = new() { Height = 6, CornerRadius = new CornerRadius(3), VerticalAlignment = VerticalAlignment.Center };
        readonly Border _fill = new() { Height = 6, CornerRadius = new CornerRadius(3), HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
        readonly TextBlock _value = new() { FontSize = 12, FontWeight = FontWeights.Bold, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        double _percent;

        public BarRow(string name)
        {
            Margin = new Thickness(0, 0, 0, 7);
            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(62) });
            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(42) });
            var label = new TextBlock { Text = name, FontSize = 12, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            label.SetResourceReference(TextBlock.ForegroundProperty, "Fg");
            _track.SetResourceReference(Border.BackgroundProperty, "Track");
            _track.Child = _fill;
            _value.SetResourceReference(TextBlock.ForegroundProperty, "Fg");
            System.Windows.Documents.Typography.SetNumeralAlignment(_value, FontNumeralAlignment.Tabular);
            SetColumn(_track, 1);
            SetColumn(_value, 2);
            Children.Add(label);
            Children.Add(_track);
            Children.Add(_value);
            _track.SizeChanged += (_, _) => Paint();
        }

        public void Set(double percent, string value)
        {
            _percent = Math.Clamp(double.IsFinite(percent) ? percent : 0, 0, 100);
            _value.Text = value;
            if (_percent >= 95)
                _fill.Background = CriticalBrush;
            else if (_percent >= 80)
                _fill.Background = WarningBrush;
            else
                _fill.SetResourceReference(Border.BackgroundProperty, "Accent");
            Paint();
        }

        void Paint() => _fill.Width = Math.Round(_track.ActualWidth * _percent / 100);
    }
}
