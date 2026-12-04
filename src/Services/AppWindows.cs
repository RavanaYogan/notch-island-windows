using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NotchIsland.Interop;

namespace NotchIsland.Services;

public sealed record AppWindow(IntPtr Handle, string Title);

// The open app windows the way Alt+Tab lists them, front to back, and bringing one to the front. Only window handles,
// titles and icons are read, all on this machine.
public static class AppWindows
{
    static readonly Dictionary<IntPtr, ImageSource> Icons = new();
    static readonly int OwnProcess = Environment.ProcessId;

    public static List<AppWindow> List()
    {
        var windows = new List<AppWindow>();
        IntPtr shell = Native.GetShellWindow();
        EnumWindows((hwnd, _) =>
        {
            if (hwnd == shell || !Native.IsWindowVisible(hwnd) || GetWindow(hwnd, GW_OWNER) != IntPtr.Zero)
                return true;
            int style = Native.GetWindowLong(hwnd, Native.GWL_EXSTYLE);
            if ((style & Native.WS_EX_TOOLWINDOW) != 0 && (style & Native.WS_EX_APPWINDOW) == 0)
                return true;
            if (IsCloaked(hwnd))
                return true;
            Native.GetWindowThreadProcessId(hwnd, out uint process);
            if (process == OwnProcess)
                return true;
            int length = GetWindowTextLength(hwnd);
            if (length == 0)
                return true;
            var title = new StringBuilder(length + 1);
            GetWindowText(hwnd, title, title.Capacity);
            windows.Add(new AppWindow(hwnd, title.ToString()));
            return true;
        }, IntPtr.Zero);
        return windows;
    }

    // Restores a minimised window and brings it to the front.
    public static void Activate(IntPtr hwnd)
    {
        if (!Native.IsWindow(hwnd))
            return;
        if (Native.IsIconic(hwnd))
            ShowWindow(hwnd, SW_RESTORE);
        Native.ForceForeground(hwnd);
    }

    // The window's own icon, or its program's; asked with a short timeout so a hung app cannot stall the notch.
    public static ImageSource IconOf(IntPtr hwnd)
    {
        if (Icons.TryGetValue(hwnd, out var cached))
            return cached;
        ImageSource image = null;
        try
        {
            IntPtr icon = IntPtr.Zero;
            if (SendMessageTimeout(hwnd, WM_GETICON, (IntPtr)ICON_BIG, IntPtr.Zero, SMTO_ABORTIFHUNG, 60, out var big) != IntPtr.Zero)
                icon = big;
            if (icon == IntPtr.Zero)
                icon = IntPtr.Size == 8 ? GetClassLongPtr(hwnd, GCLP_HICON) : (IntPtr)GetClassLong(hwnd, GCLP_HICON);
            if (icon != IntPtr.Zero)
            {
                var source = Imaging.CreateBitmapSourceFromHIcon(icon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                source.Freeze();
                image = source;
            }
            else
            {
                Native.GetWindowThreadProcessId(hwnd, out uint processId);
                using var process = Process.GetProcessById((int)processId);
                string path = process.MainModule?.FileName;
                if (path != null)
                {
                    using var fromFile = System.Drawing.Icon.ExtractAssociatedIcon(path);
                    if (fromFile != null)
                    {
                        var source = Imaging.CreateBitmapSourceFromHIcon(fromFile.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                        source.Freeze();
                        image = source;
                    }
                }
            }
        }
        catch
        {
            // No icon for this window: the switcher shows its own glyph.
        }
        if (Icons.Count > 200)
            Icons.Clear();
        Icons[hwnd] = image;
        return image;
    }

    static bool IsCloaked(IntPtr hwnd) =>
        DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0;

    const uint GW_OWNER = 4;
    const int SW_RESTORE = 9;
    const int DWMWA_CLOAKED = 14;
    const uint WM_GETICON = 0x007F;
    const int ICON_BIG = 1;
    const uint SMTO_ABORTIFHUNG = 0x0002;
    const int GCLP_HICON = -14;

    delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr data);

    [DllImport("user32.dll")] static extern bool EnumWindows(EnumWindowsProc callback, IntPtr data);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr hwnd, uint command);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hwnd, int command);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int max);
    [DllImport("user32.dll")] static extern int GetWindowTextLength(IntPtr hwnd);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr SendMessageTimeout(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam, uint flags, uint timeout, out IntPtr result);
    // 64-bit Windows only has the Ptr form; 32-bit Windows only the plain one.
    [DllImport("user32.dll", EntryPoint = "GetClassLongPtrW")] static extern IntPtr GetClassLongPtr(IntPtr hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "GetClassLongW")] static extern uint GetClassLong(IntPtr hwnd, int index);
}
