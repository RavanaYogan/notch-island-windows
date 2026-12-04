using System;

namespace NotchIsland.Core;

// A spring described the way designers tune motion: how long one swing takes (response, seconds) and how much of
// the bounce is damped away (1 = no overshoot, below 1 = a little overshoot).
public readonly record struct SpringSpec(double Response, double DampingFraction)
{
    public double Stiffness => Math.Pow(2 * Math.PI / Response, 2);
    public double Damping => 4 * Math.PI * DampingFraction / Response;

    // Tuned after a phone's dynamic island: growing overshoots a little and settles, shrinking is quicker with the
    // faintest bounce; the content fade is a little faster than the shape and never overshoots, while the content's
    // own scale pops with a small bounce of its own.
    public static readonly SpringSpec Open = new(0.40, 0.68);
    public static readonly SpringSpec Close = new(0.36, 0.86);
    public static readonly SpringSpec Fade = new(0.30, 1.0);
    public static readonly SpringSpec Pop = new(0.42, 0.66);
    public static readonly SpringSpec Panel = new(0.22, 1.0);
}

public sealed class Spring
{
    const double Epsilon = 0.0015;

    public double Value;
    public double Target;
    public double Velocity;

    public Spring(double initial = 0) => Snap(initial);

    public bool IsSettled => Math.Abs(Target - Value) < Epsilon * Scale && Math.Abs(Velocity) < Epsilon * Scale * 10;

    // Settling is judged relative to the size of the value, so pixel sizes and 0..1 fades both settle cleanly.
    double Scale => Math.Max(1, Math.Abs(Target));

    public void Snap(double value)
    {
        Value = value;
        Target = value;
        Velocity = 0;
    }

    // Semi-implicit Euler in small fixed steps, stable for any frame time up to the clamp.
    public bool Step(double seconds, SpringSpec spec, double speed = 1)
    {
        if (IsSettled)
        {
            Value = Target;
            Velocity = 0;
            return false;
        }
        double total = Math.Clamp(seconds / Math.Max(speed, 0.05), 0.0005, 0.064);
        const double h = 1.0 / 240.0;
        int steps = Math.Max(1, (int)Math.Ceiling(total / h));
        double dt = total / steps;
        double k = spec.Stiffness, c = spec.Damping;
        for (int i = 0; i < steps; i++)
        {
            double accel = -k * (Value - Target) - c * Velocity;
            Velocity += accel * dt;
            Value += Velocity * dt;
        }
        if (IsSettled)
        {
            Value = Target;
            Velocity = 0;
            return false;
        }
        return true;
    }
}
