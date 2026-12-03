using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using NotchIsland.Core;

namespace NotchIsland.Views;

// STUB: replaced by its feature module.
public sealed class ShelfView : UserControl, IDisposable
{
    public ShelfView(IIslandHost host)
    {
        Content = new TextBlock { Text = "ShelfView", Foreground = System.Windows.Media.Brushes.Gray, Margin = new Thickness(8) };
    }

    public int Count => 0;
    public event Action ItemsChanged;
    public event Action<int> Copied;
    public void SetDropActive(bool active) { }
    public int AddPaths(IEnumerable<string> paths) => 0;
    void Silence() { ItemsChanged?.Invoke(); Copied?.Invoke(0); }

    public void Dispose() { }
}
