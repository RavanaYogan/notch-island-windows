using System;
using System.Windows.Threading;
using Microsoft.Win32;
using NotchIsland.Core;
using NotchIsland.Interop;

namespace NotchIsland.Services;

// Watches what the foreground window does on the primary screen: a fullscreen app hides the notch, a maximised
// window turns it into a slim strip, and the Windows light/dark setting drives the panel style.
public sealed class ScreenWatcher : IDisposable
{
    readonly IntPtr _ownWindow;
    readonly DispatcherTimer _poll;
    readonly Native.WinEventProc _onForeground;
    readonly IntPtr _foregroundHook;

    public bool IsFullscreen { get; private set; }
    public bool IsMaximizedUnder { get; private set; }
    public bool SystemUsesLightTheme { get; private set; }

    public event Action Changed;
    public event Action ThemeChanged;
    public event Action ForegroundChanged;

    public ScreenWatcher(IntPtr ownWindow)
    {
        _ownWindow = ownWindow;
        SystemUsesLightTheme = ReadLightTheme();
        _poll = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(700) };
        _poll.Tick += (_, _) => Check();
        _poll.Start();
        _onForeground = (_, _, _, _, _, _, _) => Dispatcher.CurrentDispatcher.BeginInvoke(() =>
        {
            Check();
            ForegroundChanged?.Invoke();
        });
        _foregroundHook = Native.SetWinEventHook(Native.EVENT_SYSTEM_FOREGROUND, Native.EVENT_SYSTEM_FOREGROUND, IntPtr.Zero,
            _onForeground, 0, 0, Native.WINEVENT_OUTOFCONTEXT | Native.WINEVENT_SKIPOWNPROCESS);
        SystemEvents.UserPreferenceChanged += OnPreferenceChanged;
        Check();
    }

    void OnPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        bool light = ReadLightTheme();
        if (light == SystemUsesLightTheme)
            return;
        SystemUsesLightTheme = light;
        ThemeChanged?.Invoke();
    }

    static bool ReadLightTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int value && value != 0;
        }
        catch
        {
            return false;
        }
    }

    public void Check()
    {
        bool fullscreen = false, maximized = false;
        string detail = "";
        try
        {
            bool busy = false;
            if (Native.SHQueryUserNotificationState(out int state) == 0)
            {
                detail = $"state={state}";
                if (state == Native.QUNS_RUNNING_D3D_FULL_SCREEN || state == Native.QUNS_PRESENTATION_MODE)
                    fullscreen = true;
                // Windows' own word that a fullscreen app (such as a browser playing a fullscreen video) is in front.
                busy = state == Native.QUNS_BUSY;
            }

            var foreground = Native.GetForegroundWindow();
            if (foreground != IntPtr.Zero && foreground != _ownWindow && !IsShellWindow(foreground) &&
                Native.IsWindowVisible(foreground) && !Native.IsIconic(foreground) &&
                Native.GetWindowRect(foreground, out var rect))
            {
                var primary = Native.PrimaryMonitor().rcMonitor;
                bool onPrimary = rect.Left < primary.Right && rect.Right > primary.Left && rect.Top < primary.Bottom && rect.Bottom > primary.Top;
                if (onPrimary)
                {
                    // A maximised window overhangs the screen by its resize border, so with an auto-hidden taskbar
                    // it covers the whole monitor too. But a maximised browser that goes fullscreen for a video stays
                    // marked maximised: it counts as fullscreen when it fits the monitor exactly, with no overhang,
                    // or when Windows reports a fullscreen app.
                    bool zoomed = Native.IsZoomed(foreground);
                    bool covers = rect.Left <= primary.Left && rect.Top <= primary.Top && rect.Right >= primary.Right && rect.Bottom >= primary.Bottom;
                    bool exact = rect.Left == primary.Left && rect.Top == primary.Top && rect.Right == primary.Right && rect.Bottom == primary.Bottom;
                    detail += $" zoomed={zoomed} covers={covers} exact={exact}";
                    if (covers && (!zoomed || exact || busy))
                        fullscreen = true;
                    else if (zoomed)
                        maximized = rect.Top <= primary.Top + 8;
                }
            }
        }
        catch
        {
        }
        if (fullscreen == IsFullscreen && maximized == IsMaximizedUnder)
            return;
        IsFullscreen = fullscreen;
        IsMaximizedUnder = maximized;
        // Only the window's shape and Windows' fullscreen state are logged, nothing about what it shows.
        Log.Info($"screen: fullscreen={fullscreen} maximized={maximized} ({detail})");
        Changed?.Invoke();
    }

    static bool IsShellWindow(IntPtr hwnd)
    {
        if (hwnd == Native.GetShellWindow())
            return true;
        string name = Native.ClassNameOf(hwnd);
        return name is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or
            "Windows.UI.Core.CoreWindow" or "XamlExplorerHostIslandWindow" or "TopLevelWindowForOverflowXamlIsland" or
            "NotifyIconOverflowWindow" or "ForegroundStaging";
    }

    public void Dispose()
    {
        _poll.Stop();
        SystemEvents.UserPreferenceChanged -= OnPreferenceChanged;
        if (_foregroundHook != IntPtr.Zero)
            Native.UnhookWinEvent(_foregroundHook);
    }
}
