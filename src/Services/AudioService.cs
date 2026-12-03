using System;

namespace NotchIsland.Services;

// STUB: replaced by the control centre module (Core Audio, default render device).
// Shared by the control centre's sound slider and the media card's volume slider.
public sealed class AudioService
{
    public static AudioService Default { get; } = new();

    // 0..1 master volume of the default output device.
    public double Volume { get; set; }
    public bool IsMuted { get; set; }
    public bool IsAvailable => false;

    // Raised (on any thread) when the volume or mute changes, from any source.
    public event Action Changed;

    void Silence() => Changed?.Invoke();
}
