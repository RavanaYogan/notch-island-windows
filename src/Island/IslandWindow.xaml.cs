using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Media;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using NotchIsland.Core;
using NotchIsland.Interop;
using NotchIsland.Services;
using NotchIsland.Views;

namespace NotchIsland.Island;

// The notch: a black pill at the top centre of the primary screen that shows the time, grows for alerts and live
// activities, and opens into a panel on hover. Every frame of its motion comes from springs: the island's width,
// height and corners, the light/dark body colour and each content layer's fade.
public partial class IslandWindow : Window, IIslandHost
{
    enum Mode { Compact, Slim, Alert, Activity, Expanded }

    const double PillHeight = 32;
    const double PillPadding = 16;
    const double EqualizerGap = 10;
    const double AlertWidth = 420;
    const double AlertHeight = 60;
    const double ActivityWidth = 340;
    const double ActivityBarWidth = 110;
    const double CompactRadius = 14;
    const double OpenRadius = 26;
    const double CompactEar = 8;
    const double OpenEar = 14;
    const double SlimHeight = 6;
    const double CompactWindowHeight = 96;
    const double MenuWidth = 386;
    const double DropMargin = 40;
    const int ExpandDelayMs = 150;
    const int CollapseDelayMs = 350;
    const int StatsIntervalSeconds = 2;
    const double RevealProgress = 0.55;
    static readonly string[] MediaSettingKeys = { "lyrics", "particles", "particleAmount", "particleSpeed", "equalizer", "equalizerStyle", "equalizerSize", "equalizerSpeed" };

    sealed class Layer
    {
        public FrameworkElement Element;
        public Spring Opacity = new(0);
        public bool PendingReveal;
        public TranslateTransform Shift = new();
    }

    readonly NotchSettings _settings;
    readonly Spring _width = new(190);
    readonly Spring _height = new(PillHeight);
    readonly Spring _radius = new(CompactRadius);
    readonly Spring _ear = new(CompactEar);
    readonly Spring _light = new(0);
    readonly Dictionary<Mode, Layer> _layers = new();
    readonly SolidColorBrush _surfaceBrush = new(Colors.Black);
    readonly ResourceDictionary _darkPanel = new() { Source = new Uri("pack://application:,,,/src/Themes/Dark.xaml") };
    readonly ResourceDictionary _lightPanel = new() { Source = new Uri("pack://application:,,,/src/Themes/Light.xaml") };

    Mode _mode = Mode.Compact;
    double _fromWidth, _fromHeight;
    bool _animating;
    TimeSpan _lastFrame;
    bool _isTall;
    bool _hovering;
    bool _hasAlert, _hasActivity;
    bool _isLightPanel;
    IntPtr _hwnd;
    IntPtr _previousForeground;
    double _dpiScale = 1;

    // Timers
    readonly DispatcherTimer _hoverTimer = new();
    readonly DispatcherTimer _alertTimer = new();
    readonly DispatcherTimer _activityTimer = new();
    readonly DispatcherTimer _statsTimer = new() { Interval = TimeSpan.FromSeconds(StatsIntervalSeconds) };
    readonly DispatcherTimer _clockTimer = new();
    readonly DispatcherTimer _dragWatch = new() { Interval = TimeSpan.FromMilliseconds(60) };
    readonly DispatcherTimer _dragLeaveTimer = new() { Interval = TimeSpan.FromMilliseconds(120) };
    readonly DispatcherTimer _resetArmTimer = new() { Interval = TimeSpan.FromSeconds(3) };

    // Services
    ScreenWatcher _screen;
    readonly NotificationFeed _feed = new();
    readonly BatteryWatch _battery = new();
    readonly BluetoothWatch _bluetooth = new();
    readonly TransferWatch _transfers = new();
    readonly LevelWatch _levels = new();
    readonly TimerClock _timerClock = new();
    BatteryReading _lastBattery;
    DateTime _bluetoothQuietUntil = DateTime.Now.AddSeconds(5);

    // Screens and menus
    HomeView _home;
    MediaView _media;
    TimerView _timerView;
    ShelfView _shelf;
    CustomiseView _customise;
    readonly List<(ToggleButton Button, FrameworkElement View)> _views = new();
    FrameworkElement _shownView;
    ToggleButton _mediaButton, _timerButton, _shelfButton, _customiseButton, _resetButton, _toolsButton;
    readonly Dictionary<string, (ToggleButton Button, FrameworkElement View)> _tools = new();
    readonly List<(ToggleButton Button, Border Frame, IHeaderMenu Menu)> _menus = new();
    IHeaderMenu _openMenu;
    readonly LevelBar _activityBar = new(ActivityBarWidth);

    // File drags
    bool _dropOpen;
    bool _dragInside;
    ToggleButton _viewBeforeDrop;

    public IslandWindow(NotchSettings settings)
    {
        _settings = settings;
        InitializeComponent();
        Surface.Fill = _surfaceBrush;
        ExpandedLayer.Resources.MergedDictionaries.Add(_darkPanel);
        ExpandedLayer.Width = NotchSettings.PanelWidths[settings.GetString("panelWidth")];
        ActivityTrackSlot.Content = _activityBar;

        _layers[Mode.Compact] = new Layer { Element = CompactLayer };
        _layers[Mode.Alert] = new Layer { Element = AlertLayer };
        _layers[Mode.Activity] = new Layer { Element = ActivityLayer };
        _layers[Mode.Expanded] = new Layer { Element = ExpandedLayer };
        foreach (var layer in _layers.Values)
        {
            layer.Element.Opacity = 0;
            layer.Element.IsHitTestVisible = false;
            layer.Element.RenderTransform = layer.Shift;
        }
        _layers[Mode.Compact].Opacity.Snap(1);
        CompactLayer.Opacity = 1;

        BuildScreens();
        WireEvents();
        UpdateClock();
        SourceInitialized += OnSourceInitialized;
        Loaded += (_, _) =>
        {
            Place();
            Retarget(snap: true);
        };
    }

    // ---------------------------------------------------------------- IIslandHost

    public NotchSettings Settings => _settings;
    public bool IsOpen => _mode == Mode.Expanded;
    public bool IsShown => IsVisible;
    public event Action<bool> OpenChanged;

    public void ShowAlert(AlertInfo alert)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => ShowAlert(alert));
            return;
        }
        _hasActivity = false;
        _activityTimer.Stop();
        AlertIcon.Content = IconOf(alert.Glyph, alert.Image, alert.PathIcon, 22, alert.IconBrush);
        AlertTitle.Text = alert.Title;
        AlertDetail.Text = alert.Detail;
        AlertDetail.Visibility = string.IsNullOrEmpty(alert.Detail) ? Visibility.Collapsed : Visibility.Visible;
        _hasAlert = true;
        Restart(_alertTimer, alert.Seconds);
        if (_mode == Mode.Alert)
            RevealAgain(Mode.Alert);
        else if (_mode != Mode.Expanded)
            SetMode(Mode.Alert);
    }

    // A short live activity in the closed pill: it widens a little, the icon pops in, and it goes back after a
    // moment. A new reading while it shows only updates the text and the level.
    public void ShowActivity(ActivityInfo activity)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => ShowActivity(activity));
            return;
        }
        bool isShowing = _mode == Mode.Activity;
        ActivityIcon.Content = IconOf(activity.Glyph, null, activity.PathIcon, 16, activity.IconBrush);
        ActivityTitle.Text = activity.Title;
        ActivityValue.Text = activity.Value;
        ActivityTrackSlot.Visibility = activity.Level.HasValue ? Visibility.Visible : Visibility.Collapsed;
        if (activity.Level is double level)
        {
            _activityBar.SetFillBrush(activity.LevelBrush);
            _activityBar.SetLevel(level, animate: isShowing);
        }
        _hasActivity = true;
        Restart(_activityTimer, activity.Seconds);
        if (_mode != Mode.Expanded && !isShowing)
        {
            SetMode(Mode.Activity);
            PopActivityIcon();
        }
    }

    public void CloseMenus() => CloseMenus(immediate: false);

    public void Collapse()
    {
        CloseMenus(immediate: true);
        _hovering = false;
        _hoverTimer.Stop();
        SetMode(RestingMode());
    }

    public void TakeKeyboardFocus()
    {
        var foreground = Native.GetForegroundWindow();
        if (foreground != _hwnd)
            _previousForeground = foreground;
        SetNoActivate(false);
        Native.ForceForeground(_hwnd);
        Activate();
    }

    public void ReturnFocus()
    {
        SetNoActivate(true);
        if (_previousForeground != IntPtr.Zero && Native.IsWindow(_previousForeground))
            Native.SetForegroundWindow(_previousForeground);
        _previousForeground = IntPtr.Zero;
    }

    // ---------------------------------------------------------------- Window setup

    void OnSourceInitialized(object sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        int style = Native.GetWindowLong(_hwnd, Native.GWL_EXSTYLE);
        style |= Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE;
        style &= ~Native.WS_EX_APPWINDOW;
        Native.SetWindowLong(_hwnd, Native.GWL_EXSTYLE, style);
        HwndSource.FromHwnd(_hwnd)?.AddHook(WndProc);

        _screen = new ScreenWatcher(_hwnd);
        _screen.Changed += OnScreenChanged;
        _screen.ThemeChanged += SyncPanelStyle;
        _screen.ForegroundChanged += KeepOnTop;
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += (_, _) => Dispatcher.BeginInvoke(Place);
    }

    IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Native.WM_MOUSEACTIVATE && (Native.GetWindowLong(_hwnd, Native.GWL_EXSTYLE) & Native.WS_EX_NOACTIVATE) != 0)
        {
            handled = true;
            return new IntPtr(Native.MA_NOACTIVATE);
        }
        if (msg == Native.WM_DPICHANGED || msg == Native.WM_DISPLAYCHANGE)
            Dispatcher.BeginInvoke(Place);
        return IntPtr.Zero;
    }

    void SetNoActivate(bool noActivate)
    {
        if (_hwnd == IntPtr.Zero)
            return;
        int style = Native.GetWindowLong(_hwnd, Native.GWL_EXSTYLE);
        style = noActivate ? style | Native.WS_EX_NOACTIVATE : style & ~Native.WS_EX_NOACTIVATE;
        Native.SetWindowLong(_hwnd, Native.GWL_EXSTYLE, style);
    }

    // The window spans a fixed width at the top centre of the primary screen; it is only as tall as the closed pill
    // needs until the panel opens, so the rest of the screen top stays clickable and cheap to compose.
    void Place()
    {
        if (_hwnd == IntPtr.Zero)
            return;
        var monitor = Native.PrimaryMonitor().rcMonitor;
        _dpiScale = Native.GetDpiForWindow(_hwnd) / 96.0;
        if (_dpiScale <= 0)
            _dpiScale = 1;
        int widthPx = (int)Math.Ceiling(Width * _dpiScale);
        double heightDip = _isTall ? monitor.Height / _dpiScale : CompactWindowHeight;
        int heightPx = (int)Math.Ceiling(heightDip * _dpiScale);
        int left = (int)Math.Round(CenterX(monitor) - widthPx / 2.0);
        Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, left, monitor.Top, widthPx, heightPx, Native.SWP_NOACTIVATE);
        Height = heightDip;
        ApplyGeometry();
    }

    // NOTCH_ISLAND_CENTER (0..1) moves the notch sideways, for testing next to another notch app.
    static readonly double CenterFraction =
        double.TryParse(Environment.GetEnvironmentVariable("NOTCH_ISLAND_CENTER"), System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var f) && f > 0 && f < 1 ? f : 0.5;

    static double CenterX(Native.RECT monitor) => monitor.Left + monitor.Width * CenterFraction;

    void SetTall(bool tall)
    {
        if (tall == _isTall)
            return;
        _isTall = tall;
        Place();
    }

    void KeepOnTop()
    {
        if (_hwnd != IntPtr.Zero)
            Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
    }

    void OnScreenChanged()
    {
        bool hide = _screen.IsFullscreen && _mode != Mode.Expanded;
        if (hide && IsVisible)
        {
            CloseMenus(immediate: true);
            Hide();
        }
        else if (!hide && !IsVisible)
        {
            Show();
            KeepOnTop();
        }
        if (_mode is Mode.Compact or Mode.Slim)
            SetMode(RestingMode());
    }

    // ---------------------------------------------------------------- Screens, header and services

    void BuildScreens()
    {
        _home = new HomeView(this, _feed);
        _media = new MediaView(this);
        _timerView = new TimerView(_timerClock);
        _shelf = new ShelfView(this);
        _customise = new CustomiseView(_settings);
        _tools["web"] = (HiddenToggle(), new WebPanelView(this));
        _tools["terminal"] = (HiddenToggle(), new TerminalView(this));
        _tools["github"] = (HiddenToggle(), new GitHubView(this));
        _tools["phone"] = (HiddenToggle(), new PhoneView(this, _feed));
        var toolsMenu = new ToolsMenu();
        toolsMenu.ToolPicked += id =>
        {
            CloseMenus(immediate: true);
            _tools[id].Button.IsChecked = true;
        };

        BackdropHost.Children.Add(_media.Backdrop);
        EqualizerSlot.Content = _media.PillEqualizer;

        _mediaButton = HeaderToggle("Media", Icons.Glyph(Icons.Music, 15));
        _timerButton = HeaderToggle("Timer", Icons.Glyph(Icons.Timer, 15));
        _shelfButton = HeaderToggle("Shelf", Icons.PathIcon(Icons.Shelf, 16));
        _customiseButton = HeaderToggle("Customise", Icons.PathIcon(Icons.Customise, 16));
        _resetButton = HeaderToggle("Reset settings", Icons.Glyph(Icons.Reset, 14));
        _resetButton.Visibility = Visibility.Collapsed;
        _shelfButton.Visibility = Visibility.Collapsed;

        var bell = AddMenu("Notifications", Icons.PathIcon(Icons.Notifications, 16), new NotificationMenu(this, _feed));
        HeaderButtons.Children.Add(bell);
        HeaderButtons.Children.Add(_mediaButton);
        HeaderButtons.Children.Add(_timerButton);
        HeaderButtons.Children.Add(_shelfButton);
        HeaderButtons.Children.Add(AddMenu("Clipboard", Icons.Glyph(Icons.Clipboard, 15), new ClipboardMenu(this)));
        _toolsButton = AddMenu("Tools", Icons.Glyph("\uE80A", 14), toolsMenu);
        HeaderButtons.Children.Add(_toolsButton);
        HeaderButtons.Children.Add(_resetButton);
        HeaderButtons.Children.Add(_customiseButton);
        HeaderButtons.Children.Add(AddMenu("Control centre", Icons.PathIcon(Icons.ControlCentre, 16), new ControlCentreMenu(this)));
        for (int i = 1; i < HeaderButtons.Children.Count; i++)
            ((FrameworkElement)HeaderButtons.Children[i]).Margin = new Thickness(12, 0, 0, 0);

        _views.Add((_mediaButton, _media));
        _views.Add((_timerButton, _timerView));
        _views.Add((_shelfButton, _shelf));
        _views.Add((_customiseButton, _customise));
        foreach (var tool in _tools.Values)
            _views.Add(tool);

        BodyHost.Children.Add(_home);
        _shownView = _home;
        foreach (var (button, view) in _views)
        {
            view.Visibility = Visibility.Collapsed;
            view.RenderTransform = new TranslateTransform();
            BodyHost.Children.Add(view);
            button.Checked += (_, _) =>
            {
                foreach (var (other, _) in _views)
                {
                    if (other != button)
                        other.IsChecked = false;
                }
                SyncView();
            };
            button.Unchecked += (_, _) => SyncView();
        }
        _home.RenderTransform = new TranslateTransform();

        HomeButton.Click += (_, _) =>
        {
            foreach (var (button, _) in _views)
                button.IsChecked = false;
        };
        _resetButton.Click += (_, _) => OnResetClicked();
        _resetArmTimer.Tick += (_, _) =>
        {
            _resetArmTimer.Stop();
            _resetButton.Tag = null;
        };
    }

    static ToggleButton HiddenToggle() => new();

    ToggleButton HeaderToggle(string name, FrameworkElement icon) => new()
    {
        Style = (Style)FindResource("HeaderButton"),
        Content = icon,
        ToolTip = name,
    };

    ToggleButton AddMenu(string name, FrameworkElement icon, UserControl content)
    {
        var button = HeaderToggle(name, icon);
        var frame = new Border
        {
            Width = MenuWidth,
            Background = Brushes.Black,
            BorderBrush = Icons.BrushOf("#2c2c2e"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(22),
            Padding = new Thickness(12),
            Child = content,
            Visibility = Visibility.Collapsed,
            RenderTransformOrigin = new Point(1, 0),
            RenderTransform = new ScaleTransform(1, 1),
        };
        MenuLayer.Children.Add(frame);
        var menu = (IHeaderMenu)content;
        _menus.Add((button, frame, menu));
        // The button never stays "checked" (that is the accent look of open views); an open menu shows as pressed.
        button.Click += (_, _) =>
        {
            button.IsChecked = false;
            if (_openMenu == menu)
                CloseMenus(immediate: false);
            else
                OpenMenu(menu);
            SyncToolsButton();
        };
        return button;
    }

    void WireEvents()
    {
        MouseEnter += (_, _) => SetHover(true);
        MouseLeave += (_, _) => SetHover(false);
        _hoverTimer.Tick += (_, _) =>
        {
            _hoverTimer.Stop();
            Decide();
        };
        _alertTimer.Tick += (_, _) =>
        {
            _alertTimer.Stop();
            _hasAlert = false;
            if (_mode == Mode.Alert)
                SetMode(RestingMode());
        };
        _activityTimer.Tick += (_, _) =>
        {
            _activityTimer.Stop();
            _hasActivity = false;
            if (_mode == Mode.Activity)
                SetMode(RestingMode());
        };
        _statsTimer.Tick += (_, _) => _home.UpdateStats();
        _clockTimer.Tick += (_, _) => UpdateClock();

        CompactBox.SizeChanged += (_, _) => OnCompactContentChanged();
        LiveChip.SizeChanged += (_, _) => OnCompactContentChanged();
        if (_media.PillEqualizer is FrameworkElement equalizer)
        {
            equalizer.SizeChanged += (_, _) => OnCompactContentChanged();
            equalizer.IsVisibleChanged += (_, _) => OnCompactContentChanged();
        }
        LiveChip.IsVisibleChanged += (_, _) => OnCompactContentChanged();
        ExpandedLayer.SizeChanged += (_, _) =>
        {
            if (_mode == Mode.Expanded)
                Retarget();
        };

        Stage.PreviewMouseDown += OnStagePreviewMouseDown;
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && _openMenu != null)
            {
                CloseMenus(immediate: false);
                e.Handled = true;
            }
        };
        Deactivated += (_, _) => SetNoActivate(true);

        _settings.Changed += OnSettingChanged;

        _feed.Changed += () => Dispatcher.BeginInvoke(SyncNotifications);
        _feed.Arrived += item => Dispatcher.BeginInvoke(() => OnNotificationArrived(item));
        _battery.Changed += reading => Dispatcher.BeginInvoke(() => OnBatteryChanged(reading));
        _bluetooth.Changed += () => Dispatcher.BeginInvoke(() => _home.SetBluetoothDevices(_bluetooth.Connected));
        _bluetooth.DeviceConnected += device => Dispatcher.BeginInvoke(() => OnBluetoothConnected(device));
        _transfers.Changed += () => Dispatcher.BeginInvoke(() =>
        {
            _home.SetTransfers(_transfers.Transfers);
            SyncLiveChip();
        });
        _transfers.Finished += name => Dispatcher.BeginInvoke(() => ShowAlert(new AlertInfo(
            Icons.Download, "Download complete", name, 4, StateColors.Idle)));
        _levels.LevelChanged += reading => Dispatcher.BeginInvoke(() => OnLevelChanged(reading));
        _timerClock.Changed += () => Dispatcher.BeginInvoke(SyncLiveChip);
        _timerClock.Finished += (title, detail) => Dispatcher.BeginInvoke(() => OnTimerFinished(title, detail));
        _shelf.ItemsChanged += () => Dispatcher.BeginInvoke(SyncShelfButton);
        _shelf.Copied += count => Dispatcher.BeginInvoke(() => ShowActivity(new ActivityInfo(
            Icons.Copy, $"{(count == 1 ? "File" : $"{count} files")} copied, paste anywhere", Seconds: 2.5)));

        DragEnter += OnDragEnter;
        DragOver += OnDragOver;
        DragLeave += (_, _) => _dragLeaveTimer.Start();
        Drop += OnDrop;
        _dragLeaveTimer.Tick += (_, _) =>
        {
            _dragLeaveTimer.Stop();
            _dragInside = false;
            CloseDrop();
        };
        _dragWatch.Tick += (_, _) => WatchDrag();
        _dragWatch.Start();
    }

    // Services start once the window exists, so their first events find the screens ready.
    public void StartServices()
    {
        foreach (var start in new Action[] { _feed.Start, _battery.Start, _bluetooth.Start, _transfers.Start, _levels.Start })
        {
            try
            {
                start();
            }
            catch (Exception e)
            {
                Log.Warn($"starting a service failed: {e.Message}");
            }
        }
        _home.SetBattery(_battery.Current);
        _lastBattery = _battery.Current;
        _home.SetBluetoothDevices(_bluetooth.Connected);
        _home.SetTransfers(_transfers.Transfers);
        SyncNotifications();
        SyncLiveChip();
    }

    // ---------------------------------------------------------------- Modes and motion

    Mode RestingMode()
    {
        if (_hasActivity)
            return Mode.Activity;
        if (_hasAlert)
            return Mode.Alert;
        bool slim = _settings.GetBool("slimOverMaximized") && _screen != null && _screen.IsMaximizedUnder;
        return slim ? Mode.Slim : Mode.Compact;
    }

    void SetHover(bool hovering)
    {
        _hovering = hovering;
        _hoverTimer.Stop();
        _hoverTimer.Interval = TimeSpan.FromMilliseconds(hovering ? ExpandDelayMs : CollapseDelayMs);
        _hoverTimer.Start();
    }

    void Decide()
    {
        bool keepOpen = _hovering || _dropOpen || _openMenu != null;
        SetMode(keepOpen ? Mode.Expanded : RestingMode());
    }

    Layer LayerOf(Mode mode) => _layers[mode == Mode.Slim ? Mode.Compact : mode];

    void SetMode(Mode mode)
    {
        if (mode == _mode)
            return;
        var previous = _mode;
        _mode = mode;
        bool showsCompactContent = mode == Mode.Compact;
        foreach (var (layerMode, layer) in _layers)
        {
            bool isTarget = layerMode == mode || (layerMode == Mode.Compact && showsCompactContent);
            layer.Element.IsHitTestVisible = isTarget;
            if (isTarget)
            {
                layer.PendingReveal = true;
            }
            else
            {
                layer.PendingReveal = false;
                layer.Opacity.Target = 0;
            }
        }
        if (mode == Mode.Slim)
            _layers[Mode.Compact].PendingReveal = false;

        if (mode == Mode.Expanded)
        {
            SetTall(true);
            _home.OnOpened();
            _home.UpdateStats();
            _statsTimer.Start();
            _feed.AcknowledgeAll();
            OpenChanged?.Invoke(true);
        }
        else if (previous == Mode.Expanded)
        {
            _statsTimer.Stop();
            CloseMenus(immediate: true);
            if (_previousForeground != IntPtr.Zero)
                ReturnFocus();
            OpenChanged?.Invoke(false);
            if (_screen != null && _screen.IsFullscreen)
                OnScreenChanged();
        }
        CatchZone.Visibility = mode == Mode.Slim ? Visibility.Visible : Visibility.Collapsed;
        SyncView();
        SyncPanelStyle();
        Retarget();
    }

    // A fresh alert while one shows fades its content back in, so the change is noticed.
    void RevealAgain(Mode mode)
    {
        var layer = _layers[mode];
        layer.Opacity.Value = 0.25;
        layer.PendingReveal = true;
        EnsureAnimating();
    }

    double PillWidth()
    {
        double content = CompactBox.ActualWidth;
        double equalizerSide = _media.PillEqualizer is FrameworkElement eq && eq.IsVisible && eq.ActualWidth > 0
            ? EqualizerGap + eq.ActualWidth : 0;
        double chipSide = LiveChip.IsVisible ? EqualizerGap + LiveChip.ActualWidth : 0;
        double sides = 2 * Math.Max(equalizerSide, chipSide);
        return Math.Max(NotchSettings.PillWidths[_settings.GetString("pillSize")], Math.Ceiling(content + sides + 2 * PillPadding));
    }

    (double Width, double Height, double Radius, double Ear) TargetOf(Mode mode)
    {
        double pill = PillWidth();
        return mode switch
        {
            Mode.Slim => (Math.Round(pill * 0.62), SlimHeight, SlimHeight / 2, 4),
            Mode.Alert => (AlertWidth, AlertHeight, OpenRadius, OpenEar),
            Mode.Activity => (Math.Max(ActivityWidth, pill), PillHeight, CompactRadius, CompactEar),
            Mode.Expanded => (ExpandedLayer.Width, Math.Max(PillHeight, ExpandedLayer.ActualHeight), OpenRadius, OpenEar),
            _ => (pill, PillHeight, CompactRadius, CompactEar),
        };
    }

    void Retarget(bool snap = false)
    {
        var (width, height, radius, ear) = TargetOf(_mode);
        ActivityLayer.Width = Math.Max(ActivityWidth, PillWidth());
        CatchZone.Width = width + 2 * DropMargin;
        CatchZone.Height = 12;
        _fromWidth = _width.Value;
        _fromHeight = _height.Value;
        _width.Target = width;
        _height.Target = height;
        _radius.Target = radius;
        _ear.Target = ear;
        if (snap)
        {
            _width.Snap(width);
            _height.Snap(height);
            _radius.Snap(radius);
            _ear.Snap(ear);
        }
        EnsureAnimating();
    }

    void EnsureAnimating()
    {
        if (_animating)
            return;
        _animating = true;
        _lastFrame = TimeSpan.Zero;
        CompositionTarget.Rendering += OnFrame;
    }

    double GeometryProgress()
    {
        double dw = Math.Abs(_width.Target - _fromWidth), dh = Math.Abs(_height.Target - _fromHeight);
        double pw = dw < 1 ? 1 : 1 - Math.Abs(_width.Target - _width.Value) / dw;
        double ph = dh < 1 ? 1 : 1 - Math.Abs(_height.Target - _height.Value) / dh;
        return Math.Min(pw, ph);
    }

    void OnFrame(object sender, EventArgs e)
    {
        var time = ((RenderingEventArgs)e).RenderingTime;
        if (time == _lastFrame)
            return;
        double dt = _lastFrame == TimeSpan.Zero ? 1 / 60.0 : (time - _lastFrame).TotalSeconds;
        _lastFrame = time;

        bool moving = false;
        moving |= _width.Step(dt, _width.Target >= _width.Value ? SpringSpec.Open : SpringSpec.Close);
        moving |= _height.Step(dt, _height.Target >= _height.Value ? SpringSpec.Open : SpringSpec.Close);
        moving |= _radius.Step(dt, SpringSpec.Fade);
        moving |= _ear.Step(dt, SpringSpec.Fade);
        moving |= _light.Step(dt, SpringSpec.Fade);

        double progress = GeometryProgress();
        foreach (var layer in _layers.Values)
        {
            if (layer.PendingReveal && progress >= RevealProgress)
            {
                layer.PendingReveal = false;
                layer.Opacity.Target = 1;
            }
            moving |= layer.PendingReveal;
            bool fadingOut = layer.Opacity.Target < 0.5;
            moving |= layer.Opacity.Step(dt, SpringSpec.Fade, fadingOut ? 0.45 : 1);
            double opacity = Math.Clamp(layer.Opacity.Value, 0, 1);
            layer.Element.Opacity = opacity;
            // Content drifts up into place as it fades in; it leaves without moving.
            layer.Shift.Y = fadingOut ? 0 : (1 - opacity) * 8;
        }

        ApplyGeometry();
        if (!moving)
        {
            CompositionTarget.Rendering -= OnFrame;
            _animating = false;
            OnSettled();
        }
    }

    void OnSettled()
    {
        if (_mode != Mode.Expanded && _openMenu == null)
            SetTall(false);
    }

    void ApplyGeometry()
    {
        double stageWidth = Stage.ActualWidth > 0 ? Stage.ActualWidth : Width;
        double cx = Math.Round(stageWidth / 2);
        double w = Math.Max(_width.Value, 4), h = Math.Max(_height.Value, 2);
        double r = Math.Max(0, Math.Min(_radius.Value, Math.Min(h / 2, w / 2)));
        double ear = Math.Max(0, Math.Min(_ear.Value, h * 0.75));
        double x0 = cx - w / 2, x1 = cx + w / 2;

        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            // Flush with the screen top; the top corners flare out into the screen edge like a notch.
            ctx.BeginFigure(new Point(x0 - ear, 0), true, true);
            ctx.ArcTo(new Point(x0, ear), new Size(ear, ear), 0, false, SweepDirection.Clockwise, true, false);
            ctx.LineTo(new Point(x0, h - r), true, false);
            ctx.ArcTo(new Point(x0 + r, h), new Size(r, r), 0, false, SweepDirection.Counterclockwise, true, false);
            ctx.LineTo(new Point(x1 - r, h), true, false);
            ctx.ArcTo(new Point(x1, h - r), new Size(r, r), 0, false, SweepDirection.Counterclockwise, true, false);
            ctx.LineTo(new Point(x1, ear), true, false);
            ctx.ArcTo(new Point(x1 + ear, 0), new Size(ear, ear), 0, false, SweepDirection.Clockwise, true, false);
        }
        geometry.Freeze();
        Surface.Data = geometry;
        ContentHost.Clip = geometry;

        double light = Math.Clamp(_light.Value, 0, 1);
        byte level = (byte)Math.Round(255 * light);
        _surfaceBrush.Color = Color.FromRgb(level, level, level);

        if (BackdropHost.Visibility == Visibility.Visible)
        {
            BackdropHost.Margin = new Thickness(x0, 0, 0, 0);
            BackdropHost.Width = w;
            BackdropHost.Height = h;
            var local = geometry.Clone();
            local.Transform = new TranslateTransform(-x0, 0);
            local.Freeze();
            BackdropHost.Clip = local;
            BackdropHost.Opacity = ExpandedLayer.Opacity;
        }
    }

    // ---------------------------------------------------------------- Screens inside the panel

    void SyncView()
    {
        bool anyView = _views.Any(v => v.Button.IsChecked == true);
        var next = _views.FirstOrDefault(v => v.Button.IsChecked == true).View ?? _home;
        bool showsMedia = _mediaButton.IsChecked == true;
        bool mediaOnScreen = showsMedia && _mode == Mode.Expanded;
        HomeButton.IsHitTestVisible = anyView;
        _resetButton.Visibility = _customiseButton.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        BackdropHost.Visibility = mediaOnScreen ? Visibility.Visible : Visibility.Collapsed;
        foreach (var (button, view) in _views)
        {
            if (view is IPanelView panelView)
                panelView.SetActive(button.IsChecked == true && _mode == Mode.Expanded);
        }
        SyncToolsButton();
        ApplyPanelWidth(next);
        SyncShelfButton();
        SyncPanelStyle();
        if (next != _shownView)
            SwapView(_shownView, next);
    }

    // The outgoing screen fades out quickly; the new one fades in and drifts up while the island springs to its
    // height.
    void SwapView(FrameworkElement outgoing, FrameworkElement incoming)
    {
        _shownView = incoming;
        var fadeOut = new DoubleAnimation(0, TimeSpan.FromMilliseconds(90));
        fadeOut.Completed += (_, _) =>
        {
            if (_shownView != outgoing)
            {
                outgoing.BeginAnimation(OpacityProperty, null);
                outgoing.Opacity = 0;
                outgoing.Visibility = Visibility.Collapsed;
            }
        };
        outgoing.IsHitTestVisible = false;
        outgoing.BeginAnimation(OpacityProperty, fadeOut);

        incoming.Visibility = Visibility.Visible;
        incoming.IsHitTestVisible = true;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        incoming.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(240))
        {
            BeginTime = TimeSpan.FromMilliseconds(70),
            EasingFunction = ease,
        });
        if (incoming.RenderTransform is TranslateTransform shift)
        {
            shift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(10, 0, TimeSpan.FromMilliseconds(320))
            {
                BeginTime = TimeSpan.FromMilliseconds(70),
                EasingFunction = ease,
            });
        }
    }

    // The tools button looks checked while one of its screens is open.
    void SyncToolsButton()
    {
        if (_toolsButton != null)
            _toolsButton.IsChecked = _tools.Values.Any(t => t.Button.IsChecked == true);
    }

    // Wider tools (terminal, GitHub) ask for their own width; everything else uses the chosen panel width.
    void ApplyPanelWidth(FrameworkElement shown = null)
    {
        shown ??= _shownView;
        double width = (shown as IPanelView)?.PreferredWidth ?? NotchSettings.PanelWidths[_settings.GetString("panelWidth")];
        if (Math.Abs(ExpandedLayer.Width - width) > 0.5)
        {
            ExpandedLayer.Width = width;
            if (_mode == Mode.Expanded)
                Retarget();
        }
    }

    void SyncShelfButton()
    {
        _shelfButton.Visibility = _shelf.Count > 0 || _shelfButton.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    // In light mode the open home panel, timer, shelf and settings turn white; the closed pill, alerts and the media
    // card stay black.
    void SyncPanelStyle()
    {
        string style = _settings.GetString("panelStyle");
        bool lightTheme = ForceLightPanel || style == "light" || (style == "system" && _screen != null && _screen.SystemUsesLightTheme);
        bool light = lightTheme && _mode == Mode.Expanded && _mediaButton?.IsChecked != true;
        _light.Target = light ? 1 : 0;
        if (light != _isLightPanel)
        {
            _isLightPanel = light;
            ExpandedLayer.Resources.MergedDictionaries.Clear();
            ExpandedLayer.Resources.MergedDictionaries.Add(light ? _lightPanel : _darkPanel);
        }
        EnsureAnimating();
    }

    // ---------------------------------------------------------------- Closed pill content

    void OnCompactContentChanged()
    {
        double half = CompactBox.ActualWidth / 2;
        if (_media.PillEqualizer is FrameworkElement eq)
            EqualizerShift.X = Math.Round(half + EqualizerGap + eq.ActualWidth / 2);
        LiveChipShift.X = -Math.Round(half + EqualizerGap + LiveChip.ActualWidth / 2);
        if (_mode is Mode.Compact or Mode.Slim or Mode.Activity)
            Retarget();
    }

    void UpdateClock()
    {
        var now = DateTime.Now;
        bool is24 = _settings.GetBool("clock24h");
        string time = now.ToString(is24 ? "HH:mm" : "h:mm tt");
        CompactTime.Text = time;
        BigTime.Text = time;
        DateLabel.Text = now.ToString("dddd, d MMMM");
        _clockTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(200, 60000 - now.Second * 1000 - now.Millisecond + 30));
        _clockTimer.Start();
    }

    // The closed pill's left side shows one live thing: a running timer first, else the first transfer.
    void SyncLiveChip()
    {
        string glyph = null, text = null;
        Brush brush = null;
        bool paused = false;
        if (_timerClock.IsActive)
        {
            glyph = Icons.Timer;
            brush = _timerClock.Mode switch
            {
                "stopwatch" => StateColors.Stopwatch,
                "pomodoro" => _timerClock.Phase == "focus" ? StateColors.Critical : StateColors.Idle,
                _ => StateColors.Waiting,
            };
            text = TimerClock.ClockText(_timerClock.DisplayMs);
            paused = !_timerClock.IsRunning;
        }
        else if (_transfers.Transfers.Count > 0)
        {
            var transfer = _transfers.Transfers[0];
            glyph = Icons.Download;
            brush = StateColors.Busy;
            text = transfer.Progress is double p ? $"{Math.Round(p * 100)}%" : transfer.Detail.Split(" · ")[0];
        }
        LiveChip.Visibility = glyph == null ? Visibility.Collapsed : Visibility.Visible;
        if (glyph == null)
            return;
        LiveChipIcon.Text = glyph;
        LiveChipIcon.Foreground = brush;
        LiveChipLabel.Text = text;
        LiveChip.Opacity = paused ? 140 / 255.0 : 1;
    }

    void SyncNotifications()
    {
        int unread = _feed.UnreadCount;
        UnreadBadge.Visibility = unread > 0 ? Visibility.Visible : Visibility.Collapsed;
        UnreadText.Text = unread > 99 ? "99+" : unread.ToString();
        _home.SetNotifications(_feed.Items);
    }

    void PopActivityIcon()
    {
        var pop = new DoubleAnimation(0.3, 1, TimeSpan.FromMilliseconds(420))
        {
            BeginTime = TimeSpan.FromMilliseconds(150),
            EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.45 },
        };
        ActivityIconScale.ScaleX = 0.3;
        ActivityIconScale.ScaleY = 0.3;
        ActivityIconScale.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
        ActivityIconScale.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
    }

    static FrameworkElement IconOf(string glyph, ImageSource image, Geometry path, double size, Brush brush)
    {
        if (image != null)
        {
            var img = new Image { Source = image, Width = size + 2, Height = size + 2 };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            return img;
        }
        if (path != null)
        {
            return new System.Windows.Shapes.Path
            {
                Data = path,
                Stretch = Stretch.Uniform,
                Width = size,
                Height = size,
                Fill = brush ?? Brushes.White,
            };
        }
        return Icons.Glyph(glyph ?? Icons.Info, size, brush ?? Brushes.White);
    }

    static void Restart(DispatcherTimer timer, double seconds)
    {
        timer.Stop();
        timer.Interval = TimeSpan.FromSeconds(Math.Max(0.2, seconds));
        timer.Start();
    }

    // ---------------------------------------------------------------- Header menus

    void OpenMenu(IHeaderMenu menu)
    {
        CloseMenus(immediate: true);
        var (button, frame, _) = _menus.First(m => m.Menu == menu);
        _openMenu = menu;
        button.Tag = "menu-open";
        SetTall(true);

        var headerCorner = Header.TranslatePoint(new Point(Header.ActualWidth, Header.ActualHeight), Stage);
        Canvas.SetLeft(frame, Math.Round(headerCorner.X - MenuWidth));
        Canvas.SetTop(frame, Math.Round(headerCorner.Y + 6));
        frame.Visibility = Visibility.Visible;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        frame.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)) { EasingFunction = ease });
        var scale = (ScaleTransform)frame.RenderTransform;
        var grow = new DoubleAnimation(0.94, 1, TimeSpan.FromMilliseconds(260))
        {
            EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.25 },
        };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
        try
        {
            menu.OnOpened();
        }
        catch (Exception e)
        {
            Log.Warn($"opening a menu failed: {e.Message}");
        }
    }

    void CloseMenus(bool immediate)
    {
        if (_openMenu == null)
            return;
        var (button, frame, menu) = _menus.First(m => m.Menu == _openMenu);
        _openMenu = null;
        button.Tag = null;
        try
        {
            menu.OnClosed();
        }
        catch (Exception e)
        {
            Log.Warn($"closing a menu failed: {e.Message}");
        }
        if (immediate)
        {
            frame.BeginAnimation(OpacityProperty, null);
            frame.Visibility = Visibility.Collapsed;
        }
        else
        {
            var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(120));
            fade.Completed += (_, _) =>
            {
                if (_openMenu != menu)
                    frame.Visibility = Visibility.Collapsed;
            };
            frame.BeginAnimation(OpacityProperty, fade);
        }
        if (_previousForeground != IntPtr.Zero)
            ReturnFocus();
        SetHover(IsMouseOver);
    }

    void OnStagePreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_openMenu == null)
            return;
        var (button, frame, _) = _menus.First(m => m.Menu == _openMenu);
        if (e.OriginalSource is DependencyObject source && (IsWithin(source, frame) || IsWithin(source, button)))
            return;
        CloseMenus(immediate: false);
    }

    static bool IsWithin(DependencyObject node, DependencyObject ancestor)
    {
        while (node != null)
        {
            if (node == ancestor)
                return true;
            node = node is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(node)
                : LogicalTreeHelper.GetParent(node);
        }
        return false;
    }

    // ---------------------------------------------------------------- File drags onto the notch

    // While a mouse button is held near the notch, a faint catch zone appears around it so files dragged from
    // Explorer or a browser are noticed before they touch the island itself.
    void WatchDrag()
    {
        if (!IsVisible || _hwnd == IntPtr.Zero)
            return;
        bool buttonDown = (Native.GetAsyncKeyState(0x01) & 0x8000) != 0;
        if (!buttonDown)
        {
            if (_mode != Mode.Slim && CatchZone.Visibility == Visibility.Visible && !_dropOpen)
                CatchZone.Visibility = Visibility.Collapsed;
            return;
        }
        if (_mode == Mode.Expanded || !Native.GetCursorPos(out var cursor))
            return;
        var monitor = Native.PrimaryMonitor().rcMonitor;
        double cx = CenterX(monitor);
        double halfWidth = (_width.Value / 2 + DropMargin) * _dpiScale;
        double bottom = monitor.Top + (_height.Value + DropMargin) * _dpiScale;
        bool near = cursor.X >= cx - halfWidth && cursor.X <= cx + halfWidth && cursor.Y <= bottom && cursor.Y >= monitor.Top;
        if (near && CatchZone.Visibility != Visibility.Visible)
        {
            CatchZone.Width = _width.Value + 2 * DropMargin;
            CatchZone.Height = _height.Value + DropMargin;
            CatchZone.Visibility = Visibility.Visible;
        }
    }

    static bool HasFiles(DragEventArgs e) => e.Data.GetDataPresent(DataFormats.FileDrop);

    void OnDragEnter(object sender, DragEventArgs e)
    {
        _dragLeaveTimer.Stop();
        _dragInside = true;
        e.Effects = HasFiles(e) ? DragDropEffects.Copy : DragDropEffects.None;
        if (HasFiles(e))
            OpenDrop();
        e.Handled = true;
    }

    void OnDragOver(object sender, DragEventArgs e)
    {
        _dragLeaveTimer.Stop();
        _dragInside = true;
        e.Effects = HasFiles(e) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    void OpenDrop()
    {
        if (_dropOpen)
            return;
        _dropOpen = true;
        _viewBeforeDrop = _views.FirstOrDefault(v => v.Button.IsChecked == true).Button;
        _shelfButton.Visibility = Visibility.Visible;
        _shelfButton.IsChecked = true;
        _shelf.SetDropActive(true);
        CatchZone.Width = ExpandedLayer.Width + 2 * DropMargin;
        SetMode(Mode.Expanded);
    }

    void CloseDrop()
    {
        if (!_dropOpen)
            return;
        _dropOpen = false;
        _shelf.SetDropActive(false);
        if (_viewBeforeDrop != null)
            _viewBeforeDrop.IsChecked = true;
        else
            _shelfButton.IsChecked = false;
        CatchZone.Visibility = _mode == Mode.Slim ? Visibility.Visible : Visibility.Collapsed;
        SetHover(IsMouseOver);
    }

    void OnDrop(object sender, DragEventArgs e)
    {
        _dragLeaveTimer.Stop();
        _dragInside = false;
        e.Handled = true;
        if (!HasFiles(e) || e.Data.GetData(DataFormats.FileDrop) is not string[] paths)
        {
            CloseDrop();
            return;
        }
        _dropOpen = false;
        _shelf.SetDropActive(false);
        CatchZone.Visibility = _mode == Mode.Slim ? Visibility.Visible : Visibility.Collapsed;
        int added = _shelf.AddPaths(paths);
        _shelfButton.IsChecked = true;
        ShowActivity(new ActivityInfo(
            null,
            added > 0 ? $"{added} {(added == 1 ? "file" : "files")} on the shelf" : "Already on the shelf",
            $"{_shelf.Count}",
            Seconds: 2.5,
            PathIcon: Icons.Shelf));
        SetHover(IsMouseOver);
    }

    // ---------------------------------------------------------------- Events from the services

    void OnSettingChanged(string key)
    {
        switch (key)
        {
            case "accent":
                App.ApplyAccent(_settings.Accent);
                break;
            case "panelStyle":
                SyncPanelStyle();
                break;
            case "pillSize":
                if (_mode is Mode.Compact or Mode.Slim or Mode.Activity)
                    Retarget();
                break;
            case "panelWidth":
                ApplyPanelWidth();
                break;
            case "clock24h":
                UpdateClock();
                break;
            case "slimOverMaximized":
                if (_mode is Mode.Compact or Mode.Slim)
                    SetMode(RestingMode());
                break;
            case "startWithWindows":
                App.SetStartWithWindows(_settings.GetBool("startWithWindows"));
                break;
        }
    }

    void OnResetClicked()
    {
        _resetButton.IsChecked = false;
        if (Equals(_resetButton.Tag, "armed"))
        {
            _resetArmTimer.Stop();
            _resetButton.Tag = null;
            _settings.Reset();
            return;
        }
        _resetButton.Tag = "armed";
        _resetArmTimer.Stop();
        _resetArmTimer.Start();
    }

    void OnNotificationArrived(NotificationItem item)
    {
        if (item == null || !_settings.GetBool("alerts"))
            return;
        double seconds = item.IsCritical ? 10 : 5;
        string title = NotificationRow.PlainText(item.Title) is { Length: > 0 } t ? t : item.AppName is { Length: > 0 } app ? app : "Notification";
        string detail = NotificationRow.PlainText(item.Body) is { Length: > 0 } b ? b : item.AppName;
        ShowAlert(new AlertInfo(Icons.Info, title, detail, seconds, item.IsCritical ? StateColors.Critical : null,
            item.AppIcon, item.AppIcon == null ? Icons.Notifications : null));
    }

    void OnBatteryChanged(BatteryReading reading)
    {
        _home.SetBattery(reading);
        var previous = _lastBattery;
        _lastBattery = reading;
        if (reading == null || previous == null)
            return;
        string glyph = reading.IsPluggedIn ? Icons.BatteryCharging : Icons.Battery;
        if (reading.IsPluggedIn != previous.IsPluggedIn)
        {
            ShowActivity(new ActivityInfo(glyph, reading.IsPluggedIn ? "Charging" : "On battery", $"{reading.Percent}%",
                reading.Percent / 100.0, 3, reading.IsPluggedIn ? StateColors.Idle : null, reading.IsPluggedIn ? StateColors.Idle : null));
        }
        bool crossedLow = new[] { 20, 10, 5 }.Any(low => reading.Percent <= low && previous.Percent > low);
        if (!reading.IsPluggedIn && crossedLow)
        {
            ShowAlert(new AlertInfo(glyph, "Battery low",
                reading.SecondsToEmpty > 0
                    ? $"{reading.Percent}% left, about {HomeView.DurationText(reading.SecondsToEmpty)}"
                    : $"{reading.Percent}% left, plug in soon",
                10, StateColors.Critical));
        }
    }

    // Devices already connected when the notch starts would otherwise all announce themselves at sign-in.
    void OnBluetoothConnected(BluetoothDevice device)
    {
        if (device == null || DateTime.Now < _bluetoothQuietUntil)
            return;
        ShowActivity(new ActivityInfo(device.Glyph, device.Name,
            device.Battery is int battery ? $"{battery}%" : "Connected",
            device.Battery is int level ? level / 100.0 : null, 3));
    }

    // Volume and brightness show their level in the pill, unless the notch is hidden, already open, or the
    // setting is off.
    void OnLevelChanged(LevelReading reading)
    {
        if (reading == null || !_settings.GetBool("osd") || !IsVisible || _mode == Mode.Expanded)
            return;
        string glyph, title;
        switch (reading.Kind)
        {
            case LevelKind.Brightness:
                glyph = Icons.Brightness;
                title = "Brightness";
                break;
            case LevelKind.Microphone:
                glyph = Icons.Microphone;
                title = "Microphone";
                break;
            default:
                glyph = reading.IsMuted || reading.Level <= 0 ? Icons.Mute
                    : reading.Level < 0.34 ? Icons.VolumeLow : reading.Level < 0.67 ? Icons.VolumeMid : Icons.VolumeHigh;
                title = reading.IsMuted ? "Muted" : "Volume";
                break;
        }
        ShowActivity(new ActivityInfo(glyph, title, $"{Math.Round(reading.Level * 100)}%", reading.IsMuted ? 0 : reading.Level, 1.5));
    }

    void OnTimerFinished(string title, string detail)
    {
        ShowAlert(new AlertInfo(Icons.Timer, title, detail, 10, StateColors.Waiting));
        try
        {
            string sound = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Media", "Alarm01.wav");
            if (File.Exists(sound))
                new SoundPlayer(sound).Play();
            else
                SystemSounds.Exclamation.Play();
        }
        catch (Exception e)
        {
            Log.Warn($"playing the timer sound failed: {e.Message}");
        }
    }

    // ---------------------------------------------------------------- Offscreen snapshots (--snapshot)

    // Renders one state of the island to a PNG without showing a window: "compact", "home", a screen ("media",
    // "timer", "shelf", "customise", "web", "terminal", "github", "phone") or a menu ("menu:bell", "menu:clipboard",
    // "menu:tools", "menu:cc"). Used to check layouts while developing.
    public bool ForceLightPanel { get; set; }

    public void PrepareSnapshot(string target)
    {
        LayoutStage();
        if (target == "compact")
            return;
        SetMode(Mode.Expanded);
        var toggle = target switch
        {
            "media" => _mediaButton,
            "timer" => _timerButton,
            "shelf" => _shelfButton,
            "customise" => _customiseButton,
            _ => _tools.TryGetValue(target, out var tool) ? tool.Button : null,
        };
        if (toggle != null)
            toggle.IsChecked = true;
        if (target.StartsWith("menu:"))
        {
            int index = target switch { "menu:bell" => 0, "menu:clipboard" => 1, "menu:tools" => 2, _ => 3 };
            LayoutStage();
            if (_openMenu != _menus[index].Menu)
                OpenMenu(_menus[index].Menu);
        }
    }

    public void SaveSnapshot(string path)
    {
        foreach (var view in _views.Select(v => v.View).Append(_home))
        {
            view.BeginAnimation(OpacityProperty, null);
            view.Opacity = view == _shownView ? 1 : 0;
            view.Visibility = view == _shownView ? Visibility.Visible : Visibility.Collapsed;
            if (view.RenderTransform is TranslateTransform shift)
            {
                shift.BeginAnimation(TranslateTransform.YProperty, null);
                shift.Y = 0;
            }
        }
        foreach (var (_, frame, _) in _menus)
        {
            frame.BeginAnimation(OpacityProperty, null);
            frame.Opacity = 1;
            if (frame.RenderTransform is ScaleTransform scale)
            {
                scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                scale.ScaleX = scale.ScaleY = 1;
            }
        }
        if (ForceLightPanel && _mode == Mode.Expanded && _mediaButton.IsChecked != true)
        {
            ExpandedLayer.Resources.MergedDictionaries.Clear();
            ExpandedLayer.Resources.MergedDictionaries.Add(_lightPanel);
            _light.Target = 1;
        }
        LayoutStage();
        Retarget(snap: true);
        foreach (var (layerMode, layer) in _layers)
        {
            bool shown = layerMode == (_mode == Mode.Slim ? Mode.Compact : _mode);
            layer.Opacity.Snap(shown ? 1 : 0);
            layer.PendingReveal = false;
            layer.Element.Opacity = shown ? 1 : 0;
            layer.Shift.Y = 0;
        }
        _light.Snap(_light.Target);
        ApplyGeometry();
        LayoutStage();

        double height = _mode == Mode.Expanded ? Math.Max(_height.Value + 20, MenuBottom() + 20) : 70;
        const double scaleFactor = 1.5;
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            var area = new Rect(0, 0, Width, height);
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x3a, 0x3f, 0x4a)), null, area);
            dc.DrawRectangle(new VisualBrush(Stage)
            {
                Stretch = Stretch.None,
                AlignmentX = AlignmentX.Left,
                AlignmentY = AlignmentY.Top,
                ViewboxUnits = BrushMappingMode.Absolute,
                Viewbox = area,
            }, null, area);
        }
        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(
            (int)(Width * scaleFactor), (int)(height * scaleFactor), 96 * scaleFactor, 96 * scaleFactor, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    double MenuBottom()
    {
        var frame = _menus.FirstOrDefault(m => m.Menu == _openMenu).Frame;
        return frame == null ? 0 : Canvas.GetTop(frame) + frame.ActualHeight;
    }

    void LayoutStage()
    {
        const double height = 1400;
        Stage.Measure(new Size(Width, height));
        Stage.Arrange(new Rect(0, 0, Width, height));
        Stage.UpdateLayout();
    }


    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        _screen?.Dispose();
        var disposables = new List<IDisposable> { _feed, _battery, _bluetooth, _transfers, _levels, _timerClock, _media, _timerView, _shelf, _customise };
        disposables.AddRange(_tools.Values.Select(t => t.View).OfType<IDisposable>());
        foreach (var disposable in disposables)
        {
            try
            {
                disposable.Dispose();
            }
            catch
            {
            }
        }
        foreach (var (_, frame, _) in _menus)
            (frame.Child as IDisposable)?.Dispose();
    }
}
