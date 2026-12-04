using System;
using System.Windows;
using System.Windows.Media;
using NotchIsland.Services;

namespace NotchIsland.Views.Media;

// The island's music visualiser: a few slim rounded bars, centred on one line, that rise and fall with the music.
// How tall they reach follows the real loudness of what is playing (the sound mixer's peak meter); a lively,
// ever-changing pattern spreads it across the bars, and each bar glides on a slightly bouncy spring so nothing jumps.
// Paused, the bars sink to small dots. They wear the cover's colour, shading from a lighter tone on the left.
public sealed class WaveVisualizer : FrameworkElement
{
    const int Bars = 6;
    const double Rest = 0.16;
    const double Stiffness = 320;
    const double Damping = 22;
    // A new pattern this often, in seconds.
    const double RetargetEvery = 0.11;
    // Middle bars reach a little higher, like a voice or a beat in the centre of the mix.
    static readonly double[] Profile = { 0.62, 0.86, 1.0, 0.94, 0.8, 0.6 };

    readonly double[] _level = new double[Bars];
    readonly double[] _speed = new double[Bars];
    readonly double[] _target = new double[Bars];
    readonly Brush[] _brushes = new Brush[Bars];
    readonly Random _random = new();
    double _barWidth = 3, _gap = 2.2, _height = 18;
    double _loudness;
    double _untilRetarget;
    bool _playing, _active, _ticking;
    TimeSpan _lastFrame;
    Color _tint = Colors.White;

    public WaveVisualizer()
    {
        IsHitTestVisible = false;
        for (int i = 0; i < Bars; i++)
            _level[i] = _target[i] = Rest;
        Paint();
        Fit();
    }

    // Small, medium or large.
    public void SetScale(double scale)
    {
        scale = Math.Clamp(scale, 0.6, 1.6);
        _barWidth = Math.Round(3 * scale * 2) / 2;
        _gap = Math.Round(2.2 * scale * 2) / 2;
        _height = Math.Round(18 * scale);
        Fit();
    }

    void Fit()
    {
        Width = Bars * _barWidth + (Bars - 1) * _gap;
        Height = _height;
        InvalidateVisual();
    }

    public Color Tint
    {
        get => _tint;
        set
        {
            if (_tint == value)
                return;
            _tint = value;
            Paint();
            InvalidateVisual();
        }
    }

    public bool IsPlaying
    {
        get => _playing;
        set
        {
            _playing = value;
            Sync();
        }
    }

    // On screen: only then does it animate.
    public bool Active
    {
        get => _active;
        set
        {
            _active = value;
            Sync();
        }
    }

    void Paint()
    {
        var light = Color.FromRgb(Mix(_tint.R), Mix(_tint.G), Mix(_tint.B));
        for (int i = 0; i < Bars; i++)
        {
            double t = i / (double)(Bars - 1);
            var color = Color.FromRgb(Lerp(light.R, _tint.R, t), Lerp(light.G, _tint.G, t), Lerp(light.B, _tint.B, t));
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            _brushes[i] = brush;
        }
        static byte Mix(byte c) => (byte)Math.Round(c + (255 - c) * 0.55);
        static byte Lerp(byte a, byte b, double t) => (byte)Math.Round(a + (b - a) * t);
    }

    void Sync()
    {
        bool tick = _active && (_playing || !Settled);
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
            if (!_active)
            {
                // Off screen it is simply shown at rest next time.
                for (int i = 0; i < Bars; i++)
                {
                    _level[i] = _playing ? _level[i] : Rest;
                    _speed[i] = 0;
                }
            }
        }
    }

    bool Settled
    {
        get
        {
            for (int i = 0; i < Bars; i++)
            {
                if (Math.Abs(_level[i] - Rest) > 0.01 || Math.Abs(_speed[i]) > 0.05)
                    return false;
            }
            return true;
        }
    }

    static readonly TimeSpan MinFrame = TimeSpan.FromSeconds(1 / 31.0);

    void OnFrame(object sender, EventArgs e)
    {
        var time = ((RenderingEventArgs)e).RenderingTime;
        // 30 frames a second is smooth for this slow motion and halves the redraws of the see-through window.
        if (time == _lastFrame || (_lastFrame != TimeSpan.Zero && time - _lastFrame < MinFrame))
            return;
        double dt = _lastFrame == TimeSpan.Zero ? 1 / 30.0 : Math.Min(0.05, (time - _lastFrame).TotalSeconds);
        _lastFrame = time;

        if (_playing)
        {
            // Quick to rise, slower to fall, like a level meter; quiet passages still keep a little life.
            double peak = AudioService.Default.Peak;
            double heard = peak < 0 ? 0.55 + 0.25 * _random.NextDouble() : Math.Sqrt(Math.Clamp(peak, 0, 1));
            _loudness = heard > _loudness ? heard : Math.Max(heard, _loudness - dt * 1.6);
            _untilRetarget -= dt;
            if (_untilRetarget <= 0)
            {
                _untilRetarget = RetargetEvery * (0.75 + 0.5 * _random.NextDouble());
                for (int i = 0; i < Bars; i++)
                {
                    double reach = _loudness * Profile[i] * (0.45 + 0.75 * _random.NextDouble());
                    _target[i] = Rest + (1 - Rest) * Math.Clamp(reach, 0, 1);
                }
            }
        }
        else
        {
            for (int i = 0; i < Bars; i++)
                _target[i] = Rest;
        }

        for (int i = 0; i < Bars; i++)
        {
            _speed[i] += (Stiffness * (_target[i] - _level[i]) - Damping * _speed[i]) * dt;
            _level[i] = Math.Clamp(_level[i] + _speed[i] * dt, Rest * 0.7, 1.08);
        }
        InvalidateVisual();
        if (!_playing && Settled)
            Sync();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double mid = _height / 2;
        for (int i = 0; i < Bars; i++)
        {
            double h = Math.Max(_barWidth, _level[i] * _height);
            double x = i * (_barWidth + _gap);
            double r = _barWidth / 2;
            dc.DrawRoundedRectangle(_brushes[i], null, new Rect(x, mid - h / 2, _barWidth, h), r, r);
        }
    }
}
