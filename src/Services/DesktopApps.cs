using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Microsoft.Win32;
using NotchIsland.Core;

namespace NotchIsland.Services;

// A desktop app the web tab can start or bring to the front. Kind picks the drawn logo, as for sites.
public sealed record DesktopApp(string Name, string Kind, string ProcessName, string Protocol, string DownloadUrl)
{
    // Where the app is installed: its program, or only its link handler for a store install. Null when it is not.
    public string Launch { get; init; }
    public bool Installed => Launch != null;
}

// The desktop apps the web tab offers, found on this PC from the usual install places and registry keys.
public static class DesktopApps
{
    public static IReadOnlyList<DesktopApp> All() => new[]
    {
        Find(new DesktopApp("Spotify", "spotify", "Spotify", "spotify", "https://www.spotify.com/download/windows/"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Spotify", "Spotify.exe")),
    };

    static DesktopApp Find(DesktopApp app, string usualPath)
    {
        if (File.Exists(usualPath))
            return app with { Launch = usualPath };
        // A store install has no fixed folder, but it registers its link handler.
        foreach (var root in new[] { Registry.CurrentUser, Registry.ClassesRoot })
        {
            try
            {
                using var key = root.OpenSubKey(root == Registry.CurrentUser ? $@"Software\Classes\{app.Protocol}" : app.Protocol);
                if (key?.GetValue("URL Protocol") != null)
                    return app with { Launch = app.Protocol + ":" };
            }
            catch
            {
            }
        }
        return app;
    }

    // Brings the running app forward, else starts it; an app that is not installed opens its download page.
    public static void Open(DesktopApp app)
    {
        try
        {
            if (!app.Installed)
            {
                Process.Start(new ProcessStartInfo(app.DownloadUrl) { UseShellExecute = true });
                return;
            }
            var window = MainWindow(app.ProcessName);
            if (window != IntPtr.Zero)
            {
                AppWindows.Activate(window);
                return;
            }
            // Started again while it runs hidden in the tray, the app shows its window.
            Process.Start(new ProcessStartInfo(app.Launch) { UseShellExecute = true });
        }
        catch (Exception e)
        {
            Log.Warn($"opening {app.Name} failed: {e.Message}");
        }
    }

    public static bool IsRunning(DesktopApp app)
    {
        var processes = Process.GetProcessesByName(app.ProcessName);
        foreach (var process in processes)
            process.Dispose();
        return processes.Length > 0;
    }

    static IntPtr MainWindow(string processName)
    {
        IntPtr found = IntPtr.Zero;
        foreach (var process in Process.GetProcessesByName(processName))
        {
            using (process)
            {
                if (found == IntPtr.Zero && process.MainWindowHandle != IntPtr.Zero)
                    found = process.MainWindowHandle;
            }
        }
        return found;
    }
}
