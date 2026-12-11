using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using NotchIsland.Core;
using NotchIsland.Services;
using NotchIsland.Services.Media;
using NotchIsland.Views.Media;

namespace NotchIsland.Views;

// The media card of the open notch: cover, title and artist, the progress line in the look picked in Appearance,
// transport controls and volume, with a switch on top between the players when more than one has something on. It is always dark, with the cover blurred behind it unless the
// plain background is picked.
public sealed class MediaView : Grid, IPanelView, IDisposable
{
    const double CoverSize = 72;
    const double CoverRadius = 16;
    const double MaxCoverAspect = 16.0 / 9.0;
    static readonly Color SoftText = Color.FromRgb(0xc7, 0xc7, 0xcc);

    readonly IIslandHost _host;
    readonly MediaService _media;
    readonly AudioService _audio = AudioService.Default;
    readonly DispatcherTimer _positionTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };

    readonly Border _cover = new() { CornerRadius = new CornerRadius(CoverRadius), ClipToBounds = true };
    readonly ScaleTransform _coverPop = new(1, 1);
    readonly TextBlock _coverPlaceholder;
    readonly Border _badge;
    readonly Image _badgeImage = new() { Width = 16, Height = 16 };
    readonly TextBlock _badgeGlyph;
    readonly TextBlock _title = new() { FontSize = 15, FontWeight = FontWeights.Bold, Foreground = Brushes.White, TextTrimming = TextTrimming.CharacterEllipsis };
    readonly TextBlock _artist = new() { FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0) };
    readonly EqualizerVisual _cardEqualizer = new();
    readonly DotProgress _progress = new();
    readonly TextBlock _elapsed = TimeLabel(TextAlignment.Left);
    readonly TextBlock _remaining = TimeLabel(TextAlignment.Right);
    readonly Button _previous, _playPause, _next, _loop;
    readonly TextBlock _loopGlyph;
    readonly TextBlock _playGlyph;
    readonly Button _muteButton;
    readonly TextBlock _muteGlyph;
    readonly FlatSlider _volume = new(96);
    readonly StackPanel _volumeBox;
    // One chip per player (a browser playing a video, a music app playing a song); the card shows the chosen one.
    readonly WrapPanel _sources = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10), Visibility = Visibility.Collapsed };

    readonly Grid _backdrop = new() { IsHitTestVisible = false, ClipToBounds = true };
    readonly Image _backdropImage = new() { Stretch = Stretch.UniformToFill, RenderTransformOrigin = new Point(0.5, 0.5) };
    readonly Rectangle _backdropShade = new() { Fill = Brushes.Black };

    BitmapSource _shownCover;
    bool _coverShownOnce;
    bool _active;
    string _shownSession;

    public MediaView(IIslandHost host, MediaService media)
    {
        _host = host;
        _media = media;
        TextElement.SetForeground(this, Brushes.White);

        // Backdrop: the cover blown up and blurred, darkened so white text stays readable.
        // Oversized so the blur's soft edges fall outside the panel instead of fading to black inside it.
        _backdropImage.Margin = new Thickness(-90);
        _backdropImage.RenderTransform = new ScaleTransform(1.2, 1.2);
        RenderOptions.SetBitmapScalingMode(_backdropImage, BitmapScalingMode.LowQuality);
        _backdrop.Children.Add(_backdropImage);
        _backdrop.Children.Add(_backdropShade);
        _backdrop.Visibility = Visibility.Collapsed;

        // Cover with the player's badge at its corner.
        _coverPlaceholder = Icons.Glyph(Icons.Music, 28, new SolidColorBrush(Color.FromArgb(140, 255, 255, 255)));
        _coverPlaceholder.HorizontalAlignment = HorizontalAlignment.Center;
        _coverPlaceholder.VerticalAlignment = VerticalAlignment.Center;
        _cover.Height = CoverSize;
        _cover.Width = CoverSize;
        _cover.Child = _coverPlaceholder;
        _cover.RenderTransformOrigin = new Point(0.5, 0.5);
        _cover.RenderTransform = _coverPop;
        // Clicking the cover goes to where it plays: the browser tab with the video (picked if another tab is in
        // front), or the music app. The tab is looked up off the UI thread, since it asks the browser.
        _cover.Cursor = System.Windows.Input.Cursors.Hand;
        _cover.MouseLeftButtonUp += async (_, e) =>
        {
            var track = _media.Current;
            if (track == null)
                return;
            e.Handled = true;
            string aumid = track.Aumid, title = track.Title;
            if (await System.Threading.Tasks.Task.Run(() => PlayerWindow.Show(aumid, title)))
                _host.Collapse();
        };
        RenderOptions.SetBitmapScalingMode(_cover, BitmapScalingMode.HighQuality);
        _badgeGlyph = Icons.Glyph(Icons.Music, 12, Brushes.White);
        _badge = new Border
        {
            Width = 26,
            Height = 26,
            CornerRadius = new CornerRadius(8),
            Background = Icons.BrushOf("#2c2c2e"),
            BorderBrush = Brushes.Black,
            BorderThickness = new Thickness(2),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, -6, -6),
            Child = new Grid { Children = { _badgeImage, _badgeGlyph } },
        };
        var coverStack = new Grid { VerticalAlignment = VerticalAlignment.Center, Children = { _cover, _badge } };

        // Title, artist and the card's own equaliser.
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 12, 0) };
        texts.Children.Add(_title);
        texts.Children.Add(_artist);
        _cardEqualizer.VerticalAlignment = VerticalAlignment.Center;
        _cardEqualizer.Margin = new Thickness(0, 0, 4, 0);
        var trackRow = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(coverStack, Dock.Left);
        DockPanel.SetDock(_cardEqualizer, Dock.Right);
        trackRow.Children.Add(coverStack);
        trackRow.Children.Add(_cardEqualizer);
        trackRow.Children.Add(texts);

        // Progress with elapsed and remaining time at its ends.
        _progress.Margin = new Thickness(10, 0, 10, 0);
        _progress.SeekRequested += fraction =>
        {
            var track = _media.Current;
            if (track != null && track.CanSeek)
                _media.Seek(TimeSpan.FromTicks((long)(track.Duration.Ticks * fraction)));
        };
        var progressRow = new DockPanel { Margin = new Thickness(0, 14, 0, 0) };
        _elapsed.MinWidth = 36;
        _remaining.MinWidth = 40;
        DockPanel.SetDock(_elapsed, Dock.Left);
        DockPanel.SetDock(_remaining, Dock.Right);
        progressRow.Children.Add(_elapsed);
        progressRow.Children.Add(_remaining);
        progressRow.Children.Add(_progress);

        // Volume | previous, play, next | players
        _muteGlyph = Icons.Glyph(Icons.VolumeHigh, 14, Brushes.White);
        _muteButton = new Button { Style = (Style)Application.Current.FindResource("IconButton"), Width = 26, Height = 26, Content = _muteGlyph, ToolTip = "Mute" };
        _muteButton.Click += (_, _) => _audio.IsMuted = !_audio.IsMuted;
        _volume.Margin = new Thickness(6, 0, 0, 0);
        _volume.VerticalAlignment = VerticalAlignment.Center;
        _volume.ValueChanged += value =>
        {
            _audio.Volume = value;
            if (value <= 0 != _audio.IsMuted)
                _audio.IsMuted = value <= 0;
            SyncMuteGlyph(value);
        };
        _volumeBox = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left };
        _volumeBox.Children.Add(_muteButton);
        _volumeBox.Children.Add(_volume);

        _previous = ControlButton(Icons.Previous, 16, 38, "Previous");
        _playGlyph = Icons.Glyph(Icons.Play, 22, Brushes.White);
        _playPause = ControlButton(null, 22, 46, "Play");
        _playPause.Content = _playGlyph;
        _next = ControlButton(Icons.Next, 16, 38, "Next");
        _previous.Click += (_, _) => _media.Previous();
        _playPause.Click += (_, _) => _media.PlayPause();
        _next.Click += (_, _) => _media.Next();
        // Loop sits after next; an empty slot of the same size before previous keeps play in the middle.
        _loopGlyph = Icons.Glyph(Icons.Repeat, 14, Brushes.White);
        _loop = ControlButton(null, 14, 30, "Loop");
        _loop.Content = _loopGlyph;
        _loop.Margin = new Thickness(8, 0, 0, 0);
        _loop.Click += (_, _) => _media.ToggleLoop();
        var controls = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        controls.Children.Add(new Border { Width = 38 });
        controls.Children.Add(_previous);
        controls.Children.Add(_playPause);
        controls.Children.Add(_next);
        controls.Children.Add(_loop);
        _playPause.Margin = new Thickness(10, 0, 10, 0);

        var bottomRow = new Grid { Margin = new Thickness(0, 6, 0, 0) };
        bottomRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bottomRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bottomRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        SetColumn(controls, 1);
        bottomRow.Children.Add(_volumeBox);
        bottomRow.Children.Add(controls);

        var stack = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
        stack.Children.Add(_sources);
        stack.Children.Add(trackRow);
        stack.Children.Add(progressRow);
        stack.Children.Add(bottomRow);
        Children.Add(stack);

        _positionTimer.Tick += (_, _) => SyncPosition();
        _media.Changed += Sync;
        _audio.Changed += _ => Dispatcher.BeginInvoke(SyncVolume);
        _host.Settings.Changed += key =>
        {
            if (key.StartsWith("equalizer"))
                ApplyEqualizerLook();
            if (key == "progressStyle")
                _progress.Look = _host.Settings.GetString("progressStyle");
            if (key == "mediaBackdrop")
            {
                _coverShownOnce = false;
                Sync();
            }
        };
        _progress.Look = _host.Settings.GetString("progressStyle");
        ApplyEqualizerLook();
        SyncVolume();
        Sync();
    }

    // The blurred cover; the island places it behind the whole panel and clips it to its shape.
    public FrameworkElement Backdrop => _backdrop;

    public double? PreferredWidth => null;

    public void SetActive(bool onScreen)
    {
        _active = onScreen;
        Sync();
    }

    static TextBlock TimeLabel(TextAlignment alignment)
    {
        var label = new TextBlock
        {
            FontSize = 11.5,
            Foreground = new SolidColorBrush(SoftText),
            TextAlignment = alignment,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Typography.SetNumeralAlignment(label, FontNumeralAlignment.Tabular);
        return label;
    }

    static Button ControlButton(string glyph, double glyphSize, double size, string tip) => new()
    {
        Style = (Style)Application.Current.FindResource("IconButton"),
        Width = size,
        Height = size,
        Content = glyph == null ? null : Icons.Glyph(glyph, glyphSize, Brushes.White),
        ToolTip = tip,
    };

    void ApplyEqualizerLook()
    {
        var settings = _host.Settings;
        _cardEqualizer.SetLook(settings.GetString("equalizerStyle"), settings.GetString("equalizerSize"),
            NotchSettings.MotionSpeeds[settings.GetString("equalizerSpeed")]);
    }

    void Sync()
    {
        var track = _media.Current;
        bool has = track != null;
        Color tint = track?.Tint ?? Colors.White;

        _title.Text = has ? track.Title : "Nothing playing";
        _artist.Text = has ? (track.Artist is { Length: > 0 } artist ? artist : track.AppName) : "Play a song or a video to see it here";
        _artist.Foreground = new SolidColorBrush(track?.Tint ?? SoftText);
        _playGlyph.Text = has && track.IsPlaying ? Icons.Pause : Icons.Play;
        _playPause.ToolTip = has && track.IsPlaying ? "Pause" : "Play";
        _playPause.IsEnabled = has;
        _previous.IsEnabled = has && (track.CanPrevious || track.CanSeek);
        _next.IsEnabled = has && (track.CanNext || track.CanSeek);
        _previous.ToolTip = has && !track.CanPrevious ? "Back 10 seconds" : "Previous";
        _next.ToolTip = has && !track.CanNext ? "Forward 10 seconds" : "Next";
        bool looping = has && track.Looping;
        _loop.IsEnabled = has && track.CanLoop;
        _loop.ToolTip = looping ? "Loop is on" : "Loop";
        _loopGlyph.Text = looping ? Icons.RepeatOne : Icons.Repeat;
        _loopGlyph.Foreground = looping ? new SolidColorBrush(tint) : Brushes.White;
        _loopGlyph.Opacity = looping ? 1 : 0.6;
        _loop.Background = looping ? new SolidColorBrush(Color.FromArgb(46, 255, 255, 255)) : Brushes.Transparent;
        _progress.Tint = tint;
        _progress.Seed = has ? track.Title + track.Artist : "";
        _progress.CanSeek = has && track.CanSeek;
        _progress.IsPlaying = has && track.IsPlaying && _active;
        _cardEqualizer.Tint = tint;
        _cardEqualizer.IsPlaying = has && track.IsPlaying && _active;
        _cardEqualizer.Visibility = has && track.IsPlaying && _host.Settings.GetBool("equalizer") ? Visibility.Visible : Visibility.Hidden;

        _cover.ToolTip = has && !string.IsNullOrWhiteSpace(track.AppName) ? $"Go to {track.AppName}" : null;
        SyncBadge(track);
        SyncCover(track);
        SyncPlayerTabs();
        SyncPosition();

        bool tick = _active && has && track.IsPlaying;
        if (tick && !_positionTimer.IsEnabled)
            _positionTimer.Start();
        else if (!tick)
            _positionTimer.Stop();

        if (has && _shownSession != null && _shownSession != track.SessionId)
            SlideIn();
        _shownSession = track?.SessionId;
    }

    void SyncPosition()
    {
        var track = _media.Current;
        if (track == null)
        {
            _elapsed.Text = "";
            _remaining.Text = "";
            _progress.Set(0, false);
            return;
        }
        var position = track.CurrentPosition;
        _elapsed.Text = Clock(position);
        _remaining.Text = track.Duration > TimeSpan.Zero ? "-" + Clock(track.Duration - position) : "";
        _progress.Set(track.Duration > TimeSpan.Zero ? position.TotalSeconds / track.Duration.TotalSeconds : 0, true);
    }

    public static string Clock(TimeSpan time)
    {
        if (time < TimeSpan.Zero)
            time = TimeSpan.Zero;
        return time.TotalHours >= 1 ? $"{(int)time.TotalHours}:{time.Minutes:00}:{time.Seconds:00}" : $"{time.Minutes}:{time.Seconds:00}";
    }

    void SyncBadge(MediaTrack track)
    {
        _badge.Visibility = track == null ? Visibility.Collapsed : Visibility.Visible;
        _badgeImage.Source = track?.AppIcon;
        _badgeImage.Visibility = track?.AppIcon != null ? Visibility.Visible : Visibility.Collapsed;
        _badgeGlyph.Visibility = track?.AppIcon == null ? Visibility.Visible : Visibility.Collapsed;
    }

    // A new cover pops in on the card and fades in behind the panel; video thumbnails keep their wide shape.
    void SyncCover(MediaTrack track)
    {
        var cover = track?.Cover;
        if (cover == _shownCover && _coverShownOnce)
            return;
        _coverShownOnce = true;
        _shownCover = cover;
        if (cover == null)
        {
            _cover.Width = CoverSize;
            _cover.Background = new SolidColorBrush(Color.FromArgb(31, 255, 255, 255));
            _coverPlaceholder.Visibility = Visibility.Visible;
            _backdrop.Visibility = Visibility.Collapsed;
            _backdropImage.Source = null;
            return;
        }
        double aspect = Math.Clamp((double)cover.PixelWidth / Math.Max(1, cover.PixelHeight), 1, MaxCoverAspect);
        _cover.Width = Math.Round(CoverSize * aspect);
        _cover.Background = new ImageBrush(cover) { Stretch = Stretch.UniformToFill };
        _coverPlaceholder.Visibility = Visibility.Collapsed;

        var pop = new DoubleAnimation(0.88, 1, TimeSpan.FromMilliseconds(380))
        {
            EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.4 },
        };
        _coverPop.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
        _coverPop.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
        _cover.BeginAnimation(OpacityProperty, new DoubleAnimation(0.3, 1, TimeSpan.FromMilliseconds(260)));

        if (_host.Settings.GetString("mediaBackdrop") == "plain")
        {
            _backdrop.Visibility = Visibility.Collapsed;
            _backdropImage.Source = null;
            return;
        }
        // Blurred once per cover: a live blur under the moving progress bar was redrawn on every frame.
        _backdropImage.Source = CoverBlur.Of(cover, 48, 640);
        double brightness = Math.Min(0.6, 0.3 / Math.Max(track.CoverLuminance, 0.01));
        _backdropShade.Opacity = Math.Max(0.4, 1 - brightness);
        _backdrop.Visibility = Visibility.Visible;
        _backdropImage.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(420)));
    }

    void SyncPlayerTabs()
    {
        var players = _media.Players;
        _sources.Children.Clear();
        _sources.Visibility = players.Count < 2 ? Visibility.Collapsed : Visibility.Visible;
        if (players.Count < 2)
            return;
        foreach (var player in players)
            _sources.Children.Add(SourceChip(player, players));
    }

    // The app's icon and name; two players from one app (two browser windows) are told apart by what they play.
    FrameworkElement SourceChip(MediaTrack player, IReadOnlyList<MediaTrack> players)
    {
        bool shown = player.SessionId == _media.Current?.SessionId;
        bool sameApp = players.Count(p => p.AppName == player.AppName) > 1;
        FrameworkElement icon = player.AppIcon != null
            ? new Image { Source = player.AppIcon, Width = 14, Height = 14 }
            : Icons.Glyph(Icons.Music, 11, Brushes.White);
        icon.VerticalAlignment = VerticalAlignment.Center;
        var label = new TextBlock
        {
            Text = sameApp || string.IsNullOrWhiteSpace(player.AppName) ? player.Title : player.AppName,
            FontSize = 11.5,
            FontWeight = shown ? FontWeights.Bold : FontWeights.SemiBold,
            Foreground = Brushes.White,
            MaxWidth = 150,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 0, 0, 0),
        };
        var content = new StackPanel { Orientation = Orientation.Horizontal, Children = { icon, label } };
        // A player playing behind the shown one gets a small dot.
        if (player.IsPlaying && !shown)
            content.Children.Add(new Ellipse { Width = 5, Height = 5, Fill = Brushes.White, Opacity = 0.75, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        byte rest = shown ? (byte)64 : (byte)22;
        var chip = new Border
        {
            Height = 24,
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(7, 0, 10, 0),
            Margin = new Thickness(0, 0, 6, 0),
            Background = new SolidColorBrush(Color.FromArgb(rest, 255, 255, 255)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(shown ? (byte)90 : (byte)0, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            Opacity = shown ? 1 : 0.8,
            Child = content,
            Cursor = System.Windows.Input.Cursors.Hand,
            ToolTip = string.IsNullOrWhiteSpace(player.Title) ? player.AppName : $"{player.AppName}: {player.Title}",
        };
        chip.MouseEnter += (_, _) => chip.Background = new SolidColorBrush(Color.FromArgb((byte)(rest + 24), 255, 255, 255));
        chip.MouseLeave += (_, _) => chip.Background = new SolidColorBrush(Color.FromArgb(rest, 255, 255, 255));
        string id = player.SessionId;
        chip.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            if (!shown)
                _media.Choose(id);
        };
        return chip;
    }

    // Switching players slides the card in from the side.
    void SlideIn()
    {
        var shift = RenderTransform as TranslateTransform ?? new TranslateTransform();
        RenderTransform = shift;
        var ease = new QuadraticEase { EasingMode = EasingMode.EaseOut };
        shift.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(40, 0, TimeSpan.FromMilliseconds(240)) { EasingFunction = ease });
    }

    void SyncVolume()
    {
        _volumeBox.Visibility = _audio.IsAvailable ? Visibility.Visible : Visibility.Collapsed;
        double level = _audio.IsMuted ? 0 : _audio.Volume;
        if (!_volume.IsDragging)
            _volume.Value = level;
        SyncMuteGlyph(level);
    }

    void SyncMuteGlyph(double level)
    {
        _muteGlyph.Text = level <= 0 ? Icons.Mute : level < 0.34 ? Icons.VolumeLow : level < 0.67 ? Icons.VolumeMid : Icons.VolumeHigh;
        _muteButton.ToolTip = _audio.IsMuted ? "Unmute" : "Mute";
    }

    public void Dispose()
    {
        _positionTimer.Stop();
        _media.Changed -= Sync;
    }
}
