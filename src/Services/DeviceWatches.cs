using System;
using System.Collections.Generic;

namespace NotchIsland.Services;

public sealed record BatteryReading(int Percent, bool IsCharging, bool IsPluggedIn, bool IsFull, double SecondsToEmpty, double SecondsToFull);
public sealed record BluetoothDevice(string Id, string Name, string Glyph, int? Battery);
public sealed record TransferInfo(string Id, string Name, double? Progress, string Detail);

// STUB: replaced by the devices module. Current is null on machines without a battery.
public sealed class BatteryWatch : IDisposable
{
    public BatteryReading Current => null;
    public event Action<BatteryReading> Changed;
    public void Start() { }
    public void Dispose() { }
    void Silence() => Changed?.Invoke(null);
}

// STUB: replaced by the devices module.
public sealed class BluetoothWatch : IDisposable
{
    public IReadOnlyList<BluetoothDevice> Connected => Array.Empty<BluetoothDevice>();
    public event Action Changed;
    public event Action<BluetoothDevice> DeviceConnected;
    public void Start() { }
    public void Dispose() { }
    void Silence() { Changed?.Invoke(); DeviceConnected?.Invoke(null); }
}

// STUB: replaced by the transfers module.
public sealed class TransferWatch : IDisposable
{
    public IReadOnlyList<TransferInfo> Transfers => Array.Empty<TransferInfo>();
    public event Action Changed;
    public event Action<string> Finished;   // file name
    public void Start() { }
    public void Dispose() { }
    void Silence() { Changed?.Invoke(); Finished?.Invoke(null); }
}

public enum LevelKind { Volume, Brightness, Microphone }
public sealed record LevelReading(LevelKind Kind, double Level, bool IsMuted);

// STUB: replaced by the control centre module. Raised when the volume or brightness changes (keys, sliders, apps).
public sealed class LevelWatch : IDisposable
{
    public event Action<LevelReading> LevelChanged;
    public void Start() { }
    public void Dispose() { }
    void Silence() => LevelChanged?.Invoke(null);
}
