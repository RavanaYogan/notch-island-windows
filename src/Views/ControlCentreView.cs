using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
using NotchIsland.Core;
using NotchIsland.Services;
using NotchIsland.Views.Media;

namespace NotchIsland.Views;

// Quick settings in the open notch: Wi-Fi, Bluetooth, dark mode and Settings tiles; tall rounded volume and
// brightness sliders of their own beside them; the battery; and lock, sleep, restart and shut down. Restart and shut down ask for a second tap.
public sealed class ControlCentreView : Grid, IPanelView
{
    readonly ControlCentreService _controls;
    readonly AudioService _audio;
    readonly BrightnessService _brightness;
    readonly PowerService _power;
    readonly IIslandHost _host;

    readonly Tile _wifi, _bluetooth, _dark, _settings;
    readonly TextBlock _volumeGlyph = Icons.Glyph(Icons.VolumeHigh, 15);
    readonly LevelPill _volume, _brightnessPill;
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

        // Volume and brightness, each a tall rounded slider of its own.
        _volume = new LevelPill(_volumeGlyph, "Volume");
        _brightnessPill = new LevelPill(Icons.Glyph(Icons.Brightness, 15), "Brightness");
        _volume.ValueChanged += value =>
        {
            _audio.Volume = value;
            if (value <= 0 != _audio.IsMuted)
                _audio.IsMuted = value <= 0;
            SyncVolumeGlyph(value);
        };
        _brightnessPill.ValueChanged += value => _brightness.SetLevel(value);
        _volume.Margin = new Thickness(8, 0, 0, 0);
        _brightnessPill.Margin = new Thickness(8, 0, 0, 0);
        var sliders = new UniformGrid { Rows = 1, Children = { _volume, _brightnessPill } };

        var top = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(tiles, Dock.Left);
        top.Children.Add(tiles);
        top.Children.Add(sliders);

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
        _brightnessPill.Visibility = _brightness.IsAvailable ? Visibility.Visible : Visibility.Collapsed;
        if (!_brightnessPill.IsDragging)
            _brightnessPill.Value = _brightness.Level;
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

    // A tall rounded slider like a phone's control centre: it fills from the bottom with the level, the icon sits at
    // the foot and the percentage at the top. Drag or click anywhere on it, or scroll over it.
    sealed class LevelPill : Border
    {
        const double Radius = 20;
        readonly Border _fill;
        readonly TextBlock _percent = new() { FontSize = 11.5, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 10, 0, 0) };
        readonly TextBlock _icon;
        readonly RectangleGeometry _shape = new() { RadiusX = Radius, RadiusY = Radius };
        double _value;
        bool _dragging;

        public LevelPill(TextBlock icon, string tip)
        {
            CornerRadius = new CornerRadius(Radius);
            SetResourceReference(BackgroundProperty, "Card");
            Cursor = System.Windows.Input.Cursors.Hand;
            ToolTip = tip;
            Clip = _shape;
            _fill = new Border { VerticalAlignment = VerticalAlignment.Bottom, Height = 0 };
            _fill.SetResourceReference(Border.BackgroundProperty, "Fg");
            _icon = icon;
            icon.HorizontalAlignment = HorizontalAlignment.Center;
            icon.VerticalAlignment = VerticalAlignment.Bottom;
            icon.Margin = new Thickness(0, 0, 0, 13);
            Typography.SetNumeralAlignment(_percent, FontNumeralAlignment.Tabular);
            Child = new Grid { Children = { _fill, _percent, _icon } };
            SizeChanged += (_, _) =>
            {
                _shape.Rect = new Rect(0, 0, ActualWidth, ActualHeight);
                Show(_value);
            };
        }

        public event Action<double> ValueChanged;
        public bool IsDragging => _dragging;

        public double Value
        {
            get => _value;
            set
            {
                if (!_dragging)
                    Show(value);
            }
        }

        // The icon and the percentage turn dark once the white fill reaches them, so they stay readable.
        void Show(double value)
        {
            _value = Math.Clamp(double.IsFinite(value) ? value : 0, 0, 1);
            double height = ActualHeight;
            double filled = Math.Round(height * _value);
            _fill.Height = filled;
            _percent.Text = $"{Math.Round(_value * 100)}%";
            bool iconCovered = filled > 24;
            bool percentCovered = filled > height - 26;
            _icon.SetResourceReference(TextBlock.ForegroundProperty, iconCovered ? "Bg" : "Fg");
            _percent.SetResourceReference(TextBlock.ForegroundProperty, percentCovered ? "Bg" : "Fg2");
        }

        protected override void OnMouseLeftButtonDown(System.Windows.Input.MouseButtonEventArgs e)
        {
            _dragging = true;
            CaptureMouse();
            Track(e);
            e.Handled = true;
        }

        protected override void OnMouseMove(System.Windows.Input.MouseEventArgs e)
        {
            if (_dragging)
                Track(e);
        }

        protected override void OnMouseLeftButtonUp(System.Windows.Input.MouseButtonEventArgs e)
        {
            if (!_dragging)
                return;
            Track(e);
            _dragging = false;
            ReleaseMouseCapture();
            e.Handled = true;
        }

        protected override void OnMouseWheel(System.Windows.Input.MouseWheelEventArgs e)
        {
            Show(_value + Math.Sign(e.Delta) * 0.04);
            ValueChanged?.Invoke(_value);
            e.Handled = true;
        }

        void Track(System.Windows.Input.MouseEventArgs e)
        {
            Show(1 - e.GetPosition(this).Y / Math.Max(1, ActualHeight));
            ValueChanged?.Invoke(_value);
        }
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
