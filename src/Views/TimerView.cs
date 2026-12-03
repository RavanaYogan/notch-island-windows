using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using NotchIsland.Core;

namespace NotchIsland.Views;

// STUB: replaced by its feature module.
public sealed class TimerView : UserControl, IDisposable
{
    public TimerView(NotchIsland.Services.TimerClock clock)
    {
        Content = new TextBlock { Text = "TimerView", Foreground = System.Windows.Media.Brushes.Gray, Margin = new Thickness(8) };
    }



    public void Dispose() { }
}
