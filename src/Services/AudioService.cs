using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using NotchIsland.Core;
using NotchIsland.Interop;

namespace NotchIsland.Services;

// Master volume and mute of the default output device through Core Audio. It follows the default device when the
// user switches speakers or headphones, and reports every change, whether it came from the volume keys, another
// app or the notch's own slider.
[ComVisible(true)]
public sealed class AudioService : CoreAudio.IAudioEndpointVolumeCallback, CoreAudio.IMMNotificationClient, IDisposable
{
    public static AudioService Default { get; } = new();

    // Changes the notch makes itself carry this context, so they can be told apart from the volume keys.
    public static readonly Guid OwnChange = new("7A1C6E54-0F37-4C4B-9A55-2E3B1D6F0C11");

    // Readers never wait. The volume, mute and the two Core Audio objects are plain fields swapped whole, so the UI
    // thread (the visualiser reads the peak about thirty times a second) and the keyboard hook never queue behind a
    // call into the audio service. An earlier version held one lock across those calls and inside Core Audio's own
    // callbacks: switching the default device (earbuds connecting, waking from sleep) unregistered a callback that was
    // itself waiting for the lock, the two waited on each other for ever, and the notch froze until the watchdog
    // restarted it.
    readonly object _bindGate = new();
    // Volume changes made by the notch, kept in order; never taken by a reader or a callback.
    readonly object _writeGate = new();
    CoreAudio.IMMDeviceEnumerator _enumerator;
    volatile CoreAudio.IAudioEndpointVolume _endpoint;
    volatile CoreAudio.IAudioMeterInformation _meter;
    double _volume;
    volatile bool _muted;

    // Raised (on any thread) when the volume or mute changes. The bool says whether the notch made the change.
    public event Action<bool> Changed;

    AudioService()
    {
        try
        {
            _enumerator = (CoreAudio.IMMDeviceEnumerator)new CoreAudio.MMDeviceEnumeratorComObject();
            _enumerator.RegisterEndpointNotificationCallback(this);
            Bind();
        }
        catch (Exception e)
        {
            Log.Warn($"opening the audio device failed: {e.Message}");
        }
    }

    public bool IsAvailable => _endpoint != null;

    // 0..1 master volume of the default output device.
    public double Volume
    {
        get => Volatile.Read(ref _volume);
        set
        {
            var endpoint = _endpoint;
            if (endpoint == null)
                return;
            lock (_writeGate)
            {
                var context = OwnChange;
                float level = (float)Math.Clamp(value, 0, 1);
                endpoint.SetMasterVolumeLevelScalar(level, ref context);
                if (_muted && level > 0)
                    endpoint.SetMute(false, ref context);
            }
        }
    }

    public bool IsMuted
    {
        get => _muted;
        set
        {
            var endpoint = _endpoint;
            if (endpoint == null)
                return;
            lock (_writeGate)
            {
                var context = OwnChange;
                endpoint.SetMute(value, ref context);
            }
        }
    }

    // 0..1 peak of what the speakers or headphones are playing right now, for the music visualiser; -1 when the
    // device has no meter.
    public double Peak
    {
        get
        {
            var meter = _meter;
            try
            {
                if (meter == null || meter.GetPeakValue(out float peak) != 0)
                    return -1;
                return peak;
            }
            catch (Exception)
            {
                // The device went away between reading the field and asking it.
                return -1;
            }
        }
    }

    // A volume key press handled by the notch instead of Windows (so Windows' own flyout stays away): 2% a press
    // like Windows, and any press lifts mute. It reports as not the notch's own change, so the volume pill shows.
    public void StepFromKey(int direction)
    {
        var endpoint = _endpoint;
        if (endpoint == null)
            return;
        bool unchanged;
        lock (_writeGate)
        {
            var context = Guid.Empty;
            double volume = Volatile.Read(ref _volume);
            float level = (float)Math.Clamp(Math.Round((volume + direction * 0.02) * 50) / 50, 0, 1);
            unchanged = Math.Abs(level - volume) < 0.001 && !_muted;
            endpoint.SetMasterVolumeLevelScalar(level, ref context);
            Volatile.Write(ref _volume, level);
            if (_muted)
                endpoint.SetMute(false, ref context);
        }
        // At the end of the range Windows reports nothing; the pill still answers the press.
        if (unchanged)
            Changed?.Invoke(false);
    }

    public void ToggleMuteFromKey()
    {
        var endpoint = _endpoint;
        if (endpoint == null)
            return;
        lock (_writeGate)
        {
            var context = Guid.Empty;
            endpoint.SetMute(!_muted, ref context);
        }
    }

    // Follows the default output device. Never called from inside a Core Audio callback (see OnDefaultDeviceChanged).
    // The old objects are dropped rather than released at once: a reader may still hold one for a moment, and the
    // runtime lets go of them when nothing does.
    void Bind()
    {
        lock (_bindGate)
        {
            var old = _endpoint;
            _endpoint = null;
            _meter = null;
            if (old != null)
            {
                try
                {
                    old.UnregisterControlChangeNotify(this);
                }
                catch
                {
                }
            }
            if (_enumerator == null || _enumerator.GetDefaultAudioEndpoint(CoreAudio.ERender, CoreAudio.EMultimedia, out var device) != 0 || device == null)
                return;
            var iid = CoreAudio.IidAudioEndpointVolume;
            if (device.Activate(ref iid, CoreAudio.ClsctxAll, IntPtr.Zero, out var instance) != 0)
                return;
            var endpoint = (CoreAudio.IAudioEndpointVolume)instance;
            var meterIid = CoreAudio.IidAudioMeterInformation;
            CoreAudio.IAudioMeterInformation meter = null;
            if (device.Activate(ref meterIid, CoreAudio.ClsctxAll, IntPtr.Zero, out var meterInstance) == 0)
                meter = meterInstance as CoreAudio.IAudioMeterInformation;
            endpoint.GetMasterVolumeLevelScalar(out float level);
            endpoint.GetMute(out bool muted);
            Volatile.Write(ref _volume, level);
            _muted = muted;
            endpoint.RegisterControlChangeNotify(this);
            _meter = meter;
            _endpoint = endpoint;
        }
    }

    // Core Audio's callbacks must not block, so they only record what changed.
    int CoreAudio.IAudioEndpointVolumeCallback.OnNotify(IntPtr notifyData)
    {
        try
        {
            var data = Marshal.PtrToStructure<CoreAudio.VolumeNotification>(notifyData);
            Volatile.Write(ref _volume, data.MasterVolume);
            _muted = data.Muted;
            Changed?.Invoke(data.EventContext == OwnChange);
        }
        catch (Exception e)
        {
            Log.Warn($"reading a volume change failed: {e.Message}");
        }
        return 0;
    }

    // Rebinding talks to the audio service and unregisters a callback, which waits for that callback to finish: done
    // here, inside a callback, it can wait on itself. So it is handed to a worker thread.
    void CoreAudio.IMMNotificationClient.OnDefaultDeviceChanged(int dataFlow, int role, string defaultDeviceId)
    {
        if (dataFlow != CoreAudio.ERender || role != CoreAudio.EMultimedia)
            return;
        Task.Run(() =>
        {
            try
            {
                Bind();
                Changed?.Invoke(true);
            }
            catch (Exception e)
            {
                Log.Warn($"switching the audio device failed: {e.Message}");
            }
        });
    }

    void CoreAudio.IMMNotificationClient.OnDeviceStateChanged(string deviceId, int newState) { }
    void CoreAudio.IMMNotificationClient.OnDeviceAdded(string deviceId) { }
    void CoreAudio.IMMNotificationClient.OnDeviceRemoved(string deviceId) { }
    void CoreAudio.IMMNotificationClient.OnPropertyValueChanged(string deviceId, CoreAudio.PropertyKey key) { }

    public void Dispose()
    {
        lock (_bindGate)
        {
            try
            {
                _endpoint?.UnregisterControlChangeNotify(this);
                _enumerator?.UnregisterEndpointNotificationCallback(this);
            }
            catch
            {
            }
            _endpoint = null;
            _meter = null;
            _enumerator = null;
        }
    }
}
