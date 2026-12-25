using System.Numerics;
using Jarvis.Shell.Interop;
using Jarvis.Shell.Render;
using Windows.UI.Composition;

namespace Jarvis.Shell;

public enum Mood { Idle, Listening, Thinking, Speaking, Attention, Paused, Hidden }

/// <summary>
/// The resting form of JARVIS: one short line at the top edge of the screen. It is made of fine strokes so it can
/// become a voice. When nothing is happening nothing animates, and the window is only as large as the line.
/// </summary>
public sealed class Ambient : IDisposable
{
    const int N = 41; const float Pitch = 4, W = 260, H = 46, Mid = 15;
    readonly Gpu _gpu; readonly OverlayWindow _win; readonly SpriteVisual[] _bars = new SpriteVisual[N]; readonly SpriteVisual _halo, _mic, _runner; readonly float _s;
    readonly CompositionColorBrush _ink; readonly CubicBezierEasingFunction _ease; readonly float[] _level = new float[N]; readonly bool _still;
    public Mood Mood { get; private set; } = Mood.Hidden;
    public nint Handle => _win.Handle;

    public Ambient(Gpu gpu, Screen d, bool still)
    {
        _gpu = gpu; _s = d.Scale; _still = still; var c = gpu.Compositor;
        int w = (int)(W * _s), h = (int)(H * _s);
        _win = new(gpu, "JARVIS line", d.X + (d.W - w) / 2, d.Y, w, h, true);
        _ease = c.CreateCubicBezierEasingFunction(new(.16f, 1), new(.3f, 1));
        _ink = c.CreateColorBrush(Ink.Ui(Ink.Ice));
        // A soft shadow keeps the line visible on a white page without adding a shape.
        _halo = c.CreateSpriteVisual(); _halo.Size = new(w, h); _halo.Brush = c.CreateSurfaceBrush(gpu.Draw(w, h, dc =>
        {
            using var st = dc.CreateGradientStopCollection([new() { Position = 0, Color = new(.04f, .05f, .06f, .62f) }, new() { Position = .5f, Color = new(.04f, .05f, .06f, .26f) }, new() { Position = 1, Color = new(.04f, .05f, .06f, 0) }]);
            using var b = dc.CreateRadialGradientBrush(new() { Center = new(w / 2f, Mid * _s), RadiusX = w / 2f, RadiusY = Mid * _s }, st); dc.FillRectangle(new Vortice.Mathematics.Rect(0, 0, w, h), b);
        })); _win.Root.Children.InsertAtBottom(_halo);
        for (int i = 0; i < N; i++)
        {
            var b = c.CreateSpriteVisual(); b.Brush = _ink; b.Size = new(MathF.Ceiling(Pitch * _s) + .5f, 2 * _s); b.AnchorPoint = new(.5f, .5f); b.Offset = new(w / 2f + (i - N / 2) * Pitch * _s, Mid * _s, 0); b.Opacity = 0;
            var im = c.CreateImplicitAnimationCollection(); im["Scale"] = Vec(c, "Scale", 110); im["Opacity"] = Num(c, "Opacity", 260); im["Size"] = Vec2(c, "Size", 260); b.ImplicitAnimations = im;
            _bars[i] = b; _win.Root.Children.InsertAtTop(b);
        }
        _mic = c.CreateSpriteVisual(); _mic.Size = new(3 * _s, 3 * _s); _mic.AnchorPoint = new(.5f, .5f); _mic.Brush = c.CreateColorBrush(Ink.Ui(Ink.Signal)); _mic.Opacity = 0; _win.Root.Children.InsertAtTop(_mic);
        _runner = c.CreateSpriteVisual(); _runner.Size = new(22 * _s, 2 * _s); _runner.AnchorPoint = new(.5f, .5f); _runner.Brush = c.CreateColorBrush(Ink.Ui(Ink.Signal)); _runner.Opacity = 0; _runner.Offset = new(w / 2f, Mid * _s, 0); _win.Root.Children.InsertAtTop(_runner);
    }

    Vector3KeyFrameAnimation Vec(Compositor c, string t, double ms) { var a = c.CreateVector3KeyFrameAnimation(); a.InsertExpressionKeyFrame(1, "this.FinalValue", _ease); a.Duration = Stage.Ms(ms); a.Target = t; return a; }
    Vector2KeyFrameAnimation Vec2(Compositor c, string t, double ms) { var a = c.CreateVector2KeyFrameAnimation(); a.InsertExpressionKeyFrame(1, "this.FinalValue", _ease); a.Duration = Stage.Ms(ms); a.Target = t; return a; }
    ScalarKeyFrameAnimation Num(Compositor c, string t, double ms) { var a = c.CreateScalarKeyFrameAnimation(); a.InsertExpressionKeyFrame(1, "this.FinalValue", _ease); a.Duration = Stage.Ms(ms); a.Target = t; return a; }

    public void Set(Mood m)
    {
        if (m == Mood) return;
        Mood = m;
        if (m == Mood.Hidden) { _win.Hide(); _runner.StopAnimation("Offset.X"); return; }
        var (half, alpha, ink) = m switch { Mood.Listening => (20, .95f, Ink.Signal), Mood.Speaking => (20, .95f, Ink.Ice), Mood.Thinking => (14, .35f, Ink.Ice), Mood.Attention => (9, .95f, Ink.Amber), Mood.Paused => (6, .30f, Ink.Ice), _ => (6, .62f, Ink.Ice) };
        _ink.Color = Ink.Ui(ink);
        for (int i = 0; i < N; i++) { var on = Math.Abs(i - N / 2) <= half && !(m == Mood.Paused && Math.Abs(i - N / 2) <= 1); _bars[i].Opacity = on ? alpha : 0; _bars[i].Scale = Vector3.One; _level[i] = 0; }
        _runner.Opacity = 0; _runner.StopAnimation("Offset.X");
        if (m == Mood.Thinking && !_still)
        {
            var x = W * _s / 2; var r = 14 * Pitch * _s - 11 * _s; var a = _gpu.Compositor.CreateScalarKeyFrameAnimation(); var e = _gpu.Compositor.CreateCubicBezierEasingFunction(new(.45f, 0), new(.55f, 1));
            a.InsertKeyFrame(0, x - r); a.InsertKeyFrame(.5f, x + r, e); a.InsertKeyFrame(1, x - r, e); a.Duration = Stage.Ms(1900); a.IterationBehavior = AnimationIterationBehavior.Forever; _runner.Opacity = .9f; _runner.StartAnimation("Offset.X", a);
        }
        if (!_win.Visible) _win.Show();
    }

    /// <summary>Shown exactly while the microphone stream is open, and never otherwise.</summary>
    public void Mic(bool open) { _mic.Offset = new(W * _s / 2, (Mid + 9) * _s, 0); _mic.Opacity = open ? .9f : 0; }

    /// <summary>Voice level 0..1. New sound enters at the centre and travels outward, so speech reads as motion, not noise.</summary>
    public void Level(float v)
    {
        if (Mood is not (Mood.Listening or Mood.Speaking) || _still) return;
        for (int k = N / 2; k > 0; k--) _level[N / 2 + k] = _level[N / 2 + k - 1] * .965f;
        _level[N / 2] = Math.Clamp(v, 0, 1);
        for (int k = 0; k <= N / 2; k++)
        {
            var taper = 1 - k / (N / 2f + 1); var sc = 1 + _level[N / 2 + k] * 10f * taper;
            _bars[N / 2 + k].Scale = new(1, sc, 1); _bars[N / 2 - k].Scale = new(1, sc, 1);
        }
    }

    public void Raise() { if (_win.Visible) _win.Show(); }
    public void Dispose() => _win.Dispose();
}
