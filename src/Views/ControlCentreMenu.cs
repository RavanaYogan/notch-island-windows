using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using NotchIsland.Core;

namespace NotchIsland.Views;

// STUB: replaced by its feature module.
public sealed class ControlCentreMenu : UserControl, IHeaderMenu, IDisposable
{
    public ControlCentreMenu(IIslandHost host)
    {
        Content = new TextBlock { Text = "ControlCentreMenu", Foreground = System.Windows.Media.Brushes.Gray, Margin = new Thickness(8) };
    }

    public void OnOpened() { }
    public void OnClosed() { }

    public void Dispose() { }
}
