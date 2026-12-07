using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using NotchIsland.Interop;

namespace NotchIsland.Services.Media;

// Finds the window a media session plays in, so clicking the cover can bring it to the front. Windows' media
// controls only name the app behind a session, so the app's windows are matched by its program (or its package for
// store apps), and among them the one whose title shows what is playing wins: a browser's window title is its
// shown tab's title, so a video playing in the shown tab is found exactly.
public static class PlayerWindow
{
    // App ids that do not name their program.
    static readonly Dictionary<string, string> KnownIds = new(StringComparer.OrdinalIgnoreCase)
    {
        ["308046B0AF4A39CB"] = "firefox",
        ["MSEdge"] = "msedge",
        ["Chrome"] = "chrome",
    };

    public static bool Show(string aumid, string title)
    {
        var window = Find(aumid, title);
        if (window == IntPtr.Zero)
            return false;
        AppWindows.Activate(window);
        return true;
    }

    public static IntPtr Find(string aumid, string title)
    {
        if (string.IsNullOrEmpty(aumid))
            return IntPtr.Zero;
        string program = ProgramOf(aumid);
        var names = new Dictionary<uint, (string Exe, string Package)>();
        IntPtr best = IntPtr.Zero, first = IntPtr.Zero;
        // AppWindows lists them front to back, so the first match is the one used last.
        foreach (var window in AppWindows.List())
        {
            Native.GetWindowThreadProcessId(window.Handle, out uint pid);
            if (!names.TryGetValue(pid, out var name))
                names[pid] = name = NameOf(pid);
            bool sameApp = string.Equals(name.Package, aumid, StringComparison.OrdinalIgnoreCase)
                || (program.Length > 0 && string.Equals(name.Exe, program, StringComparison.OrdinalIgnoreCase));
            if (!sameApp)
                continue;
            if (first == IntPtr.Zero)
                first = window.Handle;
            if (!string.IsNullOrWhiteSpace(title) && window.Title.Contains(title.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                best = window.Handle;
                break;
            }
        }
        return best != IntPtr.Zero ? best : first;
    }

    // "Spotify.exe" and "C:\...\vlc.exe" name their program; "Brave.ABC123" starts with it; store apps are matched
    // by package instead.
    static string ProgramOf(string aumid)
    {
        if (aumid.Contains('!'))
            return "";
        if (KnownIds.TryGetValue(aumid, out var known))
            return known;
        string last = aumid.Split('\\', '/').Last();
        if (last.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            return Path.GetFileNameWithoutExtension(last);
        return last.Split('.')[0];
    }

    static (string Exe, string Package) NameOf(uint pid)
    {
        string exe = "", package = "";
        try
        {
            using var process = Process.GetProcessById((int)pid);
            exe = process.ProcessName;
        }
        catch
        {
        }
        IntPtr handle = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (handle != IntPtr.Zero)
        {
            try
            {
                uint length = 256;
                var id = new StringBuilder((int)length);
                if (GetApplicationUserModelId(handle, ref length, id) == 0)
                    package = id.ToString();
            }
            catch
            {
            }
            finally
            {
                CloseHandle(handle);
            }
        }
        return (exe, package);
    }

    const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

    [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern int GetApplicationUserModelId(IntPtr process, ref uint length, StringBuilder id);
}
