using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using NotchIsland.Core;
using NotchIsland.Services;

namespace NotchIsland.Views;

// The open notch's home: the month calendar, system stats, Bluetooth devices, transfers and the latest
// notifications.
public sealed class HomeView : StackPanel
{
    const int MaxListedNotifications = 3;
    const double BarWidth = 140;
    const double TransferBarWidth = 80;

    readonly IIslandHost _host;
    readonly NotificationFeed _feed;
    readonly CalendarView _calendar = new();
    readonly SystemStats _stats = new();
    readonly (DockPanel Row, LevelBar Bar, TextBlock Value) _cpu, _memory, _battery;
    readonly TextBlock _batteryTime;
    readonly TextBlock _network;
    readonly StackPanel _devices = new() { Visibility = Visibility.Collapsed };
    readonly Border _transfersSeparator;
    readonly TextBlock _transfersTitle;
    readonly StackPanel _transfers = new() { Visibility = Visibility.Collapsed };
    readonly StackPanel _notifications = new();
    readonly Button _clearButton;

    public HomeView(IIslandHost host, NotificationFeed feed)
    {
        _host = host;
        _feed = feed;

        var body = new DockPanel { LastChildFill = true };
        _calendar.Margin = new Thickness(0, 0, 22, 0);
        DockPanel.SetDock(_calendar, Dock.Left);
        body.Children.Add(_calendar);

        var side = new StackPanel { MinWidth = 280 };
        side.Children.Add(Title("SYSTEM"));
        _cpu = BarRow(side, "CPU");
        _memory = BarRow(side, "RAM");
        _battery = BarRow(side, "BAT");
        _batteryTime = new TextBlock { FontSize = 11.33, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(9, 0, 0, 0) };
        _batteryTime.SetResourceReference(TextBlock.ForegroundProperty, "Fg3");
        _battery.Row.Children.Add(_batteryTime);
        _battery.Row.Visibility = Visibility.Collapsed;
        _network = new TextBlock { FontSize = 12, Margin = new Thickness(0, 0, 0, 7), Text = "Down 0 B/s    Up 0 B/s" };
        _network.SetResourceReference(TextBlock.ForegroundProperty, "Fg2");
        side.Children.Add(_network);
        side.Children.Add(_devices);
        _transfersSeparator = Separator();
        _transfersSeparator.Visibility = Visibility.Collapsed;
        side.Children.Add(_transfersSeparator);
        _transfersTitle = Title("TRANSFERS");
        _transfersTitle.Visibility = Visibility.Collapsed;
        side.Children.Add(_transfersTitle);
        side.Children.Add(_transfers);
        body.Children.Add(side);
        Children.Add(body);

        var notificationsHeader = new DockPanel { Margin = new Thickness(0, 12, 0, 6) };
        _clearButton = new Button { Style = (Style)Application.Current.FindResource("TextButton"), Content = "Clear", Visibility = Visibility.Collapsed };
        _clearButton.Click += (_, _) => _feed.ClearAll();
        DockPanel.SetDock(_clearButton, Dock.Right);
        notificationsHeader.Children.Add(_clearButton);
        var notificationsTitle = Title("NOTIFICATIONS");
        notificationsTitle.Margin = new Thickness(0);
        notificationsTitle.VerticalAlignment = VerticalAlignment.Center;
        notificationsHeader.Children.Add(notificationsTitle);
        Children.Add(notificationsHeader);
        Children.Add(_notifications);
        SetNotifications(feed.Items);
    }

    static TextBlock Title(string text) => new()
    {
        Text = text,
        Style = (Style)Application.Current.FindResource("SectionTitle"),
        Margin = new Thickness(0, 0, 0, 7),
    };

    static Border Separator()
    {
        var line = new Border { Height = 1, Margin = new Thickness(0, 8, 0, 4) };
        line.SetResourceReference(Border.BackgroundProperty, "Separator");
        return line;
    }

    static (DockPanel, LevelBar, TextBlock) BarRow(Panel parent, string name)
    {
        var row = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 0, 0, 7) };
        var label = new TextBlock { Text = name, MinWidth = 36, FontSize = 12, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 9, 0) };
        label.SetResourceReference(TextBlock.ForegroundProperty, "Fg2");
        var bar = new LevelBar(BarWidth) { Margin = new Thickness(0, 0, 9, 0) };
        var value = new TextBlock { FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        Typography.SetNumeralAlignment(value, FontNumeralAlignment.Tabular);
        row.Children.Add(label);
        row.Children.Add(bar);
        row.Children.Add(value);
        parent.Children.Add(row);
        return (row, bar, value);
    }

    // Called when the notch opens: the calendar goes back to this month.
    public void OnOpened() => _calendar.SetDate(DateTime.Today);

    public void UpdateStats()
    {
        try
        {
            var sample = _stats.Sample();
            SetBar(_cpu, sample.CpuPercent);
            SetBar(_memory, sample.MemoryPercent);
            _network.Text = $"Down {SystemStats.RateText(sample.DownBytesPerSecond)}    Up {SystemStats.RateText(sample.UpBytesPerSecond)}";
        }
        catch (Exception e)
        {
            Log.Warn($"reading system stats failed: {e.Message}");
        }
    }

    static void SetBar((DockPanel Row, LevelBar Bar, TextBlock Value) bar, int percent)
    {
        bar.Bar.SetFillBrush(LevelBar.PercentBrush(percent));
        bar.Bar.SetLevel(percent / 100.0);
        bar.Value.Text = $"{percent}%";
    }

    public void SetBattery(BatteryReading reading)
    {
        _battery.Row.Visibility = reading == null ? Visibility.Collapsed : Visibility.Visible;
        if (reading == null)
            return;
        bool isLow = !reading.IsPluggedIn && reading.Percent <= 20;
        _battery.Bar.SetFillBrush(reading.IsPluggedIn ? StateColors.Idle : isLow ? StateColors.Critical : null);
        _battery.Bar.SetLevel(reading.Percent / 100.0);
        _battery.Value.Text = $"{reading.Percent}%";
        _batteryTime.Text = BatteryTimeText(reading);
    }

    public static string DurationText(double seconds)
    {
        int totalMinutes = Math.Max((int)Math.Round(seconds / 60), 1);
        int hours = totalMinutes / 60;
        return hours > 0 ? $"{hours}h {totalMinutes % 60}m" : $"{totalMinutes}m";
    }

    static string BatteryTimeText(BatteryReading reading)
    {
        if (reading.IsFull)
            return "charged";
        if (reading.IsCharging)
            return reading.SecondsToFull > 0 ? $"full in {DurationText(reading.SecondsToFull)}" : "charging";
        if (reading.IsPluggedIn)
            return "plugged in";
        return reading.SecondsToEmpty > 0 ? $"{DurationText(reading.SecondsToEmpty)} left" : "";
    }

    public void SetBluetoothDevices(IReadOnlyList<BluetoothDevice> devices)
    {
        _devices.Children.Clear();
        _devices.Visibility = devices.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var device in devices)
            _devices.Children.Add(DeviceRow(device.Glyph, device.Name, null, device.Battery is int battery ? $"{battery}%" : "connected"));
    }

    public void SetTransfers(IReadOnlyList<TransferInfo> transfers)
    {
        _transfers.Children.Clear();
        foreach (var transfer in transfers)
            _transfers.Children.Add(DeviceRow(Icons.Download, transfer.Name, transfer.Progress, transfer.Detail));
        var visibility = transfers.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _transfersSeparator.Visibility = visibility;
        _transfersTitle.Visibility = visibility;
        _transfers.Visibility = visibility;
    }

    static FrameworkElement DeviceRow(string glyph, string name, double? progress, string value)
    {
        var row = new DockPanel { Margin = new Thickness(0, 0, 0, 5) };
        var icon = Icons.Glyph(glyph, 14);
        icon.SetResourceReference(TextBlock.ForegroundProperty, "Fg2");
        icon.Margin = new Thickness(0, 0, 9, 0);
        DockPanel.SetDock(icon, Dock.Left);
        row.Children.Add(icon);
        var valueText = new TextBlock { Text = value, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(9, 0, 0, 0) };
        Typography.SetNumeralAlignment(valueText, FontNumeralAlignment.Tabular);
        DockPanel.SetDock(valueText, Dock.Right);
        row.Children.Add(valueText);
        if (progress is double fraction)
        {
            var bar = new LevelBar(TransferBarWidth) { Margin = new Thickness(9, 0, 0, 0) };
            bar.SetLevel(fraction);
            DockPanel.SetDock(bar, Dock.Right);
            row.Children.Add(bar);
        }
        row.Children.Add(new TextBlock { Text = name, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
        return row;
    }

    public void SetNotifications(IReadOnlyList<NotificationItem> items)
    {
        _clearButton.Visibility = items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _notifications.Children.Clear();
        if (items.Count == 0)
            _notifications.Children.Add(Empty("No notifications"));
        foreach (var item in items.Take(MaxListedNotifications))
            _notifications.Children.Add(NotificationRow.Create(item, _feed, _host));
        int hidden = items.Count - MaxListedNotifications;
        if (hidden > 0)
            _notifications.Children.Add(Empty($"+{hidden} more, the bell shows them all"));
    }

    static TextBlock Empty(string text)
    {
        var block = new TextBlock { Text = text, FontSize = 12, Margin = new Thickness(0, 2, 0, 2) };
        block.SetResourceReference(TextBlock.ForegroundProperty, "Fg2");
        return block;
    }
}
