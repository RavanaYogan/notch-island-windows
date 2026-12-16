using System;
using System.Windows.Media;
using System.Windows.Threading;

namespace NotchIsland.Core;

// What the island offers to its screens, menus and services.
public interface IIslandHost
{
    NotchSettings Settings { get; }
    Dispatcher Dispatcher { get; }

    // True while the notch is open (expanded panel showing).
    bool IsOpen { get; }

    // True while the notch is visible on screen (not hidden by a fullscreen app).
    bool IsShown { get; }

    // The island pops open to show this for a few seconds (notifications, timer done, battery low...).
    void ShowAlert(AlertInfo alert);

    // A short live activity in the closed pill (volume, brightness, charging, earbuds, shelf...).
    void ShowActivity(ActivityInfo activity);

    // Closes any open header menu (bell, clipboard, control centre).
    void CloseMenus();

    // Returns the notch to its resting state, as after clicking a notification.
    void Collapse();

    // The notch window normally never takes keyboard focus. A search box asks for it here; the app that had focus
    // before is remembered so ReturnFocus can give it back (for example before pasting into it).
    void TakeKeyboardFocus();
    void ReturnFocus();

    event Action<bool> OpenChanged;
}

public sealed record AlertInfo(
    string Glyph,
    string Title,
    string Detail,
    double Seconds,
    Brush IconBrush = null,
    ImageSource Image = null,
    Geometry PathIcon = null,
    bool Notification = false);

public sealed record ActivityInfo(
    string Glyph,
    string Title = "",
    string Value = "",
    double? Level = null,
    double Seconds = 1.5,
    Brush IconBrush = null,
    Brush LevelBrush = null,
    Geometry PathIcon = null);

// The fixed colours the GNOME version hard-codes (they do not follow the accent).
public static class StateColors
{
    public static readonly Brush Waiting = Icons.BrushOf("#ff9f0a");
    public static readonly Brush Warning = Icons.BrushOf("#ffcc00");
    public static readonly Brush Busy = Icons.BrushOf("#0a84ff");
    public static readonly Brush Idle = Icons.BrushOf("#30d158");
    public static readonly Brush Unknown = Icons.BrushOf("#8e8e93");
    public static readonly Brush Critical = Icons.BrushOf("#ff453a");
    public static readonly Brush Stopwatch = Icons.BrushOf("#64d2ff");
}

// A header dropdown (bell, clipboard, control centre). The island shows one at a time below its header.
public interface IHeaderMenu
{
    void OnOpened();
    void OnClosed();
}

// Optional for a screen of the open panel: a width it needs (the terminal and GitHub graph are wider), and a call
// when it comes on or leaves the screen so it can start or stop work.
public interface IPanelView
{
    double? PreferredWidth { get; }
    void SetActive(bool onScreen);
}
