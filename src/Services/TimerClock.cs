using System;

namespace NotchIsland.Services;

// STUB: replaced by the timer module. One clock for the timer, the stopwatch and Pomodoro.
public sealed class TimerClock : IDisposable
{
    public string Mode { get; private set; } = "timer";      // timer | stopwatch | pomodoro
    public string Phase { get; private set; } = "focus";     // focus | shortBreak | longBreak
    public bool IsRunning { get; private set; }
    public bool IsActive => IsRunning;
    public double DisplayMs => 0;

    public event Action Changed;
    public event Action<string, string> Finished;            // title, detail

    public static string ClockText(double milliseconds)
    {
        long total = Math.Max((long)Math.Floor(milliseconds / 1000), 0);
        long h = total / 3600, m = total / 60 % 60, s = total % 60;
        return h > 0 ? $"{h}:{m:00}:{s:00}" : $"{m:00}:{s:00}";
    }

    public void Dispose() { }

    void Silence() { Changed?.Invoke(); Finished?.Invoke("", ""); }
}
