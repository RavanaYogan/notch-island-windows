using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using NotchIsland.Core;

namespace NotchIsland.Views;

// STUB: replaced by its feature module.
public sealed class NotificationMenu : UserControl, IHeaderMenu, IDisposable
{
    public NotificationMenu(IIslandHost host, NotchIsland.Services.NotificationFeed feed)
    {
        Content = new TextBlock { Text = "NotificationMenu", Foreground = System.Windows.Media.Brushes.Gray, Margin = new Thickness(8) };
    }

    public void OnOpened() { }
    public void OnClosed() { }

    public void Dispose() { }
}
