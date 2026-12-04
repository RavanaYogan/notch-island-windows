using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using NotchIsland.Core;

namespace NotchIsland.Interop;

public sealed record AudioOutput(string Id, string Name, bool IsDefault);

// The speakers and headphones Windows can play through, and choosing the one it uses. Windows has no public call for
// changing the default device; its own sound settings use the policy-config interface used here.
public static class AudioOutputs
{
    const int ERender = 0;
    const int Active = 1;
    static readonly CoreAudio.PropertyKey FriendlyName = new() { FormatId = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), PropertyId = 14 };

    public static IReadOnlyList<AudioOutput> List()
    {
        var outputs = new List<AudioOutput>();
        try
        {
            var enumerator = (CoreAudio.IMMDeviceEnumerator)new CoreAudio.MMDeviceEnumeratorComObject();
            string defaultId = null;
            if (enumerator.GetDefaultAudioEndpoint(ERender, CoreAudio.EMultimedia, out var current) == 0 && current != null)
                current.GetId(out defaultId);
            if (enumerator.EnumAudioEndpoints(ERender, Active, out IntPtr listPointer) != 0 || listPointer == IntPtr.Zero)
                return outputs;
            var list = (IMMDeviceCollection)Marshal.GetObjectForIUnknown(listPointer);
            Marshal.Release(listPointer);
            list.GetCount(out uint count);
            for (uint i = 0; i < count; i++)
            {
                if (list.Item(i, out var device) != 0 || device == null || device.GetId(out string id) != 0)
                    continue;
                outputs.Add(new AudioOutput(id, NameOf(device) ?? "Speakers", id == defaultId));
            }
        }
        catch (Exception e)
        {
            Log.Warn($"listing sound outputs failed: {e.Message}");
        }
        return outputs;
    }

    static string NameOf(CoreAudio.IMMDevice device)
    {
        if (device.OpenPropertyStore(0, out IntPtr storePointer) != 0 || storePointer == IntPtr.Zero)
            return null;
        var store = (IPropertyStore)Marshal.GetObjectForIUnknown(storePointer);
        Marshal.Release(storePointer);
        var key = FriendlyName;
        var value = new PropVariant();
        try
        {
            if (store.GetValue(ref key, out value) != 0 || value.Type != 31 || value.Pointer == IntPtr.Zero)
                return null;
            return Marshal.PtrToStringUni(value.Pointer);
        }
        finally
        {
            PropVariantClear(ref value);
        }
    }

    // Makes the device the default for everything: games and media, communications and system sounds.
    public static bool SetDefault(string id)
    {
        try
        {
            var policy = (IPolicyConfig)new PolicyConfigComObject();
            bool done = true;
            for (int role = 0; role < 3; role++)
                done &= policy.SetDefaultEndpoint(id, role) == 0;
            return done;
        }
        catch (Exception e)
        {
            Log.Warn($"choosing the sound output failed: {e.Message}");
            return false;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct PropVariant
    {
        public ushort Type;
        public ushort Reserved1, Reserved2, Reserved3;
        public IntPtr Pointer;
        public IntPtr Extra;
    }

    [DllImport("ole32.dll")]
    static extern int PropVariantClear(ref PropVariant value);

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int Item(uint index, out CoreAudio.IMMDevice device);
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out CoreAudio.PropertyKey key);
        [PreserveSig] int GetValue(ref CoreAudio.PropertyKey key, out PropVariant value);
        [PreserveSig] int SetValue(ref CoreAudio.PropertyKey key, ref PropVariant value);
        [PreserveSig] int Commit();
    }

    [ComImport, Guid("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9")]
    class PolicyConfigComObject
    {
    }

    // Only SetDefaultEndpoint is called; the methods before it hold their places in the interface.
    [ComImport, Guid("F8679F50-850A-41CF-9C72-430F290290C8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPolicyConfig
    {
        [PreserveSig] int GetMixFormat(IntPtr a, IntPtr b);
        [PreserveSig] int GetDeviceFormat(IntPtr a, int b, IntPtr c);
        [PreserveSig] int ResetDeviceFormat(IntPtr a);
        [PreserveSig] int SetDeviceFormat(IntPtr a, IntPtr b, IntPtr c);
        [PreserveSig] int GetProcessingPeriod(IntPtr a, int b, IntPtr c, IntPtr d);
        [PreserveSig] int SetProcessingPeriod(IntPtr a, IntPtr b);
        [PreserveSig] int GetShareMode(IntPtr a, IntPtr b);
        [PreserveSig] int SetShareMode(IntPtr a, IntPtr b);
        [PreserveSig] int GetPropertyValue(IntPtr a, IntPtr b, IntPtr c);
        [PreserveSig] int SetPropertyValue(IntPtr a, IntPtr b, IntPtr c);
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string id, int role);
        [PreserveSig] int SetEndpointVisibility([MarshalAs(UnmanagedType.LPWStr)] string id, int visible);
    }
}
