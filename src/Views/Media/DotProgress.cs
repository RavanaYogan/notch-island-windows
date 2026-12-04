using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace NotchIsland.Views.Media;

// The track's progress, in one of several looks (the "progressStyle" setting):
// - wave: the played part is a gently moving wave, what remains a straight line, and the play head an upright bar
// - pixels: a row of small squares, lit in the cover tint up to the play head
// - comet: a tail that brightens toward a glowing head, with sparks trailing behind it while music plays
// - shape: the song drawn as a waveform of bars, played bars in the tint
// - simple: a plain filled line with a round head
// - hearts: little hearts along the played part and a beating heart for the head
// - dots: dots flowing toward the play head
// While music plays the looks move; paused, they rest. Click or drag to seek when the player allows it.
public sealed class DotProgress : FrameworkElement
{
    const double HeadSize = 10;
    const double LineThickness = 3;

    static readonly Geometry Heart = MakeHeart();

    Color _tint = Colors.White;
    string _look = "wave";
    string _seed = "";
    double[] _shape = Array.Empty<double>();
    double _fraction;
    bool _hasPlayer;
    bool _dragging;
    bool _playing;
    bool _ticking;
    // After a seek the chosen point is held for a moment, until the player catches up.
    double _heldFraction = -1;
    DateTime _heldUntil;
    double _phase;
    TimeSpan _lastFrame;
    readonly SolidColorBrush _restBrush = new(Color.FromArgb(70, 255, 255, 255));

    public DotProgress()
    {
        Height = 20;
        Cursor = Cursors.Hand;
        Focusable = false;
        _restBrush.Freeze();
        IsVisibleChanged += (_, _) => SyncTicking();
    }

    public bool CanSeek { get; set; }

    // Raised when the user lets go after clicking or dragging, with the 0..1 point chosen.
    public event Action<double> SeekRequested;

    public Color Tint
    {
        get => _tint;
        set
        {
            if (_tint == value)
                return;
            _tint = value;
            InvalidateVisual();
        }
    }

    public string Look
    {
        get => _look;
        set
        {
            if (_look == value)
                return;
            _look = value ?? "wave";
            InvalidateVisual();
        }
    }

    // What the song shape is drawn from (the title), so each song keeps its own shape.
    public string Seed
    {
        get => _seed;
        set
        {
            value ??= "";
            if (_seed == value && _shape.Length > 0)
                return;
            _seed = value;
            _shape = Array.Empty<double>();
            InvalidateVisual();
        }
    }

    // The looks only move while music plays and the card is on screen.
    public bool IsPlaying
    {
        get => _playing;
        set
        {
            if (_playing == value)
                return;
            _playing = value;
            SyncTicking();
            InvalidateVisual();
        }
    }

    public void Set(double fraction, bool hasPlayer)
    {
        fraction = double.IsFinite(fraction) ? Math.Clamp(fraction, 0, 1) : 0;
        if (_heldFraction >= 0)
        {
            if (DateTime.UtcNow < _heldUntil && Math.Abs(fraction - _heldFraction) > 0.01)
                return;
            _heldFraction = -1;
        }
        if (_dragging || (Math.Abs(fraction - _fraction) < 0.0005 && hasPlayer == _hasPlayer))
            return;
        _fraction = fraction;
        _hasPlayer = hasPlayer;
        InvalidateVisual();
    }

    void SyncTicking()
    {
        bool tick = _playing && IsVisible;
        if (tick == _ticking)
            return;
        _ticking = tick;
        if (tick)
        {
            _lastFrame = TimeSpan.Zero;
            CompositionTarget.Rendering += OnFrame;
        }
        else
        {
            CompositionTarget.Rendering -= OnFrame;
        }
    }

    static readonly TimeSpan MinFrame = TimeSpan.FromSeconds(1 / 31.0);

    void OnFrame(object sender, EventArgs e)
    {
        var time = ((RenderingEventArgs)e).RenderingTime;
        // 30 frames a second is smooth for this slow motion and halves the redraws of the see-through window.
        if (time == _lastFrame || (_lastFrame != TimeSpan.Zero && time - _lastFrame < MinFrame))
            return;
        double dt = _lastFrame == TimeSpan.Zero ? 0 : Math.Min(0.1, (time - _lastFrame).TotalSeconds);
        _lastFrame = time;
        _phase += dt;
        InvalidateVisual();
    }

    // ---------------------------------------------------------------- Drawing

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth;
        double start = HeadSize / 2, end = w - HeadSize / 2;
        if (end <= start)
            return;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, ActualHeight));
        double head = _hasPlayer ? start + _fraction * (end - start) : start;
        var tint = new SolidColorBrush(_tint);
        tint.Freeze();
        var span = new Span(start, end, head, ActualHeight / 2, tint);
        switch (_look)
        {
            case "pixels": DrawPixels(dc, span); break;
            case "comet": DrawComet(dc, span); break;
            case "shape": DrawShape(dc, span); break;
            case "simple": DrawSimple(dc, span); break;
            case "hearts": DrawHearts(dc, span); break;
            case "dots": DrawDots(dc, span); break;
            default: DrawWave(dc, span); break;
        }
    }

    readonly record struct Span(double Start, double End, double Head, double Mid, Brush Tint);

    // A faint straight line from x to the end: what is still to play.
    void Rest(DrawingContext dc, Span s, double from, double thickness = LineThickness)
    {
        if (s.End + thickness / 2 <= from)
            return;
        var line = new Rect(from, s.Mid - thickness / 2, s.End + thickness / 2 - from, thickness);
        dc.DrawRoundedRectangle(_restBrush, null, line, thickness / 2, thickness / 2);
    }

    Brush Faded(byte alpha)
    {
        var brush = new SolidColorBrush(Color.FromArgb(alpha, _tint.R, _tint.G, _tint.B));
        brush.Freeze();
        return brush;
    }

    void RoundHead(DrawingContext dc, Span s, double size, bool glow)
    {
        if (!_hasPlayer)
            return;
        double pulse = _playing ? 1 + 0.08 * Math.Sin(_phase * 2 * Math.PI * 1.2) : 1;
        double r = size / 2 * pulse;
        if (glow)
            dc.DrawEllipse(Faded(60), null, new Point(s.Head, s.Mid), r + 3, r + 3);
        dc.DrawEllipse(Brushes.White, null, new Point(s.Head, s.Mid), r, r);
    }

    void DrawWave(DrawingContext dc, Span s)
    {
        Rest(dc, s, _hasPlayer ? s.Head : s.Start - LineThickness / 2);
        if (_hasPlayer && s.Head > s.Start + 2)
        {
            // The wave settles flat when paused and swells back when music plays.
            double amplitude = _playing ? 3.2 : 1.2;
            const double wavelength = 16;
            var geometry = new StreamGeometry();
            using (var ctx = geometry.Open())
            {
                bool first = true;
                for (double x = s.Start; x <= s.Head; x += 1)
                {
                    // Tapers to a point at both ends so it meets the line and the head cleanly.
                    double taper = Math.Min(1, Math.Min(x - s.Start, s.Head - x) / 8);
                    double y = s.Mid + amplitude * taper * Math.Sin(2 * Math.PI * ((x - s.Start) / wavelength - _phase * 0.9));
                    if (first)
                    {
                        ctx.BeginFigure(new Point(x, y), false, false);
                        first = false;
                    }
                    else
                        ctx.LineTo(new Point(x, y), true, true);
                }
            }
            geometry.Freeze();
            var pen = new Pen(s.Tint, 2.6) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
            pen.Freeze();
            dc.DrawGeometry(null, pen, geometry);
        }
        if (_hasPlayer)
        {
            // An upright bar for the play head.
            var bar = new Rect(s.Head - 2, s.Mid - 7, 4, 14);
            dc.DrawRoundedRectangle(Brushes.White, null, bar, 2, 2);
        }
    }

    void DrawPixels(DrawingContext dc, Span s)
    {
        const double size = 4, gap = 2;
        double shine = _playing ? _phase * 30 : 0;
        for (double x = s.Start - size / 2; x + size <= s.End + size / 2; x += size + gap)
        {
            bool played = _hasPlayer && x + size / 2 <= s.Head;
            if (played)
            {
                // A brighter band sweeps along the played squares.
                double wave = _playing ? 0.5 + 0.5 * Math.Sin((x - shine) / 18) : 0.7;
                dc.PushOpacity(0.55 + 0.45 * wave);
                dc.DrawRoundedRectangle(s.Tint, null, new Rect(x, s.Mid - size / 2, size, size), 1, 1);
                dc.Pop();
            }
            else
                dc.DrawRoundedRectangle(_restBrush, null, new Rect(x, s.Mid - size / 2, size, size), 1, 1);
        }
        if (_hasPlayer)
            dc.DrawRoundedRectangle(Brushes.White, null, new Rect(s.Head - 3.5, s.Mid - 3.5, 7, 7), 1.5, 1.5);
    }

    void DrawComet(DrawingContext dc, Span s)
    {
        Rest(dc, s, s.Start - 1, 2);
        if (!_hasPlayer)
            return;
        double tail = Math.Max(0, s.Head - s.Start);
        if (tail > 1)
        {
            // A tail that widens and brightens toward the head.
            var geometry = new StreamGeometry();
            using (var ctx = geometry.Open())
            {
                ctx.BeginFigure(new Point(s.Start, s.Mid), true, true);
                ctx.LineTo(new Point(s.Head, s.Mid - 3), true, false);
                ctx.LineTo(new Point(s.Head, s.Mid + 3), true, false);
            }
            geometry.Freeze();
            var fill = new LinearGradientBrush(Color.FromArgb(0, _tint.R, _tint.G, _tint.B), _tint, new Point(0, 0), new Point(1, 0))
            {
                MappingMode = BrushMappingMode.Absolute,
                StartPoint = new Point(Math.Max(s.Start, s.Head - 140), 0),
                EndPoint = new Point(s.Head, 0),
            };
            fill.Freeze();
            dc.DrawGeometry(fill, null, geometry);
        }
        if (_playing)
        {
            // Sparks drift back from the head and fade.
            for (int i = 0; i < 6; i++)
            {
                double age = (_phase * 0.9 + i / 6.0) % 1;
                double x = s.Head - age * 46;
                if (x < s.Start)
                    continue;
                double y = s.Mid + Math.Sin(i * 2.3 + _phase * 3) * 4 * age;
                dc.PushOpacity(1 - age);
                dc.DrawEllipse(s.Tint, null, new Point(x, y), 1.3, 1.3);
                dc.Pop();
            }
        }
        dc.DrawEllipse(Faded(50), null, new Point(s.Head, s.Mid), 9, 9);
        dc.DrawEllipse(Faded(110), null, new Point(s.Head, s.Mid), 6.5, 6.5);
        RoundHead(dc, s, 8, glow: false);
    }

    void DrawShape(DrawingContext dc, Span s)
    {
        const double step = 4, barWidth = 2.4;
        int count = Math.Max(1, (int)((s.End - s.Start) / step) + 1);
        if (_shape.Length != count)
            _shape = ShapeOf(_seed, count);
        double maxHeight = Math.Max(4, ActualHeight - 2);
        for (int i = 0; i < count; i++)
        {
            double x = s.Start + i * step;
            bool played = _hasPlayer && x <= s.Head;
            double level = _shape[i];
            // Bars just behind the head breathe while music plays.
            if (played && _playing && s.Head - x < 24)
                level = Math.Min(1, level * (0.85 + 0.25 * Math.Sin(_phase * 8 + i)));
            double h = Math.Max(barWidth, level * maxHeight);
            dc.DrawRoundedRectangle(played ? s.Tint : _restBrush, null, new Rect(x - barWidth / 2, s.Mid - h / 2, barWidth, h), barWidth / 2, barWidth / 2);
        }
        if (_hasPlayer)
            dc.DrawRoundedRectangle(Brushes.White, null, new Rect(s.Head - 1, s.Mid - maxHeight / 2, 2, maxHeight), 1, 1);
    }

    // A smooth, repeatable waveform for a song: random levels from its title, averaged with their neighbours.
    static double[] ShapeOf(string seed, int count)
    {
        int hash = 17;
        foreach (char c in seed ?? "")
            hash = unchecked(hash * 31 + c);
        var random = new Random(hash);
        var raw = new double[count];
        for (int i = 0; i < count; i++)
            raw[i] = 0.25 + random.NextDouble() * 0.75;
        var smooth = new double[count];
        for (int i = 0; i < count; i++)
        {
            double a = raw[Math.Max(0, i - 1)], b = raw[i], c = raw[Math.Min(count - 1, i + 1)];
            smooth[i] = (a + 2 * b + c) / 4;
        }
        return smooth;
    }

    void DrawSimple(DrawingContext dc, Span s)
    {
        const double thickness = 4;
        Rest(dc, s, s.Start - thickness / 2, thickness);
        if (_hasPlayer && s.Head > s.Start)
        {
            var played = new Rect(s.Start - thickness / 2, s.Mid - thickness / 2, s.Head - s.Start + thickness, thickness);
            dc.DrawRoundedRectangle(s.Tint, null, played, thickness / 2, thickness / 2);
        }
        if (_hasPlayer)
            dc.DrawEllipse(Brushes.White, null, new Point(s.Head, s.Mid), 4.5, 4.5);
    }

    void DrawHearts(DrawingContext dc, Span s)
    {
        Rest(dc, s, _hasPlayer ? s.Head : s.Start - 1, 2);
        if (!_hasPlayer)
            return;
        const double step = 11, size = 6;
        double flow = _playing ? _phase * 10 % step : 0;
        for (double x = s.Start + flow; x < s.Head - 7; x += step)
        {
            double wave = _playing ? 0.5 + 0.5 * Math.Sin((x - s.Start) / 30 - _phase * 2) : 0.6;
            double edge = Math.Clamp((x - s.Start) / step, 0, 1);
            dc.PushOpacity((0.5 + 0.5 * wave) * edge);
            DrawHeart(dc, s.Tint, x, s.Mid, size * (0.85 + 0.25 * wave));
            dc.Pop();
        }
        // The head beats, a quick double pulse.
        double beat = 0;
        if (_playing)
        {
            double t = _phase % 1.0;
            beat = t < 0.12 ? Math.Sin(t / 0.12 * Math.PI) : t is > 0.2 and < 0.32 ? 0.6 * Math.Sin((t - 0.2) / 0.12 * Math.PI) : 0;
        }
        DrawHeart(dc, Faded(70), s.Head, s.Mid, 15 + 2 * beat);
        DrawHeart(dc, Brushes.White, s.Head, s.Mid, 11 + 2 * beat);
    }

    static void DrawHeart(DrawingContext dc, Brush brush, double x, double y, double size)
    {
        dc.PushTransform(new MatrixTransform(size, 0, 0, size, x - size / 2, y - size / 2));
        dc.DrawGeometry(brush, null, Heart);
        dc.Pop();
    }

    static Geometry MakeHeart()
    {
        var heart = Geometry.Parse("M 0.5,0.92 C 0.12,0.66 0,0.44 0.06,0.27 C 0.13,0.08 0.4,0.04 0.5,0.26 C 0.6,0.04 0.87,0.08 0.94,0.27 C 1,0.44 0.88,0.66 0.5,0.92 Z");
        heart.Freeze();
        return heart;
    }

    void DrawDots(DrawingContext dc, Span s)
    {
        const double spacing = 7, playedSize = 3.6, flowSpeed = 14, shimmerLength = 70, shimmerSpeed = 1.6;
        Rest(dc, s, _hasPlayer ? s.Head : s.Start - LineThickness / 2);
        if (_hasPlayer && s.Head > s.Start + spacing / 2)
        {
            double flow = _playing ? _phase * flowSpeed % spacing : 0;
            for (double x = s.Start + flow; x < s.Head - spacing / 2; x += spacing)
            {
                double wave = _playing
                    ? 0.5 + 0.5 * Math.Sin(2 * Math.PI * ((x - s.Start) / shimmerLength - _phase * shimmerSpeed))
                    : 0.6;
                double edge = Math.Clamp((x - s.Start) / spacing, 0, 1);
                double size = playedSize * (0.8 + 0.35 * wave);
                dc.PushOpacity((0.45 + 0.55 * wave) * edge);
                dc.DrawEllipse(s.Tint, null, new Point(x, s.Mid), size / 2, size / 2);
                dc.Pop();
            }
        }
        RoundHead(dc, s, HeadSize, glow: true);
    }

    // ---------------------------------------------------------------- Seeking

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (!CanSeek || !_hasPlayer)
            return;
        _dragging = true;
        CaptureMouse();
        Track(e.GetPosition(this).X);
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_dragging)
            Track(e.GetPosition(this).X);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (!_dragging)
            return;
        Track(e.GetPosition(this).X);
        _dragging = false;
        ReleaseMouseCapture();
        _heldFraction = _fraction;
        _heldUntil = DateTime.UtcNow.AddSeconds(1.5);
        SeekRequested?.Invoke(_fraction);
        e.Handled = true;
    }

    void Track(double x)
    {
        // The same span the head is drawn on, so the head lands exactly under the pointer.
        double start = HeadSize / 2, end = Math.Max(start + 1, ActualWidth - HeadSize / 2);
        _fraction = Math.Clamp((x - start) / (end - start), 0, 1);
        InvalidateVisual();
    }
}
