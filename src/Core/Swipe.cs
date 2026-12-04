using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace NotchIsland.Core;

// Swiping a row sideways, with the mouse, a finger or two fingers on a touchpad: far enough to the right it opens,
// to the left it goes away, and short of that it springs back. A coloured backing under the row shows which.
public static class Swipe
{
    const double Threshold = 90;
    const double DragStart = 8;
    static readonly Brush DismissBrush = Icons.BrushOf("#ff453a");

    static readonly DependencyProperty StateProperty = DependencyProperty.RegisterAttached(
        "SwipeState", typeof(State), typeof(Swipe), new PropertyMetadata(null));

    sealed class State
    {
        public Grid Host;
        public FrameworkElement Row;
        public TranslateTransform Shift;
        public Border Backing;
        public FrameworkElement OpenHint, DismissHint;
        public Action Right, Left;
        public Point Start;
        public bool Down, Swiping, Done;
        public double Offset;
        public DispatcherTimer WheelSettle;
    }

    // Returns the row inside a host that carries the swipe; give the host the row's margin.
    public static FrameworkElement Wrap(FrameworkElement row, Action right, Action left, double cornerRadius = 12)
    {
        var shift = new TranslateTransform();
        row.RenderTransform = shift;
        var openHint = Hint(Icons.ChevronRight, "Open", HorizontalAlignment.Left);
        var dismissHint = Hint(Icons.Delete, "Dismiss", HorizontalAlignment.Right);
        var backing = new Border
        {
            CornerRadius = new CornerRadius(cornerRadius),
            Opacity = 0,
            IsHitTestVisible = false,
            Child = new Grid { Children = { openHint, dismissHint } },
        };
        var host = new Grid { Children = { backing, row }, ClipToBounds = true };
        var state = new State
        {
            Host = host,
            Row = row,
            Shift = shift,
            Backing = backing,
            OpenHint = openHint,
            DismissHint = dismissHint,
            Right = right,
            Left = left,
        };
        host.SetValue(StateProperty, state);

        row.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (state.Done)
                return;
            state.Start = e.GetPosition(host);
            state.Down = true;
            state.Swiping = false;
        };
        row.PreviewMouseMove += (_, e) =>
        {
            if (!state.Down || state.Done)
                return;
            if (e.LeftButton != MouseButtonState.Pressed)
            {
                state.Down = false;
                if (state.Swiping)
                    Finish(state);
                return;
            }
            var at = e.GetPosition(host);
            double dx = at.X - state.Start.X, dy = at.Y - state.Start.Y;
            if (!state.Swiping && Math.Abs(dx) > DragStart && Math.Abs(dx) > Math.Abs(dy) * 1.5)
            {
                state.Swiping = true;
                row.CaptureMouse();
            }
            if (state.Swiping)
                Show(state, dx);
        };
        row.PreviewMouseLeftButtonUp += (_, e) =>
        {
            state.Down = false;
            if (!state.Swiping)
                return;
            // The row's own click must not fire at the end of a swipe.
            e.Handled = true;
            row.ReleaseMouseCapture();
            Finish(state);
        };
        row.LostMouseCapture += (_, _) =>
        {
            if (state.Swiping && state.Down)
            {
                state.Down = false;
                Finish(state);
            }
        };
        return host;
    }

    // A sideways scroll from a touchpad or a tilting wheel over a swipeable row moves it; it settles a moment after
    // the fingers stop. Returns false when the pointer is over nothing swipeable.
    public static bool HorizontalWheel(int delta)
    {
        var over = Mouse.DirectlyOver as DependencyObject;
        State state = null;
        while (over != null && state == null)
        {
            state = over.GetValue(StateProperty) as State;
            over = over is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(over) : LogicalTreeHelper.GetParent(over);
        }
        if (state == null || state.Done || state.Down)
            return false;
        if (state.WheelSettle == null)
        {
            state.WheelSettle = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
            state.WheelSettle.Tick += (_, _) =>
            {
                state.WheelSettle.Stop();
                Finish(state);
            };
        }
        state.Swiping = true;
        Show(state, state.Offset - delta * 0.6);
        state.WheelSettle.Stop();
        state.WheelSettle.Start();
        return true;
    }

    static FrameworkElement Hint(string glyph, string text, HorizontalAlignment side)
    {
        var label = new TextBlock { Text = text, FontSize = 12, FontWeight = FontWeights.Bold, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 6, 0) };
        var icon = Icons.Glyph(glyph, 12, Brushes.White);
        icon.VerticalAlignment = VerticalAlignment.Center;
        var panel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = side, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 16, 0) };
        if (side == HorizontalAlignment.Left)
        {
            panel.Children.Add(label);
            panel.Children.Add(icon);
        }
        else
        {
            panel.Children.Add(icon);
            panel.Children.Add(label);
        }
        return panel;
    }

    static void Show(State state, double offset)
    {
        state.Offset = offset;
        state.Shift.BeginAnimation(TranslateTransform.XProperty, null);
        state.Shift.X = offset;
        bool opening = offset > 0;
        state.OpenHint.Visibility = opening ? Visibility.Visible : Visibility.Collapsed;
        state.DismissHint.Visibility = opening ? Visibility.Collapsed : Visibility.Visible;
        if (opening)
            state.Backing.SetResourceReference(Border.BackgroundProperty, "Accent");
        else
            state.Backing.Background = DismissBrush;
        state.Backing.BeginAnimation(UIElement.OpacityProperty, null);
        state.Backing.Opacity = Math.Clamp(Math.Abs(offset) / Threshold, 0, 1);
    }

    static void Finish(State state)
    {
        state.Swiping = false;
        double offset = state.Offset;
        double width = Math.Max(state.Host.ActualWidth, 200);
        if (Math.Abs(offset) >= Threshold)
        {
            bool right = offset > 0;
            state.Done = true;
            var away = new DoubleAnimation(right ? width : -width, TimeSpan.FromMilliseconds(200)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn } };
            away.Completed += (_, _) =>
            {
                (right ? state.Right : state.Left)?.Invoke();
                // An opened row that stays in the list (the list is rebuilt when it changes) comes back in place.
                state.Done = false;
                state.Offset = 0;
                state.Shift.BeginAnimation(TranslateTransform.XProperty, null);
                state.Shift.X = 0;
                state.Backing.Opacity = 0;
            };
            state.Shift.BeginAnimation(TranslateTransform.XProperty, away);
            return;
        }
        state.Offset = 0;
        state.Shift.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(320))
        {
            EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.4 },
        });
        state.Backing.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(220)));
    }
}
