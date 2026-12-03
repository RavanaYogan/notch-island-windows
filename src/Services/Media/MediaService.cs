using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NotchIsland.Core;
using Windows.Media.Control;
using WinMedia = Windows.Media.Control;

namespace NotchIsland.Services.Media;

// What one player is showing right now.
public sealed class MediaTrack
{
    public string SessionId { get; init; }
    public string AppName { get; init; } = "";
    public ImageSource AppIcon { get; init; }
    public string Title { get; init; } = "";
    public string Artist { get; init; } = "";
    public string Album { get; init; } = "";
    public BitmapSource Cover { get; init; }
    public Color? Tint { get; init; }
    public Color? Glow { get; init; }
    public double CoverLuminance { get; init; } = 0.5;
    public bool IsPlaying { get; init; }
    public TimeSpan Position { get; init; }
    public TimeSpan Duration { get; init; }
    public DateTime PositionAt { get; init; } = DateTime.UtcNow;
    public bool CanPrevious { get; init; }
    public bool CanNext { get; init; }
    public bool CanSeek { get; init; }
    public DateTime LastPlayedAt { get; init; }

    // The position now: between the player's own updates it is carried forward on the wall clock while playing.
    public TimeSpan CurrentPosition
    {
        get
        {
            var position = IsPlaying ? Position + (DateTime.UtcNow - PositionAt) : Position;
            if (Duration > TimeSpan.Zero && position > Duration)
                position = Duration;
            return position < TimeSpan.Zero ? TimeSpan.Zero : position;
        }
    }

    // Covers wider than they are tall are video thumbnails; they are shown wide instead of cropped square.
    public bool IsWideCover => Cover != null && Cover.PixelWidth > Cover.PixelHeight * 1.2;
}

// Every app that plays media through Windows' media controls (Spotify, browsers, the Media Player, VLC and more).
// The shown player is the playing one, else the most recently played; a player picked by hand stays shown until
// another one starts playing.
public sealed class MediaService : IDisposable
{
    static readonly TimeSpan SkipStep = TimeSpan.FromSeconds(10);

    sealed class Entry
    {
        public GlobalSystemMediaTransportControlsSession Session;
        public MediaTrack Track;
        public string CoverKey;
        public BitmapSource Cover;
        public Color? Tint;
        public Color? Glow;
        public double Luminance = 0.5;
        public DateTime LastPlayedAt;
    }

    readonly Dispatcher _ui;
    readonly Dictionary<string, Entry> _entries = new();
    readonly Dictionary<string, (string Name, ImageSource Icon)> _apps = new();
    GlobalSystemMediaTransportControlsSessionManager _manager;
    string _chosenId;
    bool _disposed;

    public MediaService(Dispatcher ui) => _ui = ui;

    // Shown player, or null when nothing with a title is playing or paused.
    public MediaTrack Current { get; private set; }

    // Every player with a title, in a stable order.
    public IReadOnlyList<MediaTrack> Players { get; private set; } = Array.Empty<MediaTrack>();

    public event Action Changed;

    public async void Start()
    {
        try
        {
            _manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            _manager.SessionsChanged += (_, _) => _ui.BeginInvoke(SyncSessions);
            _manager.CurrentSessionChanged += (_, _) => _ui.BeginInvoke(Publish);
            await _ui.InvokeAsync(SyncSessions);
        }
        catch (Exception e)
        {
            Log.Warn($"opening the media controls failed: {e.Message}");
        }
    }

    void SyncSessions()
    {
        if (_manager == null || _disposed)
            return;
        IReadOnlyList<GlobalSystemMediaTransportControlsSession> sessions;
        try
        {
            sessions = _manager.GetSessions();
        }
        catch (Exception e)
        {
            Log.Warn($"listing media sessions failed: {e.Message}");
            return;
        }
        var ids = new HashSet<string>();
        foreach (var session in sessions)
        {
            string id = session.SourceAppUserModelId;
            if (string.IsNullOrEmpty(id) || !ids.Add(id))
                continue;
            if (_entries.TryGetValue(id, out var existing) && existing.Session == session)
                continue;
            var entry = new Entry { Session = session };
            _entries[id] = entry;
            session.MediaPropertiesChanged += (_, _) => _ui.BeginInvoke(() => Refresh(id, properties: true));
            session.PlaybackInfoChanged += (_, _) => _ui.BeginInvoke(() => Refresh(id, properties: false));
            session.TimelinePropertiesChanged += (_, _) => _ui.BeginInvoke(() => Refresh(id, properties: false));
            Refresh(id, properties: true);
        }
        foreach (var gone in _entries.Keys.Where(k => !ids.Contains(k)).ToList())
            _entries.Remove(gone);
        if (_chosenId != null && !_entries.ContainsKey(_chosenId))
            _chosenId = null;
        Publish();
    }

    async void Refresh(string id, bool properties)
    {
        if (!_entries.TryGetValue(id, out var entry) || _disposed)
            return;
        var session = entry.Session;
        try
        {
            string title = entry.Track?.Title ?? "", artist = entry.Track?.Artist ?? "", album = entry.Track?.Album ?? "";
            if (properties || entry.Track == null)
            {
                var media = await session.TryGetMediaPropertiesAsync();
                if (media != null)
                {
                    title = media.Title ?? "";
                    artist = media.Artist ?? "";
                    album = media.AlbumTitle ?? "";
                    string coverKey = $"{title}\u0001{artist}\u0001{album}";
                    if (coverKey != entry.CoverKey)
                    {
                        entry.CoverKey = coverKey;
                        entry.Cover = null;
                        entry.Tint = null;
                        entry.Glow = null;
                        entry.Luminance = 0.5;
                        if (media.Thumbnail != null)
                        {
                            var cover = await LoadCoverAsync(media.Thumbnail);
                            if (cover != null && entry.CoverKey == coverKey)
                            {
                                entry.Cover = cover;
                                (entry.Tint, entry.Glow, entry.Luminance) = TintOf(cover);
                            }
                        }
                    }
                }
            }

            var playback = session.GetPlaybackInfo();
            var timeline = session.GetTimelineProperties();
            bool playing = playback?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            if (playing)
                entry.LastPlayedAt = DateTime.UtcNow;
            var duration = timeline.EndTime - timeline.StartTime;
            var position = timeline.Position - timeline.StartTime;
            var updatedAt = timeline.LastUpdatedTime.UtcDateTime;
            // Some players never refresh the timeline's time stamp; then the reading is taken as of now.
            if (updatedAt == default || updatedAt > DateTime.UtcNow || DateTime.UtcNow - updatedAt > TimeSpan.FromHours(6))
                updatedAt = DateTime.UtcNow;
            var app = AppOf(id);
            entry.Track = new MediaTrack
            {
                SessionId = id,
                AppName = app.Name,
                AppIcon = app.Icon,
                Title = title,
                Artist = artist,
                Album = album,
                Cover = entry.Cover,
                Tint = entry.Tint,
                Glow = entry.Glow,
                CoverLuminance = entry.Luminance,
                IsPlaying = playing,
                Position = position,
                Duration = duration > TimeSpan.Zero ? duration : TimeSpan.Zero,
                PositionAt = updatedAt,
                CanPrevious = playback?.Controls?.IsPreviousEnabled ?? false,
                CanNext = playback?.Controls?.IsNextEnabled ?? false,
                CanSeek = (playback?.Controls?.IsPlaybackPositionEnabled ?? false) && duration > TimeSpan.Zero,
                LastPlayedAt = entry.LastPlayedAt,
            };
            bool startedPlaying = playing && entry.Track != null && _chosenId != null && _chosenId != id;
            if (startedPlaying && _entries.TryGetValue(_chosenId, out var chosen) && chosen.Track?.IsPlaying != true)
                _chosenId = null;
            Publish();
        }
        catch (Exception e)
        {
            Log.Warn($"reading media session {id} failed: {e.Message}");
        }
    }

    void Publish()
    {
        if (_disposed)
            return;
        var players = _entries.Values
            .Select(e => e.Track)
            .Where(t => t != null && !string.IsNullOrWhiteSpace(t.Title))
            .OrderBy(t => t.SessionId, StringComparer.OrdinalIgnoreCase)
            .ToList();
        MediaTrack current = null;
        if (_chosenId != null)
            current = players.FirstOrDefault(t => t.SessionId == _chosenId);
        current ??= players.Where(t => t.IsPlaying).OrderByDescending(t => t.LastPlayedAt).FirstOrDefault();
        if (current == null)
        {
            string systemId = null;
            try
            {
                systemId = _manager?.GetCurrentSession()?.SourceAppUserModelId;
            }
            catch
            {
            }
            current = players.FirstOrDefault(t => t.SessionId == systemId)
                ?? players.OrderByDescending(t => t.LastPlayedAt).FirstOrDefault();
        }
        Players = players;
        Current = current;
        Changed?.Invoke();
    }

    public void Choose(string sessionId)
    {
        if (!_entries.ContainsKey(sessionId))
            return;
        _chosenId = sessionId;
        Publish();
    }

    GlobalSystemMediaTransportControlsSession SessionOfCurrent() =>
        Current != null && _entries.TryGetValue(Current.SessionId, out var entry) ? entry.Session : null;

    public async void PlayPause()
    {
        var session = SessionOfCurrent();
        if (session == null)
            return;
        // Answer the click at once; the player's own update follows.
        Optimistic(t => new MediaTrack
        {
            SessionId = t.SessionId, AppName = t.AppName, AppIcon = t.AppIcon, Title = t.Title, Artist = t.Artist, Album = t.Album,
            Cover = t.Cover, Tint = t.Tint, Glow = t.Glow, CoverLuminance = t.CoverLuminance, IsPlaying = !t.IsPlaying, Position = t.CurrentPosition,
            Duration = t.Duration, PositionAt = DateTime.UtcNow, CanPrevious = t.CanPrevious, CanNext = t.CanNext, CanSeek = t.CanSeek,
            LastPlayedAt = DateTime.UtcNow,
        });
        await Try(() => session.TryTogglePlayPauseAsync().AsTask());
    }

    // Players without a previous or next track (most videos) jump 10 seconds instead.
    public async void Next()
    {
        var session = SessionOfCurrent();
        if (session == null)
            return;
        if (Current.CanNext)
            await Try(() => session.TrySkipNextAsync().AsTask());
        else if (Current.CanSeek)
            Seek(Current.CurrentPosition + SkipStep);
    }

    public async void Previous()
    {
        var session = SessionOfCurrent();
        if (session == null)
            return;
        if (Current.CanPrevious)
            await Try(() => session.TrySkipPreviousAsync().AsTask());
        else if (Current.CanSeek)
            Seek(Current.CurrentPosition - SkipStep);
    }

    public async void Seek(TimeSpan position)
    {
        var session = SessionOfCurrent();
        var track = Current;
        if (session == null || track == null || !track.CanSeek)
            return;
        if (position < TimeSpan.Zero)
            position = TimeSpan.Zero;
        if (position > track.Duration)
            position = track.Duration;
        Optimistic(t => new MediaTrack
        {
            SessionId = t.SessionId, AppName = t.AppName, AppIcon = t.AppIcon, Title = t.Title, Artist = t.Artist, Album = t.Album,
            Cover = t.Cover, Tint = t.Tint, Glow = t.Glow, CoverLuminance = t.CoverLuminance, IsPlaying = t.IsPlaying, Position = position,
            Duration = t.Duration, PositionAt = DateTime.UtcNow, CanPrevious = t.CanPrevious, CanNext = t.CanNext, CanSeek = t.CanSeek,
            LastPlayedAt = t.LastPlayedAt,
        });
        long ticks = (session.GetTimelineProperties().StartTime + position).Ticks;
        await Try(() => session.TryChangePlaybackPositionAsync(ticks).AsTask());
    }

    void Optimistic(Func<MediaTrack, MediaTrack> change)
    {
        if (Current == null || !_entries.TryGetValue(Current.SessionId, out var entry) || entry.Track == null)
            return;
        entry.Track = change(entry.Track);
        Publish();
    }

    static async Task Try(Func<Task<bool>> action)
    {
        try
        {
            await action();
        }
        catch (Exception e)
        {
            Log.Warn($"a media command failed: {e.Message}");
        }
    }

    // ---------------------------------------------------------------- Covers and colours

    static async Task<BitmapSource> LoadCoverAsync(Windows.Storage.Streams.IRandomAccessStreamReference reference)
    {
        try
        {
            using var winStream = await reference.OpenReadAsync();
            using var stream = winStream.AsStreamForRead();
            var memory = new MemoryStream();
            await stream.CopyToAsync(memory);
            memory.Position = 0;
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelHeight = 320;
            image.StreamSource = memory;
            image.EndInit();
            image.Freeze();
            return TrimLetterbox(image);
        }
        catch (Exception e)
        {
            Log.Warn($"loading a cover failed: {e.Message}");
            return null;
        }
    }

    // Browsers hand over video thumbnails padded with black bars; the bars are cut so the picture fills the card.
    static BitmapSource TrimLetterbox(BitmapSource source)
    {
        var bgra = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        int width = bgra.PixelWidth, height = bgra.PixelHeight, stride = width * 4;
        var pixels = new byte[stride * height];
        bgra.CopyPixels(pixels, stride, 0);
        bool IsDarkRow(int y)
        {
            for (int x = 0; x < width; x += 4)
            {
                int i = y * stride + x * 4;
                if (pixels[i] > 24 || pixels[i + 1] > 24 || pixels[i + 2] > 24)
                    return false;
            }
            return true;
        }
        int top = 0, bottom = height - 1;
        while (top < height / 3 && IsDarkRow(top))
            top++;
        while (bottom > height * 2 / 3 && IsDarkRow(bottom))
            bottom--;
        if (top < 4 && height - 1 - bottom < 4)
            return source;
        var cropped = new CroppedBitmap(source, new Int32Rect(0, top, width, bottom - top + 1));
        cropped.Freeze();
        return cropped;
    }

    // The average colour of the cover, lightened toward white, tints the artist, progress and equaliser. The same
    // colour made vivid is the glow behind the closed pill.
    static (Color?, Color?, double) TintOf(BitmapSource cover)
    {
        try
        {
            var small = new TransformedBitmap(cover, new ScaleTransform(16.0 / cover.PixelWidth, 16.0 / cover.PixelHeight));
            var bgra = new FormatConvertedBitmap(small, PixelFormats.Bgra32, null, 0);
            int w = bgra.PixelWidth, h = bgra.PixelHeight;
            var pixels = new byte[w * h * 4];
            bgra.CopyPixels(pixels, w * 4, 0);
            double r = 0, g = 0, b = 0;
            int count = w * h;
            for (int i = 0; i < pixels.Length; i += 4)
            {
                b += pixels[i];
                g += pixels[i + 1];
                r += pixels[i + 2];
            }
            r /= count * 255.0;
            g /= count * 255.0;
            b /= count * 255.0;
            double luminance = 0.2126 * r + 0.7152 * g + 0.0722 * b;
            static byte Light(double c) => (byte)Math.Round(255 * (c * 0.45 + 0.55));
            return (Color.FromRgb(Light(r), Light(g), Light(b)), Vivid(r, g, b), luminance);
        }
        catch
        {
            return (null, null, 0.5);
        }
    }

    // The hue of the average colour at a strong saturation and medium lightness, so dull covers still glow.
    static Color Vivid(double r, double g, double b)
    {
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
        double hue = 0, delta = max - min;
        if (delta > 0.0001)
        {
            hue = max == r ? (g - b) / delta % 6 : max == g ? (b - r) / delta + 2 : (r - g) / delta + 4;
            hue *= 60;
            if (hue < 0)
                hue += 360;
        }
        double saturation = delta < 0.04 ? 0 : 0.85, lightness = 0.5;
        double c = (1 - Math.Abs(2 * lightness - 1)) * saturation;
        double x = c * (1 - Math.Abs(hue / 60 % 2 - 1)), m = lightness - c / 2;
        (double r1, double g1, double b1) = hue switch
        {
            < 60 => (c, x, 0.0),
            < 120 => (x, c, 0.0),
            < 180 => (0.0, c, x),
            < 240 => (0.0, x, c),
            < 300 => (x, 0.0, c),
            _ => (c, 0.0, x),
        };
        static byte B(double v) => (byte)Math.Round(255 * Math.Clamp(v, 0, 1));
        return Color.FromRgb(B(r1 + m), B(g1 + m), B(b1 + m));
    }

    // ---------------------------------------------------------------- App names and icons

    (string Name, ImageSource Icon) AppOf(string aumid)
    {
        if (_apps.TryGetValue(aumid, out var known))
            return known;
        string name = FriendlyName(aumid);
        ImageSource icon = null;
        try
        {
            if (aumid.Contains('!'))
            {
                var info = Windows.ApplicationModel.AppInfo.GetFromAppUserModelId(aumid);
                name = info.DisplayInfo.DisplayName;
                _ = LoadPackagedIconAsync(aumid, info);
            }
            else
            {
                icon = ProcessIcon(aumid);
            }
        }
        catch
        {
        }
        var result = (name, icon);
        _apps[aumid] = result;
        return result;
    }

    async Task LoadPackagedIconAsync(string aumid, Windows.ApplicationModel.AppInfo info)
    {
        try
        {
            var logo = info.DisplayInfo.GetLogo(new Windows.Foundation.Size(48, 48));
            using var winStream = await logo.OpenReadAsync();
            using var stream = winStream.AsStreamForRead();
            var memory = new MemoryStream();
            await stream.CopyToAsync(memory);
            memory.Position = 0;
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = memory;
            image.EndInit();
            image.Freeze();
            _apps[aumid] = (_apps[aumid].Name, image);
            foreach (var key in _entries.Keys.Where(k => k == aumid).ToList())
                Refresh(key, properties: false);
        }
        catch
        {
        }
    }

    static string FriendlyName(string aumid)
    {
        string id = aumid;
        int bang = id.IndexOf('!');
        if (bang >= 0)
            id = id[(bang + 1)..];
        id = Path.GetFileNameWithoutExtension(id.Split('\\', '/').Last());
        return id.ToLowerInvariant() switch
        {
            "chrome" => "Chrome",
            "msedge" => "Edge",
            "firefox" or "308046b0af4a39cb" => "Firefox",
            "spotify" => "Spotify",
            "vlc" => "VLC",
            "brave" => "Brave",
            "opera" => "Opera",
            _ => id.Length > 0 ? char.ToUpper(id[0]) + id[1..] : "Player",
        };
    }

    static ImageSource ProcessIcon(string aumid)
    {
        string name = Path.GetFileNameWithoutExtension(aumid.Split('\\', '/').Last());
        foreach (var process in Process.GetProcessesByName(name))
        {
            try
            {
                string path = process.MainModule?.FileName;
                if (path == null)
                    continue;
                using var icon = System.Drawing.Icon.ExtractAssociatedIcon(path);
                if (icon == null)
                    continue;
                var source = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                source.Freeze();
                return source;
            }
            catch
            {
            }
            finally
            {
                process.Dispose();
            }
        }
        return null;
    }

    public void Dispose()
    {
        _disposed = true;
        _entries.Clear();
    }
}
