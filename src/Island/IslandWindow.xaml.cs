using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using NotchIsland.Core;
using NotchIsland.Interop;
using NotchIsland.Services;
using NotchIsland.Services.Media;
using NotchIsland.Views;
using NotchIsland.Views.Media;

namespace NotchIsland.Island;

// The notch: a black pill at the top centre of the primary screen. It shows the time, turns into a wider media pill
// while something plays, grows for alerts and live activities, and opens into a panel on hover.
//
// Motion: the island's width and height ride a lively spring when growing and a calm one when shrinking; corners
// and the content crossfade ride a softer spring. On every change the old content fades out within the first
// third of the crossfade while the new content fades in at once and drifts up into place.
public partial class IslandWindow : Window, IIslandHost
{
    enum Mode { Compact, Slim, Media, Alert, Activity, Expanded }

    const double PillHeight = 32;
    const double MediaPillHeight = 34;
    const double MediaPillWidth = 380;
    const double AlertWidth = 420;
    const double AlertHeight = 60;
    const double ActivityWidth = 340;
    const double ActivityBarWidth = 110;
    const double CompactRadius = 14;
    const double MediaRadius = 16;
    const double OpenRadius = 26;
    const double CompactEar = 8;
    const double OpenEar = 14;
    const double SlimHeight = 6;
    const double CompactWindowHeight = 96;
    const double DriftPixels = 9;
    const double OutgoingShare = 0.3;
    const int ExpandDelayMs = 150;
    const int CollapseDelayMs = 350;
    const int MediaGraceMs = 4000;

    sealed class Layer
    {
        public FrameworkElement Element;
        public bool Incoming;
        public double StartOpacity;
        public TranslateTransform Shift = new();
    }

    readonly NotchSettings _settings;
    readonly Spring _width = new(190);
    readonly Spring _height = new(PillHeight);
    readonly Spring _radius = new(CompactRadius);
    readonly Spring _ear = new(CompactEar);
    readonly Spring _light = new(0);
    readonly Spring _crossfade = new(1);
    readonly Spring _panelFade = new(1);
    readonly Dictionary<Mode, Layer> _layers = new();
    readonly SolidColorBrush _surfaceBrush = new(Colors.Black);
    readonly ResourceDictionary _darkPanel = new() { Source = new Uri("pack://application:,,,/src/Themes/Dark.xaml") };
    readonly ResourceDictionary _lightPanel = new() { Source = new Uri("pack://application:,,,/src/Themes/Light.xaml") };

    Mode _mode = Mode.Compact;
    bool _animating;
    TimeSpan _lastFrame;
    bool _isTall;
    bool _hovering;
    bool _hasAlert, _hasActivity;
    bool _isLightPanel;
    IntPtr _hwnd;
    IntPtr _previousForeground;
    double _dpiScale = 1;

    readonly DispatcherTimer _hoverTimer = new();
    readonly DispatcherTimer _alertTimer = new();
    readonly DispatcherTimer _activityTimer = new();
    readonly DispatcherTimer _clockTimer = new();
    readonly DispatcherTimer _mediaGrace = new() { Interval = TimeSpan.FromMilliseconds(MediaGraceMs) };

    ScreenWatcher _screen;
    readonly MediaService _media;
    readonly AudioService _audio = AudioService.Default;
    DateTime _audioQuietUntil = DateTime.Now.AddSeconds(2);
    bool _mediaPillWanted;
    object _pillCoverSource;
    string _pillTitleText;

    // Tabs of the open panel
    MediaView _mediaView;
    CalendarStripView _calendarView;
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
        Surface.Fill = _surfaceBrush;
        ExpandedLayer.Resources.MergedDictionaries.Add(_darkPanel);
        ExpandedLayer.Width = NotchSettings.PanelWidths[settings.GetString("panelWidth")];
        ActivityTrackSlot.Content = _activityBar;
        PillEqualizerSlot.Content = _pillEqualizer;
        RenderOptions.SetBitmapScalingMode(PillCover, BitmapScalingMode.HighQuality);

        _layers[Mode.Compact] = new Layer { Element = CompactLayer };
        _layers[Mode.Media] = new Layer { Element = MediaPillLayer };
        _layers[Mode.Alert] = new Layer { Element = AlertLayer };
        _layers[Mode.Activity] = new Layer { Element = ActivityLayer };
        _layers[Mode.Expanded] = new Layer { Element = ExpandedLayer };
        foreach (var layer in _layers.Values)
        {
            layer.Element.Opacity = 0;
            layer.Element.IsHitTestVisible = false;
            layer.Element.RenderTransform = layer.Shift;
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
        AlertTitle.Text = alert.Title;
        AlertDetail.Text = alert.Detail;
        AlertDetail.Visibility = string.IsNullOrEmpty(alert.Detail) ? Visibility.Collapsed : Visibility.Visible;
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

    public void CloseMenus() { }

    public void Collapse()
    {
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
        _calendarView = new CalendarStripView();
        BackdropHost.Children.Add(_mediaView.Backdrop);

        AddTab("Media", Icons.Music, _mediaView);
        AddTab("Calendar", Icons.Calendar, _calendarView);
        _tabs[0].Tab.IsChecked = true;
        _shownView = _mediaView;
        _mediaView.Visibility = Visibility.Visible;
        _mediaView.Opacity = 1;
    }

    void AddTab(string name, string glyph, FrameworkElement view)
    {
        var label = new StackPanel { Orientation = Orientation.Horizontal };
        label.Children.Add(new TextBlock { Text = glyph, Style = (Style)FindResource("Glyph"), FontSize = 12, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center });
        label.Children.Add(new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center });
        var tab = new ToggleButton
        {
            Style = (Style)FindResource("TabButton"),
            Content = label,
            Padding = new Thickness(12, 6, 14, 6),
            Margin = new Thickness(_tabs.Count == 0 ? 0 : 6, 0, 0, 0),
        };
        // A tab cannot be unchecked by clicking it again; picking another one switches.
        tab.Click += (_, _) =>
        {
            tab.IsChecked = true;
            foreach (var (other, _) in _tabs)
            {
                if (other != tab)
                    other.IsChecked = false;
            }
            ShowTab(view);
        };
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
        _audio.Changed += own => Dispatcher.BeginInvoke(() => OnVolumeChanged(own));
    }

    // Services start once the window exists, so their first events find everything ready.
    public void StartServices()
    {
        try
        {
            _media.Start();
        }
        catch (Exception e)
        {
            Log.Warn($"starting the media service failed: {e.Message}");
        }
    }

    // ---------------------------------------------------------------- Modes and motion

    Mode RestingMode()
    {
        if (_hasActivity)
            return Mode.Activity;
        if (_hasAlert)
            return Mode.Alert;
        if (_mediaPillWanted && _media.Current != null)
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
    }

    void Decide() => SetMode(_hovering ? Mode.Expanded : RestingMode());

    // The slim strip shows no content; every other mode has its own layer.
    Layer LayerOf(Mode mode) => mode == Mode.Slim ? null : _layers[mode];

    void SetMode(Mode mode, bool force = false)
    {
        if (mode == _mode && !force)
            return;
        var previous = _mode;
        _mode = mode;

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

        if (mode == Mode.Expanded)
        {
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
        SyncViewsActive();
        SyncPanelStyle();
        SyncPillEqualizer();
        Retarget();
    }

    (double Width, double Height, double Radius, double Ear) TargetOf(Mode mode)
    {
        double pill = NotchSettings.PillWidths[_settings.GetString("pillSize")];
        return mode switch
        {
            Mode.Slim => (Math.Round(pill * 0.62), SlimHeight, SlimHeight / 2, 4),
            Mode.Media => (MediaPillWidth, MediaPillHeight, MediaRadius, CompactEar),
            Mode.Alert => (AlertWidth, AlertHeight, OpenRadius, OpenEar),
            Mode.Activity => (ActivityWidth, PillHeight, CompactRadius, CompactEar),
            Mode.Expanded => (ExpandedLayer.Width, Math.Max(PillHeight, ExpandedLayer.ActualHeight), OpenRadius, OpenEar),
            _ => (pill, PillHeight, CompactRadius, CompactEar),
        };
    }

    void Retarget(bool snap = false)
    {
        var (width, height, radius, ear) = TargetOf(_mode);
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
        moving |= _light.Step(dt, SpringSpec.Fade);
        moving |= _crossfade.Step(dt, SpringSpec.Fade);

        // Outgoing content is gone within the first third; incoming content fades in at once and drifts up.
        double p = Math.Clamp(_crossfade.Value, 0, 1);
        foreach (var layer in _layers.Values)
        {
            double opacity;
            if (layer.Incoming)
            {
                opacity = layer.StartOpacity + (1 - layer.StartOpacity) * p;
                layer.Shift.Y = DriftPixels * (1 - EaseOut(p)) * (1 - layer.StartOpacity);
            }
            else
            {
                opacity = layer.StartOpacity * Math.Max(0, 1 - p / OutgoingShare);
                layer.Shift.Y = 0;
            }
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

    // In light mode the calendar tab turns white; the closed pill, alerts and the media card stay black.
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

    void OnMediaChanged()
    {
        var track = _media.Current;
        if (track != null && track.IsPlaying)
        {
            _mediaGrace.Stop();
            _mediaPillWanted = true;
        }
        else if (_mediaPillWanted && !_mediaGrace.IsEnabled)
        {
            // A short pause (or the gap between tracks) keeps the media pill; a longer one gives the clock back.
            _mediaGrace.Start();
        }
        if (track == null)
        {
            _mediaGrace.Stop();
            _mediaPillWanted = false;
        }
        SyncMediaPill(track);
        if (_mode is Mode.Compact or Mode.Slim or Mode.Media)
            SetMode(RestingMode());
        else
            SyncPillEqualizer();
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
        SetGlow(track.Glow);
        _pillEqualizer.Tint = track.Tint ?? Colors.White;
    }

    // The pill glows in the cover's colour: strongest behind the cover, fading toward the equaliser.
    void SetGlow(Color? glow)
    {
        var c = glow ?? Color.FromRgb(0x3a, 0x3a, 0x3c);
        void To(GradientStop stop, double alpha)
        {
            var color = Color.FromArgb((byte)Math.Round(255 * alpha), c.R, c.G, c.B);
            stop.BeginAnimation(GradientStop.ColorProperty, new ColorAnimation(color, TimeSpan.FromMilliseconds(500)));
        }
        To(GlowLeft, glow == null ? 0.25 : 0.62);
        To(GlowMiddle, glow == null ? 0.12 : 0.36);
        To(GlowRight, glow == null ? 0.08 : 0.24);
    }

    // The glow and content span the island's live width, so they follow the spring instead of popping.
    void SyncMediaGlowSize()
    {
        if (MediaPillLayer.Visibility != Visibility.Visible)
            return;
        double ear = Math.Max(0, _ear.Value);
        MediaPillLayer.Width = Math.Max(0, _width.Value + 2 * ear);
        MediaPillLayer.Height = Math.Max(0, _height.Value);
        MediaPillContent.Margin = new Thickness(ear + 6, 0, ear + 14, 0);
    }

    void SyncPillEqualizer()
    {
        var track = _media.Current;
        bool show = _settings.GetBool("equalizer") && track != null && track.IsPlaying;
        PillEqualizerSlot.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        _pillEqualizer.IsPlaying = show && _mode == Mode.Media && IsVisible;
    }

    void ApplyEqualizerLook() =>
        _pillEqualizer.SetLook(_settings.GetString("equalizerStyle"), _settings.GetString("equalizerSize"),
            NotchSettings.MotionSpeeds[_settings.GetString("equalizerSpeed")]);

    // ---------------------------------------------------------------- Clock, volume, activities

    void UpdateClock()
    {
        var now = DateTime.Now;
        bool is24 = _settings.GetBool("clock24h");
        string time = now.ToString(is24 ? "HH:mm" : "h:mm");
        CompactTime.Text = time;
        PillTime.Text = time;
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
        ShowActivity(new ActivityInfo(glyph, _audio.IsMuted ? "Muted" : "Volume", $"{Math.Round(_audio.Volume * 100)}%", level, 1.5));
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
                Retarget();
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
    // "media" or "calendar". Used to check layouts while developing.
    public bool ForceLightPanel { get; set; }

    public void PrepareSnapshot(string target)
    {
        LayoutStage();
        switch (target)
        {
            case "compact":
                SetMode(Mode.Compact);
                break;
            case "pill":
                if (_media.Current != null)
                    SyncMediaPill(_media.Current);
                else
                {
                    PillTitle.Text = "Nothing playing";
                    SetGlow(Color.FromRgb(0xd8, 0x4a, 0x1b));
                }
                PillEqualizerSlot.Visibility = Visibility.Visible;
                SetMode(Mode.Media);
                break;
            default:
                SetMode(Mode.Expanded);
                var tab = _tabs.FirstOrDefault(t => t.View == (target == "calendar" ? (FrameworkElement)_calendarView : _mediaView));
                foreach (var (other, _) in _tabs)
                    other.IsChecked = other == tab.Tab;
                _pendingView = null;
                SwapTo(tab.View);
                _panelFade.Snap(1);
                ApplyPanelFade();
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
        }
        foreach (var stop in new[] { GlowLeft, GlowMiddle, GlowRight })
        {
            var color = stop.Color;
            stop.BeginAnimation(GradientStop.ColorProperty, null);
            stop.Color = color;
        }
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
        _screen?.Dispose();
        foreach (var disposable in new IDisposable[] { _mediaView, _media })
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
