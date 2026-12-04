using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using NotchIsland.Core;
using NotchIsland.Services;

namespace NotchIsland.Views;

// The coloured dot that tells what an AI agent session is doing, as notch-island draws it: orange when it needs you,
// blue and slowly pulsing while it works, green when idle, grey when unknown.
public static class AgentDot
{
    public static Brush BrushOf(AgentState state) => state switch
    {
        AgentState.Waiting => StateColors.Waiting,
        AgentState.Busy => StateColors.Busy,
        AgentState.Idle => StateColors.Idle,
        _ => StateColors.Unknown,
    };

    public static Ellipse Of(AgentState state, double size)
    {
        var dot = new Ellipse { Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center };
        Paint(dot, state);
        return dot;
    }

    public static void Paint(Ellipse dot, AgentState state)
    {
        dot.Fill = BrushOf(state);
        dot.BeginAnimation(UIElement.OpacityProperty, null);
        dot.Opacity = 1;
        if (state != AgentState.Busy)
            return;
        dot.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1, 0.27, TimeSpan.FromMilliseconds(900))
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
        });
    }
}
