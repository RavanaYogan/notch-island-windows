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

public sealed record AudioDeviceInfo(string Name, int? Battery);

// Bluetooth headphones and earbuds connecting. Devices already connected when the app starts are not announced.
// The battery level, when the device shares it, is read from the device's nodes a moment after it connects.
public sealed class BluetoothAudioService : IDisposable
{
    const string ContainerKey = "System.Devices.Aep.ContainerId";
    const string BatteryKey = "{104EA319-6EE2-4701-BD47-8DDBF425BBE5} 2";

    readonly Dispatcher _ui;
    DeviceWatcher _watcher;
    bool _ready;
    readonly HashSet<string> _connected = new();

    public BluetoothAudioService(Dispatcher ui) => _ui = ui;

    // Raised on the UI thread when headphones or earbuds connect.
    public event Action<AudioDeviceInfo> Connected;

    public void Start()
    {
        try
        {
            string selector = BluetoothDevice.GetDeviceSelectorFromConnectionStatus(BluetoothConnectionStatus.Connected);
            _watcher = DeviceInformation.CreateWatcher(selector, new[] { ContainerKey }, DeviceInformationKind.AssociationEndpoint);
            _watcher.Added += (_, info) => OnAdded(info);
            _watcher.Removed += (_, update) =>
            {
                lock (_connected)
                    _connected.Remove(update.Id);
            };
            _watcher.EnumerationCompleted += (_, _) => _ready = true;
            _watcher.Start();
        }
        catch (Exception e)
        {
            Log.Warn($"watching Bluetooth failed: {e.Message}");
        }
    }

    async void OnAdded(DeviceInformation info)
    {
        lock (_connected)
        {
            if (!_connected.Add(info.Id))
                return;
        }
        if (!_ready)
            return;
        try
        {
            using var device = await BluetoothDevice.FromIdAsync(info.Id);
            if (device == null || device.ClassOfDevice.MajorClass != BluetoothMajorClass.AudioVideo)
                return;
            string name = string.IsNullOrWhiteSpace(device.Name) ? info.Name : device.Name;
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
            var found = new AudioDeviceInfo(name, battery);
            _ = _ui.BeginInvoke(() => Connected?.Invoke(found));
        }
        catch (Exception e)
        {
            Log.Warn($"reading a Bluetooth device failed: {e.Message}");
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
