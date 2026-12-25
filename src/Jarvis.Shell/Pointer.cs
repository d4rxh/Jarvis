using System.Numerics;
using Jarvis.Shell.Interop;
using Jarvis.Shell.Render;
using Vortice.Direct2D1;
using Vortice.Mathematics;
using Windows.UI.Composition;

namespace Jarvis.Shell;

/// <summary>
/// JARVIS's own cursor and the marks it makes. This is a drawing, not a second Windows pointer: it shows intent before
/// an action happens. Coordinates are physical screen pixels, so it lands correctly at any scaling on any monitor.
/// </summary>
public sealed class Pointer : IDisposable
{
    readonly Gpu _gpu; readonly Typeset _type; readonly Screen _d; readonly OverlayWindow _win; readonly SpriteVisual _cur; readonly ContainerVisual _marks; readonly float _s; readonly bool _still;
    Stage? _mark; Vector2 _at; bool _shown;
    public nint Handle => _win.Handle;

    public Pointer(Gpu gpu, Typeset type, Screen d, bool still)
    {
        _gpu = gpu; _type = type; _d = d; _s = d.Scale; _still = still; var c = gpu.Compositor;
        _win = new(gpu, "JARVIS pointer", d.X, d.Y, d.W, d.H, true);
        _marks = c.CreateContainerVisual(); _marks.RelativeSizeAdjustment = Vector2.One; _win.Root.Children.InsertAtBottom(_marks);
        int z = (int)(44 * _s);
        _cur = c.CreateSpriteVisual(); _cur.Size = new(z, z); _cur.Opacity = 0;
        // A slim blade with an open seam. The tip is the exact hot spot, six units in from the corner for the outline.
        _cur.Brush = c.CreateSurfaceBrush(gpu.Draw(z, z, dc =>
        {
            var t = dc.Transform; dc.Transform = Matrix3x2.CreateScale(_s) * t;
            ID2D1PathGeometry Path(params Vector2[] p) { var g = gpu.D2D.CreatePathGeometry(); using var k = g.Open(); k.BeginFigure(p[0], FigureBegin.Filled); foreach (var q in p[1..]) k.AddLine(q); k.EndFigure(FigureEnd.Closed); k.Close(); return g; }
            using var blade = Path(new(6, 6), new(13.5f, 32), new(18.2f, 18.2f)); using var wing = Path(new(6, 6), new(32, 13.5f), new(18.2f, 18.2f));
            using var dark = dc.CreateSolidColorBrush(new Color4(.04f, .05f, .06f, .9f)); using var ice = dc.CreateSolidColorBrush(Ink.Ice); using var sig = dc.CreateSolidColorBrush(Ink.Signal);
            using var round = gpu.D2D.CreateStrokeStyle(new StrokeStyleProperties { LineJoin = LineJoin.Round, StartCap = CapStyle.Round, EndCap = CapStyle.Round });
            dc.DrawGeometry(blade, dark, 4.2f, round); dc.DrawGeometry(wing, dark, 4.2f, round); dc.FillGeometry(blade, ice); dc.FillGeometry(wing, sig);
            dc.DrawLine(new(7.4f, 7.4f), new(18.2f, 18.2f), dark, 1.1f); dc.Transform = t;
        }));
        _win.Root.Children.InsertAtTop(_cur);
    }

    Vector3 Pos(Vector2 p) => new(p.X - _d.X - 6 * _s, p.Y - _d.Y - 6 * _s, 0);

    /// <returns>Milliseconds until it arrives.</returns>
    public int Move(float x, float y, int? ms = null)
    {
        var to = new Vector2(x, y); var c = _gpu.Compositor;
        if (!_shown)
        {
            if (Native.GetCursorPos(out var p)) _at = new(p.X, p.Y); // it sets out from where the owner is looking
            _cur.Offset = Pos(_at); _win.Show(); _shown = true; Fade(1, 160);
        }
        var dist = Vector2.Distance(_at, to); var t = _still ? 1 : ms ?? (int)Math.Clamp(190 + dist * .34f, 190, 720);
        // X and Y ease differently, which bends the path the way a wrist does.
        void Axis(string n, float a, float b, CompositionEasingFunction e) { var k = c.CreateScalarKeyFrameAnimation(); k.InsertKeyFrame(0, a); k.InsertKeyFrame(1, b, e); k.Duration = Stage.Ms(t); _cur.StartAnimation(n, k); }
        var f = Pos(_at); var g = Pos(to);
        Axis("Offset.X", f.X, g.X, c.CreateCubicBezierEasingFunction(new(.3f, .05f), new(.15f, 1))); Axis("Offset.Y", f.Y, g.Y, c.CreateCubicBezierEasingFunction(new(.5f, 0), new(.2f, 1)));
        _at = to; return t;
    }

    public void Press()
    {
        _cur.CenterPoint = new(6 * _s, 6 * _s, 0); var a = _gpu.Compositor.CreateVector3KeyFrameAnimation(); a.InsertKeyFrame(0, Vector3.One); a.InsertKeyFrame(.35f, new(.82f, .82f, 1)); a.InsertKeyFrame(1, Vector3.One); a.Duration = Stage.Ms(220); _cur.StartAnimation("Scale", a);
    }

    void Fade(float to, int ms) { var a = _gpu.Compositor.CreateScalarKeyFrameAnimation(); a.InsertKeyFrame(1, to); a.Duration = Stage.Ms(ms); _cur.StartAnimation("Opacity", a); }

    /// <param name="kind">ring, box, underline, arrow or spotlight.</param>
    public void Mark(string kind, float x, float y, float w, float h, string? label)
    {
        _mark?.Leave(ms: 160); if (!_win.Visible) _win.Show();
        var s = _mark = new Stage(_gpu, _type, _marks, _s, _still); x = (x - _d.X) / _s; y = (y - _d.Y) / _s; w /= _s; h /= _s; var sw = _d.W / _s; var sh = _d.H / _s;
        const float p = 12; var ink = Ink.Signal;
        if (kind == "spotlight")
            s.Arrive(s.Drawing(0, 0, sw, sh, dc =>
            {
                using var dark = dc.CreateSolidColorBrush(new Color4(.04f, .05f, .06f, .60f)); using var all = _gpu.D2D.CreateRectangleGeometry(new Rect(0, 0, sw, sh)); using var hole = _gpu.D2D.CreateRoundedRectangleGeometry(new RoundedRectangle(new Vortice.RawRectF(x - p, y - p, x + w + p, y + h + p), 10, 10));
                using var cut = _gpu.D2D.CreatePathGeometry(); using (var k = cut.Open()) { all.CombineWithGeometry(hole, CombineMode.Exclude, null, .25f, k); k.Close(); }
                dc.FillGeometry(cut, dark);
            }), 0, 0);
        else if (kind == "underline") { s.Rule(x - 2, y + h + 3, w + 4, 2.5f, ink, 0); }
        else
        {
            const float m = 60; var v = s.Drawing(x - m, y - m, w + 2 * m, h + 2 * m, dc =>
            {
                using var b = dc.CreateSolidColorBrush(ink); using var d = dc.CreateSolidColorBrush(new Color4(.04f, .05f, .06f, .55f)); using var r = _gpu.D2D.CreateStrokeStyle(new StrokeStyleProperties { StartCap = CapStyle.Round, EndCap = CapStyle.Round, LineJoin = LineJoin.Round });
                if (kind == "ring") { var e = new Ellipse(new(m + w / 2, m + h / 2), w / 2 * 1.2f + p, h / 2 * 1.2f + p); dc.DrawEllipse(e, d, 5); dc.DrawEllipse(e, b, 2.2f); }
                else if (kind == "arrow") { var tip = new Vector2(m + w / 2 - 4, m + h + 8); Vector2 a = tip + new Vector2(-26, 38); void L(Vector2 q, Vector2 z) { dc.DrawLine(q, z, d, 5.5f, r); dc.DrawLine(q, z, b, 2.4f, r); } L(a, tip); L(tip, tip + new Vector2(-13, 4)); L(tip, tip + new Vector2(1, 14)); }
                else { var q = new RoundedRectangle(new Vortice.RawRectF(m - p / 2, m - p / 2, m + w + p / 2, m + h + p / 2), 8, 8); dc.DrawRoundedRectangle(q, d, 5); dc.DrawRoundedRectangle(q, b, 2.2f); }
            }, 0);
            if (!_still) { v.CenterPoint = new(v.Size / 2, 0); var a = _gpu.Compositor.CreateVector3KeyFrameAnimation(); a.InsertKeyFrame(0, new(1.06f, 1.12f, 1)); a.InsertKeyFrame(1, Vector3.One, _gpu.Compositor.CreateCubicBezierEasingFunction(new(.16f, 1), new(.3f, 1))); a.Duration = Stage.Ms(420); v.StartAnimation("Scale", a); }
        }
        if (string.IsNullOrWhiteSpace(label)) return;
        // Beside the target, sized to the words, so the note never hides the control's neighbours.
        var tw = Math.Min(300, label.Length * 9.5f) + 8; var right = x + w * 1.1f + p + 30 + tw < sw; var lx = right ? x + w * (kind == "ring" ? 1.1f : 1) + p + 24 : Math.Max(20, x - w * .1f - p - 24 - tw); var ly = y + h / 2 - 12;
        s.Haze(lx - 34, ly - 26, tw + 68, 76); s.Veil(lx - 34, ly - 26, tw + 68, 76, .86f); s.Text(label, Face.Title, lx, ly, 300, Ink.Ice, 18, 2, 140);
    }

    public void Clear(bool marksOnly = false)
    {
        var m = _mark; _mark = null; m?.Leave(); if (marksOnly || !_shown) { if (!_shown && m != null) Later(); return; }
        _shown = false; Fade(0, 220); Later();
        void Later() { var b = _gpu.Compositor.CreateScopedBatch(CompositionBatchTypes.Animation); Fade(0, 320); b.End(); b.Completed += (_, _) => { if (!_shown && _mark == null) _win.Hide(); }; }
    }

    public void Dispose() => _win.Dispose();
}
