using System;
using System.Windows.Forms;
using System.Windows.Threading;
using Microsoft.Win32;

namespace NotchIsland.Services;

// Whether the charger is plugged in, and the battery level. Windows reports power changes as they happen; a slow
// poll backs that up for drivers that report late.
public sealed class PowerService : IDisposable
{
    readonly Dispatcher _ui;
    readonly DispatcherTimer _poll = new() { Interval = TimeSpan.FromSeconds(5) };
    bool? _plugged;

    public PowerService(Dispatcher ui)
    {
        _ui = ui;
        _poll.Tick += (_, _) => Check();
    }

    public bool HasBattery { get; private set; }
    public bool IsPluggedIn { get; private set; }
    public double Level { get; private set; }

    // Raised on the UI thread when the charger is plugged in (true) or out (false).
    public event Action<bool> PluggedChanged;

    // Raised on the UI thread when the battery level or the charger changes, for the header's battery.
    public event Action Changed;

    public void Start()
    {
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        Check();
        _poll.Start();
    }

    void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.StatusChange)
            _ui.BeginInvoke(Check);
    }

    void Check()
    {
        var status = SystemInformation.PowerStatus;
        HasBattery = (status.BatteryChargeStatus & BatteryChargeStatus.NoSystemBattery) == 0 && status.BatteryLifePercent <= 1;
        if (!HasBattery)
            return;
        double level = Math.Clamp(status.BatteryLifePercent, 0, 1);
        bool plugged = status.PowerLineStatus == PowerLineStatus.Online;
        bool changed = level != Level || plugged != IsPluggedIn;
        Level = level;
        IsPluggedIn = plugged;
        if (changed)
            Changed?.Invoke();
        // The first reading only sets the baseline, so starting the app never announces anything.
        if (_plugged == null)
        {
            _plugged = plugged;
            return;
        }
        if (plugged == _plugged)
            return;
        _plugged = plugged;
        PluggedChanged?.Invoke(plugged);
    }

    public void Dispose()
    {
        _poll.Stop();
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
    }
}
