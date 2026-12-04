using System;
using System.Runtime.InteropServices;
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

    readonly object _gate = new();
    CoreAudio.IMMDeviceEnumerator _enumerator;
    CoreAudio.IAudioEndpointVolume _endpoint;
    CoreAudio.IAudioMeterInformation _meter;
    double _volume;
    bool _muted;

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

    public bool IsAvailable
    {
        get
        {
            lock (_gate)
                return _endpoint != null;
        }
    }

    // 0..1 master volume of the default output device.
    public double Volume
    {
        get
        {
            lock (_gate)
                return _volume;
        }
        set
        {
            lock (_gate)
            {
                if (_endpoint == null)
                    return;
                var context = OwnChange;
                float level = (float)Math.Clamp(value, 0, 1);
                _endpoint.SetMasterVolumeLevelScalar(level, ref context);
                if (_muted && level > 0)
                    _endpoint.SetMute(false, ref context);
            }
        }
    }

    public bool IsMuted
    {
        get
        {
            lock (_gate)
                return _muted;
        }
        set
        {
            lock (_gate)
            {
                if (_endpoint == null)
                    return;
                var context = OwnChange;
                _endpoint.SetMute(value, ref context);
            }
        }
    }

    // 0..1 peak of what the speakers or headphones are playing right now, for the music visualiser; -1 when the
    // device has no meter.
    public double Peak
    {
        get
        {
            lock (_gate)
            {
                if (_meter == null || _meter.GetPeakValue(out float peak) != 0)
                    return -1;
                return peak;
            }
        }
    }

    // A volume key press handled by the notch instead of Windows (so Windows' own flyout stays away): 2% a press
    // like Windows, and any press lifts mute. It reports as not the notch's own change, so the volume pill shows.
    public void StepFromKey(int direction)
    {
        bool unchanged;
        lock (_gate)
        {
            if (_endpoint == null)
                return;
            var context = Guid.Empty;
            float level = (float)Math.Clamp(Math.Round((_volume + direction * 0.02) * 50) / 50, 0, 1);
            unchanged = Math.Abs(level - _volume) < 0.001 && !_muted;
            _endpoint.SetMasterVolumeLevelScalar(level, ref context);
            _volume = level;
            if (_muted)
                _endpoint.SetMute(false, ref context);
        }
        // At the end of the range Windows reports nothing; the pill still answers the press.
        if (unchanged)
            Changed?.Invoke(false);
    }

    public void ToggleMuteFromKey()
    {
        lock (_gate)
        {
            if (_endpoint == null)
                return;
            var context = Guid.Empty;
            _endpoint.SetMute(!_muted, ref context);
        }
    }

    void Bind()
    {
        lock (_gate)
        {
            if (_endpoint != null)
            {
                try
                {
                    _endpoint.UnregisterControlChangeNotify(this);
                }
                catch
                {
                }
                Marshal.ReleaseComObject(_endpoint);
                _endpoint = null;
            }
            if (_meter != null)
            {
                Marshal.ReleaseComObject(_meter);
                _meter = null;
            }
            if (_enumerator == null || _enumerator.GetDefaultAudioEndpoint(CoreAudio.ERender, CoreAudio.EMultimedia, out var device) != 0 || device == null)
                return;
            var iid = CoreAudio.IidAudioEndpointVolume;
            if (device.Activate(ref iid, CoreAudio.ClsctxAll, IntPtr.Zero, out var instance) != 0)
                return;
            _endpoint = (CoreAudio.IAudioEndpointVolume)instance;
            var meterIid = CoreAudio.IidAudioMeterInformation;
            if (device.Activate(ref meterIid, CoreAudio.ClsctxAll, IntPtr.Zero, out var meter) == 0)
                _meter = meter as CoreAudio.IAudioMeterInformation;
            _endpoint.GetMasterVolumeLevelScalar(out float level);
            _endpoint.GetMute(out bool muted);
            _volume = level;
            _muted = muted;
            _endpoint.RegisterControlChangeNotify(this);
        }
    }

    int CoreAudio.IAudioEndpointVolumeCallback.OnNotify(IntPtr notifyData)
    {
        try
        {
            var data = Marshal.PtrToStructure<CoreAudio.VolumeNotification>(notifyData);
            lock (_gate)
            {
                _volume = data.MasterVolume;
                _muted = data.Muted;
            }
            Changed?.Invoke(data.EventContext == OwnChange);
        }
        catch (Exception e)
        {
            Log.Warn($"reading a volume change failed: {e.Message}");
        }
        return 0;
    }

    void CoreAudio.IMMNotificationClient.OnDefaultDeviceChanged(int dataFlow, int role, string defaultDeviceId)
    {
        if (dataFlow != CoreAudio.ERender || role != CoreAudio.EMultimedia)
            return;
        try
        {
            Bind();
            Changed?.Invoke(true);
        }
        catch (Exception e)
        {
            Log.Warn($"switching the audio device failed: {e.Message}");
        }
    }

    void CoreAudio.IMMNotificationClient.OnDeviceStateChanged(string deviceId, int newState) { }
    void CoreAudio.IMMNotificationClient.OnDeviceAdded(string deviceId) { }
    void CoreAudio.IMMNotificationClient.OnDeviceRemoved(string deviceId) { }
    void CoreAudio.IMMNotificationClient.OnPropertyValueChanged(string deviceId, CoreAudio.PropertyKey key) { }

    public void Dispose()
    {
        lock (_gate)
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
            _enumerator = null;
        }
    }
}
