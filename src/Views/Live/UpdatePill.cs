using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;
using NotchIsland.Core;

namespace NotchIsland.Views.Live;

// The update pop-up: "Update 2.4.9 available" and a button. Update downloads and installs the release in place (the
// notch then restarts on its own); Get it opens the release page instead, where this copy cannot update itself or the
// in-place update failed.
public sealed class UpdatePill : DockPanel
{
    static readonly Color Green = Color.FromRgb(0x30, 0xd1, 0x58);
    static readonly Color Red = Color.FromRgb(0xff, 0x45, 0x3a);

    readonly string _version;
    readonly TextBlock _label;
    readonly Button _button;
    readonly TextBlock _icon;
    Action _onClick;

    public UpdatePill(string version, bool canInstall, Action update, Action open)
    {
        _version = version;
        LastChildFill = true;
        Margin = new Thickness(18, 0, 8, 0);
        VerticalAlignment = VerticalAlignment.Center;

        _icon = Icons.Glyph(Icons.Download, 15, new SolidColorBrush(Green));
        _icon.VerticalAlignment = VerticalAlignment.Center;
        _label = new TextBlock
        {
            Text = $"Update {version} available",
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(9, 0, 10, 0),
        };
        Typography.SetNumeralAlignment(_label, FontNumeralAlignment.Tabular);
        _button = new Button
        {
            Padding = new Thickness(14, 4, 14, 4),
            FontSize = 12.5,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _button.SetResourceReference(StyleProperty, "AccentButton");
        _button.Click += (_, _) => _onClick?.Invoke();
        if (canInstall)
            Offer("Update", "Download and install it; the notch restarts on its own", update);
        else
            Offer("Get it", "Open the release page", open);

        SetDock(_icon, Dock.Left);
        SetDock(_button, Dock.Right);
        Children.Add(_icon);
        Children.Add(_button);
        Children.Add(_label);

        var shift = new TranslateTransform(-10, 0);
        _label.RenderTransform = shift;
        _label.Opacity = 0;
        var begin = TimeSpan.FromMilliseconds(80);
        shift.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(-10, 0, TimeSpan.FromMilliseconds(380)) { BeginTime = begin, EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        _label.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(300)) { BeginTime = begin });
    }

    void Offer(string text, string tip, Action action)
    {
        _button.Content = text;
        _button.ToolTip = tip;
        _button.Visibility = Visibility.Visible;
        _onClick = action;
    }

    // While it downloads: "Downloading 2.4.9 · 42%", no button.
    public void ShowProgress(double fraction)
    {
        _button.Visibility = Visibility.Collapsed;
        _label.Text = $"Downloading {_version} · {Math.Round(Math.Clamp(fraction, 0, 1) * 100)}%";
    }

    public void ShowInstalling()
    {
        _button.Visibility = Visibility.Collapsed;
        _label.Text = $"Installing {_version}…";
    }

    // It did not work: say so, and offer the release page.
    public void ShowFailed(Action open)
    {
        _icon.Foreground = new SolidColorBrush(Red);
        _label.Text = "Update failed";
        Offer("Get it", "Open the release page", open);
    }
}
