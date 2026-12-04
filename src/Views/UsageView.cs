using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using NotchIsland.Core;
using NotchIsland.Services;

namespace NotchIsland.Views;

// AI plan usage, laid out like notch-island's AI USAGE section: a row per limit (session, week) with a slim bar
// filled to how much is used and the percentage, with the date and time it resets under the bar. The bar turns
// orange from 80% and red from 95%.
public sealed class UsageView : Grid, IPanelView
{
    const double BarWidth = 260;
    const double WarningPercent = 80;
    const double CriticalPercent = 95;
    static readonly Brush WarningBrush = Icons.BrushOf("#ff9f0a");
    static readonly Brush CriticalBrush = Icons.BrushOf("#ff453a");

    readonly UsageService _usage;
    readonly NotchSettings _settings;
    readonly TextBlock _plan = new() { FontSize = 11, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center };
    readonly Border _planChip;
    readonly TextBlock _updated = new() { FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
    readonly StackPanel _rows = new();
    readonly TextBlock _message = new() { FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 4, 2, 6) };
    bool _active;

    public UsageView(UsageService usage, NotchSettings settings)
    {
        _usage = usage;
        _settings = settings;
        var title = new TextBlock { Text = "AI USAGE", Style = (Style)Application.Current.FindResource("SectionTitle"), VerticalAlignment = VerticalAlignment.Center };
        _planChip = new Border { CornerRadius = new CornerRadius(7), Padding = new Thickness(6, 1, 6, 1), Margin = new Thickness(8, 3, 0, 0), Child = _plan, VerticalAlignment = VerticalAlignment.Center };
        _planChip.SetResourceReference(Border.BackgroundProperty, "Fill2");
        _plan.SetResourceReference(TextBlock.ForegroundProperty, "Fg2");
        _updated.SetResourceReference(TextBlock.ForegroundProperty, "Fg3");
        var refresh = new Button { Style = (Style)Application.Current.FindResource("DismissButton"), Content = Icons.Glyph(Icons.Reset, 11), ToolTip = "Check now" };
        refresh.Click += async (_, _) => await _usage.RefreshAsync();

        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        right.Children.Add(_updated);
        right.Children.Add(refresh);
        var header = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 0, 0, 10) };
        DockPanel.SetDock(right, Dock.Right);
        header.Children.Add(title);
        header.Children.Add(_planChip);
        header.Children.Add(right);

        _message.SetResourceReference(TextBlock.ForegroundProperty, "Fg2");
        var stack = new StackPanel { Margin = new Thickness(0, 2, 0, 4) };
        stack.Children.Add(header);
        stack.Children.Add(_rows);
        stack.Children.Add(_message);
        Children.Add(stack);

        _usage.Changed += () => Sync(animate: false);
        Sync(animate: false);
    }

    public double? PreferredWidth => null;

    public void SetActive(bool onScreen)
    {
        bool cameOn = onScreen && !_active;
        _active = onScreen;
        if (cameOn)
        {
            Sync(animate: !_usage.IsSample);
            _usage.RefreshIfStale();
        }
    }

    void Sync(bool animate)
    {
        _plan.Text = string.IsNullOrEmpty(_usage.Plan) ? "" : CultureInfo.CurrentCulture.TextInfo.ToTitleCase(_usage.Plan);
        _planChip.Visibility = _plan.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _updated.Text = _usage.UpdatedAt is DateTime at ? $"Updated {NotificationsView.Ago(at)}".Replace("Updated now", "Updated just now") : "";

        bool ready = _usage.Limits.Count > 0 && _usage.State != UsageState.SignInExpired;
        _rows.Children.Clear();
        if (ready)
        {
            foreach (var limit in _usage.Limits)
                _rows.Children.Add(Row(limit, animate));
        }
        _message.Visibility = ready && _usage.State != UsageState.Failed ? Visibility.Collapsed : Visibility.Visible;
        _message.Text = _usage.State switch
        {
            UsageState.SignInExpired => "Sign-in expired. Open the app this sign-in belongs to and it renews on its own.",
            UsageState.Failed when ready => "Could not check just now; showing the last reading.",
            UsageState.Failed => "Usage could not be checked right now.",
            UsageState.NotConfigured => "Usage is not set up.",
            UsageState.Loading => "Checking usage…",
            _ => "No usage reading yet",
        };
    }

    // Name, bar, percentage, reset time: one line, the way the GNOME version lists them.
    FrameworkElement Row(UsageLimit limit, bool animate)
    {
        double percent = CurrentPercent(limit);
        var name = new TextBlock { Text = limit.Label, FontSize = 12.5, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        name.SetResourceReference(TextBlock.ForegroundProperty, "Fg");

        var fill = new Border { Height = 6, CornerRadius = new CornerRadius(3), HorizontalAlignment = HorizontalAlignment.Left };
        if (percent >= CriticalPercent)
            fill.Background = CriticalBrush;
        else if (percent >= WarningPercent)
            fill.Background = WarningBrush;
        else
            fill.SetResourceReference(Border.BackgroundProperty, "Accent");
        double width = BarWidth * Math.Clamp(percent, 0, 100) / 100;
        if (animate)
            fill.BeginAnimation(WidthProperty, new DoubleAnimation(0, width, TimeSpan.FromMilliseconds(700)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        else
            fill.Width = width;
        var track = new Border { Width = BarWidth, Height = 6, CornerRadius = new CornerRadius(3), Child = fill, VerticalAlignment = VerticalAlignment.Center };
        track.SetResourceReference(Border.BackgroundProperty, "Track");

        var value = new TextBlock { Text = $"{Math.Round(percent)}%", FontSize = 12.5, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Right };
        System.Windows.Documents.Typography.SetNumeralAlignment(value, FontNumeralAlignment.Tabular);
        value.SetResourceReference(TextBlock.ForegroundProperty, "Fg");
        string resetText = ResetText(limit.ResetsAt, _settings.GetBool("clock24h"));
        var resets = new TextBlock { Text = resetText, FontSize = 11, Margin = new Thickness(0, 3, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
        resets.SetResourceReference(TextBlock.ForegroundProperty, "Fg2");
        if (resetText.Length == 0)
            resets.Visibility = Visibility.Collapsed;

        var row = new Grid { Margin = new Thickness(2, 0, 0, 10) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(68) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(48) });
        row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetColumn(track, 1);
        Grid.SetColumn(value, 2);
        Grid.SetColumn(resets, 1);
        Grid.SetColumnSpan(resets, 2);
        Grid.SetRow(resets, 1);
        row.Children.Add(name);
        row.Children.Add(track);
        row.Children.Add(value);
        row.Children.Add(resets);
        return row;
    }

    // A window whose reset time has passed is empty again, whatever the last reading said.
    static double CurrentPercent(UsageLimit limit) =>
        limit.ResetsAt is DateTime at && at <= DateTime.Now ? 0 : limit.Percent;

    // When a limit resets, as its date and time in the notch's clock format: "05 Dec, 2:30 PM" or "05 Dec, 14:30".
    // Nothing once that time has passed.
    public static string ResetText(DateTime? resetsAt, bool clock24h)
    {
        if (resetsAt is not DateTime at || at <= DateTime.Now)
            return "";
        return at.ToString("dd MMM", CultureInfo.InvariantCulture) + ", " + at.ToString(clock24h ? "HH:mm" : "h:mm tt", CultureInfo.InvariantCulture);
    }
}
