using System;
using System.Windows;
using System.Windows.Controls;
using NotchIsland.Core;

namespace NotchIsland.Views;

// STUB: replaced by its feature module.
public sealed class PhoneView : UserControl, IPanelView, IDisposable
{
    public PhoneView(IIslandHost host, NotchIsland.Services.NotificationFeed feed)
    {
        Content = new TextBlock { Text = "PhoneView", Foreground = System.Windows.Media.Brushes.Gray, Margin = new Thickness(8) };
    }

    public double? PreferredWidth => null;
    public void SetActive(bool onScreen) { }
    public void Dispose() { }
}
