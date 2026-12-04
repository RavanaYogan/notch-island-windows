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

    int _startAttempts;

    public void Start()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(Scope, "SELECT CurrentBrightness FROM WmiMonitorBrightness WHERE Active = TRUE");
            var monitor = searcher.Get().Cast<ManagementObject>().FirstOrDefault();
            if (monitor == null)
            {
                // Desktop monitors have no brightness here; a laptop panel may not be listed yet right after
                // sign-in, so it is looked for again a few times.
                RetryLater();
                return;
            }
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
            RetryLater();
        }
    }

    void RetryLater()
    {
        if (++_startAttempts < 6)
            _ = System.Threading.Tasks.Task.Delay(5000).ContinueWith(_ => Start());
    }

    int _pending = -1;
    int _applying;

    // Sets the built-in display's brightness (0..1); the change event follows as for the keys. While a slider is
    // dragged only the latest value is applied, so slow WMI calls never pile up.
    public void SetLevel(double level)
    {
        if (!IsAvailable)
            return;
        int value = (int)Math.Round(Math.Clamp(level, 0, 1) * 100);
        Level = value / 100.0;
        System.Threading.Interlocked.Exchange(ref _pending, value);
        if (System.Threading.Interlocked.Exchange(ref _applying, 1) == 1)
            return;
        System.Threading.Tasks.Task.Run(() =>
        {
            int next;
            while ((next = System.Threading.Interlocked.Exchange(ref _pending, -1)) >= 0)
            {
                try
                {
                    using var searcher = new ManagementObjectSearcher(Scope, "SELECT * FROM WmiMonitorBrightnessMethods WHERE Active = TRUE");
                    foreach (ManagementObject methods in searcher.Get())
                    {
                        using (methods)
                            methods.InvokeMethod("WmiSetBrightness", new object[] { (uint)1, (byte)next });
                    }
                }
                catch (Exception e)
                {
                    Log.Warn($"setting brightness failed: {e.Message}");
                }
            }
            System.Threading.Interlocked.Exchange(ref _applying, 0);
        });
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
