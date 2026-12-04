using System;
using System.Linq;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;

namespace NotchIsland.Services;

// CPU and memory use and the network speed, read from Windows on this machine only. Each Sample compares with the
// previous one, so the first reading after a pause shows no speed.
public sealed class SystemStats
{
    ulong _idle, _kernel, _user;
    long _received, _sent;
    DateTime _sampledAt;

    public double Cpu { get; private set; }
    public double Memory { get; private set; }
    public double DownBytesPerSecond { get; private set; }
    public double UpBytesPerSecond { get; private set; }

    public void Sample()
    {
        var now = DateTime.UtcNow;
        double seconds = (now - _sampledAt).TotalSeconds;
        bool fresh = _sampledAt != default && seconds is > 0.2 and < 10;

        if (GetSystemTimes(out var idleTime, out var kernelTime, out var userTime))
        {
            ulong idle = idleTime.Value, kernel = kernelTime.Value, user = userTime.Value;
            if (_sampledAt != default)
            {
                // Kernel time includes idle time.
                ulong total = (kernel - _kernel) + (user - _user);
                ulong busy = total - (idle - _idle);
                if (total > 0)
                    Cpu = Math.Clamp(100.0 * busy / total, 0, 100);
            }
            (_idle, _kernel, _user) = (idle, kernel, user);
        }

        var memory = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        if (GlobalMemoryStatusEx(ref memory))
            Memory = memory.Load;

        long received = 0, sent = 0;
        try
        {
            foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces().Where(a =>
                         a.OperationalStatus == OperationalStatus.Up &&
                         a.NetworkInterfaceType is not NetworkInterfaceType.Loopback and not NetworkInterfaceType.Tunnel))
            {
                var stats = adapter.GetIPStatistics();
                received += stats.BytesReceived;
                sent += stats.BytesSent;
            }
        }
        catch
        {
            // An adapter that goes away mid-read gives no speed this time.
        }
        if (fresh)
        {
            DownBytesPerSecond = Math.Max(0, (received - _received) / seconds);
            UpBytesPerSecond = Math.Max(0, (sent - _sent) / seconds);
        }
        else
        {
            DownBytesPerSecond = UpBytesPerSecond = 0;
        }
        (_received, _sent, _sampledAt) = (received, sent, now);
    }

    // "52 KB/s", "1.4 MB/s".
    public static string Speed(double bytesPerSecond)
    {
        if (bytesPerSecond >= 1024 * 1024)
            return $"{bytesPerSecond / (1024 * 1024):0.0} MB/s";
        return $"{Math.Round(bytesPerSecond / 1024)} KB/s";
    }

    [StructLayout(LayoutKind.Sequential)]
    struct FileTime
    {
        public uint Low;
        public uint High;
        public ulong Value => ((ulong)High << 32) | Low;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MemoryStatus
    {
        public uint Length;
        public uint Load;
        public ulong TotalPhysical;
        public ulong AvailablePhysical;
        public ulong TotalPageFile;
        public ulong AvailablePageFile;
        public ulong TotalVirtual;
        public ulong AvailableVirtual;
        public ulong AvailableExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetSystemTimes(out FileTime idle, out FileTime kernel, out FileTime user);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
}
