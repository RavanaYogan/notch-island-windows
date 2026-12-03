using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using NotchIsland.Core;

namespace NotchIsland.Views;

// A one-week calendar: the month above, seven days in a row, today in the accent. The arrows page a week at a
// time; clicking the month comes back to this week. Small on purpose, it never takes over the panel.
public sealed class CalendarStripView : Grid, IPanelView
{
    const double CellSize = 34;

    readonly TextBlock _month = new() { FontSize = 14, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center };
    readonly Button _monthButton;
    readonly UniformGrid _days = new() { Columns = 7, Rows = 1 };
    readonly TranslateTransform _daysShift = new();
    DateTime _weekStart;

    public CalendarStripView()
    {
        _monthButton = new Button { Style = (Style)Application.Current.FindResource("BareButton"), Content = _month, Cursor = System.Windows.Input.Cursors.Hand, ToolTip = "This week" };
        _monthButton.Click += (_, _) => Show(StartOfWeek(DateTime.Today), 0);
        var previous = Pager(Icons.ChevronLeft, "Previous week", -1);
        var next = Pager(Icons.ChevronRight, "Next week", 1);
        var header = new DockPanel { LastChildFill = true, Margin = new Thickness(4, 0, 0, 8) };
        var pagers = new StackPanel { Orientation = Orientation.Horizontal };
        pagers.Children.Add(previous);
        pagers.Children.Add(next);
        next.Margin = new Thickness(6, 0, 0, 0);
        DockPanel.SetDock(pagers, Dock.Right);
        header.Children.Add(pagers);
        _monthButton.HorizontalAlignment = HorizontalAlignment.Left;
        header.Children.Add(_monthButton);

        _days.RenderTransform = _daysShift;
        var stack = new StackPanel { Margin = new Thickness(0, 4, 0, 2) };
        stack.Children.Add(header);
        stack.Children.Add(_days);
        Children.Add(stack);
        Show(StartOfWeek(DateTime.Today), 0);
    }

    public double? PreferredWidth => null;

    // Coming on screen always lands on the current week, so the strip is never stale after a day change.
    public void SetActive(bool onScreen)
    {
        if (onScreen)
            Show(StartOfWeek(DateTime.Today), 0);
    }

    Button Pager(string glyph, string tip, int weeks)
    {
        var button = new Button
        {
            Style = (Style)Application.Current.FindResource("CalendarCell"),
            Width = 26,
            Height = 26,
            Content = Icons.Glyph(glyph, 10),
            ToolTip = tip,
            Cursor = System.Windows.Input.Cursors.Hand,
        };
        button.Click += (_, _) => Show(_weekStart.AddDays(7 * weeks), weeks);
        return button;
    }

    static DateTime StartOfWeek(DateTime day)
    {
        var first = CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek;
        int offset = ((int)day.DayOfWeek - (int)first + 7) % 7;
        return day.Date.AddDays(-offset);
    }

    void Show(DateTime weekStart, int direction)
    {
        _weekStart = weekStart;
        var today = DateTime.Today;
        var middle = weekStart.AddDays(3);
        _month.Text = middle.ToString("MMMM yyyy");
        _days.Children.Clear();
        for (int i = 0; i < 7; i++)
        {
            var day = weekStart.AddDays(i);
            bool isToday = day == today;
            var name = new TextBlock
            {
                Text = day.ToString("ddd").Substring(0, 1).ToUpperInvariant(),
                FontSize = 11,
                FontWeight = FontWeights.Bold,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 4),
            };
            name.SetResourceReference(TextBlock.ForegroundProperty, isToday ? "Accent" : "Fg3");
            var cell = new Button
            {
                Style = (Style)Application.Current.FindResource("CalendarCell"),
                Width = CellSize,
                Height = CellSize,
                Tag = isToday ? "today" : day.Month != middle.Month ? "other" : null,
                Content = new TextBlock { Text = day.Day.ToString(), FontSize = 13, FontWeight = FontWeights.Bold },
                ToolTip = day.ToString("dddd, d MMMM"),
            };
            var column = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
            column.Children.Add(name);
            column.Children.Add(cell);
            _days.Children.Add(column);
        }
        if (direction != 0)
        {
            var ease = new QuadraticEase { EasingMode = EasingMode.EaseOut };
            _daysShift.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(24 * direction, 0, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease });
            _days.BeginAnimation(OpacityProperty, new DoubleAnimation(0.2, 1, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease });
        }
    }
}
