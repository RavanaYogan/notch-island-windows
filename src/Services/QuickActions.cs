using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.Win32;
using NotchIsland.Core;
using Windows.Networking.Connectivity;
using Windows.Networking.NetworkOperators;

namespace NotchIsland.Services;

// The switches behind the control centre's tiles that Windows' own quick settings has: night light, nearby sharing,
// live captions, the accessibility tools, projecting to a second screen, the mobile hotspot and energy saver.
// Everything here works on this machine only; nothing is sent anywhere.
public static class QuickActions
{
    static string System32 => Environment.GetFolderPath(Environment.SpecialFolder.System);

    // ---------------------------------------------------------------- Night light

    // Windows keeps night light's on/off state in a small record of its settings store. Switched on, the record carries
    // two extra bytes and a different flag; its time stamp must move forward or Windows ignores the change.
    const string NightLightKey = @"Software\Microsoft\Windows\CurrentVersion\CloudStore\Store\DefaultAccount\Current\" +
        @"default$windows.data.bluelightreduction.bluelightreductionstate\windows.data.bluelightreduction.bluelightreductionstate";

    public static bool? NightLightOn
    {
        get
        {
            var data = ReadNightLight();
            if (data == null || data.Length < 25)
                return null;
            return data[18] == 0x15;
        }
    }

    static byte[] ReadNightLight()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(NightLightKey);
            return key?.GetValue("Data") as byte[];
        }
        catch
        {
            return null;
        }
    }

    // Returns false when the record has a shape this does not know; the settings page is opened then.
    public static bool SetNightLight(bool on)
    {
        var data = ReadNightLight();
        if (data == null || data.Length < 41 || (data[18] != 0x15 && data[18] != 0x13))
            return false;
        bool isOn = data[18] == 0x15;
        if (isOn == on)
            return true;
        byte[] next;
        if (on)
        {
            next = new byte[data.Length + 2];
            Array.Copy(data, 0, next, 0, 23);
            next[23] = 0x10;
            next[24] = 0x00;
            Array.Copy(data, 23, next, 25, data.Length - 23);
            next[18] = 0x15;
        }
        else
        {
            if (data[23] != 0x10 || data[24] != 0x00)
                return false;
            next = new byte[data.Length - 2];
            Array.Copy(data, 0, next, 0, 23);
            Array.Copy(data, 25, next, 23, data.Length - 25);
            next[18] = 0x13;
        }
        for (int i = 10; i < 15; i++)
        {
            if (next[i] != 0xFF)
            {
                next[i]++;
                break;
            }
        }
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(NightLightKey, writable: true);
            if (key == null)
                return false;
            key.SetValue("Data", next, RegistryValueKind.Binary);
            return true;
        }
        catch (Exception e)
        {
            Log.Warn($"switching night light failed: {e.Message}");
            return false;
        }
    }

    // ---------------------------------------------------------------- Nearby sharing

    const string SharingKey = @"Software\Microsoft\Windows\CurrentVersion\CDP";

    // 0 off, 1 my devices only, 2 everyone nearby.
    public static bool NearbySharingOn => ReadSharing() > 0;

    static int ReadSharing()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(SharingKey);
            return key?.GetValue("NearShareChannelUserAuthzPolicy") is int value ? value : 0;
        }
        catch
        {
            return 0;
        }
    }

    public static void SetNearbySharing(bool on)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(SharingKey);
            key.SetValue("NearShareChannelUserAuthzPolicy", on ? 1 : 0, RegistryValueKind.DWord);
            if (on && key.GetValue("CdpSessionUserAuthzPolicy") is int session && session == 0)
                key.SetValue("CdpSessionUserAuthzPolicy", 1, RegistryValueKind.DWord);
        }
        catch (Exception e)
        {
            Log.Warn($"switching nearby sharing failed: {e.Message}");
        }
    }

    // ---------------------------------------------------------------- Tools that run as their own program

    public static bool IsRunning(string process) => Process.GetProcessesByName(process).Length > 0;

    // Every state the control centre's tiles show, read in one go off the UI thread: the process list is walked once
    // for all three tools that run as their own program (each walk can take tens of milliseconds).
    public static QuickState ReadState()
    {
        var running = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var process in Process.GetProcesses())
        {
            using (process)
                running.Add(process.ProcessName);
        }
        return new QuickState(NightLightOn, running.Contains("Magnify"), running.Contains("Narrator"), StickyKeysOn,
            running.Contains("LiveCaptions"), EnergySaverOn, NearbySharingOn);
    }

    public static bool LiveCaptionsOn => IsRunning("LiveCaptions");
    public static bool MagnifierOn => IsRunning("Magnify");
    public static bool NarratorOn => IsRunning("Narrator");

    public static void SetLiveCaptions(bool on) => SetProgram("LiveCaptions", "LiveCaptions.exe", on);
    public static void SetMagnifier(bool on) => SetProgram("Magnify", "Magnify.exe", on);
    public static void SetNarrator(bool on) => SetProgram("Narrator", "Narrator.exe", on);

    static void SetProgram(string process, string file, bool on)
    {
        try
        {
            if (on)
            {
                if (!IsRunning(process))
                    Process.Start(new ProcessStartInfo(Path.Combine(System32, file)) { UseShellExecute = true });
                return;
            }
            foreach (var running in Process.GetProcessesByName(process))
            {
                using (running)
                {
                    if (!running.CloseMainWindow() || !running.WaitForExit(1500))
                        running.Kill();
                }
            }
        }
        catch (Exception e)
        {
            Log.Warn($"switching {process} failed: {e.Message}");
        }
    }

    // ---------------------------------------------------------------- Sticky keys

    const uint SPI_GETSTICKYKEYS = 0x003A, SPI_SETSTICKYKEYS = 0x003B;
    const uint SKF_STICKYKEYSON = 0x1;
    const uint SPIF_UPDATEINIFILE = 0x1, SPIF_SENDCHANGE = 0x2;

    [StructLayout(LayoutKind.Sequential)]
    struct StickyKeys
    {
        public uint Size;
        public uint Flags;
    }

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool SystemParametersInfo(uint action, uint param, ref StickyKeys value, uint flags);

    public static bool StickyKeysOn
    {
        get
        {
            var value = new StickyKeys { Size = (uint)Marshal.SizeOf<StickyKeys>() };
            return SystemParametersInfo(SPI_GETSTICKYKEYS, value.Size, ref value, 0) && (value.Flags & SKF_STICKYKEYSON) != 0;
        }
    }

    public static void SetStickyKeys(bool on)
    {
        var value = new StickyKeys { Size = (uint)Marshal.SizeOf<StickyKeys>() };
        if (!SystemParametersInfo(SPI_GETSTICKYKEYS, value.Size, ref value, 0))
            return;
        value.Flags = on ? value.Flags | SKF_STICKYKEYSON : value.Flags & ~SKF_STICKYKEYSON;
        SystemParametersInfo(SPI_SETSTICKYKEYS, value.Size, ref value, SPIF_UPDATEINIFILE | SPIF_SENDCHANGE);
    }

    // ---------------------------------------------------------------- Project

    public enum ProjectMode { PcOnly, Duplicate, Extend, SecondOnly }

    public static void Project(ProjectMode mode)
    {
        string argument = mode switch
        {
            ProjectMode.PcOnly => "/internal",
            ProjectMode.Duplicate => "/clone",
            ProjectMode.Extend => "/extend",
            _ => "/external",
        };
        try
        {
            Process.Start(new ProcessStartInfo(Path.Combine(System32, "DisplaySwitch.exe"), argument) { UseShellExecute = false, CreateNoWindow = true });
        }
        catch (Exception e)
        {
            Log.Warn($"switching the display mode failed: {e.Message}");
        }
    }

    // ---------------------------------------------------------------- Energy saver

    [StructLayout(LayoutKind.Sequential)]
    struct PowerStatus
    {
        public byte AcLine, BatteryFlag, BatteryPercent, SaverFlag;
        public int LifeTime, FullLifeTime;
    }

    [DllImport("kernel32.dll")]
    static extern bool GetSystemPowerStatus(out PowerStatus status);

    // Windows offers no call to switch energy saver; its tile shows the state and opens its settings.
    public static bool EnergySaverOn => GetSystemPowerStatus(out var status) && status.SaverFlag == 1;

    // ---------------------------------------------------------------- Mobile hotspot

    static readonly TimeSpan HotspotLimit = TimeSpan.FromSeconds(20);

    static NetworkOperatorTetheringManager Hotspot()
    {
        var profile = NetworkInformation.GetInternetConnectionProfile();
        return profile == null ? null : NetworkOperatorTetheringManager.CreateFromConnectionProfile(profile);
    }

    // Null when this machine cannot share its connection (no connection, or no adapter able to host).
    public static Task<bool?> HotspotOnAsync() => Task.Run<bool?>(() =>
    {
        try
        {
            var manager = Hotspot();
            return manager == null ? null : manager.TetheringOperationalState == TetheringOperationalState.On;
        }
        catch
        {
            return null;
        }
    }).WaitAsync(TimeSpan.FromSeconds(5));

    public static Task<bool> SetHotspotAsync(bool on) => Task.Run(async () =>
    {
        try
        {
            var manager = Hotspot();
            if (manager == null)
                return false;
            var result = on
                ? await manager.StartTetheringAsync().AsTask().WaitAsync(HotspotLimit)
                : await manager.StopTetheringAsync().AsTask().WaitAsync(HotspotLimit);
            if (result.Status != TetheringOperationStatus.Success)
                Log.Warn($"switching the mobile hotspot: {result.Status}");
            return result.Status == TetheringOperationStatus.Success;
        }
        catch (Exception e)
        {
            Log.Warn($"switching the mobile hotspot failed: {e.Message}");
            return false;
        }
    });
}

public sealed record QuickState(bool? NightLight, bool Magnifier, bool Narrator, bool StickyKeys, bool LiveCaptions, bool EnergySaver, bool NearbySharing)
{
    public static readonly QuickState Unknown = new(null, false, false, false, false, false, false);
}
