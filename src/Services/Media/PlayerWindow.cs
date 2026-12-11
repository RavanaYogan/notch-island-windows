using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;
using NotchIsland.Core;
using NotchIsland.Interop;

namespace NotchIsland.Services.Media;

// Finds the window a media session plays in, so clicking the cover can bring it to the front. Windows' media
// controls only name the app behind a session, so the app's windows are matched by its program (or its package for
// store apps), and among them the one whose title shows what is playing wins: a browser's window title is its
// shown tab's title, so a video playing in the shown tab is found exactly. When the video plays in a tab behind
// another one, that tab is found in the browser's tab strip and picked, so the click lands on the video itself.
public static class PlayerWindow
{
    // How deep the tab strip may lie under a browser window, in UI Automation's control view.
    const int TabSearchDepth = 14;

    // App ids that do not name their program.
    static readonly Dictionary<string, string> KnownIds = new(StringComparer.OrdinalIgnoreCase)
    {
        ["308046B0AF4A39CB"] = "firefox",
        ["MSEdge"] = "msedge",
        ["Chrome"] = "chrome",
    };

    // Brings the player to the front: the window showing the track, else the browser tab playing it (picked first),
    // else the app's last used window. False when the app has no window open.
    public static bool Show(string aumid, string title)
    {
        var windows = WindowsOf(aumid);
        if (windows.Count == 0)
            return false;
        string wanted = (title ?? "").Trim();
        if (wanted.Length > 0)
        {
            foreach (var window in windows)
            {
                if (window.Title.Contains(wanted, StringComparison.OrdinalIgnoreCase))
                {
                    AppWindows.Activate(window.Handle);
                    return true;
                }
            }
            foreach (var window in windows)
            {
                if (SelectTab(window.Handle, wanted))
                {
                    AppWindows.Activate(window.Handle);
                    return true;
                }
            }
        }
        AppWindows.Activate(windows[0].Handle);
        return true;
    }

    // The app's windows, front to back, so the first is the one used last.
    static List<AppWindow> WindowsOf(string aumid)
    {
        var result = new List<AppWindow>();
        if (string.IsNullOrEmpty(aumid))
            return result;
        string program = ProgramOf(aumid);
        var names = new Dictionary<uint, (string Exe, string Package)>();
        foreach (var window in AppWindows.List())
        {
            Native.GetWindowThreadProcessId(window.Handle, out uint pid);
            if (!names.TryGetValue(pid, out var name))
                names[pid] = name = NameOf(pid);
            bool sameApp = string.Equals(name.Package, aumid, StringComparison.OrdinalIgnoreCase)
                || (program.Length > 0 && string.Equals(name.Exe, program, StringComparison.OrdinalIgnoreCase));
            if (sameApp)
                result.Add(window);
        }
        return result;
    }

    // Looks through the window's tab strip for a tab named after the track and picks it. Web pages are skipped, so
    // the search stays in the browser's own controls (a few dozen elements) and never wakes the pages' accessibility.
    static bool SelectTab(IntPtr window, string title)
    {
        try
        {
            var tab = FindTab(AutomationElement.FromHandle(window), title, 0);
            if (tab == null)
                return false;
            if (tab.TryGetCurrentPattern(SelectionItemPattern.Pattern, out var pattern))
            {
                ((SelectionItemPattern)pattern).Select();
                return true;
            }
            if (tab.TryGetCurrentPattern(InvokePattern.Pattern, out pattern))
            {
                ((InvokePattern)pattern).Invoke();
                return true;
            }
        }
        catch (Exception e)
        {
            Log.Warn($"picking the playing tab failed: {e.Message}");
        }
        return false;
    }

    static AutomationElement FindTab(AutomationElement parent, string title, int depth)
    {
        if (depth > TabSearchDepth)
            return null;
        var walker = TreeWalker.ControlViewWalker;
        for (var child = walker.GetFirstChild(parent); child != null; child = walker.GetNextSibling(child))
        {
            var type = child.Current.ControlType;
            if (type == ControlType.TabItem && child.Current.Name.Contains(title, StringComparison.OrdinalIgnoreCase))
                return child;
            if (type == ControlType.Document)
                continue;
            if (FindTab(child, title, depth + 1) is AutomationElement found)
                return found;
        }
        return null;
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
