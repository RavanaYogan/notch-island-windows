using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NotchIsland.Core;

namespace NotchIsland.Services;

// Keeps the machine's own volume and brightness popups away while the notch shows the level instead.
//
// Windows 11 draws its volume flyout inside the shell with no window that can be hidden, so the volume keys are
// taken before Windows sees them and the notch sets the volume itself; Windows then has nothing to show. Laptop
// makers' popups (the ASUS one shows for the brightness and volume keys) are ordinary windows, hidden the moment
// they appear.
//
// Win+A, which opens Windows' quick settings, opens the notch's control centre instead while QuickSettingsActive is set.
//
// Everything runs on a thread of its own with its own message loop, so a busy UI thread never delays a key press.
//
// Windows silently drops a low-level keyboard hook that is slow to answer, even once (a garbage collection pause or a
// busy machine is enough), and never says so: Win+A then opened Windows' quick settings again and the volume keys
// showed its flyout until the notch was restarted. So the hook is set again every few seconds, which is cheap, and the
// hook itself does as little as possible.
// While the notch is hidden (a fullscreen game or video) or its level pills are switched off, nothing is taken
// over and the usual popups show.
public sealed class SystemOsd : IDisposable
{
    const int WH_KEYBOARD_LL = 13;
    const int WM_KEYDOWN = 0x0100, WM_KEYUP = 0x0101, WM_SYSKEYDOWN = 0x0104, WM_SYSKEYUP = 0x0105, WM_QUIT = 0x0012, WM_TIMER = 0x0113;
    // How often the keyboard hook is set again, in case Windows dropped it.
    const uint RehookMs = 15000;
    const int VK_VOLUME_MUTE = 0xAD, VK_VOLUME_DOWN = 0xAE, VK_VOLUME_UP = 0xAF;
    const int VK_LWIN = 0x5B, VK_RWIN = 0x5C, VK_A = 0x41;
    // An unassigned key, pressed while Windows is held so letting go of it does not open Start.
    const ushort VK_UNASSIGNED = 0xE8;
    const uint LLKHF_INJECTED = 0x10;
    const uint EVENT_OBJECT_SHOW = 0x8002;
    const uint WINEVENT_OUTOFCONTEXT = 0x0000, WINEVENT_SKIPOWNPROCESS = 0x0002;
    const int OBJID_WINDOW = 0;
    const int SW_HIDE = 0;

    // Window classes of makers' level popups.
    static readonly HashSet<string> VendorPopups = new(StringComparer.Ordinal)
    {
        "CNewOsd", // ASUS (ATKOSD2)
    };

    readonly AudioService _audio;
    readonly Thread _thread;
    uint _threadId;
    IntPtr _keyboardHook, _showHook;
    // Kept alive for as long as the hooks are set.
    HookProc _keyboardProc;
    WinEventProc _showProc;
    volatile bool _active, _quickSettings;
    bool _leftWin, _rightWin, _swallowA;

    public SystemOsd(AudioService audio)
    {
        _audio = audio;
        _thread = new Thread(Run) { IsBackground = true, Name = "system popups" };
        _thread.Start();
    }

    // Set by the window: true while the notch is on screen and shows the level pills.
    public bool Active
    {
        get => _active;
        set => _active = value;
    }

    // Set by the window: true while the notch is on screen and stands in for Windows' quick settings.
    public bool QuickSettingsActive
    {
        get => _quickSettings;
        set => _quickSettings = value;
    }

    // Raised on the hook's thread when Win+A is pressed while QuickSettingsActive is set.
    public event Action QuickSettingsRequested;

    void Run()
    {
        _threadId = GetCurrentThreadId();
        _keyboardProc = OnKey;
        _showProc = OnShow;
        _keyboardHook = SetWindowsHookEx(WH_KEYBOARD_LL, _keyboardProc, GetModuleHandle(null), 0);
        if (_keyboardHook == IntPtr.Zero)
            Log.Warn($"taking over the volume keys failed: {Marshal.GetLastWin32Error()}");
        _showHook = SetWinEventHook(EVENT_OBJECT_SHOW, EVENT_OBJECT_SHOW, IntPtr.Zero, _showProc, 0, 0, WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
        // A thread timer: its ticks arrive in this loop as WM_TIMER messages with no window.
        SetTimer(IntPtr.Zero, IntPtr.Zero, RehookMs, IntPtr.Zero);
        while (GetMessage(out var message, IntPtr.Zero, 0, 0) > 0)
        {
            if (message.message == WM_TIMER && message.hwnd == IntPtr.Zero)
            {
                Rehook();
                continue;
            }
            TranslateMessage(ref message);
            DispatchMessage(ref message);
        }
        if (_keyboardHook != IntPtr.Zero)
            UnhookWindowsHookEx(_keyboardHook);
        if (_showHook != IntPtr.Zero)
            UnhookWinEvent(_showHook);
    }

    // The new hook is set before the old one goes, so no key press falls between them. The Windows keys are read
    // afresh, in case one was let go while the old hook was no longer hearing anything.
    void Rehook()
    {
        var fresh = SetWindowsHookEx(WH_KEYBOARD_LL, _keyboardProc, GetModuleHandle(null), 0);
        if (fresh == IntPtr.Zero)
            return;
        var old = _keyboardHook;
        _keyboardHook = fresh;
        if (old != IntPtr.Zero)
            UnhookWindowsHookEx(old);
        _leftWin = (GetAsyncKeyState(VK_LWIN) & 0x8000) != 0;
        _rightWin = (GetAsyncKeyState(VK_RWIN) & 0x8000) != 0;
    }

    IntPtr OnKey(int code, IntPtr message, IntPtr data)
    {
        if (code >= 0 && OnQuickSettingsKey(message.ToInt32(), data))
            return new IntPtr(1);
        if (code >= 0 && _active && _audio.IsAvailable)
        {
            int key = Marshal.ReadInt32(data);
            if (key is VK_VOLUME_UP or VK_VOLUME_DOWN or VK_VOLUME_MUTE)
            {
                int kind = message.ToInt32();
                if (kind is WM_KEYDOWN or WM_SYSKEYDOWN)
                {
                    // Held keys repeat their key-down, so holding a key keeps stepping like it does in Windows.
                    Task.Run(() =>
                    {
                        try
                        {
                            if (key == VK_VOLUME_MUTE)
                                _audio.ToggleMuteFromKey();
                            else
                                _audio.StepFromKey(key == VK_VOLUME_UP ? 1 : -1);
                        }
                        catch (Exception e)
                        {
                            Log.Warn($"changing the volume failed: {e.Message}");
                        }
                    });
                }
                if (kind is WM_KEYDOWN or WM_SYSKEYDOWN or WM_KEYUP or WM_SYSKEYUP)
                    return new IntPtr(1);
            }
        }
        return CallNextHookEx(IntPtr.Zero, code, message, data);
    }

    bool OnQuickSettingsKey(int kind, IntPtr data)
    {
        int key = Marshal.ReadInt32(data);
        uint flags = (uint)Marshal.ReadInt32(data, 8);
        bool down = kind is WM_KEYDOWN or WM_SYSKEYDOWN;
        bool up = kind is WM_KEYUP or WM_SYSKEYUP;
        if (key == VK_LWIN)
            _leftWin = down || (!up && _leftWin);
        else if (key == VK_RWIN)
            _rightWin = down || (!up && _rightWin);
        if (key != VK_A || (flags & LLKHF_INJECTED) != 0)
            return false;
        if (up && _swallowA)
        {
            _swallowA = false;
            return true;
        }
        if (!down || !_quickSettings || !(_leftWin || _rightWin))
            return false;
        // Held keys repeat their key-down; only the first press opens the panel.
        if (!_swallowA)
        {
            _swallowA = true;
            // Off the hook: sending input from inside it is slow, and a slow hook is one Windows drops.
            Task.Run(() =>
            {
                try
                {
                    MaskStart();
                    QuickSettingsRequested?.Invoke();
                }
                catch (Exception e)
                {
                    Log.Warn($"opening the control centre failed: {e.Message}");
                }
            });
        }
        return true;
    }

    // Windows opens Start when the Windows key goes up with no other key seen; a tap of an unassigned key prevents it.
    static void MaskStart()
    {
        var inputs = new[]
        {
            new Input { Type = 1, Key = new KeyInput { Vk = VK_UNASSIGNED } },
            new Input { Type = 1, Key = new KeyInput { Vk = VK_UNASSIGNED, Flags = 0x2 } },
        };
        SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>());
    }

    [StructLayout(LayoutKind.Sequential)]
    struct KeyInput
    {
        public ushort Vk;
        public ushort Scan;
        public uint Flags;
        public uint Time;
        public IntPtr Extra;
    }

    // INPUT is a union whose largest member (the mouse input) is 32 bytes on 64-bit Windows; padding keeps the size right.
    [StructLayout(LayoutKind.Explicit, Size = 40)]
    struct Input
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(8)] public KeyInput Key;
    }

    [DllImport("user32.dll", SetLastError = true)]
    static extern uint SendInput(uint count, Input[] inputs, int size);

    void OnShow(IntPtr hook, uint kind, IntPtr window, int objectId, int childId, uint thread, uint time)
    {
        if (!_active || objectId != OBJID_WINDOW || window == IntPtr.Zero)
            return;
        var name = new StringBuilder(64);
        if (GetClassName(window, name, name.Capacity) > 0 && VendorPopups.Contains(name.ToString()))
            ShowWindowAsync(window, SW_HIDE);
    }

    public void Dispose()
    {
        if (_threadId != 0)
            PostThreadMessage(_threadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
    }

    delegate IntPtr HookProc(int code, IntPtr message, IntPtr data);
    delegate void WinEventProc(IntPtr hook, uint kind, IntPtr window, int objectId, int childId, uint thread, uint time);

    [StructLayout(LayoutKind.Sequential)]
    struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam, lParam;
        public uint time;
        public int x, y;
    }

    [DllImport("user32.dll", SetLastError = true)]
    static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr module, uint threadId);

    [DllImport("user32.dll")]
    static extern bool UnhookWindowsHookEx(IntPtr hook);

    [DllImport("user32.dll")]
    static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr data);

    [DllImport("user32.dll")]
    static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, WinEventProc proc, uint process, uint thread, uint flags);

    [DllImport("user32.dll")]
    static extern bool UnhookWinEvent(IntPtr hook);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int GetClassName(IntPtr window, StringBuilder name, int capacity);

    [DllImport("user32.dll")]
    static extern bool ShowWindowAsync(IntPtr window, int command);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr GetModuleHandle(string name);

    [DllImport("kernel32.dll")]
    static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    static extern int GetMessage(out MSG message, IntPtr window, uint min, uint max);

    [DllImport("user32.dll")]
    static extern bool TranslateMessage(ref MSG message);

    [DllImport("user32.dll")]
    static extern IntPtr DispatchMessage(ref MSG message);

    [DllImport("user32.dll")]
    static extern IntPtr SetTimer(IntPtr window, IntPtr id, uint ms, IntPtr callback);

    [DllImport("user32.dll")]
    static extern short GetAsyncKeyState(int key);

    [DllImport("user32.dll")]
    static extern bool PostThreadMessage(uint threadId, int message, IntPtr wParam, IntPtr lParam);
}
