using System;
using System.Linq;
using System.Management;
using NotchIsland.Core;

namespace NotchIsland.Services;

// Brightness of the built-in display, read through WMI. Windows raises an event whenever it changes (brightness
// keys, the quick settings slider, power plans), which is passed on as a 0..1 level.
public sealed class BrightnessService : IDisposable
{
    const string Scope = @"root\wmi";
    ManagementEventWatcher _watcher;

    // Raised on a background thread with the new 0..1 level.
    public event Action<double> Changed;

    public bool IsAvailable { get; private set; }
    public double Level { get; private set; }

    public void Start()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(Scope, "SELECT CurrentBrightness FROM WmiMonitorBrightness WHERE Active = TRUE");
            var monitor = searcher.Get().Cast<ManagementObject>().FirstOrDefault();
            if (monitor == null)
                return;
            Level = Convert.ToByte(monitor["CurrentBrightness"]) / 100.0;
            IsAvailable = true;
            _watcher = new ManagementEventWatcher(new ManagementScope(Scope), new EventQuery("SELECT * FROM WmiMonitorBrightnessEvent"));
            _watcher.EventArrived += (_, e) =>
            {
                try
                {
                    Level = Convert.ToByte(e.NewEvent["Brightness"]) / 100.0;
                    Changed?.Invoke(Level);
                }
                catch (Exception error)
                {
                    Log.Warn($"reading a brightness change failed: {error.Message}");
                }
            };
            _watcher.Start();
        }
        catch (Exception e)
        {
            // Desktop monitors without a built-in panel have no brightness through WMI.
            Log.Warn($"watching brightness failed: {e.Message}");
            IsAvailable = false;
        }
    }

    public void Dispose()
    {
        try
        {
            _watcher?.Stop();
            _watcher?.Dispose();
        }
        catch
        {
        }
        _watcher = null;
    }
}
