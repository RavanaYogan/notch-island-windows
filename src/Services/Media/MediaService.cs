using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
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
    // The app behind the session, as Windows' media controls name it.
    public string Aumid { get; init; }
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
    // Looping the item: through the player's own repeat when it has one, else the notch starts it over at the end.
    public bool CanLoop { get; init; }
    public bool Looping { get; init; }
    public bool LoopByNotch { get; init; }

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
        // The app behind the session. One app can hold several sessions, such as two browser windows.
        public string Aumid;
        public MediaTrack Track;
        public string CoverKey;
        // Fingerprint of the picture shown, so a changed picture under the same title is noticed.
        public string CoverHash;
        public int CoverRetries;
        public BitmapSource Cover;
        public Color? Tint;
        public Color? Glow;
        public double Luminance = 0.5;
        public DateTime LastPlayedAt;
        // The last play, pause or seek, and the position at that moment.
        public DateTime StateSince;
        public TimeSpan StatePosition;
        // Loop asked for on a player without its own repeat.
        public bool NotchLoop;
    }

    // Sessions live in the players' own processes. A player that stops answering (a busy browser tab, a hung app)
    // freezes whichever thread asked, so every call runs on this worker, one at a time and off the UI thread, and is
    // given up after a few seconds.
    static readonly TimeSpan CallLimit = TimeSpan.FromSeconds(4);

    readonly Dispatcher _ui;
    readonly SemaphoreSlim _worker = new(1, 1);
    // Owned by the worker.
    readonly Dictionary<string, Entry> _entries = new();
    readonly Dictionary<string, (string Name, ImageSource Icon)> _apps = new();
    readonly HashSet<string> _queued = new();
    readonly HashSet<string> _queuedProperties = new();
    GlobalSystemMediaTransportControlsSessionManager _manager;
    string _chosenId;
    volatile bool _disposed;

    public MediaService(Dispatcher ui) => _ui = ui;

    // Shown player, or null when nothing with a title is playing or paused. Read on the UI thread.
    public MediaTrack Current { get; private set; }

    // Every player with a title, in a stable order. Read on the UI thread.
    public IReadOnlyList<MediaTrack> Players { get; private set; } = Array.Empty<MediaTrack>();

    // Raised on the UI thread.
    public event Action Changed;

    int _connectAttempts;

    public void Start() => Post(async () =>
    {
        try
        {
            _manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(15));
        }
        catch (Exception e)
        {
            // Right after sign-in the media service may not be up yet; it is asked again shortly.
            Log.Warn($"opening the media controls failed: {e.Message}");
            if (++_connectAttempts < 12)
                _ = Task.Delay(5000).ContinueWith(_ => Start());
            return;
        }
        _manager.SessionsChanged += (_, _) => Post(SyncSessions);
        _manager.CurrentSessionChanged += (_, _) => Post(Publish);
        await SyncSessions();
    });

    // Runs work on the worker after whatever is already waiting there.
    void Post(Func<Task> work) => Task.Run(async () =>
    {
        await _worker.WaitAsync();
        try
        {
            if (!_disposed)
                await work();
        }
        catch (TimeoutException)
        {
            Log.Warn("a media player did not answer in time");
        }
        catch (Exception e)
        {
            Log.Warn($"reading the media players failed: {e.Message}");
        }
        finally
        {
            _worker.Release();
        }
    });

    static Task<T> Call<T>(Func<T> read) => Task.Run(read).WaitAsync(CallLimit);

    static Task<T> Call<T>(Windows.Foundation.IAsyncOperation<T> operation) => operation.AsTask().WaitAsync(CallLimit);

    async Task SyncSessions()
    {
        if (_manager == null)
            return;
        var sessions = await Call(() => _manager.GetSessions().Select(s => (Session: s, Aumid: s.SourceAppUserModelId)).ToList());
        var ids = new HashSet<string>();
        foreach (var (session, aumid) in sessions)
        {
            if (string.IsNullOrEmpty(aumid))
                continue;
            // A session already known keeps its key. Each session is its own player, so an app playing in two
            // places (two browser windows, say) shows twice, keyed by the app and then a number.
            string known = _entries.FirstOrDefault(e => e.Value.Session == session && !ids.Contains(e.Key)).Key;
            if (known != null)
            {
                ids.Add(known);
                continue;
            }
            string id = aumid;
            for (int n = 2; ids.Contains(id) || (_entries.TryGetValue(id, out var other) && sessions.Any(s => s.Session == other.Session)); n++)
                id = $"{aumid}#{n}";
            ids.Add(id);
            _entries[id] = new Entry { Session = session, Aumid = aumid };
            session.MediaPropertiesChanged += (_, _) => Queue(id, properties: true);
            session.PlaybackInfoChanged += (_, _) => Queue(id, properties: false);
            session.TimelinePropertiesChanged += (_, _) => Queue(id, properties: false);
            await Refresh(id, properties: true);
        }
        foreach (var gone in _entries.Keys.Where(k => !ids.Contains(k)).ToList())
            _entries.Remove(gone);
        if (_chosenId != null && !_entries.ContainsKey(_chosenId))
            _chosenId = null;
        await Publish();
    }

    // Players report in bursts (position, state and title together); a burst waiting on the worker becomes one refresh.
    void Queue(string id, bool properties)
    {
        lock (_queued)
        {
            if (properties)
                _queuedProperties.Add(id);
            if (!_queued.Add(id))
                return;
        }
        Post(async () =>
        {
            bool withProperties;
            lock (_queued)
            {
                _queued.Remove(id);
                withProperties = _queuedProperties.Remove(id);
            }
            await Refresh(id, withProperties);
        });
    }

    async Task Refresh(string id, bool properties)
    {
        if (!_entries.TryGetValue(id, out var entry) || _disposed)
            return;
        var session = entry.Session;
        try
        {
            string title = entry.Track?.Title ?? "", artist = entry.Track?.Artist ?? "", album = entry.Track?.Album ?? "";
            if (properties || entry.Track == null)
            {
                var media = await Call(session.TryGetMediaPropertiesAsync());
                if (media != null)
                {
                    var read = await Call(() => (Title: media.Title ?? "", Artist: media.Artist ?? "", Album: media.AlbumTitle ?? "", Thumbnail: media.Thumbnail));
                    (title, artist, album) = (read.Title, read.Artist, read.Album);
                    string coverKey = $"{title}\u0001{artist}\u0001{album}";
                    if (coverKey != entry.CoverKey)
                    {
                        // Another song or video: the old picture must not linger on it.
                        entry.CoverKey = coverKey;
                        entry.CoverHash = null;
                        entry.CoverRetries = 0;
                        entry.Cover = null;
                        entry.Tint = null;
                        entry.Glow = null;
                        entry.Luminance = 0.5;
                    }
                    // Browsers send the title first and the artwork a moment later, sometimes still the previous
                    // video's at first, and swap it without changing the title. So the picture is read every time
                    // and taken whenever it differs from the one shown.
                    bool pictureMissing = read.Thumbnail != null;
                    if (read.Thumbnail != null)
                    {
                        byte[] bytes = null;
                        try
                        {
                            bytes = await ReadPictureAsync(read.Thumbnail).WaitAsync(CallLimit);
                        }
                        catch (Exception e)
                        {
                            Log.Warn($"reading a cover failed: {e.GetType().Name} {e.Message}");
                        }
                        if (bytes != null && bytes.Length > 0)
                        {
                            string hash = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(bytes));
                            if (hash == entry.CoverHash)
                                pictureMissing = false;
                            else if (DecodeCover(bytes) is BitmapSource cover)
                            {
                                entry.CoverHash = hash;
                                entry.Cover = cover;
                                (entry.Tint, entry.Glow, entry.Luminance) = TintOf(cover);
                                pictureMissing = false;
                            }
                        }
                    }
                    // A picture that could not be read is tried again shortly, a few times.
                    if (pictureMissing && entry.Cover == null && entry.CoverRetries < 3)
                    {
                        entry.CoverRetries++;
                        _ = Task.Delay(1500).ContinueWith(_ => Queue(id, properties: true));
                    }
                }
            }

            var state = await Call(() =>
            {
                var playback = session.GetPlaybackInfo();
                // A session that is closing can answer without a timeline.
                var timeline = session.GetTimelineProperties();
                return (
                    Playing: playback?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing,
                    CanPrevious: playback?.Controls?.IsPreviousEnabled ?? false,
                    CanNext: playback?.Controls?.IsNextEnabled ?? false,
                    CanPosition: playback?.Controls?.IsPlaybackPositionEnabled ?? false,
                    CanRepeat: playback?.Controls?.IsRepeatEnabled ?? false,
                    Repeat: playback?.AutoRepeatMode,
                    StartTime: timeline?.StartTime ?? TimeSpan.Zero, EndTime: timeline?.EndTime ?? TimeSpan.Zero,
                    Position: timeline?.Position ?? TimeSpan.Zero, LastUpdatedTime: timeline?.LastUpdatedTime ?? default);
            });
            if (state.Playing)
                entry.LastPlayedAt = DateTime.UtcNow;
            var duration = state.EndTime - state.StartTime;
            var position = state.Position - state.StartTime;
            var updatedAt = state.LastUpdatedTime.UtcDateTime;
            // Some players never refresh the timeline's time stamp; then the reading is taken as of now.
            if (updatedAt == default || updatedAt > DateTime.UtcNow || DateTime.UtcNow - updatedAt > TimeSpan.FromHours(6))
                updatedAt = DateTime.UtcNow;
            // Players often report play and pause without a fresh timeline. Without this, a resume would count the
            // paused time as played (the bar shoots ahead) and a pause would fall back to an older reading. The
            // position shown at the moment of the change stands until the player reports a newer one.
            var previous = entry.Track;
            bool sameItem = previous != null && previous.Title == title && previous.Artist == artist;
            if (!sameItem)
                entry.StateSince = default;
            else if (previous.IsPlaying != state.Playing)
            {
                entry.StateSince = DateTime.UtcNow;
                entry.StatePosition = previous.CurrentPosition;
            }
            if (entry.StateSince != default && updatedAt < entry.StateSince.AddMilliseconds(-300))
            {
                position = entry.StatePosition;
                updatedAt = entry.StateSince;
            }
            var app = AppOf(entry.Aumid);
            entry.Track = new MediaTrack
            {
                SessionId = id,
                Aumid = entry.Aumid,
                AppName = app.Name,
                AppIcon = app.Icon,
                Title = title,
                Artist = artist,
                Album = album,
                Cover = entry.Cover,
                Tint = entry.Tint,
                Glow = entry.Glow,
                CoverLuminance = entry.Luminance,
                IsPlaying = state.Playing,
                Position = position,
                Duration = duration > TimeSpan.Zero ? duration : TimeSpan.Zero,
                PositionAt = updatedAt,
                CanPrevious = state.CanPrevious,
                CanNext = state.CanNext,
                CanSeek = state.CanPosition && duration > TimeSpan.Zero,
                LastPlayedAt = entry.LastPlayedAt,
                CanLoop = state.CanRepeat || (state.CanPosition && duration > TimeSpan.Zero),
                Looping = state.CanRepeat ? state.Repeat is Windows.Media.MediaPlaybackAutoRepeatMode.Track : entry.NotchLoop,
                LoopByNotch = !state.CanRepeat && entry.NotchLoop,
            };
            // Only a player that starts playing takes over from one picked by hand; one that simply keeps playing
            // and reports its position must not, or picking a paused player would flip straight back.
            bool startedPlaying = state.Playing && previous?.IsPlaying != true && _chosenId != null && _chosenId != id;
            if (startedPlaying && _entries.TryGetValue(_chosenId, out var chosen) && chosen.Track?.IsPlaying != true)
                _chosenId = null;
            await Publish();
        }
        catch (TimeoutException)
        {
            Log.Warn($"media session {id} did not answer in time");
        }
        catch (Exception e)
        {
            Log.Warn($"reading media session {id} failed: {e.Message}");
        }
    }

    // Snapshot renders show made-up players instead of the real ones.
    volatile bool _sample;

    public void UseSample(IReadOnlyList<MediaTrack> players)
    {
        _sample = true;
        Players = players;
        Current = players.FirstOrDefault();
        Changed?.Invoke();
    }

    async Task Publish()
    {
        if (_disposed || _sample)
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
        if (current == null && players.Count > 0)
        {
            string systemId = null;
            try
            {
                systemId = await Call(() => _manager?.GetCurrentSession()?.SourceAppUserModelId);
            }
            catch
            {
            }
            current = players.FirstOrDefault(t => t.SessionId == systemId)
                ?? players.OrderByDescending(t => t.LastPlayedAt).FirstOrDefault();
        }
        _ = _ui.BeginInvoke(() =>
        {
            Players = players;
            Current = current;
            Changed?.Invoke();
        });
    }

    public void Choose(string sessionId) => Post(async () =>
    {
        if (_sample)
        {
            _ = _ui.BeginInvoke(() =>
            {
                Current = Players.FirstOrDefault(t => t.SessionId == sessionId) ?? Current;
                Changed?.Invoke();
            });
            return;
        }
        if (!_entries.ContainsKey(sessionId))
            return;
        _chosenId = sessionId;
        await Publish();
    });

    public void PlayPause()
    {
        string id = Current?.SessionId;
        if (id == null)
            return;
        Post(async () =>
        {
            if (!_entries.TryGetValue(id, out var entry))
                return;
            // Answer the click at once; the player's own update follows.
            await Optimistic(entry, t => new MediaTrack
            {
                SessionId = t.SessionId, Aumid = t.Aumid, AppName = t.AppName, AppIcon = t.AppIcon, Title = t.Title, Artist = t.Artist, Album = t.Album,
                Cover = t.Cover, Tint = t.Tint, Glow = t.Glow, CoverLuminance = t.CoverLuminance, IsPlaying = !t.IsPlaying, Position = t.CurrentPosition,
                Duration = t.Duration, PositionAt = DateTime.UtcNow, CanPrevious = t.CanPrevious, CanNext = t.CanNext, CanSeek = t.CanSeek,
                LastPlayedAt = DateTime.UtcNow, CanLoop = t.CanLoop, Looping = t.Looping, LoopByNotch = t.LoopByNotch,
            });
            await Try(() => Call(entry.Session.TryTogglePlayPauseAsync()));
        });
    }

    // Players without a previous or next track (most videos) jump 10 seconds instead.
    public void Next()
    {
        var track = Current;
        if (track == null)
            return;
        if (track.CanNext)
            Command(track.SessionId, session => Call(session.TrySkipNextAsync()));
        else if (track.CanSeek)
            Seek(track.CurrentPosition + SkipStep);
    }

    public void Previous()
    {
        var track = Current;
        if (track == null)
            return;
        if (track.CanPrevious)
            Command(track.SessionId, session => Call(session.TrySkipPreviousAsync()));
        else if (track.CanSeek)
            Seek(track.CurrentPosition - SkipStep);
    }

    void Command(string id, Func<GlobalSystemMediaTransportControlsSession, Task<bool>> command) => Post(async () =>
    {
        if (_entries.TryGetValue(id, out var entry))
            await Try(() => command(entry.Session));
    });

    public void Seek(TimeSpan position)
    {
        var track = Current;
        if (track == null || !track.CanSeek)
            return;
        if (position < TimeSpan.Zero)
            position = TimeSpan.Zero;
        if (position > track.Duration)
            position = track.Duration;
        Post(async () =>
        {
            if (!_entries.TryGetValue(track.SessionId, out var entry))
                return;
            await Optimistic(entry, t => new MediaTrack
            {
                SessionId = t.SessionId, Aumid = t.Aumid, AppName = t.AppName, AppIcon = t.AppIcon, Title = t.Title, Artist = t.Artist, Album = t.Album,
                Cover = t.Cover, Tint = t.Tint, Glow = t.Glow, CoverLuminance = t.CoverLuminance, IsPlaying = t.IsPlaying, Position = position,
                Duration = t.Duration, PositionAt = DateTime.UtcNow, CanPrevious = t.CanPrevious, CanNext = t.CanNext, CanSeek = t.CanSeek,
                LastPlayedAt = t.LastPlayedAt, CanLoop = t.CanLoop, Looping = t.Looping, LoopByNotch = t.LoopByNotch,
            });
            var session = entry.Session;
            await Try(async () =>
            {
                var start = await Call(() => session.GetTimelineProperties().StartTime);
                return await Call(session.TryChangePlaybackPositionAsync((start + position).Ticks));
            });
        });
    }

    // Loop on or off for the shown item.
    public void ToggleLoop()
    {
        var track = Current;
        if (track == null || !track.CanLoop)
            return;
        bool on = !track.Looping;
        Post(async () =>
        {
            if (!_entries.TryGetValue(track.SessionId, out var entry) || entry.Track == null)
                return;
            var session = entry.Session;
            bool native = await Call(() => session.GetPlaybackInfo()?.Controls?.IsRepeatEnabled ?? false);
            entry.NotchLoop = !native && on;
            var t = entry.Track;
            entry.Track = new MediaTrack
            {
                SessionId = t.SessionId, Aumid = t.Aumid, AppName = t.AppName, AppIcon = t.AppIcon, Title = t.Title, Artist = t.Artist, Album = t.Album,
                Cover = t.Cover, Tint = t.Tint, Glow = t.Glow, CoverLuminance = t.CoverLuminance, IsPlaying = t.IsPlaying, Position = t.Position,
                Duration = t.Duration, PositionAt = t.PositionAt, CanPrevious = t.CanPrevious, CanNext = t.CanNext, CanSeek = t.CanSeek,
                LastPlayedAt = t.LastPlayedAt, CanLoop = t.CanLoop, Looping = on, LoopByNotch = entry.NotchLoop,
            };
            await Publish();
            if (native)
                await Try(() => Call(session.TryChangeAutoRepeatModeAsync(on ? Windows.Media.MediaPlaybackAutoRepeatMode.Track : Windows.Media.MediaPlaybackAutoRepeatMode.None)));
        });
        WatchLoop(on ? track.SessionId : null);
    }

    // For players without their own repeat: at the end of the item it is started over. Runs on the UI thread.
    DispatcherTimer _loopWatch;
    string _loopWatchId;
    DateTime _sawPlaying, _restartedAt;

    void WatchLoop(string id)
    {
        _loopWatchId = id;
        if (id == null)
            return;
        if (_loopWatch == null)
        {
            _loopWatch = new DispatcherTimer(DispatcherPriority.Background, _ui) { Interval = TimeSpan.FromMilliseconds(250) };
            _loopWatch.Tick += OnLoopWatch;
        }
        _loopWatch.Start();
    }

    void OnLoopWatch(object sender, EventArgs e)
    {
        var track = Players.FirstOrDefault(t => t.SessionId == _loopWatchId);
        if (track == null || !track.Looping)
        {
            _loopWatch.Stop();
            _loopWatchId = null;
            return;
        }
        if (!track.LoopByNotch)
            return;
        var now = DateTime.UtcNow;
        if (track.IsPlaying)
            _sawPlaying = now;
        if (track.Duration < TimeSpan.FromSeconds(3) || now - _restartedAt < TimeSpan.FromSeconds(2))
            return;
        // A video that ended stops at its end, paused; one that was playing a moment ago counts as ended.
        bool atEnd = track.CurrentPosition >= track.Duration - TimeSpan.FromMilliseconds(600);
        if (!atEnd || now - _sawPlaying > TimeSpan.FromSeconds(3))
            return;
        _restartedAt = now;
        string id = track.SessionId;
        bool resume = !track.IsPlaying;
        Post(async () =>
        {
            if (!_entries.TryGetValue(id, out var entry))
                return;
            var session = entry.Session;
            await Try(async () =>
            {
                var start = await Call(() => session.GetTimelineProperties().StartTime);
                return await Call(session.TryChangePlaybackPositionAsync(start.Ticks));
            });
            if (resume)
                await Try(() => Call(session.TryPlayAsync()));
        });
    }

    async Task Optimistic(Entry entry, Func<MediaTrack, MediaTrack> change)
    {
        if (entry.Track == null)
            return;
        entry.Track = change(entry.Track);
        // A play, pause or seek from the notch stands until the player reports a newer position.
        entry.StateSince = entry.Track.PositionAt;
        entry.StatePosition = entry.Track.Position;
        await Publish();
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

    static async Task<byte[]> ReadPictureAsync(Windows.Storage.Streams.IRandomAccessStreamReference reference)
    {
        using var winStream = await reference.OpenReadAsync();
        using var stream = winStream.AsStreamForRead();
        var memory = new MemoryStream();
        await stream.CopyToAsync(memory);
        return memory.ToArray();
    }

    static BitmapSource DecodeCover(byte[] bytes)
    {
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelHeight = 320;
            image.StreamSource = new MemoryStream(bytes);
            image.EndInit();
            image.Freeze();
            return TrimLetterbox(image);
        }
        catch (Exception e)
        {
            Log.Warn($"decoding a cover failed: {e.Message}");
            return null;
        }
    }

    // Browsers hand over video thumbnails padded with bars: black above and below a widescreen video, or coloured
    // bars either side of a square album cover (music videos and "Topic" tracks). Bars of one flat colour, the same
    // width on both sides, are cut off so the picture itself fills the card.
    static BitmapSource TrimLetterbox(BitmapSource source)
    {
        var bgra = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        int width = bgra.PixelWidth, height = bgra.PixelHeight, stride = width * 4;
        if (width < 16 || height < 16)
            return source;
        var pixels = new byte[stride * height];
        bgra.CopyPixels(pixels, stride, 0);
        const int Tolerance = 26;

        (int B, int G, int R) At(int x, int y)
        {
            int i = y * stride + x * 4;
            return (pixels[i], pixels[i + 1], pixels[i + 2]);
        }
        static bool Near((int B, int G, int R) a, (int B, int G, int R) b) =>
            Math.Abs(a.B - b.B) <= Tolerance && Math.Abs(a.G - b.G) <= Tolerance && Math.Abs(a.R - b.R) <= Tolerance;
        bool FlatColumn(int x, (int, int, int) color)
        {
            for (int y = 0; y < height; y += 2)
                if (!Near(At(x, y), color))
                    return false;
            return true;
        }
        bool FlatRow(int y, (int, int, int) color)
        {
            for (int x = 0; x < width; x += 2)
                if (!Near(At(x, y), color))
                    return false;
            return true;
        }

        // Each side's bar is measured against the colour at the middle of that edge.
        var leftColor = At(0, height / 2);
        var rightColor = At(width - 1, height / 2);
        var topColor = At(width / 2, 0);
        var bottomColor = At(width / 2, height - 1);
        int left = 0, right = 0, top = 0, bottom = 0;
        while (left < width * 0.3 && FlatColumn(left, leftColor))
            left++;
        while (right < width * 0.3 && FlatColumn(width - 1 - right, rightColor))
            right++;
        while (top < height * 0.3 && FlatRow(top, topColor))
            top++;
        while (bottom < height * 0.3 && FlatRow(height - 1 - bottom, bottomColor))
            bottom++;

        // Real padding is the same on both sides; a picture that merely has a plain edge on one side is left alone.
        static bool Pair(int a, int b, int size) => a >= 4 && b >= 4 && Math.Abs(a - b) <= 3 + size * 0.03;
        bool sides = Pair(left, right, width) && Near(leftColor, rightColor);
        bool ends = Pair(top, bottom, height) && Near(topColor, bottomColor);
        if (!sides && !ends)
            return source;
        // A pixel or two more takes off the soft seam compression leaves at the bar's edge.
        int x0 = sides ? Math.Min(left + 2, width / 3) : 0, x1 = sides ? width - Math.Min(right + 2, width / 3) : width;
        int y0 = ends ? Math.Min(top + 2, height / 3) : 0, y1 = ends ? height - Math.Min(bottom + 2, height / 3) : height;
        if (x1 - x0 < 8 || y1 - y0 < 8)
            return source;
        // Side bars frame a square cover; bars above and below frame a wide video. Anything else is a dark or plain
        // picture edge, not padding.
        double aspect = (x1 - x0) / (double)(y1 - y0);
        if (sides && !ends && (aspect < 0.8 || aspect > 1.25))
            return source;
        if (ends && !sides && aspect < 1.3)
            return source;
        var cropped = new CroppedBitmap(source, new Int32Rect(x0, y0, x1 - x0, y1 - y0));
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
            Post(async () =>
            {
                _apps[aumid] = (_apps[aumid].Name, image);
                foreach (var key in _entries.Where(e => e.Value.Aumid == aumid).Select(e => e.Key).ToList())
                    await Refresh(key, properties: false);
            });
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

    public void Dispose() => _disposed = true;
}
