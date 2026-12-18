using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using NotchIsland.Core;
using NotchIsland.Services;

namespace NotchIsland.Views;

// The control centre, in place of Windows' quick settings: pages of tiles (Wi-Fi, Bluetooth, night light, studio
// effects, accessibility, energy saver, live captions, nearby sharing, cast, project, airplane mode and mobile
// hotspot) with thin upright brightness and volume bars beside them, a dark and light mode switch, the sound output
// picker, edit, settings, and a power button whose menu holds lock, sleep, restart and shut down. (The battery is in the
// header.) A tile's arrow, or a right-click on it, drops down its list. Edit shows every tile at once to drag into the order wanted, which is kept in the settings.
public sealed class ControlCentreView : Grid, IPanelView
{
    const int TilesPerPage = 6;

    readonly ControlCentreService _controls;
    readonly AudioService _audio;
    readonly BrightnessService _brightness;
    readonly BluetoothAudioService _bluetoothDevices;
    readonly IIslandHost _host;

    readonly QuickListCard _list;
    readonly Tile _wifi, _bluetooth, _nightLight, _studio, _accessibility, _energySaver,
        _captions, _sharing, _cast, _project, _airplane, _hotspot;
    readonly List<(string Id, Tile Tile)> _allTiles;
    readonly ThemeSwitch _theme = new();
    readonly List<UniformGrid> _pages = new();
    readonly Grid _pageHost = new() { ClipToBounds = true };
    readonly StackPanel _dots = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
    int _page;
    // The wheel and the touchpad page through the tiles: small touchpad steps add up to a notch's worth, and pages
    // turn no faster than their animation, so a fast flick moves on cleanly instead of stacking animations.
    DateTime _lastWheel, _lastFlip;
    double _wheelSum;
    const double WheelNotch = 120;
    const double FlipMs = 300;

    // Arranging the tiles: all of them in one grid, dragged into place.
    readonly DockPanel _tileArea;
    readonly UniformGrid _editGrid = new() { Columns = 2, Margin = new Thickness(-4) };
    readonly FrameworkElement _editPanel;
    readonly Button _editButton;
    bool _editing;
    Tile _dragged;

    readonly TextBlock _volumeGlyph = Icons.Glyph(Icons.VolumeHigh, 14);
    readonly LevelBar _volume, _brightnessBar;
    readonly Button _powerButton;
    readonly PowerMenu _powerMenu;
    Border _bottomCard;
    // States read from other programs and settings (captions, night light, the hotspot) are read again while open,
    // off the UI thread, so scrolling and animations never wait on them.
    readonly DispatcherTimer _refresh = new() { Interval = TimeSpan.FromSeconds(2) };
    QuickState _quick = QuickState.Unknown;
    bool _readingQuick, _readQuickAgain;
    bool _active;
    bool? _hotspotOn;
    bool _hotspotBusy;

    public ControlCentreView(IIslandHost host, ControlCentreService controls, AudioService audio, BrightnessService brightness,
        BluetoothAudioService bluetooth)
    {
        _host = host;
        _controls = controls;
        _audio = audio;
        _brightness = brightness;
        _bluetoothDevices = bluetooth;
        _list = new QuickListCard(host, controls, new WifiService(), bluetooth) { Margin = new Thickness(0, 8, 0, 0) };

        // ---------------------------------------------------------------- Tiles
        _wifi = new Tile(Icons.Wifi, "Wi-Fi", hasList: true);
        _wifi.Clicked += () => _ = _controls.SetWifi(!_controls.WifiOn);
        _wifi.ListRequested += () => OpenList(QuickListCard.ListKind.Wifi, _controls.HasWifi);

        _bluetooth = new Tile(Icons.Bluetooth, "Bluetooth", hasList: true);
        _bluetooth.Clicked += () => _ = _controls.SetBluetooth(!_controls.BluetoothOn);
        _bluetooth.ListRequested += () => OpenList(QuickListCard.ListKind.Bluetooth, _controls.HasBluetooth);

        _nightLight = new Tile("", "Night light");
        _nightLight.Clicked += () =>
        {
            if (!QuickActions.SetNightLight(!(QuickActions.NightLightOn ?? false)))
                OpenSettings("nightlight");
            SyncSoon();
        };

        _studio = new Tile(Icons.Camera, "Studio effects", hasList: true);
        _studio.Clicked += () => OpenSettings("camera");
        _studio.ListRequested += () => OpenSettings("camera");

        _accessibility = new Tile("", "Accessibility", hasList: true);
        _accessibility.Clicked += () => OpenList(QuickListCard.ListKind.Accessibility, true);
        _accessibility.ListRequested += () => OpenList(QuickListCard.ListKind.Accessibility, true);

        _energySaver = new Tile(Icons.Leaf, "Energy saver");
        _energySaver.Clicked += () => OpenSettings("batterysaver");

        _captions = new Tile("", "Live captions");
        _captions.Clicked += () =>
        {
            QuickActions.SetLiveCaptions(!QuickActions.LiveCaptionsOn);
            SyncSoon();
        };

        _sharing = new Tile("", "Nearby sharing");
        _sharing.Clicked += () =>
        {
            QuickActions.SetNearbySharing(!QuickActions.NearbySharingOn);
            SyncSwitches();
        };

        _cast = new Tile("", "Cast", hasList: true);
        _cast.Clicked += () => OpenUri("ms-settings-connectabledevices:devicediscovery");
        _cast.ListRequested += () => OpenUri("ms-settings-connectabledevices:devicediscovery");

        _project = new Tile("", "Project", hasList: true);
        _project.Clicked += () => OpenList(QuickListCard.ListKind.Project, true);
        _project.ListRequested += () => OpenList(QuickListCard.ListKind.Project, true);

        _airplane = new Tile(Icons.Airplane, "Airplane mode");
        _airplane.Clicked += () => _ = _controls.SetAirplane(!_controls.AirplaneOn);

        _hotspot = new Tile("", "Mobile hotspot");
        _hotspot.Clicked += async () =>
        {
            if (_hotspotBusy || _hotspotOn == null)
            {
                if (_hotspotOn == null)
                    OpenSettings("network-mobilehotspot");
                return;
            }
            _hotspotBusy = true;
            SyncSwitches();
            await QuickActions.SetHotspotAsync(!_hotspotOn.Value);
            _hotspotBusy = false;
            await ReadHotspot();
        };

        _allTiles = new()
        {
            ("wifi", _wifi), ("bluetooth", _bluetooth), ("nightLight", _nightLight), ("studio", _studio),
            ("accessibility", _accessibility), ("energySaver", _energySaver), ("captions", _captions), ("sharing", _sharing),
            ("cast", _cast), ("project", _project), ("airplane", _airplane), ("hotspot", _hotspot),
        };
        BuildPages();

        // Dark or light: switches Windows' apps and taskbar, and the notch's panel along with them.
        _theme.Toggled += dark =>
        {
            _controls.SetDarkMode(dark);
            if (_host.Settings.GetString("panelStyle") != "system")
                _host.Settings.Set("panelStyle", dark ? "dark" : "light");
            _theme.Set(dark, animate: true);
        };
        // ---------------------------------------------------------------- Levels
        // Thin upright bars at the right of the tiles, as tall as a page of them, so they take no room from the tiles.
        _brightnessBar = new LevelBar(Icons.Glyph(Icons.Brightness, 13), "Brightness", vertical: true) { Margin = new Thickness(10, 0, 0, 0) };
        _brightnessBar.ValueChanged += value => _brightness.SetLevel(value);
        _volume = new LevelBar(_volumeGlyph, "Volume", vertical: true) { Margin = new Thickness(8, 0, 0, 0) };
        _volume.ValueChanged += value =>
        {
            _audio.Volume = value;
            if (value <= 0 != _audio.IsMuted)
                _audio.IsMuted = value <= 0;
            SyncVolumeGlyph(value);
        };
        var levels = new StackPanel { Orientation = Orientation.Horizontal, Children = { _brightnessBar, _volume } };

        var tileArea = new DockPanel { LastChildFill = true, Background = Brushes.Transparent };
        _tileArea = tileArea;
        DockPanel.SetDock(levels, Dock.Right);
        DockPanel.SetDock(_dots, Dock.Right);
        tileArea.Children.Add(levels);
        tileArea.Children.Add(_dots);
        tileArea.Children.Add(_pageHost);
        _editPanel = EditPanel();
        // The wheel pages through the tiles, one page per notch of the wheel; over a level bar it moves the level.
        tileArea.PreviewMouseWheel += (_, e) =>
        {
            if (levels.IsMouseOver)
                return;
            e.Handled = true;
            var now = DateTime.UtcNow;
            // A pause starts a new gesture; a change of direction starts the sum again.
            if ((now - _lastWheel).TotalMilliseconds > 250 || Math.Sign(e.Delta) != Math.Sign(_wheelSum))
                _wheelSum = 0;
            _lastWheel = now;
            _wheelSum += e.Delta;
            if (Math.Abs(_wheelSum) < WheelNotch || (now - _lastFlip).TotalMilliseconds < FlipMs)
                return;
            _lastFlip = now;
            int step = _wheelSum < 0 ? 1 : -1;
            _wheelSum = 0;
            ShowPage(_page + step);
        };
        var outputs = new Button
        {
            Style = Style("IconButton"),
            Width = 30,
            Height = 30,
            ToolTip = "Sound output",
            Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { Icons.Glyph("", 13), Icons.Glyph(Icons.ChevronRight, 8) } },
        };
        outputs.Click += (_, _) => OpenList(QuickListCard.ListKind.Output, true);

        // ---------------------------------------------------------------- Theme, power and settings
        _theme.VerticalAlignment = VerticalAlignment.Center;
        _editButton = PowerButton(Icons.Edit, "Arrange tiles", () =>
        {
            if (_editing)
                EndEdit();
            else
                BeginEdit();
        });
        var settings = PowerButton(Icons.Settings, "All settings", () => OpenSettings(""));
        // Lock, sleep, restart and shut down wait behind one power button, in a menu that opens upwards over the tiles.
        _powerMenu = new PowerMenu(() => _host.Collapse());
        _powerButton = PowerButton(Icons.Power, "Power", () => TogglePowerMenu());
        _powerMenu.Closed += () =>
        {
            _powerButton.Tag = null;
            _powerButton.ToolTip = "Power";
        };
        var powerRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        foreach (var button in new[] { _editButton, outputs, settings, _powerButton })
        {
            button.Margin = new Thickness(6, 0, 0, 0);
            powerRow.Children.Add(button);
        }
        var bottom = new DockPanel { LastChildFill = false };
        DockPanel.SetDock(powerRow, Dock.Right);
        bottom.Children.Add(_theme);
        bottom.Children.Add(powerRow);
        var bottomCard = Card(bottom);
        bottomCard.Margin = new Thickness(0, 10, 0, 0);
        bottomCard.Padding = new Thickness(14, 8, 10, 8);
        _bottomCard = bottomCard;

        var stack = new StackPanel { Margin = new Thickness(0, 2, 0, 2) };
        stack.Children.Add(tileArea);
        stack.Children.Add(_editPanel);
        stack.Children.Add(_list);
        stack.Children.Add(bottomCard);
        Children.Add(stack);
        Panel.SetZIndex(_powerMenu, 10);
        Children.Add(_powerMenu);
        // A click anywhere else in the control centre folds the power menu away.
        PreviewMouseLeftButtonDown += (_, _) =>
        {
            if (_powerMenu.IsOpen && !_powerMenu.IsMouseOver && !_powerButton.IsMouseOver)
                _powerMenu.Close();
        };

        _controls.Changed += SyncSwitches;
        _bluetoothDevices.DevicesChanged += SyncSwitches;
        _audio.Changed += _ => Dispatcher.BeginInvoke(SyncLevels);
        _brightness.Changed += _ => Dispatcher.BeginInvoke(SyncLevels);
        _refresh.Tick += (_, _) => SyncSwitches();
        SyncSwitches();
        SyncLevels();
    }

    public double? PreferredWidth => null;

    public void OpenList(QuickListCard.ListKind kind) => _list.Open(kind);

    // Shows every tile ready to be dragged into place (also used by the arrange snapshot).
    public void Arrange() => BeginEdit();

    // The power menu, open (also used by the power snapshot).
    public void OpenPowerMenu()
    {
        if (!_powerMenu.IsOpen)
            TogglePowerMenu();
    }

    // The menu sits just above the bottom card, its right edge under the power button.
    void TogglePowerMenu()
    {
        if (_powerMenu.IsOpen)
        {
            _powerMenu.Close();
            return;
        }
        _list.Close();
        _powerMenu.Margin = new Thickness(0, 0, 0, Math.Max(0, _bottomCard.ActualHeight) + 8);
        _powerMenu.Open();
        _powerButton.Tag = "today";
        _powerButton.ToolTip = null;
    }

    public void SetActive(bool onScreen)
    {
        _active = onScreen;
        if (onScreen)
        {
            SyncSwitches();
            SyncLevels();
            _ = ReadHotspot();
            _refresh.Start();
        }
        else
        {
            _refresh.Stop();
            _powerMenu.Close();
            _list.Close();
            EndEdit();
        }
    }

    static Style Style(string key) => (Style)Application.Current.FindResource(key);

    void OpenList(QuickListCard.ListKind kind, bool available)
    {
        if (available)
            _list.Toggle(kind);
    }

    void OpenSettings(string page)
    {
        ControlCentreService.OpenSettings(page);
        _host.Collapse();
    }

    void OpenUri(string uri)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri) { UseShellExecute = true });
        }
        catch (Exception e)
        {
            Log.Warn($"opening {uri} failed: {e.Message}");
        }
        _host.Collapse();
    }

    // A change made through another program shows once that program has caught up.
    void SyncSoon()
    {
        SyncSwitches();
        var once = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(900) };
        once.Tick += (_, _) =>
        {
            once.Stop();
            SyncSwitches();
        };
        once.Start();
    }

    async System.Threading.Tasks.Task ReadHotspot()
    {
        try
        {
            _hotspotOn = await QuickActions.HotspotOnAsync();
        }
        catch
        {
            _hotspotOn = null;
        }
        SyncSwitches();
    }

    // ---------------------------------------------------------------- Pages

    // The tiles in the saved order; tiles the saved order does not name (new ones) follow in their usual place.
    List<Tile> OrderedTiles()
    {
        var saved = _host.Settings.GetString("controlOrder").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var result = saved.Select(id => _allTiles.FirstOrDefault(t => t.Id == id).Tile).Where(t => t != null).Distinct().ToList();
        result.AddRange(_allTiles.Select(t => t.Tile).Where(t => !result.Contains(t)));
        return result;
    }

    // Pages of six tiles with a dot each beside them; the first page shows.
    void BuildPages()
    {
        foreach (var old in _pages)
            old.Children.Clear();
        _pages.Clear();
        _pageHost.Children.Clear();
        _dots.Children.Clear();
        var tiles = OrderedTiles();
        for (int start = 0; start < tiles.Count; start += TilesPerPage)
        {
            var page = new UniformGrid { Columns = 2, Rows = 3, VerticalAlignment = VerticalAlignment.Top, RenderTransform = new TranslateTransform() };
            for (int i = start; i < Math.Min(start + TilesPerPage, tiles.Count); i++)
            {
                int n = i - start;
                tiles[i].Margin = new Thickness(n % 2 == 0 ? 0 : 4, n < 2 ? 0 : 4, n % 2 == 1 ? 0 : 4, n >= 4 ? 0 : 4);
                page.Children.Add(tiles[i]);
            }
            // A short last page keeps the full height, so the panel does not jump while paging.
            for (int i = page.Children.Count; i < TilesPerPage; i++)
                page.Children.Add(new Border { Height = Tile.TileHeight, Margin = new Thickness(4) });
            page.Visibility = _pages.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            _pages.Add(page);
            _pageHost.Children.Add(page);
            int index = _pages.Count - 1;
            var dot = new Ellipse { Width = 6, Height = 6, Margin = new Thickness(0, 3, 0, 3), Cursor = Cursors.Hand };
            dot.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                ShowPage(index);
            };
            var dotHit = new Border { Background = Brushes.Transparent, Padding = new Thickness(3, 0, 3, 0), Child = dot, ToolTip = $"Page {index + 1}" };
            _dots.Children.Add(dotHit);
        }
        _page = 0;
        SyncDots();
    }

    // ---------------------------------------------------------------- Arranging the tiles

    FrameworkElement EditPanel()
    {
        var hint = new TextBlock { Text = "Drag the tiles into the order you want", FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center };
        hint.SetResourceReference(TextBlock.ForegroundProperty, "Fg2");
        var reset = new Button { Style = Style("TextButton"), Content = "Reset", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        reset.Click += (_, _) =>
        {
            _editGrid.Children.Clear();
            foreach (var (_, tile) in _allTiles)
                _editGrid.Children.Add(tile);
        };
        var done = new Button { Style = Style("AccentButton"), Content = "Done", VerticalAlignment = VerticalAlignment.Center };
        done.Click += (_, _) => EndEdit();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Children = { reset, done } };
        var bar = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 0, 0, 10) };
        DockPanel.SetDock(buttons, Dock.Right);
        bar.Children.Add(hint);
        bar.Children.Add(buttons);

        _editGrid.Background = Brushes.Transparent;
        _editGrid.PreviewMouseLeftButtonDown += (_, e) =>
        {
            var tile = TileAt(e.OriginalSource as DependencyObject);
            if (tile == null)
                return;
            e.Handled = true;
            _dragged = tile;
            tile.Lift(true);
            Panel.SetZIndex(tile, 1);
            _editGrid.CaptureMouse();
        };
        _editGrid.PreviewMouseMove += (_, e) =>
        {
            if (_dragged == null)
                return;
            // The dragged tile takes the place under the pointer and the others close up around it.
            var at = e.GetPosition(_editGrid);
            int rows = Math.Max(1, _editGrid.Rows);
            int column = Math.Clamp((int)(at.X / Math.Max(1, _editGrid.ActualWidth / 2)), 0, 1);
            int row = Math.Clamp((int)(at.Y / Math.Max(1, _editGrid.ActualHeight / rows)), 0, rows - 1);
            int target = Math.Min(row * 2 + column, _editGrid.Children.Count - 1);
            int current = _editGrid.Children.IndexOf(_dragged);
            if (current >= 0 && target != current)
            {
                _editGrid.Children.RemoveAt(current);
                _editGrid.Children.Insert(target, _dragged);
            }
        };
        _editGrid.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (_dragged == null)
                return;
            e.Handled = true;
            PutDown();
            _editGrid.ReleaseMouseCapture();
        };
        _editGrid.LostMouseCapture += (_, _) => PutDown();

        return new StackPanel { Visibility = Visibility.Collapsed, Children = { bar, _editGrid } };
    }

    void PutDown()
    {
        if (_dragged == null)
            return;
        _dragged.Lift(false);
        Panel.SetZIndex(_dragged, 0);
        _dragged = null;
    }

    Tile TileAt(DependencyObject element)
    {
        while (element != null && element != _editGrid)
        {
            if (element is Tile tile)
                return tile;
            element = element is Visual ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element);
        }
        return null;
    }

    void BeginEdit()
    {
        if (_editing)
            return;
        _editing = true;
        _list.Close();
        var tiles = OrderedTiles();
        foreach (var page in _pages)
            page.Children.Clear();
        _editGrid.Children.Clear();
        foreach (var tile in tiles)
        {
            tile.Margin = new Thickness(4);
            tile.Editing = true;
            _editGrid.Children.Add(tile);
        }
        _editGrid.Rows = (tiles.Count + 1) / 2;
        _tileArea.Visibility = Visibility.Collapsed;
        _editPanel.Visibility = Visibility.Visible;
        _editButton.Tag = "today";
        _editButton.ToolTip = "Done arranging";
    }

    void EndEdit()
    {
        if (!_editing)
            return;
        _editing = false;
        PutDown();
        var order = _editGrid.Children.OfType<Tile>().ToList();
        _editGrid.Children.Clear();
        foreach (var tile in order)
            tile.Editing = false;
        var ids = order.Select(tile => _allTiles.First(t => t.Tile == tile).Id).ToList();
        bool isDefault = ids.SequenceEqual(_allTiles.Select(t => t.Id));
        _host.Settings.Set("controlOrder", isDefault ? "" : string.Join(",", ids));
        BuildPages();
        _tileArea.Visibility = Visibility.Visible;
        _editPanel.Visibility = Visibility.Collapsed;
        _editButton.Tag = null;
        _editButton.ToolTip = "Arrange tiles";
        SyncSwitches();
    }

    void ShowPage(int index)
    {
        index = Math.Clamp(index, 0, _pages.Count - 1);
        if (index == _page)
            return;
        int direction = index > _page ? 1 : -1;
        var from = _pages[_page];
        var to = _pages[index];
        _page = index;
        SyncDots();
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var spring = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.25 };
        var duration = TimeSpan.FromMilliseconds(300);
        // While they move, both pages are drawn once into a bitmap and only that moves and fades, instead of every tile
        // being drawn again on each frame; the live tiles come back when the page settles.
        double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        from.CacheMode = new BitmapCache(scale) { SnapsToDevicePixels = true };
        to.CacheMode = new BitmapCache(scale) { SnapsToDevicePixels = true };

        // The old page slides away and fades; the new one comes from the other side with a little settle.
        var out1 = new DoubleAnimation(0, -24 * direction, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease };
        var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(160));
        fade.Completed += (_, _) =>
        {
            if (_pages[_page] != from)
            {
                from.Visibility = Visibility.Collapsed;
                from.CacheMode = null;
            }
        };
        ((TranslateTransform)from.RenderTransform).BeginAnimation(TranslateTransform.YProperty, out1);
        from.BeginAnimation(OpacityProperty, fade);

        to.Visibility = Visibility.Visible;
        var settle = new DoubleAnimation(36 * direction, 0, duration) { EasingFunction = spring };
        settle.Completed += (_, _) =>
        {
            if (_pages[_page] == to)
                to.CacheMode = null;
        };
        ((TranslateTransform)to.RenderTransform).BeginAnimation(TranslateTransform.YProperty, settle);
        to.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease });
    }

    void SyncDots()
    {
        for (int i = 0; i < _dots.Children.Count; i++)
        {
            var dot = (Ellipse)((Border)_dots.Children[i]).Child;
            dot.SetResourceReference(Shape.FillProperty, i == _page ? "Fg" : "Fg3");
            dot.Opacity = i == _page ? 1 : 0.5;
            dot.Height = i == _page ? 12 : 6;
        }
    }

    // ---------------------------------------------------------------- State

    // Shows what is known now, and asks for a fresh read of the states that come from other programs.
    void SyncSwitches()
    {
        ApplySwitches();
        ReadQuickState();
    }

    void ReadQuickState()
    {
        if (_readingQuick)
        {
            _readQuickAgain = true;
            return;
        }
        _readingQuick = true;
        System.Threading.Tasks.Task.Run(QuickActions.ReadState).ContinueWith(read => Dispatcher.BeginInvoke(() =>
        {
            _readingQuick = false;
            if (read.IsCompletedSuccessfully)
            {
                _quick = read.Result;
                ApplySwitches();
            }
            else
                Log.Warn($"reading the control centre's states failed: {read.Exception?.GetBaseException().Message}");
            if (_readQuickAgain)
            {
                _readQuickAgain = false;
                ReadQuickState();
            }
        }));
    }

    void ApplySwitches()
    {
        _wifi.Set(_controls.WifiOn, !_controls.HasWifi ? "Unavailable" : _controls.WifiOn ? (_controls.NetworkName is { Length: > 0 } name ? name : "Not connected") : "Off", _controls.HasWifi);
        string device = _bluetoothDevices.Paired.FirstOrDefault(d => d.Connected)?.Name;
        _bluetooth.Set(_controls.BluetoothOn, !_controls.HasBluetooth ? "Unavailable" : _controls.BluetoothOn ? device ?? "Not connected" : "Off", _controls.HasBluetooth);
        bool? night = _quick.NightLight;
        _nightLight.Set(night == true, night == true ? "On" : "Off", true);
        _studio.Set(false, "Camera", true);
        int helpers = (_quick.Magnifier ? 1 : 0) + (_quick.Narrator ? 1 : 0) + (_quick.StickyKeys ? 1 : 0);
        _accessibility.Set(helpers > 0, helpers > 0 ? $"{helpers} on" : "Off", true);
        bool saver = _quick.EnergySaver;
        _energySaver.Set(saver, saver ? "On" : "Off", true);
        bool captions = _quick.LiveCaptions;
        _captions.Set(captions, captions ? "On" : "Off", true);
        bool sharing = _quick.NearbySharing;
        _sharing.Set(sharing, sharing ? "My devices" : "Off", true);
        _cast.Set(false, "Screens nearby", true);
        _project.Set(false, "Second screen", true);
        _airplane.Set(_controls.AirplaneOn, _controls.AirplaneOn ? "On" : "Off", _controls.HasRadios);
        _hotspot.Set(_hotspotOn == true, _hotspotBusy ? "Switching…" : _hotspotOn == null ? "Unavailable" : _hotspotOn.Value ? "On" : "Off", true);
        _theme.Set(_controls.DarkMode, animate: false);
    }

    void SyncLevels()
    {
        double volume = _audio.IsMuted ? 0 : _audio.Volume;
        if (!_volume.IsDragging)
            _volume.Value = volume;
        SyncVolumeGlyph(volume);
        _brightnessBar.Visibility = _brightness.IsAvailable ? Visibility.Visible : Visibility.Collapsed;
        if (!_brightnessBar.IsDragging)
            _brightnessBar.Value = _brightness.Level;
    }

    void SyncVolumeGlyph(double level) =>
        _volumeGlyph.Text = level <= 0 ? Icons.Mute : level < 0.34 ? Icons.VolumeLow : level < 0.67 ? Icons.VolumeMid : Icons.VolumeHigh;

    // ---------------------------------------------------------------- Power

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
            Cursor = Cursors.Hand,
        };
        if (action != null)
            button.Click += (_, _) => action();
        return button;
    }

    // ---------------------------------------------------------------- Pieces

    // Lock, sleep, restart and shut down, opening upwards from the power button: each a round icon and its name.
    // Restart and shut down ask first: the first tap turns the row red and says "Tap again"; a second tap within 3 s
    // does it.
    sealed class PowerMenu : Border
    {
        readonly Action _collapse;
        readonly StackPanel _rows = new();
        readonly ScaleTransform _scale = new(1, 1);
        readonly DispatcherTimer _disarm = new() { Interval = TimeSpan.FromSeconds(3) };
        readonly List<(Border Row, Border Circle, TextBlock Label, string Name)> _armable = new();
        Border _armed;

        public PowerMenu(Action collapse)
        {
            _collapse = collapse;
            Width = 190;
            Padding = new Thickness(6);
            CornerRadius = new CornerRadius(14);
            BorderThickness = new Thickness(1);
            HorizontalAlignment = HorizontalAlignment.Right;
            VerticalAlignment = VerticalAlignment.Bottom;
            Visibility = Visibility.Collapsed;
            RenderTransformOrigin = new Point(1, 1);
            RenderTransform = _scale;
            SetResourceReference(BackgroundProperty, "Card");
            SetResourceReference(BorderBrushProperty, "Separator");
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 18, ShadowDepth = 4, Direction = 270, Opacity = 0.45 };
            _rows.Children.Add(Row(Icons.Lock, "Lock", false, () => { _collapse(); ControlCentreService.Lock(); }));
            _rows.Children.Add(Row(Icons.Sleep, "Sleep", false, () => { _collapse(); ControlCentreService.Sleep(); }));
            _rows.Children.Add(Row(Icons.Restart, "Restart", true, ControlCentreService.Restart));
            _rows.Children.Add(Row(Icons.Power, "Shut down", true, ControlCentreService.ShutDown));
            Child = _rows;
            MouseLeftButtonDown += (_, e) => e.Handled = true;
            _disarm.Tick += (_, _) => Disarm();
        }

        public bool IsOpen => Visibility == Visibility.Visible;

        public event Action Closed;

        public void Open()
        {
            Disarm();
            Visibility = Visibility.Visible;
            var grow = new DoubleAnimation(0.92, 1, TimeSpan.FromMilliseconds(180)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
            _scale.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
            _scale.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
            BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(140)));
        }

        public void Close()
        {
            if (!IsOpen)
                return;
            Disarm();
            BeginAnimation(OpacityProperty, null);
            Visibility = Visibility.Collapsed;
            Closed?.Invoke();
        }

        Border Row(string glyph, string name, bool armable, Action action)
        {
            var circle = new Border { Width = 28, Height = 28, CornerRadius = new CornerRadius(14), Child = Icons.Glyph(glyph, 12), Margin = new Thickness(0, 0, 10, 0) };
            circle.SetResourceReference(BackgroundProperty, "Fill2");
            var label = new TextBlock { Text = name, FontSize = 12.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
            label.SetResourceReference(TextBlock.ForegroundProperty, "Fg");
            var row = new Border
            {
                Padding = new Thickness(6, 5, 8, 5),
                CornerRadius = new CornerRadius(10),
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand,
                Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { circle, label } },
            };
            row.MouseEnter += (_, _) => row.SetResourceReference(BackgroundProperty, "CardHover");
            row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;
            if (armable)
                _armable.Add((row, circle, label, name));
            row.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                if (!armable)
                {
                    Close();
                    action();
                    return;
                }
                if (_armed == row)
                {
                    Close();
                    action();
                    return;
                }
                Disarm();
                _armed = row;
                circle.Background = StateColors.Critical;
                ((TextBlock)circle.Child).Foreground = Brushes.White;
                label.Text = name == "Restart" ? "Tap again to restart" : "Tap again to shut down";
                label.Foreground = StateColors.Critical;
                _disarm.Start();
            };
            return row;
        }

        void Disarm()
        {
            _disarm.Stop();
            _armed = null;
            foreach (var (_, circle, label, name) in _armable)
            {
                circle.SetResourceReference(BackgroundProperty, "Fill2");
                ((TextBlock)circle.Child).SetResourceReference(TextBlock.ForegroundProperty, "Fg");
                label.Text = name;
                label.SetResourceReference(TextBlock.ForegroundProperty, "Fg");
            }
        }
    }

    // Dark or light mode as a switch: a sun at one end, a moon at the other, and a round knob that slides to the one
    // in use, showing it.
    sealed class ThemeSwitch : Border
    {
        const double SwitchWidth = 46;
        const double SwitchHeight = 24;
        const double Knob = 18;
        static readonly Brush SunBrush = Icons.BrushOf("#ff9f0a");
        static readonly Brush MoonBrush = Icons.BrushOf("#5e5ce6");
        readonly TextBlock _knobGlyph = Icons.Glyph(Icons.Brightness, 10);
        readonly TranslateTransform _slide = new();
        bool? _dark;

        public ThemeSwitch()
        {
            Width = SwitchWidth;
            Height = SwitchHeight;
            CornerRadius = new CornerRadius(SwitchHeight / 2);
            Cursor = Cursors.Hand;
            SetResourceReference(BackgroundProperty, "Fill2");
            var sun = Icons.Glyph(Icons.Brightness, 9);
            sun.HorizontalAlignment = HorizontalAlignment.Left;
            sun.VerticalAlignment = VerticalAlignment.Center;
            sun.Margin = new Thickness(7, 0, 0, 0);
            sun.SetResourceReference(TextBlock.ForegroundProperty, "Fg3");
            var moon = Icons.Glyph(Icons.Moon, 9);
            moon.HorizontalAlignment = HorizontalAlignment.Right;
            moon.VerticalAlignment = VerticalAlignment.Center;
            moon.Margin = new Thickness(0, 0, 7, 0);
            moon.SetResourceReference(TextBlock.ForegroundProperty, "Fg3");
            _knobGlyph.HorizontalAlignment = HorizontalAlignment.Center;
            _knobGlyph.VerticalAlignment = VerticalAlignment.Center;
            var knob = new Border
            {
                Width = Knob,
                Height = Knob,
                CornerRadius = new CornerRadius(Knob / 2),
                Background = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(3, 0, 0, 0),
                RenderTransform = _slide,
                Child = _knobGlyph,
                Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 4, ShadowDepth = 1, Opacity = 0.3 },
            };
            Child = new Grid { Children = { sun, moon, knob } };
            MouseLeftButtonDown += (_, e) => e.Handled = true;
            MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                Toggled?.Invoke(!(_dark ?? true));
            };
        }

        public event Action<bool> Toggled;

        public void Set(bool dark, bool animate)
        {
            if (_dark == dark)
                return;
            _dark = dark;
            double x = dark ? SwitchWidth - Knob - 6 : 0;
            if (animate)
                _slide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(x, TimeSpan.FromMilliseconds(240)) { EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.3 } });
            else
            {
                _slide.BeginAnimation(TranslateTransform.XProperty, null);
                _slide.X = x;
            }
            _knobGlyph.Text = dark ? Icons.Moon : Icons.Brightness;
            _knobGlyph.Foreground = dark ? MoonBrush : SunBrush;
            ToolTip = dark ? "Dark mode (click for light)" : "Light mode (click for dark)";
        }
    }

    // A slim level bar in the style of Samsung's quick panel: a rounded track that fills in the accent colour, its icon
    // at the start. Lying down it fills from the left and shows the level at the end; standing up (thin, beside the
    // tiles) it fills from the bottom with the icon at its foot. Drag or click anywhere on it, or scroll over it.
    sealed class LevelBar : Border
    {
        const double BarHeight = 26;
        const double UprightWidth = 26;
        readonly bool _vertical;
        readonly Border _fill;
        readonly TextBlock _icon;
        readonly TextBlock _percent = new() { FontSize = 11, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        readonly string _name;
        readonly RectangleGeometry _shape = new() { RadiusX = BarHeight / 2, RadiusY = BarHeight / 2 };
        double _value;
        bool _dragging;

        public LevelBar(TextBlock icon, string name, bool vertical = false)
        {
            _name = name;
            _vertical = vertical;
            if (vertical)
            {
                Width = UprightWidth;
                CornerRadius = new CornerRadius(UprightWidth / 2);
                _shape.RadiusX = _shape.RadiusY = UprightWidth / 2;
            }
            else
            {
                Height = BarHeight;
                CornerRadius = new CornerRadius(BarHeight / 2);
            }
            SetResourceReference(BackgroundProperty, "Card");
            Cursor = Cursors.Hand;
            Clip = _shape;
            _fill = vertical
                ? new Border { VerticalAlignment = VerticalAlignment.Bottom, Height = 0 }
                : new Border { HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
            _fill.SetResourceReference(Border.BackgroundProperty, "Accent");
            _icon = icon;
            if (vertical)
            {
                icon.HorizontalAlignment = HorizontalAlignment.Center;
                icon.VerticalAlignment = VerticalAlignment.Bottom;
                icon.Margin = new Thickness(0, 0, 0, 9);
                _percent.Visibility = Visibility.Collapsed;
            }
            else
            {
                icon.HorizontalAlignment = HorizontalAlignment.Left;
                icon.VerticalAlignment = VerticalAlignment.Center;
                icon.Margin = new Thickness(11, 0, 0, 0);
            }
            _percent.SetResourceReference(TextBlock.ForegroundProperty, "Fg2");
            System.Windows.Documents.Typography.SetNumeralAlignment(_percent, FontNumeralAlignment.Tabular);
            Child = new Grid { Children = { _fill, _icon, _percent } };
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

        // The icon turns white once the accent fill covers it; the fill never shrinks below a round end.
        void Show(double value)
        {
            _value = Math.Clamp(double.IsFinite(value) ? value : 0, 0, 1);
            double round = _vertical ? UprightWidth : BarHeight;
            double length = _vertical ? ActualHeight : ActualWidth;
            double filled = _value <= 0 ? 0 : Math.Max(round, Math.Round(length * _value));
            if (_vertical)
                _fill.Height = filled;
            else
                _fill.Width = filled;
            _fill.CornerRadius = new CornerRadius(round / 2);
            _percent.Text = $"{Math.Round(_value * 100)}%";
            ToolTip = $"{_name} {Math.Round(_value * 100)}%";
            if (filled > 30)
                _icon.Foreground = Brushes.White;
            else
                _icon.SetResourceReference(TextBlock.ForegroundProperty, "Fg");
            if (filled > ActualWidth - 44)
                _percent.Foreground = Brushes.White;
            else
                _percent.SetResourceReference(TextBlock.ForegroundProperty, "Fg2");
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            _dragging = true;
            CaptureMouse();
            Track(e);
            e.Handled = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (_dragging)
                Track(e);
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            if (!_dragging)
                return;
            Track(e);
            _dragging = false;
            ReleaseMouseCapture();
            e.Handled = true;
        }

        protected override void OnMouseWheel(MouseWheelEventArgs e)
        {
            Show(_value + Math.Sign(e.Delta) * 0.04);
            ValueChanged?.Invoke(_value);
            e.Handled = true;
        }

        void Track(MouseEventArgs e)
        {
            var at = e.GetPosition(this);
            Show(_vertical ? 1 - at.Y / Math.Max(1, ActualHeight) : at.X / Math.Max(1, ActualWidth));
            ValueChanged?.Invoke(_value);
        }
    }

    // A quick-settings tile: a round icon on the left that fills with the accent while on, the name on top and its
    // state (the network, the connected device, on or off) below. Tiles with a list carry an arrow that drops it down
    // (a right-click anywhere on the tile does too). Pressing shrinks it a touch, like a phone's tiles.
    sealed class Tile : Border
    {
        public const double TileHeight = 50;
        readonly Border _circle;
        readonly TextBlock _glyph;
        readonly TextBlock _name;
        readonly TextBlock _state;
        readonly Border _arrow;
        readonly ScaleTransform _press = new(1, 1);
        bool _on, _hover, _enabled = true, _editing;

        public Tile(string glyph, string name, bool hasList = false)
        {
            Height = TileHeight;
            CornerRadius = new CornerRadius(12);
            Cursor = Cursors.Hand;
            RenderTransformOrigin = new Point(0.5, 0.5);
            RenderTransform = _press;
            _glyph = Icons.Glyph(glyph, 13);
            _glyph.HorizontalAlignment = HorizontalAlignment.Center;
            _glyph.VerticalAlignment = VerticalAlignment.Center;
            _circle = new Border { Width = 30, Height = 30, CornerRadius = new CornerRadius(15), Child = _glyph, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(9, 0, 0, 0) };
            _name = new TextBlock { Text = name, FontSize = 12, FontWeight = FontWeights.Bold, TextTrimming = TextTrimming.CharacterEllipsis };
            _state = new TextBlock { FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis };
            var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(9, 0, hasList ? 2 : 10, 0), Children = { _name, _state } };
            var row = new DockPanel { LastChildFill = true };
            DockPanel.SetDock(_circle, Dock.Left);
            row.Children.Add(_circle);
            if (hasList)
            {
                var chevron = Icons.Glyph(Icons.ChevronRight, 9);
                chevron.HorizontalAlignment = HorizontalAlignment.Center;
                chevron.VerticalAlignment = VerticalAlignment.Center;
                chevron.SetResourceReference(TextBlock.ForegroundProperty, "Fg2");
                _arrow = new Border
                {
                    Width = 26,
                    Background = Brushes.Transparent,
                    CornerRadius = new CornerRadius(0, 12, 12, 0),
                    Child = chevron,
                    ToolTip = "More",
                };
                _arrow.MouseEnter += (_, _) => _arrow.Background = new SolidColorBrush(Color.FromArgb(30, 255, 255, 255));
                _arrow.MouseLeave += (_, _) => _arrow.Background = Brushes.Transparent;
                _arrow.MouseLeftButtonDown += (_, e) => e.Handled = true;
                _arrow.MouseLeftButtonUp += (_, e) =>
                {
                    e.Handled = true;
                    ListRequested?.Invoke();
                };
                DockPanel.SetDock(_arrow, Dock.Right);
                row.Children.Add(_arrow);
            }
            row.Children.Add(texts);
            Child = row;
            MouseEnter += (_, _) =>
            {
                _hover = true;
                Paint();
            };
            MouseLeave += (_, _) =>
            {
                _hover = false;
                Paint();
                Press(false);
            };
            MouseLeftButtonDown += (_, e) =>
            {
                e.Handled = true;
                if (!_editing)
                    Press(true);
            };
            MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                if (_editing)
                    return;
                Press(false);
                if (_enabled)
                    Clicked?.Invoke();
            };
            MouseRightButtonUp += (_, e) =>
            {
                e.Handled = true;
                if (hasList && !_editing)
                    ListRequested?.Invoke();
            };
            Paint();
        }

        public event Action Clicked;
        public event Action ListRequested;

        // While the tiles are being arranged a tile only moves: it does nothing when clicked, hides its arrow and
        // wears an outline. Unavailable tiles can be moved too.
        public bool Editing
        {
            get => _editing;
            set
            {
                _editing = value;
                IsEnabled = _enabled || value;
                Cursor = value ? Cursors.SizeAll : Cursors.Hand;
                if (_arrow != null)
                    _arrow.Visibility = value ? Visibility.Hidden : Visibility.Visible;
                BorderThickness = new Thickness(value ? 1 : 0);
                SetResourceReference(BorderBrushProperty, "Separator");
                Paint();
            }
        }

        // Picked up while arranging: a little larger and see-through.
        public void Lift(bool up)
        {
            Press(false);
            var to = new DoubleAnimation(up ? 1.05 : 1, TimeSpan.FromMilliseconds(160));
            _press.BeginAnimation(ScaleTransform.ScaleXProperty, to);
            _press.BeginAnimation(ScaleTransform.ScaleYProperty, to);
            BeginAnimation(OpacityProperty, up ? new DoubleAnimation(0.8, TimeSpan.FromMilliseconds(120)) : null);
            if (up)
                SetResourceReference(BorderBrushProperty, "Accent");
            else
                SetResourceReference(BorderBrushProperty, "Separator");
            if (!up)
                Paint();
        }

        void Press(bool down)
        {
            var to = new DoubleAnimation(down ? 0.95 : 1, TimeSpan.FromMilliseconds(down ? 90 : 260))
            {
                EasingFunction = down ? null : new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.5 },
            };
            _press.BeginAnimation(ScaleTransform.ScaleXProperty, to);
            _press.BeginAnimation(ScaleTransform.ScaleYProperty, to);
        }

        public void Set(bool on, string state, bool enabled)
        {
            _on = on;
            _state.Text = state;
            _enabled = enabled;
            IsEnabled = enabled || _editing;
            Paint();
        }

        void Paint()
        {
            SetResourceReference(BackgroundProperty, _hover ? "CardHover" : "Card");
            _circle.SetResourceReference(Border.BackgroundProperty, _on ? "Accent" : "Fill2");
            if (_on)
                _glyph.Foreground = Brushes.White;
            else
                _glyph.SetResourceReference(TextBlock.ForegroundProperty, "Fg");
            _name.SetResourceReference(TextBlock.ForegroundProperty, "Fg");
            _state.SetResourceReference(TextBlock.ForegroundProperty, "Fg2");
            Opacity = _enabled ? 1 : 0.5;
        }
    }
}
