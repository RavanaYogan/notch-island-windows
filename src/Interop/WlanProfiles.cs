using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace NotchIsland.Interop;

// The Wi-Fi networks Windows has saved, and joining one of them, through the native WLAN API. Unlike the list of
// nearby networks this needs no location access.
public static class WlanProfiles
{
    const int InterfaceInfoSize = 16 + 512 + 4;
    const int ProfileInfoSize = 512 + 4;

    public static IReadOnlyList<string> Saved()
    {
        var names = new List<string>();
        Use((handle, iface) =>
        {
            if (WlanGetProfileList(handle, ref iface, IntPtr.Zero, out IntPtr list) != 0)
                return;
            try
            {
                int count = Marshal.ReadInt32(list);
                for (int i = 0; i < count; i++)
                {
                    string name = Marshal.PtrToStringUni(list + 8 + i * ProfileInfoSize);
                    if (!string.IsNullOrEmpty(name) && !names.Contains(name))
                        names.Add(name);
                }
            }
            finally
            {
                WlanFreeMemory(list);
            }
        });
        return names;
    }

    public static bool Connect(string profile)
    {
        bool done = false;
        Use((handle, iface) =>
        {
            var parameters = new ConnectionParameters { Mode = 0, Profile = profile, BssType = 3 };
            done = WlanConnect(handle, ref iface, ref parameters, IntPtr.Zero) == 0;
        });
        return done;
    }

    public static void Disconnect() => Use((handle, iface) => WlanDisconnect(handle, ref iface, IntPtr.Zero));

    // Runs on the first Wi-Fi adapter.
    static void Use(Action<IntPtr, Guid> action)
    {
        if (WlanOpenHandle(2, IntPtr.Zero, out _, out IntPtr handle) != 0)
            return;
        try
        {
            if (WlanEnumInterfaces(handle, IntPtr.Zero, out IntPtr list) != 0)
                return;
            Guid iface;
            try
            {
                if (Marshal.ReadInt32(list) == 0)
                    return;
                iface = Marshal.PtrToStructure<Guid>(list + 8);
            }
            finally
            {
                WlanFreeMemory(list);
            }
            action(handle, iface);
        }
        finally
        {
            WlanCloseHandle(handle, IntPtr.Zero);
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct ConnectionParameters
    {
        public int Mode;
        [MarshalAs(UnmanagedType.LPWStr)] public string Profile;
        public IntPtr Ssid;
        public IntPtr DesiredBssids;
        public int BssType;
        public uint Flags;
    }

    [DllImport("wlanapi.dll")]
    static extern int WlanOpenHandle(uint clientVersion, IntPtr reserved, out uint negotiatedVersion, out IntPtr handle);

    [DllImport("wlanapi.dll")]
    static extern int WlanCloseHandle(IntPtr handle, IntPtr reserved);

    [DllImport("wlanapi.dll")]
    static extern int WlanEnumInterfaces(IntPtr handle, IntPtr reserved, out IntPtr list);

    [DllImport("wlanapi.dll")]
    static extern int WlanGetProfileList(IntPtr handle, ref Guid iface, IntPtr reserved, out IntPtr list);

    [DllImport("wlanapi.dll")]
    static extern int WlanConnect(IntPtr handle, ref Guid iface, ref ConnectionParameters parameters, IntPtr reserved);

    [DllImport("wlanapi.dll")]
    static extern int WlanDisconnect(IntPtr handle, ref Guid iface, IntPtr reserved);

    [DllImport("wlanapi.dll")]
    static extern void WlanFreeMemory(IntPtr memory);
}
