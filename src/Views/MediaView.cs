using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using NotchIsland.Core;

namespace NotchIsland.Views;

// STUB: replaced by its feature module.
public sealed class MediaView : UserControl, IPanelView, IDisposable
{
    public MediaView(IIslandHost host)
    {
        Content = new TextBlock { Text = "MediaView", Foreground = System.Windows.Media.Brushes.Gray, Margin = new Thickness(8) };
    }

    // Drawn behind everything in the island while the media card shows (blurred cover, particles).
    public FrameworkElement Backdrop { get; } = new Grid();
    // The small equaliser beside the time in the closed pill; collapsed when nothing plays.
    public FrameworkElement PillEqualizer { get; } = new Grid { Visibility = Visibility.Collapsed };
    // True while the media card is on screen in the open notch.
    public double? PreferredWidth => null;
    public void SetActive(bool onScreen) { }

    public void Dispose() { }
}
