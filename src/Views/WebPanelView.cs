using System;
using System.Windows;
using System.Windows.Controls;
using NotchIsland.Core;

namespace NotchIsland.Views;

// STUB: replaced by its feature module.
public sealed class WebPanelView : UserControl, IPanelView, IDisposable
{
    public WebPanelView(IIslandHost host)
    {
        Content = new TextBlock { Text = "WebPanelView", Foreground = System.Windows.Media.Brushes.Gray, Margin = new Thickness(8) };
    }

    public double? PreferredWidth => null;
    public void SetActive(bool onScreen) { }
    public void Dispose() { }
}
