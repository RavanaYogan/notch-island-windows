using System;
using System.Runtime.InteropServices;
using NotchIsland.Core;

namespace NotchIsland.Interop;

// Connects or disconnects paired Bluetooth headphones and speakers, the way the Connect button in Windows' Bluetooth
// settings does: the Bluetooth audio driver behind each sound device takes a one-shot "reconnect" or "disconnect"
// request. The sound device is found through Core Audio's device topology: every speaker or microphone leads to the
// kernel filter that drives it, and a Bluetooth filter's id holds the device's address.
public static class BluetoothAudioLink
{
    const int EAll = 2;
    const int AnyState = 0xF;
    const uint KsPropertyGet = 1;
    const uint OneShotReconnect = 0;
    const uint OneShotDisconnect = 1;
    static readonly Guid IidDeviceTopology = new("2A07407E-6497-4A18-9787-32F79BD0D98F");
    static readonly Guid IidKsControl = new("28F54685-06FD-11D2-B27A-00A0C9223196");
    static readonly Guid BluetoothAudioProperties = new("7FA06C40-B8F6-4C7E-8556-E8C33A12E54D");

    // address: the device's 12 hex digits without separators. Returns false when no sound device of it was found.
    // Call it off the UI thread: the driver can take a moment to answer.
    public static bool Set(string address, bool connect)
    {
        if (string.IsNullOrEmpty(address))
            return false;
        bool done = false;
        try
        {
            var enumerator = (CoreAudio.IMMDeviceEnumerator)new CoreAudio.MMDeviceEnumeratorComObject();
            if (enumerator.EnumAudioEndpoints(EAll, AnyState, out IntPtr listPointer) != 0 || listPointer == IntPtr.Zero)
                return false;
            var list = (IMMDeviceCollection)Marshal.GetObjectForIUnknown(listPointer);
            Marshal.Release(listPointer);
            list.GetCount(out uint count);
            for (uint i = 0; i < count && !done; i++)
            {
                if (list.Item(i, out var device) != 0 || device == null)
                    continue;
                try
                {
                    done = TrySend(device, address, connect);
                }
                catch (Exception e)
                {
                    Log.Warn($"asking a Bluetooth sound device failed: {e.Message}");
                }
            }
        }
        catch (Exception e)
        {
            Log.Warn($"finding Bluetooth sound devices failed: {e.Message}");
        }
        return done;
    }

    static bool TrySend(CoreAudio.IMMDevice device, string address, bool connect)
    {
        var iid = IidDeviceTopology;
        if (device.Activate(ref iid, CoreAudio.ClsctxAll, IntPtr.Zero, out object topologyObject) != 0)
            return false;
        var topology = (IDeviceTopology)topologyObject;
        if (topology.GetConnector(0, out var connector) != 0 || connector == null)
            return false;
        if (connector.GetConnectedTo(out var other) != 0 || other is not IPart part)
            return false;
        if (part.GetTopologyObject(out var filter) != 0 || filter == null || filter.GetDeviceId(out string filterId) != 0 || filterId == null)
            return false;
        string id = filterId.ToLowerInvariant();
        if (!id.Contains("bth") || !id.Contains(address.ToLowerInvariant()))
            return false;
        var ksIid = IidKsControl;
        if (part.Activate(CoreAudio.ClsctxAll, ref ksIid, out object ksObject) != 0 || ksObject is not IKsControl control)
            return false;
        var property = new KsProperty { Set = BluetoothAudioProperties, Id = connect ? OneShotReconnect : OneShotDisconnect, Flags = KsPropertyGet };
        int hr = control.KsProperty(ref property, (uint)Marshal.SizeOf<KsProperty>(), IntPtr.Zero, 0, out _);
        if (hr != 0)
            Log.Warn($"the Bluetooth audio driver answered 0x{hr:X8}");
        return true;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct KsProperty
    {
        public Guid Set;
        public uint Id;
        public uint Flags;
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int Item(uint index, out CoreAudio.IMMDevice device);
    }

    [ComImport, Guid("2A07407E-6497-4A18-9787-32F79BD0D98F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDeviceTopology
    {
        [PreserveSig] int GetConnectorCount(out uint count);
        [PreserveSig] int GetConnector(uint index, out IConnector connector);
        [PreserveSig] int GetSubunitCount(out uint count);
        [PreserveSig] int GetSubunit(uint index, out IntPtr subunit);
        [PreserveSig] int GetPartById(uint id, out IntPtr part);
        [PreserveSig] int GetDeviceId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetSignalPath(IntPtr from, IntPtr to, int rejectMixedPaths, out IntPtr parts);
    }

    [ComImport, Guid("9C2C4058-23F5-41DE-877A-DF3AF236A09E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IConnector
    {
        [PreserveSig] int GetConnectorType(out int type);
        [PreserveSig] int GetDataFlow(out int flow);
        [PreserveSig] int ConnectTo(IntPtr other);
        [PreserveSig] int Disconnect();
        [PreserveSig] int IsConnected(out int connected);
        [PreserveSig] int GetConnectedTo(out IConnector other);
        [PreserveSig] int GetConnectorIdConnectedTo([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetDeviceIdConnectedTo([MarshalAs(UnmanagedType.LPWStr)] out string id);
    }

    [ComImport, Guid("AE2DE0E4-5BCA-4F2D-AA46-5D13F8FDB3A9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPart
    {
        [PreserveSig] int GetName([MarshalAs(UnmanagedType.LPWStr)] out string name);
        [PreserveSig] int GetLocalId(out uint id);
        [PreserveSig] int GetGlobalId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetPartType(out int type);
        [PreserveSig] int GetSubType(out Guid subType);
        [PreserveSig] int GetControlInterfaceCount(out uint count);
        [PreserveSig] int GetControlInterface(uint index, out IntPtr control);
        [PreserveSig] int EnumPartsIncoming(out IntPtr parts);
        [PreserveSig] int EnumPartsOutgoing(out IntPtr parts);
        [PreserveSig] int GetTopologyObject(out IDeviceTopology topology);
        [PreserveSig] int Activate(int clsContext, ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object instance);
        [PreserveSig] int RegisterControlChangeCallback(ref Guid iid, IntPtr callback);
        [PreserveSig] int UnregisterControlChangeCallback(IntPtr callback);
    }

    [ComImport, Guid("28F54685-06FD-11D2-B27A-00A0C9223196"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IKsControl
    {
        [PreserveSig] int KsProperty(ref KsProperty property, uint propertyLength, IntPtr data, uint dataLength, out uint returned);
        [PreserveSig] int KsMethod(IntPtr method, uint methodLength, IntPtr data, uint dataLength, out uint returned);
        [PreserveSig] int KsEvent(IntPtr ksEvent, uint eventLength, IntPtr data, uint dataLength, out uint returned);
    }
}
