using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Windows.Threading;
using Microsoft.Win32;
using NotchIsland.Core;

namespace NotchIsland.Services;

// The ASUS laptop operating modes, as Armoury Crate offers them: Windows, Silent, Performance and Turbo.
//
// The fan and power profile lives in the firmware's "throttle thermal policy" (0 Performance, 1 Turbo, 2 Silent), which
// the ASUS ACPI driver lets any user set through \\.\ATKACPI, the same way Fn+F5 does. Armoury Crate also moves
// Windows' power mode along with it (Silent: best power efficiency, Performance: balanced, Turbo: best performance),
// and so does this. Windows mode leaves Windows' power mode alone and the profile follows it instead.
//
// Like Armoury Crate, a mode is kept for each power source: unplugging switches to the battery's mode. A mode picked
// in Armoury Crate or with Fn+F5 is noticed through Armoury Crate's own saved modes, the moment Armoury Crate writes
// them (Windows signals the change), and the notch shows it.
//
// Shown only where the machine has these modes: an ASUS PC (by its BIOS) whose ACPI driver reports the thermal policy
// as present. Anything else (another make, no ATKACPI device, a model without the policy or one that answers
// "unsupported") leaves IsAvailable false and nothing is shown. Windows mode is offered only where Windows' power mode
// can be read, since it follows it.
public sealed class PerformanceModeService : IDisposable
{
    const uint ThermalPolicyDevice = 0x00120075;
    const uint PresenceBit = 0x00010000;
    // What the ASUS ACPI methods answer for a device or method the firmware does not have.
    const uint Unsupported = 0xFFFFFFFE;
    const uint Failed = 0xFFFFFFFF;
    const int PolicyPerformance = 0, PolicyTurbo = 1, PolicySilent = 2;
    const string ArmouryKey = @"SOFTWARE\ASUS\Armoury Crate Service\ThrottlePlugin\ROG ATKStatus";
    // Newer Armoury Crate keeps the mode picked in its own window here, one bit per mode in its tab order, and no longer
    // updates the ATKStatus values above.
    const string ArmouryExternalKey = @"SOFTWARE\ASUS\Armoury Crate Service\ThrottlePlugin\External";

    // Windows' power mode overlays (Settings > System > Power > Power mode).
    static readonly Guid BestEfficiency = new("961cc777-2547-4f9d-8174-7d86181b8a7a");
    static readonly Guid BetterBattery = new("3af9b8d9-7c97-431d-ad78-34a8bfea439f");
    static readonly Guid Balanced = Guid.Empty;
    static readonly Guid BestPerformance = new("ded574b5-45a0-4f42-8737-46345c09c238");

    readonly Dispatcher _ui;
    readonly NotchSettings _settings;
    readonly DispatcherTimer _watch = new() { Interval = TimeSpan.FromSeconds(3) };
    readonly DispatcherTimer _afterPlug = new() { Interval = TimeSpan.FromSeconds(2.5) };
    readonly object _firmware = new();
    // Set on Dispose: ends the thread that waits for Armoury Crate's saved modes to change.
    readonly ManualResetEvent _stop = new(false);
    bool _sample;
    bool? _pluggedIn;
    int? _armouryAc, _armouryDc, _armourySelected;
    int _appliedPolicy = -1;
    // When a mode was last put into the firmware here. Armoury Crate can put its own mode back right after; within this
    // window that is undone, later a firmware change is taken as Fn+F5.
    DateTime _appliedAt = DateTime.MinValue;
    static readonly TimeSpan HoldWindow = TimeSpan.FromSeconds(20);
    bool _reading;
    int _reapplied;
    // Set once a read right after a write gave back what was written: only then is the firmware's answer trusted.
    volatile bool _readsBack;

    public PerformanceModeService(Dispatcher ui, NotchSettings settings)
    {
        _ui = ui;
        _settings = settings;
        _watch.Tick += (_, _) => Watch();
        _afterPlug.Tick += (_, _) =>
        {
            _afterPlug.Stop();
            // Armoury Crate switches to its own mode for the new power source; this one comes after it and wins.
            ShowSource(apply: true, announce: true);
        };
    }

    public bool IsAvailable { get; private set; }
    public PerformanceMode Mode { get; private set; } = PerformanceMode.Performance;

    // The modes this machine has, in menu order.
    public IReadOnlyList<PerformanceMode> Modes { get; private set; } = Array.Empty<PerformanceMode>();

    // Raised on the UI thread when the mode changes. True when it should be shown (Armoury Crate, Fn+F5, the
    // charger), false for the first reading at start.
    public event Action<bool> Changed;

    public static string NameOf(PerformanceMode mode) => mode switch
    {
        PerformanceMode.Windows => "Windows",
        PerformanceMode.Silent => "Silent",
        PerformanceMode.Turbo => "Turbo",
        _ => "Performance",
    };

    // Snapshot renders show the switch without touching the hardware.
    public void UseSample()
    {
        _sample = true;
        IsAvailable = true;
        Modes = new[] { PerformanceMode.Windows, PerformanceMode.Silent, PerformanceMode.Performance, PerformanceMode.Turbo };
        Mode = PerformanceMode.Performance;
        Changed?.Invoke(false);
    }

    public void Start()
    {
        if (_sample)
            return;
        Task.Run(() =>
        {
            bool found = HasThermalPolicy();
            bool windowsMode = found && CanReadOverlay();
            _ui.BeginInvoke(() =>
            {
                if (!found)
                    return;
                var modes = new List<PerformanceMode>();
                if (windowsMode)
                    modes.Add(PerformanceMode.Windows);
                modes.AddRange(new[] { PerformanceMode.Silent, PerformanceMode.Performance, PerformanceMode.Turbo });
                Modes = modes;
                IsAvailable = true;
                Log.Info($"operating modes: {string.Join(", ", modes.Select(NameOf))}");
                (_armouryAc, _armouryDc) = ReadArmoury();
                _armourySelected = ReadArmourySelected();
                _pluggedIn = PluggedIn();
                if (FromSelected(_armourySelected) is PerformanceMode armouryMode)
                {
                    // Armoury Crate is in charge of the mode: show the one it has on, as is.
                    Log.Info($"Armoury Crate mode: {NameOf(armouryMode)}");
                    Remember(armouryMode, _pluggedIn.Value);
                    ShowSource(apply: false, announce: false);
                }
                else
                {
                    // A mode picked here before is put back; otherwise the one Armoury Crate has on now is shown as is.
                    ShowSource(apply: Saved(_pluggedIn.Value) != null, announce: false);
                }
                SystemEvents.PowerModeChanged += OnPowerModeChanged;
                SystemEvents.PowerModeChanged += OnResume;
                _watch.Start();
                WatchArmouryKeys();
                Changed?.Invoke(false);
            });
        });
    }

    // Armoury Crate writes the mode picked in its window or with Fn+F5 to its registry keys. Windows signals each
    // change, so it shows at once instead of at the next three-second check; the timer stays for anything else (the
    // firmware changed without Armoury Crate, Windows' power mode in Windows mode).
    void WatchArmouryKeys()
    {
        var thread = new Thread(() =>
        {
            var keys = new List<RegistryKey>();
            try
            {
                foreach (string name in new[] { ArmouryExternalKey, ArmouryKey })
                {
                    if (Registry.LocalMachine.OpenSubKey(name, RegistryKeyPermissionCheck.ReadSubTree, RegistryRights.ReadKey) is RegistryKey key)
                        keys.Add(key);
                }
                if (keys.Count == 0)
                    return;
                var changed = keys.Select(_ => new AutoResetEvent(false)).ToArray();
                var waitOn = changed.Cast<WaitHandle>().Append(_stop).ToArray();
                for (int i = 0; i < keys.Count; i++)
                    Arm(keys[i], changed[i]);
                while (true)
                {
                    int hit = WaitHandle.WaitAny(waitOn);
                    if (hit >= keys.Count)
                        return;
                    // Armoury Crate writes several values one after another; read them once it is done.
                    if (_stop.WaitOne(150))
                        return;
                    Arm(keys[hit], changed[hit]);
                    _ui.BeginInvoke(Watch);
                }
            }
            catch (Exception e)
            {
                Log.Warn($"watching Armoury Crate's modes failed: {e.Message}");
            }
            finally
            {
                foreach (var key in keys)
                    key.Dispose();
            }
        })
        { IsBackground = true, Name = "operating-mode-watch" };
        thread.Start();
    }

    static void Arm(RegistryKey key, AutoResetEvent changed)
    {
        int error = RegNotifyChangeKeyValue(key.Handle, false, RegNotifyChangeLastSet, changed.SafeWaitHandle, true);
        if (error != 0)
            throw new InvalidOperationException($"RegNotifyChangeKeyValue answered {error}");
    }

    // The mode for the power source in use: the one picked here, else Armoury Crate's.
    void ShowSource(bool apply, bool announce)
    {
        bool plugged = _pluggedIn ?? PluggedIn();
        var mode = Saved(plugged) ?? ArmouryMode(plugged) ?? PerformanceMode.Performance;
        bool changed = mode != Mode;
        Mode = mode;
        if (apply)
            Apply(setWindowsPowerMode: true);
        if (changed)
        {
            if (announce)
                Log.Info($"operating mode pill: {NameOf(mode)}");
            Changed?.Invoke(announce);
        }
    }

    // Keeps the mode for the power source in use. Where Armoury Crate has a single selected mode for both sources, it
    // is kept for both, so plugging in or out does not bring an older pick back.
    void Remember(PerformanceMode mode, bool plugged)
    {
        string key = Key(mode);
        if (_armourySelected != null)
        {
            _settings.Set("performanceModeAc", key);
            _settings.Set("performanceModeDc", key);
        }
        else
            _settings.Set(plugged ? "performanceModeAc" : "performanceModeDc", key);
    }

    // The mode Armoury Crate has on now. Newer versions keep it in SelectedMode and leave the older per-source values
    // stale, so those are read only where SelectedMode is missing.
    PerformanceMode? ArmouryMode(bool plugged) =>
        _armourySelected != null ? FromSelected(_armourySelected) : FromPolicy(plugged ? _armouryAc : _armouryDc);

    PerformanceMode? Saved(bool plugged) => Parse(_settings.GetString(plugged ? "performanceModeAc" : "performanceModeDc")) is PerformanceMode mode && Modes.Contains(mode) ? mode : null;

    // An ASUS machine whose firmware has the thermal policy: the ACPI driver answers with the presence bit set, not
    // with "unsupported".
    static bool HasThermalPolicy()
    {
        try
        {
            using var bios = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
            string maker = $"{bios?.GetValue("SystemManufacturer")} {bios?.GetValue("BaseBoardManufacturer")}";
            if (!maker.Contains("ASUS", StringComparison.OrdinalIgnoreCase))
                return false;
            uint status = Atk.Get(ThermalPolicyDevice);
            return status != Unsupported && status != Failed && (status & PresenceBit) != 0;
        }
        catch
        {
            return false;
        }
    }

    static bool CanReadOverlay()
    {
        try
        {
            return PowerGetEffectiveOverlayScheme(out _) == 0;
        }
        catch
        {
            return false;
        }
    }

    void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode != PowerModes.StatusChange)
            return;
        _ui.BeginInvoke(() =>
        {
            bool plugged = PluggedIn();
            if (plugged == _pluggedIn)
                return;
            _pluggedIn = plugged;
            _afterPlug.Stop();
            _afterPlug.Start();
        });
    }

    // Waking from sleep can leave the firmware on its default profile.
    void OnResume(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode != PowerModes.Resume)
            return;
        _ui.BeginInvoke(() =>
        {
            _appliedPolicy = -1;
            _afterPlug.Stop();
            _afterPlug.Start();
        });
    }

    // Every few seconds: did Armoury Crate (or Fn+F5) pick a mode, and in Windows mode, did Windows' power mode move?
    void Watch()
    {
        var (ac, dc) = ReadArmoury();
        bool plugged = _pluggedIn ?? PluggedIn();
        bool outside = false;
        int? selected = ReadArmourySelected();
        if (selected != null)
        {
            // SelectedMode is what Armoury Crate's window and Fn+F5 move; the per-source values are stale there.
            if (selected != _armourySelected && FromSelected(selected) is PerformanceMode selectedMode)
            {
                Log.Info($"Armoury Crate mode: {NameOf(selectedMode)} (SelectedMode {selected})");
                Remember(selectedMode, plugged);
                outside = true;
            }
        }
        else
        {
            if (ac != _armouryAc && FromPolicy(ac) is PerformanceMode acMode)
            {
                _settings.Set("performanceModeAc", Key(acMode));
                outside |= plugged;
            }
            if (dc != _armouryDc && FromPolicy(dc) is PerformanceMode dcMode)
            {
                _settings.Set("performanceModeDc", Key(dcMode));
                outside |= !plugged;
            }
        }
        _armouryAc = ac;
        _armouryDc = dc;
        _armourySelected = selected;
        if (outside)
        {
            // Armoury Crate has already put it into effect.
            var mode = Saved(plugged) ?? Mode;
            _appliedPolicy = mode == PerformanceMode.Windows ? -1 : PolicyOf(mode);
            if (mode != Mode)
            {
                Mode = mode;
                Log.Info($"operating mode pill: {NameOf(mode)}");
                Changed?.Invoke(true);
            }
        }
        if (Mode == PerformanceMode.Windows)
            Apply(setWindowsPowerMode: false);
        else if (!outside)
            CheckFirmware();
    }

    // The firmware's profile is read back: one Armoury Crate put back just after a pick here is undone, one changed
    // later (Fn+F5 without Armoury Crate) is shown.
    void CheckFirmware()
    {
        if (_sample || _reading || _appliedPolicy < 0 || !_readsBack)
            return;
        _reading = true;
        Task.Run(() =>
        {
            int? policy = ReadPolicy();
            _ui.BeginInvoke(() =>
            {
                _reading = false;
                if (policy is not int current || current == _appliedPolicy || Mode == PerformanceMode.Windows)
                    return;
                if (DateTime.UtcNow - _appliedAt < HoldWindow)
                {
                    if (_reapplied >= 3)
                        return;
                    _reapplied++;
                    Log.Warn($"firmware went back to policy {current}, putting {NameOf(Mode)} again");
                    var appliedAt = _appliedAt;
                    _appliedPolicy = -1;
                    Apply(setWindowsPowerMode: false);
                    _appliedAt = appliedAt;
                }
                else if (FromPolicy(current) is PerformanceMode mode)
                {
                    Log.Info($"firmware moved to {NameOf(mode)}");
                    _appliedPolicy = current;
                    Remember(mode, _pluggedIn ?? PluggedIn());
                    if (mode != Mode)
                    {
                        Mode = mode;
                        Changed?.Invoke(true);
                    }
                }
            });
        });
    }

    static int? ReadPolicy()
    {
        try
        {
            uint status = Atk.Get(ThermalPolicyDevice);
            if (status == Unsupported || status == Failed || (status & PresenceBit) == 0)
                return null;
            return (int)(status & 0xFF);
        }
        catch
        {
            return null;
        }
    }

    // Puts the mode into effect: the firmware profile, and Windows' power mode with it (except in Windows mode, where
    // the profile follows Windows' power mode instead).
    void Apply(bool setWindowsPowerMode)
    {
        if (_sample)
            return;
        var mode = Mode;
        int policy;
        if (mode == PerformanceMode.Windows)
        {
            var overlay = ReadOverlay();
            policy = overlay == BestPerformance ? PolicyTurbo : overlay == BestEfficiency || overlay == BetterBattery ? PolicySilent : PolicyPerformance;
        }
        else
        {
            policy = PolicyOf(mode);
            if (setWindowsPowerMode)
                SetOverlay(mode == PerformanceMode.Silent ? BestEfficiency : mode == PerformanceMode.Turbo ? BestPerformance : Balanced);
        }
        if (policy == _appliedPolicy)
            return;
        _appliedPolicy = policy;
        _appliedAt = DateTime.UtcNow;
        Task.Run(() =>
        {
            lock (_firmware)
            {
                try
                {
                    uint result = Atk.Set(ThermalPolicyDevice, (uint)policy);
                    int? now = ReadPolicy();
                    Log.Info($"{NameOf(mode)} mode: firmware policy {policy}, answer 0x{result:X}, reads back {(now?.ToString() ?? "nothing")}");
                    if (now == policy)
                        _readsBack = true;
                    if (result != 1 && now != policy)
                        throw new InvalidOperationException($"firmware answered 0x{result:X}");
                }
                catch (Exception e)
                {
                    Log.Warn($"setting the {NameOf(mode)} mode failed: {e.Message}");
                    _ui.BeginInvoke(() => _appliedPolicy = -1);
                }
            }
        });
    }

    static int PolicyOf(PerformanceMode mode) => mode switch
    {
        PerformanceMode.Silent => PolicySilent,
        PerformanceMode.Turbo => PolicyTurbo,
        _ => PolicyPerformance,
    };

    // Armoury Crate keeps its modes as the firmware's numbers. Others (its Windows or Manual mode) are not mapped.
    static PerformanceMode? FromPolicy(int? policy) => policy switch
    {
        PolicyPerformance => PerformanceMode.Performance,
        PolicyTurbo => PerformanceMode.Turbo,
        PolicySilent => PerformanceMode.Silent,
        _ => null,
    };

    static PerformanceMode? FromSelected(int? selected) => selected switch
    {
        1 => PerformanceMode.Windows,
        2 => PerformanceMode.Silent,
        4 => PerformanceMode.Performance,
        8 => PerformanceMode.Turbo,
        _ => null,
    };

    static int? ReadArmourySelected()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(ArmouryExternalKey);
            return key?.GetValue("SelectedMode") as int?;
        }
        catch
        {
            return null;
        }
    }

    static string Key(PerformanceMode mode) => NameOf(mode).ToLowerInvariant();

    static PerformanceMode? Parse(string key) => key switch
    {
        "windows" => PerformanceMode.Windows,
        "silent" => PerformanceMode.Silent,
        "performance" => PerformanceMode.Performance,
        "turbo" => PerformanceMode.Turbo,
        _ => null,
    };

    static bool PluggedIn() => SystemInformation.PowerStatus.PowerLineStatus != PowerLineStatus.Offline;

    static (int?, int?) ReadArmoury()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(ArmouryKey);
            return (key?.GetValue("ThrottleModeOnAC") as int?, key?.GetValue("ThrottleModeOnDC") as int?);
        }
        catch
        {
            return (null, null);
        }
    }

    static Guid ReadOverlay()
    {
        try
        {
            return PowerGetEffectiveOverlayScheme(out var overlay) == 0 ? overlay : Balanced;
        }
        catch
        {
            return Balanced;
        }
    }

    static void SetOverlay(Guid overlay)
    {
        try
        {
            if (ReadOverlay() != overlay)
                PowerSetActiveOverlayScheme(overlay);
        }
        catch (Exception e)
        {
            Log.Warn($"setting Windows' power mode failed: {e.Message}");
        }
    }

    public void Dispose()
    {
        _stop.Set();
        _watch.Stop();
        _afterPlug.Stop();
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        SystemEvents.PowerModeChanged -= OnResume;
    }

    const int RegNotifyChangeLastSet = 0x4;

    [DllImport("advapi32.dll")]
    static extern int RegNotifyChangeKeyValue(Microsoft.Win32.SafeHandles.SafeRegistryHandle key, bool watchSubtree, int filter, Microsoft.Win32.SafeHandles.SafeWaitHandle changed, bool asynchronous);

    [DllImport("powrprof.dll")]
    static extern uint PowerGetEffectiveOverlayScheme(out Guid overlay);

    [DllImport("powrprof.dll")]
    static extern uint PowerSetActiveOverlayScheme(Guid overlay);

    // The ASUS ACPI driver's methods: DSTS reads a device's status, DEVS sets it.
    static class Atk
    {
        const uint ControlCode = 0x0022240C;
        const uint Dsts = 0x53545344;
        const uint Devs = 0x53564544;

        public static uint Get(uint device) => BitConverter.ToUInt32(Call(Dsts, device, 0, 16), 0);

        // The firmware answers 1 when it took the value.
        public static uint Set(uint device, uint value) => BitConverter.ToUInt32(Call(Devs, device, value, 16), 0);

        static byte[] Call(uint method, uint device, uint value, int outputLength)
        {
            using var handle = CreateFile(@"\\.\ATKACPI", 0xC0000000, 3, IntPtr.Zero, 3, 0x80, IntPtr.Zero);
            if (handle.IsInvalid)
                throw new InvalidOperationException($"no ATKACPI device ({Marshal.GetLastWin32Error()})");
            var input = new byte[16];
            BitConverter.GetBytes(method).CopyTo(input, 0);
            BitConverter.GetBytes(8u).CopyTo(input, 4);
            BitConverter.GetBytes(device).CopyTo(input, 8);
            BitConverter.GetBytes(value).CopyTo(input, 12);
            var output = new byte[outputLength];
            if (!DeviceIoControl(handle, ControlCode, input, (uint)input.Length, output, (uint)output.Length, out _, IntPtr.Zero))
                throw new InvalidOperationException($"ATKACPI call failed ({Marshal.GetLastWin32Error()})");
            return output;
        }

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool DeviceIoControl(Microsoft.Win32.SafeHandles.SafeFileHandle device, uint code, byte[] input, uint inputLength, byte[] output, uint outputLength, out uint returned, IntPtr overlapped);
    }
}

public enum PerformanceMode
{
    Windows,
    Silent,
    Performance,
    Turbo,
}
