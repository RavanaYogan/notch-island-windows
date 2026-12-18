using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
using NotchIsland.Services.Media;
using NotchIsland.Views;
using NotchIsland.Views.Live;
using NotchIsland.Views.Media;

namespace NotchIsland.Island;

// The notch: a black pill at the top centre of the primary screen. It shows the time, turns into a wider media pill
// while something plays, grows for alerts and live activities, and opens into a panel on hover.
//
// Motion, after a phone's dynamic island: the island's width and height ride a lively spring when growing and a
// calmer one when shrinking; corners and the content crossfade ride a softer spring. On every change the old content
// shrinks, blurs and fades within the first third of the crossfade while the new content comes in from slightly
// small and blurred, sharpens and pops to full size with a small bounce, drifting down into place.
public partial class IslandWindow : Window, IIslandHost
{
    enum Mode { Compact, Slim, Media, Event, Alert, Activity, Expanded }

    const double PillHeight = 32;
    const double MediaPillHeight = 34;
    const double MediaPillMinWidth = 250;
    const double MediaPillMaxWidth = 400;
    const double AlertWidth = 420;
    const double AlertHeight = 60;
    const double DynamicAlertWidth = 480;
    const double DynamicAlertTextWidth = 400;
    const int DynamicAlertMaxLines = 4;
    const double NotificationAlertSeconds = 5;
    const double ActivityWidth = 300;
    const double ActivityBarWidth = 110;
    const double CompactRadius = 14;
    const double MediaRadius = 16;
    const double OpenRadius = 26;
    const double CompactEar = 8;
    // The island shape floats this far under the screen's top edge.
    const double IslandGap = 8;
    const double OpenEar = 14;
    const double SlimHeight = 6;
    const double CompactWindowHeight = 96;
    const double DriftPixels = 9;
    const double OutgoingShare = 0.3;
    const double ContentScaleFrom = 0.86;
    const double ContentBlur = 10;
    const int ExpandDelayMs = 150;
    const int CollapseDelayMs = 350;
    const int MediaGraceMs = 4000;

    sealed class Layer
    {
        public FrameworkElement Element;
        public bool Incoming;
        public double StartOpacity;
        public TranslateTransform Shift = new();
        public ScaleTransform Scale = new();
        public System.Windows.Media.Effects.BlurEffect Blur = new() { RenderingBias = System.Windows.Media.Effects.RenderingBias.Performance };
    }

    readonly NotchSettings _settings;
    readonly Spring _width = new(190);
    readonly Spring _height = new(PillHeight);
    readonly Spring _radius = new(CompactRadius);
    readonly Spring _ear = new(CompactEar);
    readonly Spring _gap = new(0);
    readonly TranslateTransform _stageShift = new();
    // The gap above the island still catches the pointer, so pushing it to the screen's edge opens the island.
    readonly Border _gapCatcher = new()
    {
        Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)),
        VerticalAlignment = VerticalAlignment.Top,
        HorizontalAlignment = HorizontalAlignment.Center,
        Height = 0,
    };
    readonly Spring _light = new(0);
    readonly Spring _crossfade = new(1);
    readonly Spring _contentPop = new(1);
    double _alertWidth = AlertWidth;
    double _alertHeight = AlertHeight;
    double _entranceDrift = DriftPixels;
    double _entranceScaleFrom = ContentScaleFrom;
    SpringSpec _entranceSpring = SpringSpec.Pop;
    readonly Spring _panelFade = new(1);
    readonly Spring _pillBackdrop = new(0);
    readonly Dictionary<Mode, Layer> _layers = new();
    readonly SolidColorBrush _surfaceBrush = new(Colors.Black);
    readonly ResourceDictionary _darkPanel = new() { Source = new Uri("pack://application:,,,/src/Themes/Dark.xaml") };
    readonly ResourceDictionary _lightPanel = new() { Source = new Uri("pack://application:,,,/src/Themes/Light.xaml") };

    Mode _mode = Mode.Compact;
    bool _animating;
    TimeSpan _lastFrame;
    bool _isTall;
    bool _hovering;
    // Opened from the keyboard: stays open without the pointer.
    bool _pinned;
    bool _hasAlert, _hasActivity, _hasEvent;
    // The event showing has a button: it stays put under the pointer instead of opening the panel.
    bool _eventHolds;
    double _eventWidth, _eventHeight;
    bool _isLightPanel;
    IntPtr _hwnd;
    IntPtr _previousForeground;
    double _dpiScale = 1;

    readonly DispatcherTimer _hoverTimer = new();
    readonly DispatcherTimer _alertTimer = new();
    readonly DispatcherTimer _activityTimer = new();
    readonly DispatcherTimer _eventTimer = new();
    readonly DispatcherTimer _clockTimer = new();
    readonly DispatcherTimer _mediaGrace = new() { Interval = TimeSpan.FromMilliseconds(MediaGraceMs) };
    // Checks the cursor while the notch is hovered or open: a mouse leave the window never hears about (a fast flick,
    // a popup or tooltip in the way, another window taking the mouse) must not leave the panel stuck open.
    readonly DispatcherTimer _hoverGuard = new() { Interval = TimeSpan.FromMilliseconds(200) };

    ScreenWatcher _screen;
    readonly MediaService _media;
    readonly AudioService _audio = AudioService.Default;
    readonly BrightnessService _brightness = new();
    SystemOsd _systemOsd;
    readonly PowerService _power;
    readonly PerformanceModeService _performance;
    readonly BluetoothAudioService _bluetooth;
    DateTime _audioQuietUntil = DateTime.Now.AddSeconds(2);
    bool _mediaPillWanted;
    object _pillCoverSource;
    string _pillTitleText;
    double _mediaPillWidth = MediaPillMinWidth;

    // Tabs of the open panel
    MediaView _mediaView;
    NotificationsView _notificationsView;
    ClipboardView _clipboardView;
    UsageView _usageView;
    WebSitesView _webView;
    HomeView _homeView;
    AppearanceView _appearanceView;

    // The app switcher beside the control centre's tab.
    TextBlock _switchGlyph;
    Image _switchIcon;
    readonly TextBlock _switchLabel = new() { FontSize = 12.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right, TextTrimming = TextTrimming.CharacterEllipsis, Visibility = Visibility.Collapsed, Margin = new Thickness(10, 0, 0, 0) };
    readonly DispatcherTimer _switchReset = new() { Interval = TimeSpan.FromSeconds(1.6) };
    // A while after the panel closes, memory left by its pictures (covers, icons, clipboard images) is handed back.
    // Their pixels live outside the .NET heap, which stays so small that it would rarely be collected on its own.
    readonly DispatcherTimer _release = new() { Interval = TimeSpan.FromSeconds(5) };
    List<AppWindow> _switchList;
    int _switchIndex;
    double _switchWheel;
    // Snapshot renders can show the island shape whatever the settings say.
    bool _forceIsland;
    ControlCentreView _controlView;
    readonly ControlCentreService _controls;
    readonly UsageService _usage;
    readonly UpdateService _update;
    UpdateInfo _pendingUpdate;
    readonly DispatcherTimer _updateWait = new() { Interval = TimeSpan.FromSeconds(30) };
    const double UpdateSeconds = 8;
    readonly ClipboardService _clipboard;
    readonly WebSites _webSites;
    readonly NotificationService _notifications;
    readonly AgentSessions _agents;
    // The closed notch's AI agent dot at the pill's left: orange when a session needs you, blue and pulsing while one
    // works, hidden otherwise.
    readonly System.Windows.Shapes.Ellipse _agentDot = new()
    {
        Width = 8,
        Height = 8,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        Visibility = Visibility.Collapsed,
        IsHitTestVisible = false,
    };
    readonly System.Windows.Shapes.Ellipse _unreadDot = new()
    {
        Width = 8,
        Height = 8,
        Fill = StateColors.Critical,
        HorizontalAlignment = HorizontalAlignment.Right,
        VerticalAlignment = VerticalAlignment.Top,
        Margin = new Thickness(0, -3, -3, 0),
        Visibility = Visibility.Collapsed,
        IsHitTestVisible = false,
    };
    readonly List<(ToggleButton Tab, FrameworkElement View)> _tabs = new();
    FrameworkElement _shownView;
    FrameworkElement _pendingView;
    readonly EqualizerVisual _pillEqualizer = new();
    readonly LevelBar _activityBar = new(ActivityBarWidth);

    public IslandWindow(NotchSettings settings)
    {
        _settings = settings;
        InitializeComponent();
        _media = new MediaService(Dispatcher);
        _notifications = new NotificationService(Dispatcher);
        _power = new PowerService(Dispatcher);
        _performance = new PerformanceModeService(Dispatcher, settings);
        _clipboard = new ClipboardService(Dispatcher);
        _usage = new UsageService(settings);
        _update = new UpdateService(settings);
        _webSites = new WebSites(settings.ConfigDirectory);
        _controls = new ControlCentreService(Dispatcher);
        _bluetooth = new BluetoothAudioService(Dispatcher);
        _agents = new AgentSessions(Dispatcher, settings);
        CompactLayer.Children.Add(_agentDot);
        Surface.Fill = _surfaceBrush;
        Stage.RenderTransform = _stageShift;
        Stage.Children.Insert(0, _gapCatcher);
        ExpandedLayer.Resources.MergedDictionaries.Add(_darkPanel);
        ExpandedLayer.Width = NotchSettings.PanelWidths[settings.GetString("panelWidth")];
        ActivityTrackSlot.Content = _activityBar;
        PillEqualizerSlot.Content = _pillEqualizer;
        RenderOptions.SetBitmapScalingMode(PillCover, BitmapScalingMode.HighQuality);

        _layers[Mode.Compact] = new Layer { Element = CompactLayer };
        _layers[Mode.Media] = new Layer { Element = MediaPillLayer };
        _layers[Mode.Alert] = new Layer { Element = AlertLayer };
        _layers[Mode.Event] = new Layer { Element = EventLayer };
        _layers[Mode.Activity] = new Layer { Element = ActivityLayer };
        _layers[Mode.Expanded] = new Layer { Element = ExpandedLayer };
        foreach (var layer in _layers.Values)
        {
            layer.Element.Opacity = 0;
            layer.Element.IsHitTestVisible = false;
            // Scaled from the top centre, where the island hangs from.
            layer.Element.RenderTransformOrigin = new Point(0.5, 0);
            layer.Element.RenderTransform = new TransformGroup { Children = { layer.Scale, layer.Shift } };
        }
        _layers[Mode.Compact].Incoming = true;
        CompactLayer.Opacity = 1;

        BuildTabs();
        WireEvents();
        ApplyEqualizerLook();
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
        AlertIcon.Visibility = alert.Notification && !_settings.GetBool("alertIcons") ? Visibility.Collapsed : Visibility.Visible;
        AlertTitle.Text = alert.Title;
        AlertDetail.Text = alert.Detail;
        AlertDetail.Visibility = string.IsNullOrEmpty(alert.Detail) ? Visibility.Collapsed : Visibility.Visible;
        FitAlert(alert.Notification && _settings.GetBool("alertDynamic"));
        SetEntrance(alert.Notification ? _settings.GetString("alertAnimation") : "smooth");
        _hasAlert = true;
        Restart(_alertTimer, alert.Seconds);
        if (_mode != Mode.Expanded)
            SetMode(Mode.Alert, force: _mode == Mode.Alert);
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
        // Without a title the level bar takes the whole width: icon, bar, value.
        bool barOnly = string.IsNullOrEmpty(activity.Title);
        ActivityTitle.Visibility = barOnly ? Visibility.Collapsed : Visibility.Visible;
        double layerWidth = ActivityWidthNow;
        ActivityLayer.Width = layerWidth;
        _activityBar.Width = barOnly ? layerWidth - 36 - 28 - 44 - 20 : ActivityBarWidth;
        if (barOnly)
            _activityBar.Background = new SolidColorBrush(Color.FromArgb(64, 255, 255, 255));
        else
            _activityBar.SetResourceReference(BackgroundProperty, "Track");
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

    // A one-off event with its own content and size (charger, headphones). It replaces whatever event shows.
    public void ShowEvent(FrameworkElement content, double width, double height, double seconds, bool holdOnHover = false)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => ShowEvent(content, width, height, seconds, holdOnHover));
            return;
        }
        _eventHolds = holdOnHover;
        EventSlot.Content = content;
        EventLayer.Width = width;
        EventLayer.Height = height;
        _eventWidth = width;
        _eventHeight = height;
        _hasEvent = true;
        Restart(_eventTimer, seconds);
        if (_mode != Mode.Expanded)
            SetMode(Mode.Event, force: true);
    }

    public void CloseMenus() { }

    public void Collapse()
    {
        _pinned = false;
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
        Native.AddClipboardFormatListener(_hwnd);
        // The notch's level pills replace the machine's own volume and brightness popups while it is on screen.
        _systemOsd = new SystemOsd(_audio);
        _systemOsd.QuickSettingsRequested += () => Dispatcher.BeginInvoke(ToggleControlCentre);
        IsVisibleChanged += (_, _) =>
        {
            SyncSystemOsd();
            if (_agents != null)
                SyncAgentDot();
        };
        SyncSystemOsd();

        _screen = new ScreenWatcher(_hwnd);
        _screen.Changed += OnScreenChanged;
        _screen.ThemeChanged += SyncPanelStyle;
        _screen.ForegroundChanged += KeepOnTop;
        // Picking another window closes a control centre opened from the keyboard, like Windows' own.
        _screen.ForegroundChanged += () =>
        {
            if (_pinned && Native.GetForegroundWindow() != _hwnd)
                Collapse();
        };
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += (_, _) => Dispatcher.BeginInvoke(Place);
    }

    const int WM_MOUSEHWHEEL = 0x020E;

    IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Native.WM_MOUSEACTIVATE && (Native.GetWindowLong(_hwnd, Native.GWL_EXSTYLE) & Native.WS_EX_NOACTIVATE) != 0)
        {
            handled = true;
            return new IntPtr(Native.MA_NOACTIVATE);
        }
        if (msg == Native.WM_CLIPBOARDUPDATE)
            _clipboard.OnClipboardUpdate();
        // A sideways two-finger scroll on a touchpad swipes the notification under the pointer.
        if (msg == WM_MOUSEHWHEEL && Swipe.HorizontalWheel((short)((wParam.ToInt64() >> 16) & 0xffff)))
        {
            handled = true;
            return IntPtr.Zero;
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

    // Over a fullscreen app the notch steps aside. While media plays (a fullscreen video, or music behind a game) it
    // stays as a thin strip that opens on hover, like the first version did; otherwise it hides. A short pause, such
    // as the gap between two videos, keeps the strip so it does not flicker away and back.
    static readonly TimeSpan StripGrace = TimeSpan.FromSeconds(8);

    bool FullscreenStrip => _screen != null && _screen.IsFullscreen && _media.Current is MediaTrack track
        && (track.IsPlaying || DateTime.UtcNow - track.LastPlayedAt < StripGrace);

    // Pop-ups (alerts, charger and headphone events) wait while a fullscreen video plays; volume and brightness
    // still show, as they answer a key just pressed.
    bool CanPop => IsVisible && !FullscreenStrip;

    readonly DispatcherTimer _stripCheck = new() { Interval = StripGrace + TimeSpan.FromSeconds(1) };

    void OnScreenChanged()
    {
        bool hide = _screen.IsFullscreen && _mode != Mode.Expanded && !FullscreenStrip;
        if (hide && IsVisible)
            Hide();
        else if (!hide && !IsVisible)
        {
            Show();
            KeepOnTop();
        }
        if (_mode is Mode.Compact or Mode.Slim or Mode.Media)
            SetMode(RestingMode());
    }

    // ---------------------------------------------------------------- Tabs and services

    void BuildTabs()
    {
        _mediaView = new MediaView(this, _media);
        _notificationsView = new NotificationsView(this, _notifications);
        _clipboardView = new ClipboardView(_clipboard);
        BackdropHost.Children.Add(_mediaView.Backdrop);

        // Home comes first and is what the notch opens to; notifications and the music follow it.
        _homeView = new HomeView(this, _notifications, _usage, _agents);
        _homeView.SeeAllRequested += () => SelectTab(_notificationsView);
        AddTab("Home", Icons.Glyph(Icons.Home, 15), _homeView);
        var bell = new Grid { Children = { Icons.PathIcon(Icons.Notifications, 16), _unreadDot } };
        AddTab("Notifications", bell, _notificationsView);
        AddTab("Media", Icons.Glyph(Icons.Music, 15), _mediaView);
        AddTab("Clipboard", Icons.Glyph(Icons.Clipboard, 15), _clipboardView);
        _webView = new WebSitesView(this, _webSites);
        AddTab("Web", Icons.Glyph(Icons.Globe, 15), _webView);
        // The usage tab only exists once its sign-in and address are set in the settings file.
        if (_usage.IsConfigured)
        {
            _usageView = new UsageView(_usage, _settings);
            AddTab("AI usage", Icons.PathIcon(Icons.Sparkle, 15), _usageView);
            // Usage wears its own warm orange when picked, like its rings.
            _tabs[^1].Tab.Resources["Accent"] = Icons.BrushOf("#D97757");
        }
        _appearanceView = new AppearanceView(_settings);
        AddTab("Appearance", Icons.Glyph(Icons.Palette, 15), _appearanceView);
        _controlView = new ControlCentreView(this, _controls, _audio, _brightness, _bluetooth);
        AddTab("Control centre", Icons.PathIcon(Icons.ControlCentre, 16), _controlView);
        TabStrip.Children.Add(BuildSwitcher());
        BuildHeaderStatus();
        _tabs.First(t => t.View == _homeView).Tab.IsChecked = true;
        _shownView = _homeView;
        _homeView.Visibility = Visibility.Visible;
        _homeView.Opacity = 1;
        // The time shows only on the closed notch and on Home's large clock; the header slot is left to the app
        // switcher's title.
        HeaderTime.Visibility = Visibility.Collapsed;
    }

    // Tabs are round icon buttons; the shown one wears the accent. They sit a little tighter than the header's other
    // buttons so the clock, the armour and the battery fit beside them.
    void AddTab(string name, FrameworkElement icon, FrameworkElement view)
    {
        var tab = new ToggleButton
        {
            Style = (Style)FindResource("HeaderButton"),
            Width = TabSize,
            Height = TabSize,
            Content = icon,
            ToolTip = name,
            Margin = new Thickness(_tabs.Count == 0 ? 0 : TabGap, 0, 0, 0),
        };
        // A tab cannot be unchecked by clicking it again; picking another one switches.
        tab.Click += (_, _) => SelectTab(view);
        TabStrip.Children.Add(tab);
        view.Visibility = Visibility.Collapsed;
        view.Opacity = 0;
        view.RenderTransform = new TranslateTransform();
        BodyHost.Children.Add(view);
        _tabs.Add((tab, view));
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
        _hoverGuard.Tick += (_, _) => GuardHover();
        _alertTimer.Tick += (_, _) =>
        {
            _alertTimer.Stop();
            _hasAlert = false;
            if (_mode == Mode.Alert)
                SetMode(RestingMode());
        };
        _eventTimer.Tick += (_, _) =>
        {
            // An event with a button waits while the pointer is on it.
            if (_eventHolds && _hovering && _mode == Mode.Event)
            {
                Restart(_eventTimer, 1.5);
                return;
            }
            _eventTimer.Stop();
            _hasEvent = false;
            _eventHolds = false;
            if (_mode == Mode.Event)
                SetMode(RestingMode());
        };
        _activityTimer.Tick += (_, _) =>
        {
            _activityTimer.Stop();
            _hasActivity = false;
            if (_mode == Mode.Activity)
                SetMode(RestingMode());
        };
        _clockTimer.Tick += (_, _) => UpdateClock();
        _mediaGrace.Tick += (_, _) =>
        {
            _mediaGrace.Stop();
            _mediaPillWanted = false;
            if (_mode is Mode.Media)
                SetMode(RestingMode());
        };
        ExpandedLayer.SizeChanged += (_, _) =>
        {
            if (_mode == Mode.Expanded)
                Retarget();
        };
        Deactivated += (_, _) => SetNoActivate(true);

        _settings.Changed += OnSettingChanged;
        _media.Changed += OnMediaChanged;
        _notifications.Changed += () =>
        {
            _unreadDot.Visibility = _notifications.UnreadCount > 0 ? Visibility.Visible : Visibility.Collapsed;
            SyncClosedBadge();
        };
        _notifications.Arrived += OnNotificationArrived;
        _agents.Changed += SyncAgentDot;
        _agents.StateChanged += OnAgentStateChanged;
        _audio.Changed += own => Dispatcher.BeginInvoke(() => OnVolumeChanged(own));
        _brightness.Changed += level => Dispatcher.BeginInvoke(() => OnBrightnessChanged(level));
        // A mode picked in Armoury Crate, with Fn+F5 or by the charger pops up in the notch: its icon in its colour,
        // its name and what it does, like Armoury Crate's own pop-up.
        _performance.Changed += announce =>
        {
            if (announce && _settings.GetBool("osd") && CanPop && _mode != Mode.Expanded)
                ShowEvent(LiveEvents.ModeChanged(_performance.Mode), LiveEvents.ModeWidth, LiveEvents.ModeHeight, 3);
        };
        _power.PluggedChanged += plugged =>
        {
            if (_settings.GetBool("alerts") && CanPop)
                ShowEvent(LiveEvents.Charging(plugged, _power.Level), LiveEvents.ChargeWidth, LiveEvents.ChargeHeight, 3);
        };
        _bluetooth.Connected += device =>
        {
            if (_settings.GetBool("alerts") && CanPop)
                ShowEvent(LiveEvents.DeviceConnected(device.Name, device.Battery, device.MinorClass), LiveEvents.DeviceWidth, LiveEvents.DeviceHeight, 4);
        };
        _update.Available += info =>
        {
            _pendingUpdate = info;
            ShowPendingUpdate();
        };
        _updateWait.Tick += (_, _) => ShowPendingUpdate();
    }

    // Services start once the window exists, so their first events find everything ready.
    // A snapshot render works offline: the usage check, the only call that leaves the machine, is not started.
    public void StartServices(bool snapshot = false)
    {
        var starts = new List<Action> { _media.Start, _notifications.Start, _brightness.Start, _power.Start, _bluetooth.Start, _controls.Start, _performance.Start };
        if (snapshot)
        {
            _performance.UseSample();
            _usage.UseSample();
            _agents.UseSample();
        }
        else
        {
            starts.Add(_usage.Start);
            starts.Add(_agents.Start);
            starts.Add(_update.Start);
        }
        foreach (var start in starts)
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
        StartDemo();
    }

    // Made-up clipboard entries of every kind, for the demo and for snapshot renders.
    void AddClipboardSamples()
    {
        var picture = new System.Windows.Media.Imaging.RenderTargetBitmap(320, 180, 96, 96, PixelFormats.Pbgra32);
        var drawing = new DrawingVisual();
        using (var dc = drawing.RenderOpen())
            dc.DrawRectangle(new LinearGradientBrush(Color.FromRgb(0xff, 0x6b, 0x3d), Color.FromRgb(0x5b, 0x2a, 0xd6), 30), null, new Rect(0, 0, 320, 180));
        picture.Render(drawing);
        picture.Freeze();
        _clipboard.AddSample(new ClipItem { Kind = ClipKind.Files, Files = new[] { @"C:\Users\Public\Documents\report.pdf", @"C:\Users\Public\Documents\notes.txt", @"C:\Users\Public\Documents\budget.xlsx" }, Text = "report.pdf", Time = DateTime.Now.AddMinutes(-42) });
        _clipboard.AddSample(new ClipItem { Kind = ClipKind.Files, Files = new[] { @"C:\Users\Public\Downloads\Invoice October.pdf" }, Text = "Invoice October.pdf", Time = DateTime.Now.AddMinutes(-30) });
        _clipboard.AddSample(new ClipItem { Kind = ClipKind.Text, Text = "git log --oneline -5", SourceApp = "Terminal", Time = DateTime.Now.AddMinutes(-20) });
        _clipboard.AddSample(new ClipItem { Kind = ClipKind.Image, Image = picture, Full = picture, Text = "320 \u00d7 180", SourceApp = "Snipping Tool", Time = DateTime.Now.AddMinutes(-9) });
        _clipboard.AddSample(new ClipItem { Kind = ClipKind.Link, Text = "https://github.com/RavanaYogan/notch-island", SourceApp = "Brave", Time = DateTime.Now.AddMinutes(-3) });
        _clipboard.AddSample(new ClipItem { Kind = ClipKind.Text, Text = "Meet at the station at 7, bring the tickets and the charger.", SourceApp = "Notepad", Time = DateTime.Now });
    }

    // NOTCH_ISLAND_DEMO=1 plays the live events once after start, for checking their animations.
    void StartDemo()
    {
        if (Environment.GetEnvironmentVariable("NOTCH_ISLAND_DEMO") != "1")
            return;
        AddClipboardSamples();
        var steps = new (double Seconds, Action Show)[]
        {
            (3, () => ShowEvent(LiveEvents.Charging(true, 0.78), LiveEvents.ChargeWidth, LiveEvents.ChargeHeight, 3)),
            (8, () => ShowEvent(LiveEvents.DeviceConnected("Noise Buds N1 Pro", 76), LiveEvents.DeviceWidth, LiveEvents.DeviceHeight, 4)),
            (14, () => ShowEvent(LiveEvents.Charging(false, 0.78), LiveEvents.ChargeWidth, LiveEvents.ChargeHeight, 3)),
            (19, () => ShowAlert(new AlertInfo(Icons.Info, "Ravana", "Are you coming tonight?", NotificationAlertSeconds))),
        };
        foreach (var (seconds, show) in steps)
        {
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(seconds) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                show();
            };
            timer.Start();
        }
    }

    // ---------------------------------------------------------------- Modes and motion

    Mode RestingMode()
    {
        if (_hasActivity)
            return Mode.Activity;
        if (FullscreenStrip)
            return Mode.Slim;
        if (_hasEvent)
            return Mode.Event;
        if (_hasAlert)
            return Mode.Alert;
        // Chosen in Appearance: rest as the thin strip, the music pill included; hovering opens the panel as usual.
        if (_settings.GetBool("slimStrip"))
            return Mode.Slim;
        if (_mediaPillWanted && _media.Current != null || _mediaGrace.IsEnabled)
            return Mode.Media;
        bool slim = _settings.GetBool("slimOverMaximized") && _screen != null && _screen.IsMaximizedUnder;
        return slim ? Mode.Slim : Mode.Compact;
    }

    void SetHover(bool hovering)
    {
        _hovering = hovering;
        _hoverTimer.Stop();
        _hoverTimer.Interval = TimeSpan.FromMilliseconds(hovering ? ExpandDelayMs : CollapseDelayMs);
        _hoverTimer.Start();
        if (hovering)
            _hoverGuard.Start();
    }

    // Is the cursor over the notch shape as drawn now, with a little slack around it?
    bool CursorOverNotch()
    {
        if (!IsVisible || PresentationSource.FromVisual(Stage) == null || !Native.GetCursorPos(out var cursor))
            return false;
        var point = Stage.PointFromScreen(new Point(cursor.X, cursor.Y));
        double stageWidth = Stage.ActualWidth > 0 ? Stage.ActualWidth : Width;
        double half = Math.Max(_width.Value, _width.Target) / 2 + Math.Max(0, _ear.Value) + 8;
        double height = Math.Max(_height.Value, _height.Target) + 8;
        return Math.Abs(point.X - stageWidth / 2) <= half && point.Y >= -4 - Math.Max(0, _gap.Value) && point.Y <= height;
    }

    void GuardHover()
    {
        if (!_hovering && _mode != Mode.Expanded)
        {
            _hoverGuard.Stop();
            return;
        }
        // A drag on a slider keeps the panel as it is until the button comes up.
        if (Mouse.LeftButton == MouseButtonState.Pressed || Mouse.Captured != null)
            return;
        bool over = CursorOverNotch();
        if (_pinned)
        {
            // Once the pointer comes over the panel it behaves like a hovered one again.
            if (over)
            {
                _pinned = false;
                _hovering = true;
                _hoverTimer.Stop();
            }
            return;
        }
        if (!over && _hovering)
            SetHover(false);
        else if (!over && _mode == Mode.Expanded && !_hoverTimer.IsEnabled)
            Decide();
        else if (over && !_hovering && _mode == Mode.Expanded)
        {
            // A tooltip or popup stole the mouse for a moment while the cursor never left: stay open.
            _hovering = true;
            _hoverTimer.Stop();
        }
    }

    void Decide()
    {
        // The pointer on an event with a button (the update pill) leaves it as it is, so the button can be clicked.
        if (_hovering && !_pinned && _hasEvent && _eventHolds && _mode == Mode.Event)
            return;
        SetMode(_hovering || _pinned ? Mode.Expanded : RestingMode());
    }

    // The update pill waits for a quiet moment: not over a full-screen app, not while the panel is open and not
    // over another event.
    void ShowPendingUpdate()
    {
        if (_pendingUpdate == null)
        {
            _updateWait.Stop();
            return;
        }
        if (!CanPop || _mode is Mode.Expanded or Mode.Event or Mode.Alert)
        {
            _updateWait.Start();
            return;
        }
        _updateWait.Stop();
        var info = _pendingUpdate;
        _pendingUpdate = null;
        UpdatePill pill = null;
        pill = LiveEvents.UpdateAvailable(info.Version, info.CanInstall && Updater.CanInstallHere, () => InstallUpdate(info, pill), () => OpenRelease(info.Url));
        ShowEvent(pill, LiveEvents.UpdateWidth, LiveEvents.UpdateHeight, UpdateSeconds, holdOnHover: true);
    }

    bool _installing;

    // Update pressed: the pop-up stays while the release downloads and installs, then the app hands over to the new
    // copy and quits; it comes back as the new version a moment later. A failure offers the release page instead.
    async void InstallUpdate(UpdateInfo info, UpdatePill pill)
    {
        if (_installing)
            return;
        _installing = true;
        _eventTimer.Stop();
        pill.ShowProgress(0);
        var progress = new Progress<double>(fraction =>
        {
            if (fraction >= 1)
                pill.ShowInstalling();
            else
                pill.ShowProgress(fraction);
        });
        try
        {
            if (await Updater.InstallAsync(info, progress))
            {
                pill.ShowInstalling();
                UpdateHandedOver?.Invoke();
                return;
            }
        }
        catch
        {
            // Logged by the updater.
        }
        _installing = false;
        pill.ShowFailed(() => OpenRelease(info.Url));
        Restart(_eventTimer, UpdateSeconds);
    }

    // Raised when the new copy has started and is waiting for this one to quit.
    public event Action UpdateHandedOver;

    // The updated notch says so once, after it has started.
    public void ShowUpdated(string version) =>
        ShowAlert(new AlertInfo(Icons.Download, "Notch Island updated", $"Now on version {version}", 4));

    void OpenRelease(string url)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception e)
        {
            Log.Warn($"opening the release page failed: {e.Message}");
        }
        _eventTimer.Stop();
        _hasEvent = false;
        _eventHolds = false;
        SetMode(RestingMode());
    }

    // The slim strip shows no content; every other mode has its own layer.
    Layer LayerOf(Mode mode) => mode == Mode.Slim ? null : _layers[mode];

    void SetMode(Mode mode, bool force = false)
    {
        if (mode == _mode && !force)
            return;
        var previous = _mode;
        _mode = mode;
        if (mode != Mode.Alert)
            SetEntrance("smooth");

        // Start the crossfade from wherever each layer is now, so a change mid-animation never jumps.
        var target = LayerOf(mode);
        foreach (var layer in _layers.Values)
        {
            layer.StartOpacity = layer.Element.Opacity;
            layer.Incoming = layer == target;
            layer.Element.IsHitTestVisible = layer.Incoming;
        }
        if (force && target != null)
            target.StartOpacity = Math.Min(target.StartOpacity, 0.25);
        _crossfade.Snap(0);
        _crossfade.Target = 1;
        _contentPop.Snap(0);
        _contentPop.Target = 1;

        if (mode == Mode.Expanded)
        {
            // Opening on hover starts at home, or at the music card while something plays (or from the music pill);
            // Win+A has already picked the control centre.
            FrameworkElement start = previous == Mode.Media || _media.Current is { IsPlaying: true } ? _mediaView : _homeView;
            if (previous != Mode.Expanded && !_pinned && start != null && _shownView != start)
            {
                foreach (var (tab, view) in _tabs)
                    tab.IsChecked = view == start;
                _pendingView = null;
                SwapTo(start);
                _panelFade.Snap(1);
                ApplyPanelFade();
            }
            _hoverGuard.Start();
            SetTall(true);
            OpenChanged?.Invoke(true);
        }
        else if (previous == Mode.Expanded)
        {
            if (_previousForeground != IntPtr.Zero)
                ReturnFocus();
            OpenChanged?.Invoke(false);
            if (_screen != null && _screen.IsFullscreen)
                OnScreenChanged();
        }
        CatchZone.Visibility = mode == Mode.Slim ? Visibility.Visible : Visibility.Collapsed;
        if (_agents != null && (mode == Mode.Compact || previous == Mode.Compact))
            SyncAgentDot();
        if (previous == Mode.Expanded)
        {
            _release.Stop();
            _release.Start();
        }
        SyncViewsActive();
        SyncPanelStyle();
        SyncPillEqualizer();
        Retarget();
    }

    // The closed notch shows only the time, at the chosen pill size.
    double CompactWidth => NotchSettings.PillWidths[_settings.GetString("pillSize")];

    (double Width, double Height, double Radius, double Ear) TargetOf(Mode mode)
    {
        double pill = NotchSettings.PillWidths[_settings.GetString("pillSize")];
        return mode switch
        {
            Mode.Slim => (Math.Round(pill * 0.62), SlimHeight, SlimHeight / 2, 4),
            Mode.Media => (_mediaPillWidth, MediaPillHeight, MediaRadius, CompactEar),
            Mode.Alert => (_alertWidth, _alertHeight, OpenRadius, OpenEar),
            Mode.Event => (_eventWidth, _eventHeight, _eventHeight > 40 ? OpenRadius : MediaRadius, _eventHeight > 40 ? OpenEar : CompactEar),
            Mode.Activity => MediaLoaded ? (ActivityWidthNow, MediaPillHeight, MediaRadius, CompactEar) : (ActivityWidth, PillHeight, CompactRadius, CompactEar),
            Mode.Expanded => (ExpandedLayer.Width, Math.Max(PillHeight, ExpandedLayer.ActualHeight), OpenRadius, OpenEar),
            _ => (CompactWidth, PillHeight, CompactRadius, CompactEar),
        };
    }

    // Volume and brightness over a playing track keep the media pill's width, but never so narrow the bar is short.
    double ActivityWidthNow => MediaLoaded ? Math.Max(_mediaPillWidth, ActivityWidth) : ActivityWidth;

    // The media pill is as wide as its content needs: cover, the whole title, the clock and the equaliser, within
    // limits, so a short title gives a short pill.
    void FitMediaPill()
    {
        var typeface = new Typeface(PillTitle.FontFamily, PillTitle.FontStyle, PillTitle.FontWeight, PillTitle.FontStretch);
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        double Measure(string text, Typeface face, double size) =>
            new FormattedText(text ?? "", System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, face, size, Brushes.White, dpi).WidthIncludingTrailingWhitespace;
        double title = Measure(PillTitle.Text, typeface, PillTitle.FontSize);
        double time = Measure(PillTime.Text, new Typeface(PillTime.FontFamily, PillTime.FontStyle, PillTime.FontWeight, PillTime.FontStretch), PillTime.FontSize);
        _pillEqualizer.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double equalizer = PillEqualizerSlot.Visibility == Visibility.Visible ? 10 + _pillEqualizer.DesiredSize.Width : 0;
        // Left inset, cover and its gap, title, gap and clock, equaliser, right inset.
        double needed = 6 + PillCover.Width + 10 + title + 10 + time + equalizer + 14 + 4;
        double width = Math.Clamp(Math.Ceiling(needed), MediaPillMinWidth, MediaPillMaxWidth);
        if (Math.Abs(width - _mediaPillWidth) < 0.5)
            return;
        _mediaPillWidth = width;
        if (_mode is Mode.Media or Mode.Activity)
            Retarget();
    }

    // A track is loaded (or just went away): the closed pill wears the cover's colours.
    bool MediaLoaded => _mediaPillWanted && (_media.Current != null || _mediaGrace.IsEnabled);

    void Retarget(bool snap = false)
    {
        var (width, height, radius, ear) = TargetOf(_mode);
        bool island = IsIsland;
        _gap.Target = island ? IslandGap : 0;
        if (island)
            ear = 0;
        _pillBackdrop.Target = MediaLoaded && _mode is Mode.Media or Mode.Activity ? 1 : 0;
        if (snap)
            _pillBackdrop.Snap(_pillBackdrop.Target);
        CatchZone.Width = width + 80;
        CatchZone.Height = 12;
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
            _gap.Snap(_gap.Target);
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

    static double EaseOut(double t) => 1 - Math.Pow(1 - Math.Clamp(t, 0, 1), 3);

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
        moving |= _gap.Step(dt, SpringSpec.Fade);
        moving |= _light.Step(dt, SpringSpec.Fade);
        moving |= _crossfade.Step(dt, SpringSpec.Fade);
        moving |= _contentPop.Step(dt, _entranceSpring);
        moving |= _pillBackdrop.Step(dt, SpringSpec.Fade);

        // Outgoing content shrinks, blurs and is gone within the first third; incoming content fades in at once,
        // sharpens and pops up to size (the pop spring may overshoot a touch) while drifting into place.
        double p = Math.Clamp(_crossfade.Value, 0, 1);
        double pop = _contentPop.Value;
        foreach (var layer in _layers.Values)
        {
            double opacity, scale, blur;
            if (layer.Incoming)
            {
                // Content that was already on screen (a change mid-animation) only finishes what is left.
                double travel = 1 - layer.StartOpacity;
                opacity = layer.StartOpacity + travel * p;
                layer.Shift.Y = -_entranceDrift * (1 - EaseOut(p)) * travel;
                scale = 1 - (1 - _entranceScaleFrom) * (1 - pop) * travel;
                blur = ContentBlur * (1 - EaseOut(p)) * travel;
            }
            else
            {
                double gone = Math.Min(1, p / OutgoingShare);
                opacity = layer.StartOpacity * (1 - gone);
                layer.Shift.Y = 0;
                scale = 1 - 0.08 * gone;
                blur = ContentBlur * gone;
            }
            layer.Scale.ScaleX = scale;
            layer.Scale.ScaleY = scale;
            SetBlur(layer, opacity > 0.001 ? blur : 0);
            layer.Element.Opacity = opacity;
            layer.Element.Visibility = opacity > 0.001 ? Visibility.Visible : Visibility.Hidden;
        }

        moving |= StepPanelSwap(dt);
        SyncMediaGlowSize();
        ApplyGeometry();
        if (!moving)
        {
            CompositionTarget.Rendering -= OnFrame;
            _animating = false;
            OnSettled();
        }
    }

    // The blur is only attached while it shows, so settled content stays sharp and cheap to draw.
    static void SetBlur(Layer layer, double radius)
    {
        if (radius < 0.3)
        {
            if (layer.Element.Effect != null)
                layer.Element.Effect = null;
            return;
        }
        layer.Blur.Radius = radius;
        if (layer.Element.Effect != layer.Blur)
            layer.Element.Effect = layer.Blur;
    }

    void OnSettled()
    {
        if (_mode != Mode.Expanded)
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

        // The island floats under the screen's edge with all four corners round; the notch hangs from it.
        double gap = Math.Max(0, _gap.Value);
        _stageShift.Y = gap;
        _gapCatcher.Height = gap;
        _gapCatcher.Width = w;
        _gapCatcher.Margin = new Thickness(0, -gap, 0, 0);
        double topRadius = r * Math.Clamp(gap / IslandGap, 0, 1);
        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        if (topRadius > 0.5)
        {
            ear = 0;
            ctx.BeginFigure(new Point(x0 + topRadius, 0), true, true);
            ctx.LineTo(new Point(x1 - topRadius, 0), true, false);
            ctx.ArcTo(new Point(x1, topRadius), new Size(topRadius, topRadius), 0, false, SweepDirection.Clockwise, true, false);
            ctx.LineTo(new Point(x1, h - r), true, false);
            ctx.ArcTo(new Point(x1 - r, h), new Size(r, r), 0, false, SweepDirection.Clockwise, true, false);
            ctx.LineTo(new Point(x0 + r, h), true, false);
            ctx.ArcTo(new Point(x0, h - r), new Size(r, r), 0, false, SweepDirection.Clockwise, true, false);
            ctx.LineTo(new Point(x0, topRadius), true, false);
            ctx.ArcTo(new Point(x0 + topRadius, 0), new Size(topRadius, topRadius), 0, false, SweepDirection.Clockwise, true, false);
        }
        else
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

        bool backdrop = _shownView == _mediaView && _mediaView.Backdrop.Visibility == Visibility.Visible;
        BackdropHost.Visibility = backdrop ? Visibility.Visible : Visibility.Collapsed;
        if (backdrop)
        {
            BackdropHost.Margin = new Thickness(x0 - ear, 0, 0, 0);
            BackdropHost.Width = w + 2 * ear;
            BackdropHost.Height = h;
            var local = geometry.Clone();
            local.Transform = new TranslateTransform(-(x0 - ear), 0);
            local.Freeze();
            BackdropHost.Clip = local;
            BackdropHost.Opacity = ExpandedLayer.Opacity * _mediaView.Opacity;
        }
    }

    // ---------------------------------------------------------------- Tabs inside the panel

    // Switching tabs while open: the old tab fades out, then the new one takes its place, the island springs to the
    // new height and the new tab fades in while drifting up.
    void ShowTab(FrameworkElement view)
    {
        if (view == _shownView && _pendingView == null)
            return;
        if (_mode != Mode.Expanded)
        {
            SwapTo(view);
            _panelFade.Snap(1);
            ApplyPanelFade();
            return;
        }
        _pendingView = view;
        _panelFade.Target = 0;
        EnsureAnimating();
    }

    void SelectTab(FrameworkElement view)
    {
        foreach (var (tab, shown) in _tabs)
            tab.IsChecked = shown == view;
        ShowTab(view);
    }

    void SwapTo(FrameworkElement view)
    {
        if (_shownView != null && _shownView != view)
        {
            _shownView.Visibility = Visibility.Collapsed;
            _shownView.Opacity = 0;
        }
        _shownView = view;
        view.Visibility = Visibility.Visible;
        SyncViewsActive();
        SyncPanelStyle();
    }

    bool StepPanelSwap(double dt)
    {
        bool moving = _panelFade.Step(dt, SpringSpec.Panel);
        if (_pendingView != null && _panelFade.Value < 0.03)
        {
            var next = _pendingView;
            _pendingView = null;
            SwapTo(next);
            _panelFade.Snap(0);
            _panelFade.Target = 1;
            moving = true;
        }
        ApplyPanelFade();
        return moving;
    }

    void ApplyPanelFade()
    {
        if (_shownView == null)
            return;
        double p = Math.Clamp(_panelFade.Value, 0, 1);
        _shownView.Opacity = p;
        if (_shownView.RenderTransform is TranslateTransform shift)
            shift.Y = _pendingView == null ? DriftPixels * (1 - EaseOut(p)) : 0;
    }

    void SyncViewsActive()
    {
        bool open = _mode == Mode.Expanded;
        foreach (var (_, view) in _tabs)
            (view as IPanelView)?.SetActive(open && view == _shownView);
    }

    // In light mode the notifications tab turns white; the closed pill, alerts and the media card stay black.
    void SyncPanelStyle()
    {
        string style = _settings.GetString("panelStyle");
        bool lightTheme = ForceLightPanel || style == "light" || (style == "system" && _screen != null && _screen.SystemUsesLightTheme);
        bool light = lightTheme && _mode == Mode.Expanded && _shownView != _mediaView;
        _light.Target = light ? 1 : 0;
        if (light != _isLightPanel)
        {
            _isLightPanel = light;
            ExpandedLayer.Resources.MergedDictionaries.Clear();
            ExpandedLayer.Resources.MergedDictionaries.Add(light ? _lightPanel : _darkPanel);
        }
        EnsureAnimating();
    }

    // ---------------------------------------------------------------- Media pill

    // The media pill stays while a track is loaded, playing or paused; the clock comes back a moment after the
    // last player goes away, so a gap between tracks never flickers.
    void OnMediaChanged()
    {
        var track = _media.Current;
        if (track != null)
        {
            _mediaGrace.Stop();
            _mediaPillWanted = true;
            SyncMediaPill(track);
        }
        else if (_mediaPillWanted && !_mediaGrace.IsEnabled)
        {
            _mediaGrace.Start();
        }
        if (_screen != null && _screen.IsFullscreen)
        {
            OnScreenChanged();
            // A pause ends the strip once its grace has passed, with no further word from the player.
            _stripCheck.Stop();
            _stripCheck.Start();
        }
        if (_mode is Mode.Compact or Mode.Slim or Mode.Media)
            SetMode(RestingMode());
        SyncPillEqualizer();
        Retarget();
    }

    void SyncMediaPill(MediaTrack track)
    {
        if (track == null)
            return;
        if (track.Title != _pillTitleText)
        {
            _pillTitleText = track.Title;
            PillTitle.Text = track.Title;
            PillTitle.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(260)));
        }
        object coverKey = (object)track.Cover ?? track.AppIcon;
        if (coverKey != _pillCoverSource)
        {
            _pillCoverSource = coverKey;
            // Video thumbnails keep their wide shape, so the whole picture shows instead of a dark middle slice.
            double aspect = track.Cover != null ? Math.Clamp((double)track.Cover.PixelWidth / Math.Max(1, track.Cover.PixelHeight), 1, 16.0 / 9.0) : 1;
            PillCover.Width = Math.Round(PillCover.Height * aspect);
            PillCover.CornerRadius = new CornerRadius(aspect > 1.2 ? 6 : 7);
            if (track.Cover != null)
                PillCover.Background = new ImageBrush(track.Cover) { Stretch = Stretch.UniformToFill };
            else if (track.AppIcon != null)
                PillCover.Background = new ImageBrush(track.AppIcon) { Stretch = Stretch.Uniform };
            else
                PillCover.Background = new SolidColorBrush(Color.FromArgb(51, 255, 255, 255));
            var pop = new DoubleAnimation(0.6, 1, TimeSpan.FromMilliseconds(420))
            {
                EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.5 },
            };
            PillCoverScale.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
            PillCoverScale.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
        }
        SetPillBackdrop(track);
        _pillEqualizer.Tint = track.Tint ?? Colors.White;
        FitMediaPill();
    }

    ImageSource _pillCover;

    // The pill shows the blurred cover; without a cover it glows in a flat colour from the player.
    void SetPillBackdrop(MediaTrack track)
    {
        var cover = track?.Cover;
        if (_pillCover != cover)
        {
            _pillCover = cover;
            PillBackdropImage.Source = CoverBlur.Of(cover, 34, 480);
            PillBackdropImage.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(500)));
        }
        var c = track?.Glow ?? Color.FromRgb(0x3a, 0x3a, 0x3c);
        PillBackdropFill.Fill = new SolidColorBrush(Color.FromArgb(cover == null ? (byte)150 : (byte)255, c.R, c.G, c.B));
    }

    // The pill's backdrop and media content span the island's live size, so they follow the spring instead of
    // popping to the final size.
    void SyncMediaGlowSize()
    {
        double ear = Math.Max(0, _ear.Value);
        double width = Math.Max(0, _width.Value + 2 * ear), height = Math.Max(0, _height.Value);
        double backdrop = Math.Clamp(_pillBackdrop.Value, 0, 1);
        PillBackdrop.Opacity = backdrop;
        PillBackdrop.Visibility = backdrop > 0.001 ? Visibility.Visible : Visibility.Hidden;
        if (backdrop > 0.001)
        {
            PillBackdrop.Width = width;
            PillBackdrop.Height = height;
        }
        if (MediaPillLayer.Visibility == Visibility.Visible)
        {
            MediaPillLayer.Width = width;
            MediaPillLayer.Height = height;
            MediaPillContent.Margin = new Thickness(ear + 6, 0, ear + 14, 0);
        }
    }

    void SyncPillEqualizer()
    {
        var track = _media.Current;
        bool show = _settings.GetBool("equalizer") && track != null && track.IsPlaying;
        PillEqualizerSlot.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        FitMediaPill();
        _pillEqualizer.IsPlaying = show && _mode == Mode.Media && IsVisible;
    }

    bool IsIsland => _forceIsland || _settings.GetString("shape") == "island";

    // The pill's visualizer is picked in Appearance; the music card's keeps the equalizer style.
    void ApplyEqualizerLook() =>
        _pillEqualizer.SetLook(_settings.GetString("pillVisualizer"), _settings.GetString("equalizerSize"),
            NotchSettings.MotionSpeeds[_settings.GetString("equalizerSpeed")]);

    // ---------------------------------------------------------------- Notifications

    // A new notification pops the notch open as an island alert: the app's icon, the title and one line of text,
    // for five seconds. Not while the list is already on screen, or with alerts off.
    void OnNotificationArrived(NotificationItem item)
    {
        if (item == null || !_settings.GetBool("alerts") || !CanPop)
            return;
        if (_mode == Mode.Expanded && _shownView == _notificationsView)
        {
            _notifications.MarkAllRead();
            return;
        }
        string title = string.IsNullOrWhiteSpace(item.Title) ? (string.IsNullOrWhiteSpace(item.AppName) ? "Notification" : item.AppName) : item.Title;
        string detail = string.IsNullOrWhiteSpace(item.Body) ? item.AppName : item.Body.Replace('\n', ' ');
        ShowAlert(new AlertInfo(Icons.Info, title, detail, NotificationAlertSeconds, Image: item.AppIcon, Notification: true));
    }

    // A plain alert keeps one short line in a fixed box; a dynamic one wraps the whole message over a few lines in a
    // wider, taller box.
    void FitAlert(bool dynamic)
    {
        AlertDetail.TextWrapping = dynamic ? TextWrapping.Wrap : TextWrapping.NoWrap;
        AlertDetail.TextTrimming = dynamic ? TextTrimming.None : TextTrimming.CharacterEllipsis;
        AlertDetail.MaxHeight = dynamic ? AlertDetail.FontSize * 1.4 * DynamicAlertMaxLines : double.PositiveInfinity;
        AlertTexts.MaxWidth = dynamic ? DynamicAlertTextWidth : 330;
        AlertLayer.Width = dynamic ? DynamicAlertWidth : AlertWidth;
        AlertLayer.Height = double.NaN;
        AlertLayer.Measure(new Size(AlertLayer.Width, double.PositiveInfinity));
        _alertWidth = AlertLayer.Width;
        _alertHeight = dynamic ? Math.Max(AlertHeight, Math.Ceiling(AlertLayer.DesiredSize.Height)) : AlertHeight;
        AlertLayer.Height = _alertHeight;
    }

    // How a pop-up arrives: it drifts in from above, grows from a smaller size, or does both with a livelier spring.
    void SetEntrance(string animation)
    {
        (_entranceDrift, _entranceScaleFrom, _entranceSpring) = animation switch
        {
            "slide" => (22.0, 1.0, SpringSpec.Panel),
            "pop" => (0.0, 0.7, SpringSpec.Pop),
            "bounce" => (16.0, 0.8, new SpringSpec(0.5, 0.42)),
            _ => (DriftPixels, ContentScaleFrom, SpringSpec.Pop),
        };
    }

    // The closed notch shows the unread count, the newest unread app's icon, or nothing, as chosen in Appearance.
    void SyncClosedBadge()
    {
        string choice = _settings.GetString("closedBadge");
        int unread = _notifications.UnreadCount;
        CompactBadge.Visibility = choice == "number" && unread > 0 ? Visibility.Visible : Visibility.Collapsed;
        CompactBadgeText.Text = unread > 99 ? "99+" : unread.ToString();
        var newest = _notifications.Items.FirstOrDefault(item => item.AppIcon != null);
        CompactAppIcon.Source = newest?.AppIcon;
        CompactAppIcon.Visibility = choice == "icon" && unread > 0 && newest != null ? Visibility.Visible : Visibility.Collapsed;
    }

    // ---------------------------------------------------------------- Header status

    // At the open header's right end: the battery. The time shows only on the closed notch and on Home's large clock.
    // Right-docked children line up from the right edge in the order they are added, so the battery goes in first,
    // then the app switcher's title slot that BuildSwitcher docked already. The operating mode has no button here: a
    // mode picked in Armoury Crate or with Fn+F5 pops up in the notch.
    const double TabSize = 28;
    const double TabGap = 6;

    void BuildHeaderStatus()
    {
        var battery = new BatteryBadge(_power) { Margin = new Thickness(8, 0, 0, 0) };
        DockPanel.SetDock(battery, Dock.Right);
        Header.Children.Insert(1, battery);
    }

    // ---------------------------------------------------------------- App switcher

    // A header button beside the control centre: scroll over it to step through the open apps, front to back, each one
    // brought to the front as it comes up, with its icon in the button and its title in the header. A click goes back
    // to the previous app, like a quick Alt+Tab.
    ToggleButton BuildSwitcher()
    {
        _switchGlyph = Icons.Glyph(Icons.TaskView, 15);
        _switchGlyph.HorizontalAlignment = HorizontalAlignment.Center;
        _switchGlyph.VerticalAlignment = VerticalAlignment.Center;
        _switchIcon = new Image { Width = 18, Height = 18, Visibility = Visibility.Collapsed };
        RenderOptions.SetBitmapScalingMode(_switchIcon, BitmapScalingMode.HighQuality);
        var button = new ToggleButton
        {
            Style = (Style)FindResource("HeaderButton"),
            Content = new Grid { Children = { _switchGlyph, _switchIcon } },
            ToolTip = "Switch apps: scroll here, or click for the previous app",
            Width = TabSize,
            Height = TabSize,
            Margin = new Thickness(TabGap, 0, 0, 0),
        };
        button.Click += (_, _) =>
        {
            button.IsChecked = false;
            StepApps(1, fresh: true);
        };
        button.PreviewMouseWheel += (_, e) =>
        {
            e.Handled = true;
            // A touchpad sends small steps; one app per notch's worth of them.
            _switchWheel += e.Delta;
            while (Math.Abs(_switchWheel) >= 120)
            {
                int direction = _switchWheel < 0 ? 1 : -1;
                _switchWheel += direction * 120;
                StepApps(direction, fresh: false);
            }
        };
        _stripCheck.Tick += (_, _) =>
        {
            _stripCheck.Stop();
            if (_screen != null && _screen.IsFullscreen)
                OnScreenChanged();
        };
        _release.Tick += (_, _) =>
        {
            _release.Stop();
            if (_mode != Mode.Expanded)
                GC.Collect(2, GCCollectionMode.Forced, blocking: false);
        };
        _switchReset.Tick += (_, _) =>
        {
            _switchReset.Stop();
            _switchList = null;
            _switchWheel = 0;
            _switchIcon.Visibility = Visibility.Collapsed;
            _switchGlyph.Visibility = Visibility.Visible;
            _switchLabel.Visibility = Visibility.Collapsed;
            HeaderTime.Opacity = 1;
        };

        // The title shows where the clock is, for as long as the switching goes on.
        Header.Children.Remove(HeaderTime);
        var right = new Grid { Children = { HeaderTime, _switchLabel } };
        DockPanel.SetDock(right, Dock.Right);
        Header.Children.Add(right);
        _switchLabel.SetResourceReference(TextBlock.ForegroundProperty, "Fg");
        return button;
    }

    // The list is taken once when switching starts, so the order holds while the apps come to the front in turn.
    void StepApps(int direction, bool fresh)
    {
        if (fresh || _switchList == null)
        {
            _switchList = AppWindows.List();
            _switchIndex = 0;
        }
        _switchReset.Stop();
        _switchReset.Start();
        if (_switchList.Count < 2)
        {
            ShowSwitchLabel(_switchList.Count == 0 ? "No apps open" : "No other apps open");
            return;
        }
        int count = _switchList.Count;
        _switchIndex = ((_switchIndex + direction) % count + count) % count;
        var target = _switchList[_switchIndex];
        AppWindows.Activate(target.Handle);
        var icon = AppWindows.IconOf(target.Handle);
        _switchIcon.Source = icon;
        _switchIcon.Visibility = icon != null ? Visibility.Visible : Visibility.Collapsed;
        _switchGlyph.Visibility = icon != null ? Visibility.Collapsed : Visibility.Visible;
        ShowSwitchLabel(target.Title);
    }

    void ShowSwitchLabel(string text)
    {
        _switchLabel.Text = text;
        _switchLabel.Visibility = Visibility.Visible;
        HeaderTime.Opacity = 0;
    }

    // ---------------------------------------------------------------- AI agent sessions

    void SyncAgentDot()
    {
        var summary = _agents.Summary;
        _agentDot.Visibility = summary == null ? Visibility.Collapsed : Visibility.Visible;
        // It only pulses while the closed notch shows it, not behind the open panel, a pill or an alert.
        if (summary is AgentState state)
            AgentDot.Paint(_agentDot, state, pulse: _mode == Mode.Compact && IsVisible);
        else
            _agentDot.BeginAnimation(OpacityProperty, null);
        // Centred in the window like the pill, then moved to the pill's left end.
        _agentDot.Margin = new Thickness(0, 0, 2 * (CompactWidth / 2 - 18), 0);
    }

    // Like notch-island: a session that starts waiting for you, or finishes its work, pops an alert.
    void OnAgentStateChanged(AgentSession session, AgentState before)
    {
        if (!_settings.GetBool("alerts") || !CanPop)
            return;
        if (session.State == AgentState.Waiting)
            ShowAlert(new AlertInfo(Icons.Warning, $"{session.Name} needs you", session.Label, NotificationAlertSeconds, IconBrush: StateColors.Waiting));
        else if (before == AgentState.Busy && session.State == AgentState.Idle)
            ShowAlert(new AlertInfo(Icons.Check, $"{session.Name} is done", "Finished working", NotificationAlertSeconds, IconBrush: StateColors.Idle));
    }

    // ---------------------------------------------------------------- Clock, volume, activities

    void UpdateClock()
    {
        var now = DateTime.Now;
        bool is24 = _settings.GetBool("clock24h");
        string time = now.ToString(is24 ? "HH:mm" : "h:mm");
        // The resting notch reads like a phone's status bar: "10:30 AM".
        CompactTime.Text = is24 ? time : now.ToString("h:mm tt", System.Globalization.CultureInfo.InvariantCulture);
        PillTime.Text = time;
        if (_mediaPillWanted)
            FitMediaPill();
        HeaderTime.Text = time;
        _clockTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(200, 60000 - now.Second * 1000 - now.Millisecond + 30));
        _clockTimer.Start();
    }

    // The volume keys (or another app) show the level in the pill; the notch's own slider does not.
    void OnVolumeChanged(bool own)
    {
        if (own || DateTime.Now < _audioQuietUntil || !_settings.GetBool("osd") || !IsVisible || _mode == Mode.Expanded)
            return;
        double level = _audio.IsMuted ? 0 : _audio.Volume;
        string glyph = level <= 0 ? Icons.Mute : level < 0.34 ? Icons.VolumeLow : level < 0.67 ? Icons.VolumeMid : Icons.VolumeHigh;
        ShowActivity(new ActivityInfo(glyph, "", $"{Math.Round(_audio.Volume * 100)}%", level, 1.5, LevelBrush: Brushes.White));
    }

    // Brightness keys and the quick settings slider show the level the same way as volume.
    void OnBrightnessChanged(double level)
    {
        if (DateTime.Now < _audioQuietUntil || !_settings.GetBool("osd") || !IsVisible || _mode == Mode.Expanded)
            return;
        ShowActivity(new ActivityInfo(Icons.Brightness, "", $"{Math.Round(level * 100)}%", level, 1.5, LevelBrush: Brushes.White));
    }

    void PopActivityIcon()
    {
        var pop = new DoubleAnimation(0.3, 1, TimeSpan.FromMilliseconds(420))
        {
            BeginTime = TimeSpan.FromMilliseconds(80),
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

    void SyncSystemOsd()
    {
        if (_systemOsd == null)
            return;
        _systemOsd.Active = IsVisible && _settings.GetBool("osd");
        _systemOsd.QuickSettingsActive = IsVisible && _settings.GetBool("quickSettings");
    }

    // Win+A: the control centre opens and stays open, without the pointer on it, until the pointer has been over it
    // and leaves, another window is picked, or Win+A is pressed again.
    void ToggleControlCentre()
    {
        if (_mode == Mode.Expanded && _shownView == _controlView)
        {
            _pinned = false;
            _hovering = CursorOverNotch();
            if (!_hovering)
                SetMode(RestingMode());
            return;
        }
        foreach (var (tab, view) in _tabs)
            tab.IsChecked = view == _controlView;
        _pinned = true;
        if (_mode == Mode.Expanded)
            ShowTab(_controlView);
        else
        {
            _pendingView = null;
            SwapTo(_controlView);
            _panelFade.Snap(1);
            ApplyPanelFade();
            SetMode(Mode.Expanded);
        }
    }

    void OnSettingChanged(string key)
    {
        switch (key)
        {
            case "osd" or "quickSettings":
                SyncSystemOsd();
                break;
            case "accent":
                App.ApplyAccent(_settings.Accent);
                break;
            case "panelStyle":
                SyncPanelStyle();
                break;
            case "pillSize":
                SyncAgentDot();
                Retarget();
                break;
            case "shape":
                Retarget();
                break;
            case "closedBadge":
                SyncClosedBadge();
                break;
            case "pillVisualizer":
                ApplyEqualizerLook();
                SyncPillEqualizer();
                break;
            case "panelWidth":
                ExpandedLayer.Width = NotchSettings.PanelWidths[_settings.GetString("panelWidth")];
                Retarget();
                break;
            case "clock24h":
                UpdateClock();
                break;
            case "slimOverMaximized":
                if (_mode is Mode.Compact or Mode.Slim)
                    SetMode(RestingMode());
                break;
            case "slimStrip":
                if (_mode is Mode.Compact or Mode.Slim or Mode.Media)
                    SetMode(RestingMode());
                break;
            case "equalizer":
                SyncPillEqualizer();
                break;
            case "equalizerStyle" or "equalizerSize" or "equalizerSpeed":
                ApplyEqualizerLook();
                SyncPillEqualizer();
                break;
            case "startWithWindows":
                App.SetStartWithWindows(_settings.GetBool("startWithWindows"));
                break;
        }
    }

    // ---------------------------------------------------------------- Offscreen snapshots (--snapshot)

    // Renders one state of the island to a PNG without showing a window: "compact", "pill" (the media pill),
    // "media" or "notifications". Used to check layouts while developing.
    public bool ForceLightPanel { get; set; }

    public void PrepareSnapshot(string target)
    {
        LayoutStage();
        switch (target)
        {
            case "compact":
                SetMode(Mode.Compact);
                break;
            case "island":
                _forceIsland = true;
                SetMode(Mode.Compact, force: true);
                break;
            case "pill":
                if (_media.Current != null)
                    SyncMediaPill(_media.Current);
                else
                {
                    PillTitle.Text = "Nothing playing";
                    PillBackdropFill.Fill = new SolidColorBrush(Color.FromRgb(0xd8, 0x4a, 0x1b));
                    _mediaPillWanted = true;
                    _mediaGrace.Start();
                }
                PillEqualizerSlot.Visibility = Visibility.Visible;
                SetMode(Mode.Media);
                break;
            case "charging" when _mode != Mode.Event:
                ShowEvent(LiveEvents.Charging(true, 0.78), LiveEvents.ChargeWidth, LiveEvents.ChargeHeight, 30);
                break;
            case "earbuds" when _mode != Mode.Event:
                ShowEvent(LiveEvents.DeviceConnected("Noise Buds N1 Pro", 76), LiveEvents.DeviceWidth, LiveEvents.DeviceHeight, 30);
                break;
            case "update" when _mode != Mode.Event:
                ShowEvent(LiveEvents.UpdateAvailable("2.3.0", true, () => { }, () => { }), LiveEvents.UpdateWidth, LiveEvents.UpdateHeight, 30, holdOnHover: true);
                break;
            case "headphones" when _mode != Mode.Event:
                ShowEvent(LiveEvents.DeviceConnected("Sony WH-1000XM5", 54, 6), LiveEvents.DeviceWidth, LiveEvents.DeviceHeight, 30);
                break;
            case "speaker" when _mode != Mode.Event:
                ShowEvent(LiveEvents.DeviceConnected("JBL Flip 6", 15, 5), LiveEvents.DeviceWidth, LiveEvents.DeviceHeight, 30);
                break;
            case "mode" when _mode != Mode.Event:
                ShowEvent(LiveEvents.ModeChanged(PerformanceMode.Turbo), LiveEvents.ModeWidth, LiveEvents.ModeHeight, 30);
                break;
            case "charging" or "earbuds" or "headphones" or "speaker" or "update" or "mode":
                break;
            case "alert":
                ShowAlert(new AlertInfo(Icons.Info, "Ravana", "Are you coming tonight? Bring the tickets and the charger.", 30));
                break;
            default:
                if (target == "clipboard" && _clipboard.Items.Count == 0)
                    AddClipboardSamples();
                if (target == "notifications")
                    _notifications.UseSample(new[]
                    {
                        new NotificationItem { Id = 1, AppName = "Messages", Title = "Ravana", Body = "Are you coming tonight? Bring the tickets and the charger.", Time = DateTime.Now.AddMinutes(-2) },
                        new NotificationItem { Id = 2, AppName = "Calendar", Title = "Stand-up in 10 minutes", Body = "Room 4 and online", Time = DateTime.Now.AddMinutes(-9) },
                        new NotificationItem { Id = 3, AppName = "Mail", Title = "Your order has shipped", Body = "It should arrive on Friday.", Time = DateTime.Now.AddMinutes(-40) },
                        new NotificationItem { Id = 4, AppName = "Photos", Title = "Memories from last year", Body = "12 photos from the trip", Time = DateTime.Now.AddHours(-3) },
                        new NotificationItem { Id = 5, AppName = "Updates", Title = "Restart to finish", Body = "Windows will restart tonight.", Time = DateTime.Now.AddHours(-5) },
                    });
                if (target == "players")
                    _media.UseSample(new[]
                    {
                        new MediaTrack { SessionId = "browser", AppName = "Brave", Title = "Lo-fi beats to study to", Artist = "Night Radio", IsPlaying = true, Duration = TimeSpan.FromMinutes(62), Position = TimeSpan.FromMinutes(14), CanSeek = true },
                        new MediaTrack { SessionId = "music", AppName = "Spotify", Title = "Midnight City", Artist = "M83", IsPlaying = true, Duration = TimeSpan.FromSeconds(243), Position = TimeSpan.FromSeconds(81), CanSeek = true, CanNext = true, CanPrevious = true },
                        new MediaTrack { SessionId = "browser#2", AppName = "Brave", Title = "How rockets land", Artist = "Science Channel", Duration = TimeSpan.FromMinutes(12) },
                    });
                SetMode(Mode.Expanded);
                var tab = _tabs.FirstOrDefault(t => t.View == (target switch { "notifications" => (FrameworkElement)_notificationsView, "home" => _homeView, "clipboard" => _clipboardView, "web" => _webView, "appearance" => _appearanceView, "usage" => _usageView ?? (FrameworkElement)_mediaView, "control" or "power" or "arrange" or "wifi" or "bluetooth" or "output" or "project" or "accessibility" => _controlView, _ => _mediaView }));
                foreach (var (other, _) in _tabs)
                    other.IsChecked = other == tab.Tab;
                _pendingView = null;
                SwapTo(tab.View);
                _panelFade.Snap(1);
                ApplyPanelFade();
                if (target == "arrange")
                    _controlView.Arrange();
                if (target == "power")
                    _controlView.OpenPowerMenu();
                if (Enum.TryParse<QuickListCard.ListKind>(target, ignoreCase: true, out var list) && list != QuickListCard.ListKind.None)
                    _controlView.OpenList(list);
                break;
        }
    }

    public void SaveSnapshot(string path)
    {
        if (ForceLightPanel && _mode == Mode.Expanded && _shownView != _mediaView)
        {
            ExpandedLayer.Resources.MergedDictionaries.Clear();
            ExpandedLayer.Resources.MergedDictionaries.Add(_lightPanel);
            _light.Target = 1;
        }
        LayoutStage();
        Retarget(snap: true);
        _crossfade.Snap(1);
        var target = LayerOf(_mode);
        foreach (var layer in _layers.Values)
        {
            bool shown = layer == target;
            layer.Element.Opacity = shown ? 1 : 0;
            layer.Element.Visibility = shown ? Visibility.Visible : Visibility.Hidden;
            layer.Shift.Y = 0;
            layer.Scale.ScaleX = 1;
            layer.Scale.ScaleY = 1;
            layer.Element.Effect = null;
        }
        _contentPop.Snap(1);
        PillBackdropImage.BeginAnimation(OpacityProperty, null);
        PillBackdropImage.Opacity = 1;
        _light.Snap(_light.Target);
        SyncMediaGlowSize();
        ApplyGeometry();
        LayoutStage();

        double height = _mode == Mode.Expanded ? _height.Value + 20 : 70;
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
        if (_hwnd != IntPtr.Zero)
            Native.RemoveClipboardFormatListener(_hwnd);
        _screen?.Dispose();
        foreach (var disposable in new IDisposable[] { _systemOsd, _mediaView, _media, _notifications, _brightness, _power, _performance, _bluetooth, _usage })
        {
            try
            {
                disposable.Dispose();
            }
            catch
            {
            }
        }
    }
}
