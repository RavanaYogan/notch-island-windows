using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using NotchIsland.Core;
using NotchIsland.Services;
using NotchIsland.Views.Live;

namespace NotchIsland.Views;

// AI plan usage: a ring per limit (session, week) filled to how much is used, with when it resets.
public sealed class UsageView : Grid, IPanelView
{
    readonly UsageService _usage;
    readonly TextBlock _plan = new() { FontSize = 11.5, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center };
    readonly Border _planChip;
    readonly TextBlock _updated = new() { FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
    readonly UniformGrid _cards = new() { Rows = 1 };
    readonly TextBlock _message = new() { FontSize = 13, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Margin = new Thickness(10, 18, 10, 22) };
    bool _active;

    public UsageView(UsageService usage)
    {
        _usage = usage;
        var title = new TextBlock { Text = "Plan usage", FontSize = 14, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center };
        _planChip = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(7, 2, 7, 2), Margin = new Thickness(8, 0, 0, 0), Child = _plan, VerticalAlignment = VerticalAlignment.Center };
        _planChip.SetResourceReference(Border.BackgroundProperty, "Fill2");
        _plan.SetResourceReference(TextBlock.ForegroundProperty, "Fg2");
        _updated.SetResourceReference(TextBlock.ForegroundProperty, "Fg2");
        var refresh = new Button { Style = (Style)Application.Current.FindResource("DismissButton"), Content = Icons.Glyph(Icons.Reset, 11), ToolTip = "Check now" };
        refresh.Click += async (_, _) => await _usage.RefreshAsync();

        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        right.Children.Add(_updated);
        right.Children.Add(refresh);
        var header = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 0, 0, 12) };
        DockPanel.SetDock(right, Dock.Right);
        header.Children.Add(title);
        header.Children.Add(_planChip);
        header.Children.Add(right);

        _message.SetResourceReference(TextBlock.ForegroundProperty, "Fg2");
        var stack = new StackPanel { Margin = new Thickness(0, 2, 0, 2) };
        stack.Children.Add(header);
        stack.Children.Add(_cards);
        stack.Children.Add(_message);
        Children.Add(stack);

        _usage.Changed += () => Sync(animate: false);
        Sync(animate: false);
    }

    public double? PreferredWidth => null;

    public void SetActive(bool onScreen)
    {
        _active = onScreen;
        if (onScreen)
        {
            Sync(animate: true);
            _usage.RefreshIfStale();
        }
    }

    void Sync(bool animate)
    {
        _plan.Text = string.IsNullOrEmpty(_usage.Plan) ? "" : CultureInfo.CurrentCulture.TextInfo.ToTitleCase(_usage.Plan);
        _planChip.Visibility = _plan.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _updated.Text = _usage.UpdatedAt is DateTime at ? $"Updated {NotificationsView.Ago(at)}".Replace("Updated now", "Updated just now") : "";

        bool ready = _usage.State == UsageState.Ready || (_usage.Limits.Count > 0 && _usage.State != UsageState.SignInExpired);
        _cards.Children.Clear();
        if (ready)
        {
            for (int i = 0; i < _usage.Limits.Count; i++)
            {
                var card = Card(_usage.Limits[i], animate);
                // Gaps only between cards, so the outer edges line up with the header.
                card.Margin = new Thickness(i == 0 ? 0 : 4, 0, i == _usage.Limits.Count - 1 ? 0 : 4, 0);
                _cards.Children.Add(card);
            }
        }
        _cards.Visibility = ready ? Visibility.Visible : Visibility.Collapsed;
        _message.Visibility = ready ? Visibility.Collapsed : Visibility.Visible;
        _message.Text = _usage.State switch
        {
            UsageState.SignInExpired => "Sign-in expired. Open the app this sign-in belongs to and it renews on its own.",
            UsageState.Failed => "Usage could not be checked right now.",
            UsageState.NotConfigured => "Usage is not set up.",
            _ => "Checking usage…",
        };
    }

    static FrameworkElement Card(UsageLimit limit, bool animate)
    {
        double used = Math.Clamp(limit.Percent / 100, 0, 1);
        var accent = (Application.Current.Resources["Accent"] as SolidColorBrush)?.Color ?? Color.FromRgb(0x0a, 0x84, 0xff);
        var ring = new RingGauge
        {
            Width = 66,
            Height = 66,
            Thickness = 6,
            RingColor = used >= 0.9 ? Color.FromRgb(0xff, 0x45, 0x3a) : used >= 0.75 ? Color.FromRgb(0xff, 0x9f, 0x0a) : accent,
        };
        var percent = new TextBlock { Text = $"{Math.Round(limit.Percent)}%", FontSize = 15, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var gauge = new Grid { Width = 66, Height = 66, Children = { ring, percent } };
        if (animate)
            ring.BeginAnimation(RingGauge.ProgressProperty, new DoubleAnimation(0, used, TimeSpan.FromMilliseconds(800)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        else
            ring.Progress = used;

        var label = new TextBlock { Text = limit.Label, FontSize = 13, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 3) };
        var resets = new TextBlock { Text = ResetText(limit.ResetsAt), FontSize = 11.5, TextWrapping = TextWrapping.Wrap };
        resets.SetResourceReference(TextBlock.ForegroundProperty, "Fg2");
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 0, 0) };
        texts.Children.Add(label);
        texts.Children.Add(resets);

        var row = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(gauge, Dock.Left);
        row.Children.Add(gauge);
        row.Children.Add(texts);
        var card = new Border { CornerRadius = new CornerRadius(12), Padding = new Thickness(12), Child = row };
        card.SetResourceReference(Border.BackgroundProperty, "Card");
        return card;
    }

    static string ResetText(DateTime? resetsAt)
    {
        if (resetsAt is not DateTime at)
            return "";
        var left = at - DateTime.Now;
        if (left <= TimeSpan.Zero)
            return "Resets now";
        if (left.TotalHours < 24)
            return left.TotalHours >= 1 ? $"Resets in {(int)left.TotalHours}h {left.Minutes}m" : $"Resets in {Math.Max(1, left.Minutes)}m";
        return $"Resets {at:ddd h:mm tt}";
    }
}
