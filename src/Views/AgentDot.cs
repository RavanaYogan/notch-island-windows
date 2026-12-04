using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using NotchIsland.Core;
using NotchIsland.Services;

namespace NotchIsland.Views;

// The coloured dot that tells what an AI agent session is doing, as notch-island draws it: orange when it needs you,
// blue and slowly pulsing while it works, green when idle, grey when unknown. The pulse runs at a low frame rate and
// only while the dot is on screen: every frame redraws the whole see-through notch window, so a full-rate pulse
// that never ends kept a core a quarter busy.
public static class AgentDot
{
    public static Brush BrushOf(AgentState state) => state switch
    {
        AgentState.Waiting => StateColors.Waiting,
        AgentState.Busy => StateColors.Busy,
        AgentState.Idle => StateColors.Idle,
        _ => StateColors.Unknown,
    };

    const int PulseFrameRate = 12;

    public static Ellipse Of(AgentState state, double size, bool pulse = true)
    {
        var dot = new Ellipse { Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center };
        Paint(dot, state, pulse);
        return dot;
    }

    // Pulse only where the dot is seen; elsewhere a working session shows a steady blue.
    public static void Paint(Ellipse dot, AgentState state, bool pulse = true)
    {
        dot.Fill = BrushOf(state);
        dot.BeginAnimation(UIElement.OpacityProperty, null);
        dot.Opacity = 1;
        if (state != AgentState.Busy || !pulse)
            return;
        var animation = new DoubleAnimation(1, 0.27, TimeSpan.FromMilliseconds(900))
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
        };
        Timeline.SetDesiredFrameRate(animation, PulseFrameRate);
        dot.BeginAnimation(UIElement.OpacityProperty, animation);
    }
}
