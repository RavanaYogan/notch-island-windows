using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using NotchIsland.Core;
using NotchIsland.Services;

namespace NotchIsland.Views;

// The list that drops down in the control centre from a tile's arrow (or a right-click on it): nearby Wi-Fi networks
// to join, paired Bluetooth devices to connect, the sound outputs, the ways to use a second screen, and the
// accessibility tools. Headphones and speakers connect right here; other Bluetooth devices open Windows' settings.
public sealed class QuickListCard : Border
{
    public enum ListKind { None, Wifi, Bluetooth, Output, Project, Accessibility }

    const double ListHeight = 176;

    readonly IIslandHost _host;
    readonly ControlCentreService _controls;
    readonly WifiService _wifi;
    readonly BluetoothAudioService _bluetooth;
    readonly TextBlock _title = new() { FontSize = 13, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock _status = new() { FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
    readonly StackPanel _rows = new();
    readonly ScrollViewer _scroller;
    readonly StackPanel _message = new() { Margin = new Thickness(0, 10, 0, 8), HorizontalAlignment = HorizontalAlignment.Center };
    readonly TranslateTransform _drop = new();
    // Wi-Fi: the network whose password is being typed, and the one being joined.
    string _askingSsid, _joiningSsid, _passwordError;
    // Devices being connected (true) or disconnected (false), until they report that state.
    readonly Dictionary<string, bool> _busyDevices = new();
    IReadOnlyList<WifiNetwork> _networks = Array.Empty<WifiNetwork>();
    WifiScanResult _scan;
    bool _scanning, _scanned;
    int _generation;
    bool _hasFocus;

    public QuickListCard(IIslandHost host, ControlCentreService controls, WifiService wifi, BluetoothAudioService bluetooth)
    {
        _host = host;
        _controls = controls;
        _wifi = wifi;
        _bluetooth = bluetooth;
        CornerRadius = new CornerRadius(14);
        Padding = new Thickness(12, 10, 8, 10);
        SetResourceReference(BackgroundProperty, "Card");
        Visibility = Visibility.Collapsed;
        RenderTransform = _drop;
        _status.SetResourceReference(TextBlock.ForegroundProperty, "Fg2");

        var settings = new Button { Style = Style("TextButton"), Content = "Settings", VerticalAlignment = VerticalAlignment.Center };
        settings.Click += (_, _) =>
        {
            ControlCentreService.OpenSettings(Kind switch
            {
                ListKind.Wifi => "network-wifi",
                ListKind.Bluetooth => "bluetooth",
                ListKind.Output => "sound",
                ListKind.Project => "display",
                _ => "easeofaccess",
            });
            _host.Collapse();
        };
        var close = new Button { Style = Style("IconButton"), Width = 24, Height = 24, Content = Icons.Glyph(Icons.Close, 10), ToolTip = "Close", Margin = new Thickness(4, 0, 0, 0) };
        close.Click += (_, _) => Close();
        var header = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 4, 6) };
        DockPanel.SetDock(close, Dock.Right);
        DockPanel.SetDock(settings, Dock.Right);
        DockPanel.SetDock(_status, Dock.Right);
        header.Children.Add(close);
        header.Children.Add(settings);
        header.Children.Add(_status);
        header.Children.Add(_title);

        _rows.Margin = new Thickness(0, 0, 8, 0);
        _scroller = new ScrollViewer { Style = Style("ThinScrollViewer"), MaxHeight = ListHeight, Content = _rows };
        Child = new StackPanel { Children = { header, _scroller, _message } };

        _controls.Changed += () =>
        {
            if (Kind == ListKind.None)
                return;
            // Wi-Fi that just came on (or was not ready when the list opened) is searched now.
            if (Kind == ListKind.Wifi && !_scanned && _controls.WifiOn)
                _ = ScanAsync();
            else
                Render();
        };
        _bluetooth.DevicesChanged += () =>
        {
            if (Kind == ListKind.Bluetooth)
                Render();
        };
    }

    public ListKind Kind { get; private set; }

    static Style Style(string key) => (Style)Application.Current.FindResource(key);

    // Right-click on a tile: open its list, or close it when it is already open.
    public void Toggle(ListKind kind)
    {
        if (Kind == kind)
        {
            Close();
            return;
        }
        Kind = kind;
        _askingSsid = null;
        _passwordError = null;
        _scanned = false;
        _outputsRead = false;
        _generation++;
        _title.Text = kind switch
        {
            ListKind.Wifi => "Wi-Fi networks",
            ListKind.Bluetooth => "Bluetooth devices",
            ListKind.Output => "Sound output",
            ListKind.Project => "Project",
            _ => "Accessibility",
        };
        _scroller.ScrollToTop();
        bool wasHidden = Visibility != Visibility.Visible;
        Visibility = Visibility.Visible;
        if (wasHidden)
            DropIn();
        Render();
        if (kind == ListKind.Wifi)
            _ = ScanAsync();
    }

    public void Open(ListKind kind)
    {
        if (Kind != kind)
            Toggle(kind);
    }

    public void Close()
    {
        if (Kind == ListKind.None)
            return;
        Kind = ListKind.None;
        _generation++;
        _askingSsid = null;
        GiveBackFocus();
        Visibility = Visibility.Collapsed;
        _rows.Children.Clear();
    }

    // The card drops in under the tiles while the island grows to fit it.
    void DropIn()
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(260)) { EasingFunction = ease });
        _drop.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-10, 0, TimeSpan.FromMilliseconds(360))
        {
            EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.3 },
        });
    }

    async System.Threading.Tasks.Task ScanAsync()
    {
        if (_scanning || !_controls.WifiOn)
            return;
        int generation = _generation;
        _scanning = true;
        _scanned = true;
        Render();
        var (result, networks) = await _wifi.ScanAsync(_controls.NetworkName);
        _scanning = false;
        if (generation != _generation || Kind != ListKind.Wifi)
            return;
        _scan = result;
        _networks = networks;
        Render();
    }

    void Render()
    {
        _rows.Children.Clear();
        _message.Children.Clear();
        if (Kind == ListKind.Wifi)
            RenderWifi();
        else if (Kind == ListKind.Bluetooth)
            RenderBluetooth();
        else if (Kind == ListKind.Output)
            RenderOutputs();
        else if (Kind == ListKind.Project)
            RenderProject();
        else if (Kind == ListKind.Accessibility)
            RenderAccessibility();
        _scroller.Visibility = _rows.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _message.Visibility = _message.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    // ---------------------------------------------------------------- Wi-Fi

    void RenderWifi()
    {
        _status.Text = _scanning ? "Searching…" : "";
        if (!_controls.HasWifi)
        {
            Say("No Wi-Fi adapter", null, null);
            return;
        }
        if (!_controls.WifiOn)
        {
            Say("Wi-Fi is off", "Turn on", () => _ = TurnWifiOn());
            return;
        }
        foreach (var network in _networks)
        {
            _rows.Children.Add(WifiRow(network));
            if (network.Ssid == _askingSsid)
                _rows.Children.Add(PasswordRow(network));
        }
        if (_scanning)
            return;
        // Windows keeps nearby networks from desktop apps while their location access is off; the saved ones show.
        if (_scan == WifiScanResult.NoAccess)
            Say(_networks.Count > 0 ? "Saved networks. To see every network nearby, let desktop apps use your location."
                    : "To see networks nearby, let desktop apps use your location.",
                "Location settings", () =>
                {
                    ControlCentreService.OpenSettings("privacy-location");
                    _host.Collapse();
                });
        else if (_networks.Count == 0)
            Say(_scan == WifiScanResult.Ok ? "No networks found" : "Could not look for networks", "Try again", () => _ = ScanAsync());
    }

    async System.Threading.Tasks.Task TurnWifiOn()
    {
        await _controls.SetWifi(true);
        await System.Threading.Tasks.Task.Delay(1500);
        if (Kind == ListKind.Wifi)
            await ScanAsync();
    }

    Button WifiRow(WifiNetwork network)
    {
        string signal = network.Bars switch { >= 4 or < 0 => "", 3 => "", 2 => "", _ => "" };
        var icon = Icons.Glyph(signal, 14);
        var name = new TextBlock { Text = network.Ssid, FontSize = 12.5, FontWeight = network.Connected ? FontWeights.Bold : FontWeights.Normal, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        FrameworkElement state;
        if (network.Ssid == _joiningSsid)
            state = Note("Joining…", false);
        else if (network.Connected)
            state = Note("Connected", true);
        else if (network.IsSavedOnly)
            state = null;
        else if (network.Secured)
            state = Icons.Glyph(Icons.Lock, 11);
        else
            state = Note("Open", false);
        var row = Row(icon, name, state);
        row.ToolTip = network.Connected ? "Click to disconnect" : "Click to join";
        row.Click += (_, _) =>
        {
            if (_joiningSsid != null)
                return;
            if (network.Connected)
            {
                _wifi.Disconnect();
                _ = RescanSoon();
                return;
            }
            _ = Join(network, null);
        };
        return row;
    }

    FrameworkElement PasswordRow(WifiNetwork network)
    {
        var box = new PasswordBox
        {
            FontSize = 12.5,
            Padding = new Thickness(8, 5, 8, 5),
            BorderThickness = new Thickness(0),
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        box.SetResourceReference(Control.BackgroundProperty, "InputBg");
        box.SetResourceReference(Control.ForegroundProperty, "Fg");
        box.SetResourceReference(PasswordBox.CaretBrushProperty, "Fg");
        var join = new Button { Style = Style("AccentButton"), Content = "Join", Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        void Submit()
        {
            if (box.Password.Length > 0)
                _ = Join(network, box.Password);
        }
        join.Click += (_, _) => Submit();
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
                Submit();
            else if (e.Key == Key.Escape)
            {
                _askingSsid = null;
                GiveBackFocus();
                Render();
            }
        };
        var line = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(join, Dock.Right);
        line.Children.Add(join);
        line.Children.Add(new Border { CornerRadius = new CornerRadius(8), ClipToBounds = true, Child = box });
        var panel = new StackPanel { Margin = new Thickness(34, 2, 4, 8) };
        panel.Children.Add(line);
        if (_passwordError != null)
            panel.Children.Add(new TextBlock { Text = _passwordError, FontSize = 11, Foreground = StateColors.Critical, Margin = new Thickness(2, 4, 0, 0) });
        // Typing needs the keyboard, which the notch normally never takes.
        box.Loaded += (_, _) =>
        {
            if (!_hasFocus)
            {
                _hasFocus = true;
                _host.TakeKeyboardFocus();
            }
            box.Focus();
            Keyboard.Focus(box);
        };
        return panel;
    }

    async System.Threading.Tasks.Task Join(WifiNetwork network, string password)
    {
        int generation = _generation;
        _joiningSsid = network.Ssid;
        _passwordError = null;
        Render();
        var result = await _wifi.JoinAsync(network, password);
        _joiningSsid = null;
        if (generation != _generation)
            return;
        switch (result)
        {
            case WifiJoinResult.Joined:
                _askingSsid = null;
                GiveBackFocus();
                await RescanSoon();
                return;
            case WifiJoinResult.NeedsPassword:
                _askingSsid = network.Ssid;
                break;
            case WifiJoinResult.WrongPassword:
                _askingSsid = network.Ssid;
                _passwordError = "Wrong password";
                break;
            default:
                _passwordError = password != null ? "Could not join this network" : null;
                if (password == null)
                    _status.Text = "Could not join";
                break;
        }
        Render();
    }

    async System.Threading.Tasks.Task RescanSoon()
    {
        await System.Threading.Tasks.Task.Delay(1200);
        if (Kind == ListKind.Wifi)
            await ScanAsync();
    }

    void GiveBackFocus()
    {
        if (!_hasFocus)
            return;
        _hasFocus = false;
        _host.ReturnFocus();
    }

    // ---------------------------------------------------------------- Bluetooth

    void RenderBluetooth()
    {
        _status.Text = "";
        if (!_controls.HasBluetooth)
        {
            Say("No Bluetooth adapter", null, null);
            return;
        }
        if (!_controls.BluetoothOn)
        {
            Say("Bluetooth is off", "Turn on", () => _ = _controls.SetBluetooth(true));
            return;
        }
        var devices = _bluetooth.Paired;
        if (devices.Count == 0)
        {
            Say("No paired devices", "Add a device", () =>
            {
                ControlCentreService.OpenSettings("bluetooth");
                _host.Collapse();
            });
            return;
        }
        foreach (var device in devices)
            _rows.Children.Add(BluetoothRow(device));
    }

    Button BluetoothRow(PairedDevice device)
    {
        string glyph = device.MajorClass switch
        {
            4 => Icons.Headphones,
            2 => Icons.Phone,
            1 => Icons.Desktop,
            5 => Icons.Keyboard,
            _ => Icons.Devices,
        };
        var icon = Icons.Glyph(glyph, 14);
        var name = new TextBlock { Text = device.Name, FontSize = 12.5, FontWeight = device.Connected ? FontWeights.Bold : FontWeights.Normal, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        if (_busyDevices.TryGetValue(device.Id, out bool wanted) && wanted == device.Connected)
            _busyDevices.Remove(device.Id);
        bool busy = _busyDevices.ContainsKey(device.Id);
        FrameworkElement state = busy ? Note(device.Connected ? "Disconnecting…" : "Connecting…", false)
            : device.Connected ? Note("Connected", true) : null;
        var row = Row(icon, name, state);
        row.ToolTip = !device.IsAudio ? "Open Bluetooth settings" : device.Connected ? "Click to disconnect" : "Click to connect";
        row.Click += async (_, _) =>
        {
            if (!device.IsAudio)
            {
                ControlCentreService.OpenSettings("bluetooth");
                _host.Collapse();
                return;
            }
            if (!_busyDevices.TryAdd(device.Id, !device.Connected))
                return;
            Render();
            bool handled;
            try
            {
                handled = await BluetoothAudioService.SetConnectedAsync(device, !device.Connected);
            }
            catch (Exception e)
            {
                Log.Warn($"switching a Bluetooth device failed: {e.Message}");
                handled = false;
            }
            if (!handled)
            {
                _busyDevices.Remove(device.Id);
                ControlCentreService.OpenSettings("bluetooth");
                _host.Collapse();
                return;
            }
            // The device's own report clears the note when it arrives; this one goes after a while either way.
            await System.Threading.Tasks.Task.Delay(6000);
            _busyDevices.Remove(device.Id);
            if (Kind == ListKind.Bluetooth)
                Render();
        };
        return row;
    }

    // ---------------------------------------------------------------- Sound output

    IReadOnlyList<NotchIsland.Interop.AudioOutput> _outputs = Array.Empty<NotchIsland.Interop.AudioOutput>();
    bool _outputsRead;

    void RenderOutputs()
    {
        _status.Text = "";
        if (!_outputsRead)
        {
            _outputsRead = true;
            _ = ReadOutputs();
            return;
        }
        if (_outputs.Count == 0)
        {
            Say("No sound outputs", null, null);
            return;
        }
        foreach (var output in _outputs)
        {
            var name = new TextBlock { Text = output.Name, FontSize = 12.5, FontWeight = output.IsDefault ? FontWeights.Bold : FontWeights.Normal, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            string glyph = output.Name.Contains("Headphone", StringComparison.OrdinalIgnoreCase) || output.Name.Contains("Buds", StringComparison.OrdinalIgnoreCase) ? Icons.Headphones : Icons.Volume;
            var row = Row(Icons.Glyph(glyph, 14), name, output.IsDefault ? Icons.Glyph(Icons.Check, 12) : null);
            row.ToolTip = output.IsDefault ? "Playing here" : "Play here";
            string id = output.Id;
            row.Click += async (_, _) =>
            {
                await System.Threading.Tasks.Task.Run(() => NotchIsland.Interop.AudioOutputs.SetDefault(id));
                await ReadOutputs();
            };
            _rows.Children.Add(row);
        }
    }

    async System.Threading.Tasks.Task ReadOutputs()
    {
        int generation = _generation;
        var outputs = await System.Threading.Tasks.Task.Run(NotchIsland.Interop.AudioOutputs.List);
        await Dispatcher.InvokeAsync(() =>
        {
            if (generation != _generation || Kind != ListKind.Output)
                return;
            _outputs = outputs;
            Render();
        });
    }

    // ---------------------------------------------------------------- Project

    void RenderProject()
    {
        _status.Text = "";
        foreach (var (mode, label, glyph) in new[]
        {
            (QuickActions.ProjectMode.PcOnly, "PC screen only", Icons.Desktop),
            (QuickActions.ProjectMode.Duplicate, "Duplicate", Icons.Copy),
            (QuickActions.ProjectMode.Extend, "Extend", "\uE7F4"),
            (QuickActions.ProjectMode.SecondOnly, "Second screen only", "\uE7F4"),
        })
        {
            var name = new TextBlock { Text = label, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
            var row = Row(Icons.Glyph(glyph, 14), name, null);
            row.Click += (_, _) =>
            {
                QuickActions.Project(mode);
                _status.Text = label;
            };
            _rows.Children.Add(row);
        }
    }

    // ---------------------------------------------------------------- Accessibility

    void RenderAccessibility()
    {
        _status.Text = "";
        AddSwitch("\uE71E", "Magnifier", QuickActions.MagnifierOn, QuickActions.SetMagnifier);
        AddSwitch("\uE7EF", "Narrator", QuickActions.NarratorOn, QuickActions.SetNarrator);
        AddSwitch(Icons.Keyboard, "Sticky keys", QuickActions.StickyKeysOn, QuickActions.SetStickyKeys);
        AddSwitch("\uED1E", "Live captions", QuickActions.LiveCaptionsOn, QuickActions.SetLiveCaptions);
    }

    void AddSwitch(string glyph, string label, bool on, Action<bool> set)
    {
        var name = new TextBlock { Text = label, FontSize = 12.5, FontWeight = on ? FontWeights.Bold : FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center };
        var row = Row(Icons.Glyph(glyph, 14), name, Note(on ? "On" : "Off", on));
        row.Click += async (_, _) =>
        {
            await System.Threading.Tasks.Task.Run(() => set(!on));
            // Programs take a moment to start or close.
            await System.Threading.Tasks.Task.Delay(700);
            if (Kind == ListKind.Accessibility)
                Render();
        };
        _rows.Children.Add(row);
    }

    // ---------------------------------------------------------------- Shared pieces

    static Button Row(FrameworkElement icon, TextBlock name, FrameworkElement state)
    {
        var circle = new Border { Width = 26, Height = 26, CornerRadius = new CornerRadius(13), Child = icon, VerticalAlignment = VerticalAlignment.Center };
        circle.SetResourceReference(BackgroundProperty, "Fill2");
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        icon.VerticalAlignment = VerticalAlignment.Center;
        var line = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(circle, Dock.Left);
        line.Children.Add(circle);
        if (state != null)
        {
            state.VerticalAlignment = VerticalAlignment.Center;
            state.Margin = new Thickness(8, 0, 2, 0);
            DockPanel.SetDock(state, Dock.Right);
            line.Children.Add(state);
        }
        name.Margin = new Thickness(10, 0, 0, 0);
        line.Children.Add(name);
        return new Button { Style = Style("CardButton"), Padding = new Thickness(6, 5, 8, 5), Margin = new Thickness(0, 0, 0, 2), Content = line };
    }

    static TextBlock Note(string text, bool accent)
    {
        var note = new TextBlock { Text = text, FontSize = 11.5 };
        note.SetResourceReference(TextBlock.ForegroundProperty, accent ? "Accent" : "Fg2");
        return note;
    }

    void Say(string text, string action, Action act)
    {
        var label = new TextBlock { Text = text, FontSize = 12, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, MaxWidth = 320 };
        label.SetResourceReference(TextBlock.ForegroundProperty, "Fg2");
        _message.Children.Add(label);
        if (action == null)
            return;
        var button = new Button { Style = Style("AccentButton"), Content = action, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 0) };
        button.Click += (_, _) => act();
        _message.Children.Add(button);
    }
}
