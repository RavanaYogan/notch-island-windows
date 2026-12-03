using System;
using System.Linq;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;

namespace NotchIsland.Services;

public readonly record struct StatsSample(int CpuPercent, int MemoryPercent, double DownBytesPerSecond, double UpBytesPerSecond);

// CPU from GetSystemTimes, memory from GlobalMemoryStatusEx and network from the interface counters. Each sample
// compares with the previous one, so the first reading after a pause shows 0.
public sealed class SystemStats
{
    [StructLayout(LayoutKind.Sequential)]
    struct FILETIME
    {
        public uint Low, High;
        public ulong Value => ((ulong)High << 32) | Low;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll")] static extern bool GetSystemTimes(out FILETIME idle, out FILETIME kernel, out FILETIME user);
    [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX status);

    ulong _lastIdle, _lastTotal;
    long _lastReceived, _lastSent;
    DateTime _lastNetworkAt;

    public StatsSample Sample()
    {
        int cpu = 0;
        if (GetSystemTimes(out var idle, out var kernel, out var user))
        {
            ulong total = kernel.Value + user.Value; // kernel time includes idle time
            ulong idleDelta = idle.Value - _lastIdle, totalDelta = total - _lastTotal;
            if (_lastTotal != 0 && totalDelta > 0)
                cpu = (int)Math.Round(100.0 * (totalDelta - Math.Min(idleDelta, totalDelta)) / totalDelta);
            _lastIdle = idle.Value;
            _lastTotal = total;
        }

        var memory = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        int memoryPercent = 0;
        if (GlobalMemoryStatusEx(ref memory) && memory.ullTotalPhys > 0)
            memoryPercent = (int)Math.Round(100.0 * (memory.ullTotalPhys - memory.ullAvailPhys) / memory.ullTotalPhys);

        long received = 0, sent = 0;
        try
        {
            foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces().Where(IsCounted))
            {
                var stats = adapter.GetIPStatistics();
                received += stats.BytesReceived;
                sent += stats.BytesSent;
            }
        }
        catch (NetworkInformationException)
        {
        }
        var now = DateTime.UtcNow;
        double seconds = (now - _lastNetworkAt).TotalSeconds;
        double down = 0, up = 0;
        if (_lastNetworkAt != default && seconds > 0.2)
        {
            down = Math.Max(0, received - _lastReceived) / seconds;
            up = Math.Max(0, sent - _lastSent) / seconds;
        }
        _lastReceived = received;
        _lastSent = sent;
        _lastNetworkAt = now;
        return new StatsSample(Math.Clamp(cpu, 0, 100), Math.Clamp(memoryPercent, 0, 100), down, up);
    }

    // Loopback, tunnels and adapters that are down would only add noise, like /proc/net/dev's lo is skipped.
    static bool IsCounted(NetworkInterface adapter) =>
        adapter.OperationalStatus == OperationalStatus.Up &&
        adapter.NetworkInterfaceType != NetworkInterfaceType.Loopback &&
        adapter.NetworkInterfaceType != NetworkInterfaceType.Tunnel;

    public static string RateText(double bytesPerSecond)
    {
        if (bytesPerSecond >= 1048576)
            return $"{bytesPerSecond / 1048576:0.0} MB/s";
        if (bytesPerSecond >= 1024)
            return $"{Math.Round(bytesPerSecond / 1024)} KB/s";
        return $"{Math.Round(bytesPerSecond)} B/s";
    }
}
