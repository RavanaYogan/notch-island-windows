using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace NotchIsland.Views.Media;

// The track's progress. The played part is a row of dots in the cover tint that, while music plays, keep flowing
// toward the play head with a soft shimmer running through them; what remains is a plain faint line. A larger
// white dot marks the play head. Click or drag to seek when the player allows it.
public sealed class DotProgress : FrameworkElement
{
    const double Spacing = 7;
    const double PlayedSize = 3.6;
    const double LineThickness = 3;
    const double HeadSize = 10;
    const double FlowSpeed = 14;       // pixels per second
    const double ShimmerLength = 70;   // pixels per shimmer wave
    const double ShimmerSpeed = 1.6;   // waves per second

    Color _tint = Colors.White;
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

    // The dots only move while music plays and the card is on screen.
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

    void OnFrame(object sender, EventArgs e)
    {
        var time = ((RenderingEventArgs)e).RenderingTime;
        if (time == _lastFrame)
            return;
        double dt = _lastFrame == TimeSpan.Zero ? 0 : Math.Min(0.1, (time - _lastFrame).TotalSeconds);
        _lastFrame = time;
        _phase += dt;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, mid = ActualHeight / 2;
        double start = HeadSize / 2, end = w - HeadSize / 2;
        if (end <= start)
            return;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, ActualHeight));
        double head = _hasPlayer ? start + _fraction * (end - start) : start;

        // What remains: a plain, faint line from the play head to the end.
        double lineStart = _hasPlayer ? head : start - LineThickness / 2;
        if (end + LineThickness / 2 > lineStart)
        {
            var line = new Rect(lineStart, mid - LineThickness / 2, end + LineThickness / 2 - lineStart, LineThickness);
            dc.DrawRoundedRectangle(_restBrush, null, line, LineThickness / 2, LineThickness / 2);
        }

        if (_hasPlayer && head > start + Spacing / 2)
        {
            // Played dots drift toward the head; a brighter, slightly larger crest travels through them.
            double flow = _playing ? _phase * FlowSpeed % Spacing : 0;
            var brush = new SolidColorBrush(_tint);
            brush.Freeze();
            for (double x = start + flow; x < head - Spacing / 2; x += Spacing)
            {
                double wave = _playing
                    ? 0.5 + 0.5 * Math.Sin(2 * Math.PI * ((x - start) / ShimmerLength - _phase * ShimmerSpeed))
                    : 0.6;
                // Dots fade in at the start so the flow looks continuous rather than popping.
                double edge = Math.Clamp((x - start) / Spacing, 0, 1);
                double size = PlayedSize * (0.8 + 0.35 * wave);
                dc.PushOpacity((0.45 + 0.55 * wave) * edge);
                dc.DrawEllipse(brush, null, new Point(x, mid), size / 2, size / 2);
                dc.Pop();
            }
        }

        if (_hasPlayer)
        {
            double pulse = _playing ? 1 + 0.08 * Math.Sin(_phase * 2 * Math.PI * 1.2) : 1;
            double r = HeadSize / 2 * pulse;
            var glow = new SolidColorBrush(Color.FromArgb(60, _tint.R, _tint.G, _tint.B));
            glow.Freeze();
            dc.DrawEllipse(glow, null, new Point(head, mid), r + 3, r + 3);
            dc.DrawEllipse(Brushes.White, null, new Point(head, mid), r, r);
        }
    }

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
