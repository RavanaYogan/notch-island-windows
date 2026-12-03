using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using NotchIsland.Core;

namespace NotchIsland.Views;

// STUB: replaced by its feature module.
public sealed class CustomiseView : UserControl, IDisposable
{
    public CustomiseView(NotchSettings settings)
    {
        Content = new TextBlock { Text = "CustomiseView", Foreground = System.Windows.Media.Brushes.Gray, Margin = new Thickness(8) };
    }



    public void Dispose() { }
}
