using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using NotchIsland.Core;
using NotchIsland.Services;
using NotchIsland.Views.Media;

namespace NotchIsland.Views;

// Quick settings in the open notch: Wi-Fi, Bluetooth, dark mode and Settings tiles; volume and brightness sliders;
// the battery; and lock, sleep, restart and shut down. Restart and shut down ask for a second tap.
public sealed class ControlCentreView : Grid, IPanelView
{
    readonly ControlCentreService _controls;
    readonly AudioService _audio;
    readonly BrightnessService _brightness;
    readonly PowerService _power;
    readonly IIslandHost _host;

    readonly Tile _wifi, _bluetooth, _dark, _settings;
    readonly FlatSlider _volume = new(150, 6);
    readonly FlatSlider _brightnessSlider = new(150, 6);
    readonly TextBlock _volumeGlyph = Icons.Glyph(Icons.VolumeHigh, 13);
    readonly FrameworkElement _brightnessRow;
    readonly TextBlock _battery = new() { FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock _batteryGlyph = Icons.Glyph(Icons.Battery, 14);
    readonly Button _restart, _shutDown;
    readonly DispatcherTimer _disarm = new() { Interval = TimeSpan.FromSeconds(3) };
    bool _active;

    public ControlCentreView(IIslandHost host, ControlCentreService controls, AudioService audio, BrightnessService brightness, PowerService power)
    {
        _host = host;
        _controls = controls;
        _audio = audio;
        _brightness = brightness;
        _power = power;

        // Tiles, two by two.
        _wifi = new Tile(Icons.Wifi, "Wi-Fi", () => _ = _controls.SetWifi(!_controls.WifiOn));
        _bluetooth = new Tile(Icons.Bluetooth, "Bluetooth", () => _ = _controls.SetBluetooth(!_controls.BluetoothOn));
        _dark = new Tile(Icons.Moon, "Dark mode", () => _controls.SetDarkMode(!_controls.DarkMode));
        _settings = new Tile(Icons.Settings, "Settings", () =>
        {
            ControlCentreService.OpenSettings();
            _host.Collapse();
        });
        var tiles = new UniformGrid { Columns = 2, Rows = 2, Width = 262 };
        foreach (var (tile, i) in new[] { (_wifi, 0), (_bluetooth, 1), (_dark, 2), (_settings, 3) })
        {
            tile.Margin = new Thickness(i % 2 == 0 ? 0 : 4, i < 2 ? 0 : 4, i % 2 == 0 ? 4 : 0, i < 2 ? 4 : 0);
            tiles.Children.Add(tile);
        }

        // Sliders card.
        _volume.FollowTheme();
        _brightnessSlider.FollowTheme();
        _volume.ValueChanged += value =>
        {
            _audio.Volume = value;
            if (value <= 0 != _audio.IsMuted)
                _audio.IsMuted = value <= 0;
            SyncVolumeGlyph(value);
        };
        _brightnessSlider.ValueChanged += value => _brightness.SetLevel(value);
        var mute = new Button { Style = Style("BareButton"), Content = _volumeGlyph, Cursor = System.Windows.Input.Cursors.Hand, ToolTip = "Mute" };
        mute.Click += (_, _) => _audio.IsMuted = !_audio.IsMuted;
        var sliders = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        sliders.Children.Add(SliderRow("Volume", mute, _volume));
        _brightnessRow = SliderRow("Brightness", Icons.Glyph(Icons.Brightness, 13), _brightnessSlider);
        _brightnessRow.Margin = new Thickness(0, 12, 0, 0);
        sliders.Children.Add(_brightnessRow);
        var slidersCard = Card(sliders);
        slidersCard.Margin = new Thickness(8, 0, 0, 0);

        var top = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(tiles, Dock.Left);
        top.Children.Add(tiles);
        top.Children.Add(slidersCard);

        // Battery and power.
        var battery = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        _batteryGlyph.Margin = new Thickness(0, 0, 8, 0);
        battery.Children.Add(_batteryGlyph);
        battery.Children.Add(_battery);
        var lockButton = PowerButton(Icons.Lock, "Lock", () => { _host.Collapse(); ControlCentreService.Lock(); });
        var sleep = PowerButton(Icons.Sleep, "Sleep", () => { _host.Collapse(); ControlCentreService.Sleep(); });
        _restart = PowerButton(Icons.Restart, "Restart", null);
        _shutDown = PowerButton(Icons.Power, "Shut down", null);
        _restart.Click += (_, _) => Armed(_restart, ControlCentreService.Restart);
        _shutDown.Click += (_, _) => Armed(_shutDown, ControlCentreService.ShutDown);
        _disarm.Tick += (_, _) => Disarm();
        var powerRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        foreach (var button in new[] { lockButton, sleep, _restart, _shutDown })
        {
            button.Margin = new Thickness(8, 0, 0, 0);
            powerRow.Children.Add(button);
        }
        var bottom = new DockPanel { LastChildFill = false };
        DockPanel.SetDock(powerRow, Dock.Right);
        bottom.Children.Add(battery);
        bottom.Children.Add(powerRow);
        var bottomCard = Card(bottom);
        bottomCard.Margin = new Thickness(0, 8, 0, 0);
        bottomCard.Padding = new Thickness(14, 8, 10, 8);

        var stack = new StackPanel { Margin = new Thickness(0, 2, 0, 2) };
        stack.Children.Add(top);
        stack.Children.Add(bottomCard);
        Children.Add(stack);

        _controls.Changed += SyncSwitches;
        _audio.Changed += _ => Dispatcher.BeginInvoke(SyncLevels);
        _brightness.Changed += _ => Dispatcher.BeginInvoke(SyncLevels);
        _power.PluggedChanged += _ => SyncBattery();
        SyncSwitches();
        SyncLevels();
        SyncBattery();
    }

    public double? PreferredWidth => null;

    public void SetActive(bool onScreen)
    {
        _active = onScreen;
        if (onScreen)
        {
            SyncSwitches();
            SyncLevels();
            SyncBattery();
        }
        else
        {
            Disarm();
        }
    }

    static Style Style(string key) => (Style)Application.Current.FindResource(key);

    static Border Card(UIElement child)
    {
        var card = new Border { CornerRadius = new CornerRadius(14), Padding = new Thickness(14, 12, 14, 12), Child = child };
        card.SetResourceReference(Border.BackgroundProperty, "Card");
        return card;
    }

    static FrameworkElement SliderRow(string name, FrameworkElement icon, FlatSlider slider)
    {
        var label = new TextBlock { Text = name, FontSize = 12, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 6) };
        icon.Width = 18;
        icon.VerticalAlignment = VerticalAlignment.Center;
        slider.Margin = new Thickness(8, 0, 0, 0);
        slider.Width = double.NaN;
        slider.HorizontalAlignment = HorizontalAlignment.Stretch;
        var row = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(icon, Dock.Left);
        row.Children.Add(icon);
        row.Children.Add(slider);
        var stack = new StackPanel();
        stack.Children.Add(label);
        stack.Children.Add(row);
        return stack;
    }

    static Button PowerButton(string glyph, string tip, Action action)
    {
        var button = new Button
        {
            Style = Style("CalendarCell"),
            Width = 32,
            Height = 32,
            Content = Icons.Glyph(glyph, 13),
            ToolTip = tip,
            Cursor = System.Windows.Input.Cursors.Hand,
        };
        if (action != null)
            button.Click += (_, _) => action();
        return button;
    }

    // Restart and shut down: the first tap turns the button red and asks again; the second within 3 s does it.
    void Armed(Button button, Action action)
    {
        if (Equals(button.Tag, "today"))
        {
            Disarm();
            action();
            return;
        }
        Disarm();
        button.Tag = "today";
        button.Resources["Accent"] = StateColors.Critical;
        button.ToolTip = button == _restart ? "Tap again to restart" : "Tap again to shut down";
        _disarm.Start();
    }

    void Disarm()
    {
        _disarm.Stop();
        foreach (var (button, tip) in new[] { (_restart, "Restart"), (_shutDown, "Shut down") })
        {
            button.Tag = null;
            button.Resources.Remove("Accent");
            button.ToolTip = tip;
        }
    }

    void SyncSwitches()
    {
        _wifi.Set(_controls.WifiOn, !_controls.HasWifi ? "Unavailable" : _controls.WifiOn ? (_controls.NetworkName is { Length: > 0 } name ? name : "On") : "Off", _controls.HasWifi);
        _bluetooth.Set(_controls.BluetoothOn, !_controls.HasBluetooth ? "Unavailable" : _controls.BluetoothOn ? "On" : "Off", _controls.HasBluetooth);
        _dark.Set(_controls.DarkMode, _controls.DarkMode ? "On" : "Off", true);
        _settings.Set(false, "All settings", true);
    }

    void SyncLevels()
    {
        double volume = _audio.IsMuted ? 0 : _audio.Volume;
        if (!_volume.IsDragging)
            _volume.Value = volume;
        SyncVolumeGlyph(volume);
        _brightnessRow.Visibility = _brightness.IsAvailable ? Visibility.Visible : Visibility.Collapsed;
        if (!_brightnessSlider.IsDragging)
            _brightnessSlider.Value = _brightness.Level;
    }

    void SyncVolumeGlyph(double level) =>
        _volumeGlyph.Text = level <= 0 ? Icons.Mute : level < 0.34 ? Icons.VolumeLow : level < 0.67 ? Icons.VolumeMid : Icons.VolumeHigh;

    void SyncBattery()
    {
        if (!_power.HasBattery)
        {
            _battery.Text = "Plugged in";
            _batteryGlyph.Text = Icons.Power;
            return;
        }
        int percent = (int)Math.Round(_power.Level * 100);
        _battery.Text = _power.IsPluggedIn ? $"{percent}%  ·  Charging" : $"{percent}%";
        _batteryGlyph.Text = _power.IsPluggedIn ? Icons.BatteryCharging : Icons.Battery;
        _batteryGlyph.Foreground = _power.IsPluggedIn ? StateColors.Idle : percent <= 20 ? StateColors.Critical : null;
        if (_batteryGlyph.Foreground == null)
            _batteryGlyph.SetResourceReference(TextBlock.ForegroundProperty, "Fg");
    }

    // A quick-settings tile: a round icon that fills with the accent when on, the name and its state.
    sealed class Tile : Button
    {
        readonly Border _circle;
        readonly TextBlock _state;

        public Tile(string glyph, string name, Action toggle)
        {
            Style = ControlCentreView.Style("CardButton");
            Padding = new Thickness(10, 9, 8, 9);
            HorizontalContentAlignment = HorizontalAlignment.Stretch;
            _circle = new Border { Width = 30, Height = 30, CornerRadius = new CornerRadius(15), Child = Icons.Glyph(glyph, 13), VerticalAlignment = VerticalAlignment.Center };
            var title = new TextBlock { Text = name, FontSize = 12, FontWeight = FontWeights.Bold, TextTrimming = TextTrimming.CharacterEllipsis };
            _state = new TextBlock { FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis };
            _state.SetResourceReference(TextBlock.ForegroundProperty, "Fg2");
            var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
            texts.Children.Add(title);
            texts.Children.Add(_state);
            var row = new DockPanel { LastChildFill = true };
            DockPanel.SetDock(_circle, Dock.Left);
            row.Children.Add(_circle);
            row.Children.Add(texts);
            Content = row;
            Click += (_, _) => toggle();
        }

        public void Set(bool on, string state, bool enabled)
        {
            _circle.SetResourceReference(Border.BackgroundProperty, on ? "Accent" : "Fill2");
            ((TextBlock)_circle.Child).Foreground = on ? Brushes.White : null;
            if (!on)
                ((TextBlock)_circle.Child).SetResourceReference(TextBlock.ForegroundProperty, "Fg");
            _state.Text = state;
            IsEnabled = enabled;
            Opacity = enabled ? 1 : 0.5;
        }
    }
}
