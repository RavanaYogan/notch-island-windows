using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using NotchIsland.Core;
using NotchIsland.Services;

namespace NotchIsland.Views;

// The tab the notch opens to on hover, laid out like notch-island's home without its calendar: the time and date,
// the AI agent's sessions and usage beside the system's CPU, memory and network, and the two latest notifications
// below (click or swipe right to open one, swipe left to dismiss it).
public sealed class HomeView : Grid, IPanelView
{
    const int ListedNotifications = 2;
    const int ListedSessions = 4;

    readonly IIslandHost _host;
    readonly NotificationService _notifications;
    readonly UsageService _usage;
    readonly AgentSessions _agents;
    readonly SystemStats _stats = new();
    readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromSeconds(1.5) };

    readonly TextBlock _time = new() { FontSize = 30, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Bottom };
    readonly TextBlock _date = new() { FontSize = 14, Margin = new Thickness(12, 0, 0, 5), VerticalAlignment = VerticalAlignment.Bottom };
    readonly StackPanel _usageRows = new();
    readonly FrameworkElement _usageSection;
    readonly StackPanel _sessionRows = new();
    readonly FrameworkElement _sessionsSection;
    readonly StackPanel _leftColumn = new();
    readonly FrameworkElement _systemSection;
    // A thin upright line between the AI column and the system column.
    readonly Border _divider = new() { Width = 1, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 2, 0, 2) };
    readonly BarRow _cpu = new("CPU"), _memory = new("RAM");
    readonly TextBlock _network = new() { FontSize = 11.5, Margin = new Thickness(0, 2, 0, 0) };
    readonly StackPanel _notificationRows = new();
    readonly TextBlock _noNotifications = new() { Text = "No notifications", FontSize = 12, Margin = new Thickness(0, 2, 0, 2) };
    bool _active;

    public HomeView(IIslandHost host, NotificationService notifications, UsageService usage, AgentSessions agents)
    {
        _host = host;
        _notifications = notifications;
        _usage = usage;
        _agents = agents;

        _time.SetResourceReference(TextBlock.FontFamilyProperty, "DisplayFont");
        _time.SetResourceReference(TextBlock.ForegroundProperty, "Fg");
        _date.SetResourceReference(TextBlock.ForegroundProperty, "Fg2");
        System.Windows.Documents.Typography.SetNumeralAlignment(_time, FontNumeralAlignment.Tabular);
        var clock = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 12), Children = { _time, _date } };

        _sessionsSection = Section("AI SESSIONS", _sessionRows);
        _usageSection = Section("AI USAGE", _usageRows);
        _leftColumn.Children.Add(_sessionsSection);
        _leftColumn.Children.Add(_usageSection);
        _network.SetResourceReference(TextBlock.ForegroundProperty, "Fg2");
        _systemSection = Section("SYSTEM", new StackPanel { Children = { _cpu, _memory, _network } });
        var columns = new Grid();
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(20) });
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(_systemSection, 2);
        Grid.SetColumn(_divider, 1);
        _divider.SetResourceReference(Border.BackgroundProperty, "Separator");
        columns.Children.Add(_leftColumn);
        columns.Children.Add(_divider);
        columns.Children.Add(_systemSection);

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
        _agents.Changed += () => Dispatcher.BeginInvoke(SyncSessions);
        _notifications.Changed += () => Dispatcher.BeginInvoke(SyncNotifications);
        _host.Settings.Changed += key =>
        {
            if (key == "alertIcons")
                SyncNotifications();
        };
        _stats.Sample();
        SyncClock();
        SyncSessions();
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
            SyncSessions();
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
            // The session dots stop pulsing while Home is hidden.
            SyncSessions();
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

    // The left column holds the agent's sessions (where the agent is installed) and usage (once a usage address is
    // set); with neither, the system column takes the whole width.
    void SyncColumns()
    {
        bool sessions = _agents.IsAvailable;
        bool usage = _usage.IsConfigured || _usage.IsSample;
        _sessionsSection.Visibility = sessions ? Visibility.Visible : Visibility.Collapsed;
        _usageSection.Visibility = usage ? Visibility.Visible : Visibility.Collapsed;
        _usageSection.Margin = new Thickness(0, sessions ? 10 : 0, 0, 0);
        bool left = sessions || usage;
        _leftColumn.Visibility = left ? Visibility.Visible : Visibility.Collapsed;
        _divider.Visibility = _leftColumn.Visibility;
        Grid.SetColumn(_systemSection, left ? 2 : 0);
        Grid.SetColumnSpan(_systemSection, left ? 1 : 3);
    }

    // A dot in the session's colour (blue and pulsing while it works, orange when it needs you, green when idle),
    // its name and what it is doing.
    void SyncSessions()
    {
        SyncColumns();
        _sessionRows.Children.Clear();
        if (!_agents.IsAvailable)
            return;
        if (_agents.Sessions.Count == 0)
        {
            var none = new TextBlock { Text = "No AI sessions", FontSize = 12 };
            none.SetResourceReference(TextBlock.ForegroundProperty, "Fg2");
            _sessionRows.Children.Add(none);
            return;
        }
        foreach (var session in _agents.Sessions.Take(ListedSessions))
        {
            var dot = AgentDot.Of(session.State, 8, pulse: _active);
            dot.Margin = new Thickness(0, 0, 8, 0);
            var name = new TextBlock { Text = session.Name, FontSize = 12, FontWeight = FontWeights.Bold, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            name.SetResourceReference(TextBlock.ForegroundProperty, "Fg");
            var status = new TextBlock { Text = session.Label, FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0), MaxWidth = 110, TextTrimming = TextTrimming.CharacterEllipsis };
            status.SetResourceReference(TextBlock.ForegroundProperty, "Fg2");
            var row = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 0, 6) };
            DockPanel.SetDock(dot, Dock.Left);
            DockPanel.SetDock(status, Dock.Right);
            row.Children.Add(dot);
            row.Children.Add(status);
            row.Children.Add(name);
            _sessionRows.Children.Add(row);
        }
    }

    // Usage rings side by side: each limit's arc filling clockwise from the top with its percentage in the middle, and
    // under it the limit's name and when it renews: the time for the session, the date for the weekly limit.
    void SyncUsage()
    {
        bool shown = _usage.IsConfigured || _usage.IsSample;
        SyncColumns();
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
        var gauges = new System.Windows.Controls.Primitives.UniformGrid { Rows = 1, Columns = _usage.Limits.Count, Margin = new Thickness(0, 2, 0, 4) };
        foreach (var limit in _usage.Limits)
        {
            double percent = limit.ResetsAt is DateTime at && at <= DateTime.Now ? 0 : limit.Percent;
            gauges.Children.Add(new UsageGauge(limit.Label, percent, RenewText(limit)));
        }
        _usageRows.Children.Add(gauges);
    }

    // When a limit renews, without the word reset: the session shows its time, the weekly limit its date.
    string RenewText(UsageLimit limit)
    {
        if (limit.ResetsAt is not DateTime at || at <= DateTime.Now)
            return "";
        if (limit.Label == "Weekly")
            return at.ToString("d MMM", CultureInfo.InvariantCulture);
        return at.ToString(_host.Settings.GetBool("clock24h") ? "HH:mm" : "h:mm tt", CultureInfo.InvariantCulture);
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
        if (!_host.Settings.GetBool("alertIcons"))
            icon.Visibility = Visibility.Collapsed;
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
        var row = new Button { Style = (Style)Application.Current.FindResource("CardButton"), Content = content, Padding = new Thickness(10, 7, 8, 7), ToolTip = "Open" };
        void Open()
        {
            _notifications.Open(item);
            _host.Collapse();
        }
        row.Click += (_, _) => Open();
        row.MouseEnter += (_, _) => dismiss.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(120)));
        row.MouseLeave += (_, _) => dismiss.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(160)));
        var swipeable = Swipe.Wrap(row, Open, () => _notifications.Dismiss(item));
        swipeable.Margin = new Thickness(0, 0, 0, 6);
        return swipeable;
    }

    // A usage ring: a faint track with the level's arc over it from the top, clockwise, the percentage in the middle.
    sealed class UsageGauge : StackPanel
    {
        const double Diameter = 64, Stroke = 6;

        public UsageGauge(string name, double percent, string note)
        {
            percent = Math.Clamp(double.IsFinite(percent) ? percent : 0, 0, 100);
            HorizontalAlignment = HorizontalAlignment.Center;
            double radius = (Diameter - Stroke) / 2, center = Diameter / 2;
            var track = new Ellipse { Width = Diameter - Stroke, Height = Diameter - Stroke, StrokeThickness = Stroke, Margin = new Thickness(Stroke / 2) };
            track.SetResourceReference(Shape.StrokeProperty, "Track");
            var arc = new Path
            {
                Stroke = LevelBar.PercentBrush((int)percent),
                StrokeThickness = Stroke,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
            };
            if (percent >= 99.9)
                arc.Data = new EllipseGeometry(new Point(center, center), radius, radius);
            else if (percent > 0)
            {
                double angle = percent / 100 * 2 * Math.PI;
                var end = new Point(center + radius * Math.Sin(angle), center - radius * Math.Cos(angle));
                var figure = new PathFigure { StartPoint = new Point(center, center - radius) };
                figure.Segments.Add(new ArcSegment(end, new Size(radius, radius), 0, angle > Math.PI, SweepDirection.Clockwise, true));
                arc.Data = new PathGeometry(new[] { figure });
            }
            var value = new TextBlock { Text = $"{Math.Round(percent)}%", FontSize = 13, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            value.SetResourceReference(TextBlock.ForegroundProperty, "Fg");
            Children.Add(new Grid { Width = Diameter, Height = Diameter, Children = { track, arc, value } });
            var label = new TextBlock { Text = name, FontSize = 12, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 3, 0, 0) };
            label.SetResourceReference(TextBlock.ForegroundProperty, "Fg");
            Children.Add(label);
            if (note.Length > 0)
            {
                var when = new TextBlock { Text = note, FontSize = 10.5, HorizontalAlignment = HorizontalAlignment.Center };
                when.SetResourceReference(TextBlock.ForegroundProperty, "Fg3");
                Children.Add(when);
            }
        }
    }

    // A labelled bar like notch-island's stats: name, a slim track filled to the level, the value, and an optional
    // note under the bar (when a usage limit resets). Green, then yellow, orange and red as it fills (LevelBar.PercentBrush).
    sealed class BarRow : Grid
    {
        readonly Border _track = new() { Height = 6, CornerRadius = new CornerRadius(3), VerticalAlignment = VerticalAlignment.Center };
        readonly Border _fill = new() { Height = 6, CornerRadius = new CornerRadius(3), HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
        readonly TextBlock _value = new() { FontSize = 12, FontWeight = FontWeights.Bold, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        readonly TextBlock _note = new() { FontSize = 10.5, Margin = new Thickness(0, 2, 0, 0), Visibility = Visibility.Collapsed, TextTrimming = TextTrimming.CharacterEllipsis };
        double _percent;

        public BarRow(string name)
        {
            Margin = new Thickness(0, 0, 0, 7);
            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(62) });
            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(42) });
            RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var label = new TextBlock { Text = name, FontSize = 12, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            label.SetResourceReference(TextBlock.ForegroundProperty, "Fg");
            _track.SetResourceReference(Border.BackgroundProperty, "Track");
            _track.Child = _fill;
            _value.SetResourceReference(TextBlock.ForegroundProperty, "Fg");
            System.Windows.Documents.Typography.SetNumeralAlignment(_value, FontNumeralAlignment.Tabular);
            SetColumn(_track, 1);
            SetColumn(_value, 2);
            _note.SetResourceReference(TextBlock.ForegroundProperty, "Fg3");
            SetColumn(_note, 1);
            SetColumnSpan(_note, 2);
            SetRow(_note, 1);
            Children.Add(label);
            Children.Add(_track);
            Children.Add(_value);
            Children.Add(_note);
            _track.SizeChanged += (_, _) => Paint();
        }

        public void Set(double percent, string value)
        {
            _percent = Math.Clamp(double.IsFinite(percent) ? percent : 0, 0, 100);
            _value.Text = value;
            _fill.Background = LevelBar.PercentBrush((int)_percent);
            Paint();
        }

        public void SetNote(string text)
        {
            _note.Text = text;
            _note.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
        }

        void Paint() => _fill.Width = Math.Round(_track.ActualWidth * _percent / 100);
    }
}
