using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using NotchIsland.Core;

namespace NotchIsland.Views;

// A month calendar in the GNOME look: round filled day cells, today in the accent colour, a month label between
// two round pager buttons, and the days of the neighbouring months dimmed.
public sealed class CalendarView : Border
{
    const double Cell = 32;
    const double CellGap = 4;

    readonly TextBlock _monthLabel;
    readonly UniformGrid _days;
    readonly UniformGrid _headings;
    DateTime _month;

    public CalendarView()
    {
        Padding = new Thickness(0, 0, 0, 0);
        var root = new StackPanel();

        var nav = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        nav.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        nav.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        nav.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var previous = PagerButton(Icons.ChevronLeft, -1);
        var next = PagerButton(Icons.ChevronRight, 1);
        _monthLabel = new TextBlock { FontSize = 14, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        _monthLabel.SetResourceReference(TextBlock.ForegroundProperty, "Fg");
        var monthPill = new Border
        {
            CornerRadius = new CornerRadius(16),
            Height = Cell,
            Margin = new Thickness(CellGap * 2, 0, CellGap * 2, 0),
            Child = _monthLabel,
        };
        monthPill.SetResourceReference(Border.BackgroundProperty, "CalFill");
        Grid.SetColumn(previous, 0);
        Grid.SetColumn(monthPill, 1);
        Grid.SetColumn(next, 2);
        nav.Children.Add(previous);
        nav.Children.Add(monthPill);
        nav.Children.Add(next);
        root.Children.Add(nav);

        _headings = new UniformGrid { Columns = 7, Rows = 1, Margin = new Thickness(0, 0, 0, 2) };
        root.Children.Add(_headings);
        _days = new UniformGrid { Columns = 7, Rows = 6 };
        root.Children.Add(_days);
        Child = root;
        Width = 7 * (Cell + CellGap);
        SetDate(DateTime.Today);
    }

    Button PagerButton(string glyph, int monthDelta)
    {
        var button = new Button
        {
            Style = (Style)Application.Current.FindResource("CalendarCell"),
            Width = Cell,
            Height = Cell,
            Margin = new Thickness(CellGap / 2, 0, CellGap / 2, 0),
            Content = Icons.Glyph(glyph, 12),
        };
        button.Click += (_, _) =>
        {
            _month = _month.AddMonths(monthDelta);
            Build();
        };
        return button;
    }

    public void SetDate(DateTime date)
    {
        _month = new DateTime(date.Year, date.Month, 1);
        Build();
    }

    void Build()
    {
        var culture = CultureInfo.CurrentCulture;
        var today = DateTime.Today;
        _monthLabel.Text = _month.Year == today.Year
            ? culture.DateTimeFormat.GetMonthName(_month.Month)
            : $"{culture.DateTimeFormat.GetMonthName(_month.Month)} {_month.Year}";

        var firstDay = culture.DateTimeFormat.FirstDayOfWeek;
        _headings.Children.Clear();
        for (int i = 0; i < 7; i++)
        {
            var day = (DayOfWeek)(((int)firstDay + i) % 7);
            var heading = new TextBlock
            {
                Text = culture.DateTimeFormat.GetShortestDayName(day).Substring(0, 1).ToUpper(culture),
                FontSize = 11,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 2, 0, 4),
            };
            heading.SetResourceReference(TextBlock.ForegroundProperty, "Fg3");
            _headings.Children.Add(heading);
        }

        int offset = ((int)_month.DayOfWeek - (int)firstDay + 7) % 7;
        var start = _month.AddDays(-offset);
        _days.Children.Clear();
        for (int i = 0; i < 42; i++)
        {
            var date = start.AddDays(i);
            bool isToday = date == today;
            bool isOther = date.Month != _month.Month;
            var cell = new Button
            {
                Style = (Style)Application.Current.FindResource("CalendarCell"),
                Width = Cell,
                Height = Cell,
                Margin = new Thickness(CellGap / 2),
                Content = new TextBlock
                {
                    Text = date.Day.ToString("00"),
                    FontSize = 12,
                    FontWeight = isToday ? FontWeights.Bold : FontWeights.Normal,
                },
                Tag = isToday ? "today" : isOther ? "other" : null,
            };
            _days.Children.Add(cell);
        }
    }
}
