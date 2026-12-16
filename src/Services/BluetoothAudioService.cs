using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Threading;
using NotchIsland.Core;
using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;
using Windows.Devices.Enumeration.Pnp;

namespace NotchIsland.Services;

// MinorClass is the Bluetooth audio minor class: 1 headset, 2 hands-free, 5 loudspeaker, 6 headphones, 7 portable
// audio, 8 car audio, 10 hi-fi; -1 when Windows does not say.
public sealed record AudioDeviceInfo(string Name, int? Battery, int MinorClass = -1);

// A paired Bluetooth device as the control centre lists it. MajorClass is the Bluetooth device class (1 computer,
// 2 phone, 4 audio, 5 mouse or keyboard), or -1 when unknown.
public sealed record PairedDevice(string Id, string Name, bool Connected, int MajorClass, string Address)
{
    public bool IsAudio => MajorClass == 4;
}

// Bluetooth headphones and earbuds connecting. Devices already connected when the app starts are not announced.
// Only paired devices are watched: a watcher over every Bluetooth endpoint makes Windows search for new devices
// (an inquiry scan), which interrupts headphone audio and can drop or delay connections. The paired list is read from
// the system's cache and only reports when a device's connected flag changes.
// The battery level, when the device shares it, is read from the device's nodes a moment after it connects.
public sealed class BluetoothAudioService : IDisposable
{
    const string ProtocolBluetooth = "{e0cbf06c-cd8b-4647-bb8a-263b43f0f974}";
    const string ConnectedKey = "System.Devices.Aep.IsConnected";
    const string ContainerKey = "System.Devices.Aep.ContainerId";
    const string MajorClassKey = "System.Devices.Aep.Bluetooth.Cod.Major";
    const string MinorClassKey = "System.Devices.Aep.Bluetooth.Cod.Minor";
    const string BatteryKey = "{104EA319-6EE2-4701-BD47-8DDBF425BBE5} 2";
    const int AudioVideoClass = 4;
    static readonly TimeSpan Quiet = TimeSpan.FromSeconds(15);

    readonly Dispatcher _ui;
    DeviceWatcher _watcher;
    bool _ready;
    readonly Dictionary<string, DeviceInformation> _devices = new();
    readonly Dictionary<string, bool> _connected = new();
    readonly Dictionary<string, DateTime> _announced = new();

    public BluetoothAudioService(Dispatcher ui) => _ui = ui;

    // Raised on the UI thread when headphones or earbuds connect.
    public event Action<AudioDeviceInfo> Connected;

    // Raised on the UI thread when a paired device is added, removed, connects or disconnects.
    public event Action DevicesChanged;

    // The paired devices, connected ones first.
    public IReadOnlyList<PairedDevice> Paired
    {
        get
        {
            lock (_devices)
            {
                return _devices.Values
                    .Select(d => new PairedDevice(d.Id, string.IsNullOrWhiteSpace(d.Name) ? "Unknown device" : d.Name, IsConnected(d), MajorOf(d), AddressOf(d.Id)))
                    .OrderByDescending(d => d.Connected)
                    .ThenBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase)
                    .ToList();
            }
        }
    }

    static int MajorOf(DeviceInformation info) =>
        info.Properties.TryGetValue(MajorClassKey, out var major) && major != null ? Convert.ToInt32(major) : -1;

    // "Bluetooth#Bluetooth00:11:22:33:44:55-aa:bb:cc:dd:ee:ff": the device's own address is the part after the dash.
    static string AddressOf(string id)
    {
        int dash = id?.LastIndexOf('-') ?? -1;
        return dash < 0 ? "" : id[(dash + 1)..].Replace(":", "").ToLowerInvariant();
    }

    void RaiseDevicesChanged()
    {
        if (_ready)
            _ui.BeginInvoke(() => DevicesChanged?.Invoke());
    }

    // Headphones and speakers are connected or disconnected through their audio driver; returns false when that is
    // not possible for this device (then Windows' Bluetooth settings can do it).
    public static System.Threading.Tasks.Task<bool> SetConnectedAsync(PairedDevice device, bool connect) =>
        System.Threading.Tasks.Task.Run(() => NotchIsland.Interop.BluetoothAudioLink.Set(device.Address, connect))
            .WaitAsync(TimeSpan.FromSeconds(8));

    public void Start()
    {
        try
        {
            string selector = $"System.Devices.Aep.ProtocolId:=\"{ProtocolBluetooth}\" AND System.Devices.Aep.IsPaired:=System.StructuredQueryType.Boolean#True";
            _watcher = DeviceInformation.CreateWatcher(selector, new[] { ConnectedKey, ContainerKey, MajorClassKey, MinorClassKey }, DeviceInformationKind.AssociationEndpoint);
            _watcher.Added += (_, info) =>
            {
                lock (_devices)
                {
                    _devices[info.Id] = info;
                    _connected[info.Id] = IsConnected(info);
                }
                RaiseDevicesChanged();
            };
            _watcher.Updated += (_, update) => OnUpdated(update);
            _watcher.Removed += (_, update) =>
            {
                lock (_devices)
                {
                    _devices.Remove(update.Id);
                    _connected.Remove(update.Id);
                }
                RaiseDevicesChanged();
            };
            _watcher.EnumerationCompleted += (_, _) => _ready = true;
            _watcher.Start();
        }
        catch (Exception e)
        {
            Log.Warn($"watching Bluetooth failed: {e.Message}");
        }
    }

    static bool IsConnected(DeviceInformation info) =>
        info.Properties.TryGetValue(ConnectedKey, out var value) && value is bool connected && connected;

    void OnUpdated(DeviceInformationUpdate update)
    {
        DeviceInformation info;
        bool was, now;
        lock (_devices)
        {
            if (!_devices.TryGetValue(update.Id, out info))
                return;
            info.Update(update);
            was = _connected.TryGetValue(update.Id, out var known) && known;
            now = IsConnected(info);
            _connected[update.Id] = now;
            if (was != now)
                RaiseDevicesChanged();
            if (!_ready || was || !now)
                return;
            // Earbuds that drop and come back within a moment are announced once.
            if (_announced.TryGetValue(update.Id, out var last) && DateTime.UtcNow - last < Quiet)
                return;
            _announced[update.Id] = DateTime.UtcNow;
        }
        _ = Announce(info);
    }

    async Task Announce(DeviceInformation info)
    {
        try
        {
            if (!await IsAudio(info))
                return;
            string name = info.Name;
            int? battery = null;
            if (info.Properties.TryGetValue(ContainerKey, out var container) && container is Guid id)
            {
                // Earbuds report their battery a little after the link comes up.
                for (int attempt = 0; attempt < 3 && battery == null; attempt++)
                {
                    await Task.Delay(attempt == 0 ? 600 : 700);
                    battery = await BatteryOf(id);
                }
            }
            var found = new AudioDeviceInfo(name, battery, await MinorOf(info));
            _ = _ui.BeginInvoke(() => Connected?.Invoke(found));
        }
        catch (Exception e)
        {
            Log.Warn($"reading a Bluetooth device failed: {e.GetType().Name} {e.Message}");
        }
    }

    // Whether it is a headset, headphones or a loudspeaker, so the pop-up can draw the right thing.
    static async Task<int> MinorOf(DeviceInformation info)
    {
        if (info.Properties.TryGetValue(MinorClassKey, out var minor) && minor != null)
            return Convert.ToInt32(minor);
        try
        {
            using var device = await BluetoothDevice.FromIdAsync(info.Id);
            return device == null ? -1 : (int)device.ClassOfDevice.MinorClass;
        }
        catch
        {
            return -1;
        }
    }

    // Headphones, earbuds and speakers carry the audio/video device class.
    static async Task<bool> IsAudio(DeviceInformation info)
    {
        if (info.Properties.TryGetValue(MajorClassKey, out var major) && major != null)
            return Convert.ToInt32(major) == AudioVideoClass;
        try
        {
            using var device = await BluetoothDevice.FromIdAsync(info.Id);
            return device?.ClassOfDevice.MajorClass == BluetoothMajorClass.AudioVideo;
        }
        catch
        {
            return false;
        }
    }

    static async Task<int?> BatteryOf(Guid container)
    {
        try
        {
            var nodes = await PnpObject.FindAllAsync(PnpObjectType.Device, new[] { BatteryKey },
                $"System.Devices.ContainerId:=\"{{{container}}}\"");
            foreach (var node in nodes)
            {
                if (node.Properties.TryGetValue(BatteryKey, out var value) && value is byte level && level <= 100)
                    return level;
            }
        }
        catch
        {
        }
        return null;
    }

    public void Dispose()
    {
        try
        {
            if (_watcher != null && _watcher.Status is DeviceWatcherStatus.Started or DeviceWatcherStatus.EnumerationCompleted)
                _watcher.Stop();
        }
        catch
        {
        }
        _watcher = null;
    }
}
