using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace NotchIsland.Views.Media;

// The track's progress: the played part is a gentle wave in the cover tint, the rest a faint flat line, with a
// white play head between them. Click or drag to seek when the player allows it.
public sealed class WaveProgress : FrameworkElement
{
    const double Line = 3;
    const double Amplitude = 3;
    const double WaveLength = 18;
    const double RemainingGap = 8;
    const double HeadHalf = 7;

    Color _tint = Colors.White;
    double _fraction;
    bool _hasPlayer;
    bool _dragging;

    public WaveProgress()
    {
        Height = 20;
        Cursor = Cursors.Hand;
        Focusable = false;
    }

    public bool CanSeek { get; set; }

    // Raised while the user clicks or drags, with the 0..1 point under the pointer.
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

    public void Set(double fraction, bool hasPlayer)
    {
        fraction = double.IsFinite(fraction) ? Math.Clamp(fraction, 0, 1) : 0;
        if (_dragging || (Math.Abs(fraction - _fraction) < 0.0005 && hasPlayer == _hasPlayer))
            return;
        _fraction = fraction;
        _hasPlayer = hasPlayer;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, mid = ActualHeight / 2;
        double start = Line, end = w - Line;
        if (end <= start)
            return;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, ActualHeight));
        double head = start + _fraction * (end - start);

        var rest = new Pen(new SolidColorBrush(Color.FromArgb(64, 255, 255, 255)), Line) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        double restFrom = _hasPlayer ? head + RemainingGap : start + RemainingGap;
        if (restFrom < end)
            dc.DrawLine(rest, new Point(restFrom, mid), new Point(end, mid));

        if (_hasPlayer && head > start)
        {
            var wave = new StreamGeometry();
            using (var ctx = wave.Open())
            {
                ctx.BeginFigure(new Point(start, mid), false, false);
                for (double x = start + 1; x <= head; x += 1)
                    ctx.LineTo(new Point(x, mid + Amplitude * Math.Sin(2 * Math.PI * (x - start) / WaveLength)), true, true);
            }
            wave.Freeze();
            var played = new Pen(new SolidColorBrush(_tint), Line)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round,
                LineJoin = PenLineJoin.Round,
            };
            dc.DrawGeometry(null, played, wave);
        }

        if (_hasPlayer)
        {
            var headPen = new Pen(Brushes.White, Line) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            dc.DrawLine(headPen, new Point(head, mid - HeadHalf), new Point(head, mid + HeadHalf));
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
        SeekRequested?.Invoke(_fraction);
        e.Handled = true;
    }

    void Track(double x)
    {
        double w = Math.Max(1, ActualWidth);
        _fraction = Math.Clamp(x / w, 0, 1);
        InvalidateVisual();
    }
}
