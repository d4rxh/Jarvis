using System.Numerics;
using Jarvis.Core.Mind;

namespace Jarvis.Spatial;

public sealed record Touch(string Id, float X, float Y, float W, float H);

/// <summary>
/// One independent window. It is delivered folded: a machined rail flies out from the eye and locks, a sheet of glass runs out
/// of it, and only then do the contents arrive. Each kind arranges its own contents; there is no common template inside.
/// </summary>
public abstract class Panel(Engine e, Words w)
{
    protected readonly Engine E = e; protected readonly Words T = w; public abstract string Id { get; } public virtual string Name => Id;
    public float W, H, Yaw, Pitch; public Vector2 Drift; public bool Right; public Spring X = new(0, 13, .88f), Y = new(0, 13, .88f); Spring _focus = new(0, 11, .9f), _dense = new(.70f, 5, 1), _lift = new(0, 14, .8f); public Vector2 Origin; public bool Demo, Framed = true, Still; public string? Source;
    public float Age = -1, Leaving = -1; public Func<double>? Clock; public double Until = double.MaxValue; public bool Hover, Held, Kept; public Vector2 Mouse; public string? Pressed; public readonly List<Touch> Touches = []; public Action<string, string>? Acted; public string? Voice;
    public void SettleDense(float dt) => _dense.Step(dt); public bool Gone => Leaving > .34f; public float Luma { set => _dense.To = Mo.Mix(.70f, .95f, value); } public bool Moving => Age < Cue.PanelEnd + .9f || Leaving >= 0 || !(X.Still && Y.Still && _focus.Still && _dense.Still && _lift.Still) || Live; protected virtual bool Live => false;
    protected float A => Age; protected float Dense => _dense.V; float _out;

    public abstract void Build(); protected abstract void Paint();
    public bool Step(float dt) { if (Age < 0) return false; Age = Clock != null && Age < Cue.PanelEnd ? Math.Max(Age, (float)Clock()) : Age + dt; if (Still) Age = Math.Max(Age, 5); if (Leaving >= 0) Leaving += dt; _focus.To = Hover || Held ? 1 : 0; _lift.To = Held ? 1 : 0; X.Step(dt); Y.Step(dt); _focus.Step(dt); _dense.Step(dt); _lift.Step(dt); return Moving; }
    public void Dismiss() { if (Leaving < 0) Leaving = Still ? .25f : 0; }
    public (float X, float Y, float W, float H) Bounds => (X.V, Y.V, W, H);

    public void Draw()
    {
        if (Age < 0) return; _out = Leaving < 0 ? 1 : 1 - Mo.Ease(Leaving / .32f); float rail = Mo.Seat(Age, Cue.Lock, Cue.Lock), glass = Mo.Out((Age - Cue.Lock) / (Cue.Glass - Cue.Lock + .12f)) * (Leaving < 0 ? 1 : 1 - Mo.Ease(Leaving / .24f)), away = 1 - rail; if (Leaving > .16f) away = Mo.Ease((Leaving - .16f) / .18f) * .55f;
        float yaw = Still ? 0 : Yaw * (1 - _focus.V), knock = Still ? 0 : Mo.Knock(Age, Cue.Lock) + .5f * Mo.Knock(Age, Cue.Glass); var c = new Vector2(X.V + W / 2, Y.V + H / 2); var railX = Right ? W : 0; var from = Vector2.Lerp(new(X.V + railX, Y.V + H / 2), Origin, away);
        E.Layer(); E.Alpha = Leaving > .18f ? 1 - Mo.Sat((Leaving - .18f) / .14f) : 1;
        E.World = Matrix4x4.CreateTranslation(-railX, -H / 2, 0) * Matrix4x4.CreateScale(Mo.Mix(1, .35f, away)) * Matrix4x4.CreateRotationX(away * 1.1f) * Matrix4x4.CreateRotationZ((Right ? 1 : -1) * away * .9f) * Matrix4x4.CreateTranslation(railX - W / 2, 0, 0) * Matrix4x4.CreateRotationX(Still ? 0 : Pitch * (1 - _focus.V)) * Matrix4x4.CreateRotationY(yaw + knock * .012f * (Right ? -1 : 1)) * Matrix4x4.CreateTranslation(from.X - railX + W / 2 + Drift.X * (1 - _focus.V), from.Y + Drift.Y * (1 - _focus.V), away * -260 - _lift.V * 40 + knock * 8);
        if (Framed)
        {
            if (glass > 0) E.Quad(Fx.Glass, 0, 0, W, H, Tone.Ice, new(glass, Right ? 1 : 0, _dense.V + .08f * _focus.V, 26), new(W, H, Thin, Mo.Sat(1.4f - (Age - Cue.Lock) / .5f)));
            Rail(railX, rail);
        }
        Touches.Clear(); var keep = E.Alpha; E.Alpha *= Leaving < 0 ? 1 : 1 - Mo.Ease(Leaving / .16f); Paint(); Close(); E.Alpha = keep; E.World = Matrix4x4.Identity; E.Alpha = 1;
    }
    protected virtual float Thin => .62f;

    /// <summary>Light drawn outside the glass has only the desktop behind it, so over a bright page it deepens instead of washing out.</summary>
    protected Vector4 Edge(Vector4 c) => Vector4.Lerp(c, Vector4.Lerp(new(.02f, .36f, .86f, 1), new(.80f, .03f, .05f, 1), E.Crimson), Mo.Sat((_dense.V - .76f) / .12f));
    /// <summary>The light that carries a window in and then settles to a short line at its outer side.</summary>
    void Rail(float x, float rail)
    {
        float ext = Mo.Sat((Age - .06f) / (Cue.Lock - .06f)); ext *= ext; if (Leaving > 0) ext = 1 - .8f * Mo.Ease(Leaving / .3f); float sgn = Right ? 1 : -1, half = H / 2 * Mo.Mix(.16f, 1, ext), m = H / 2; x += sgn * 6;
        var hot = Still ? 0 : MathF.Exp(-MathF.Max(0, Age - Cue.Lock) / .18f) * (Age > Cue.Lock ? 1 : .6f); float d0 = 1 - .72f * Mo.Out((Age - Cue.Glass) / .8f); Line(x, m - half * .62f, x, m + half * .62f, 1.4f, Edge(Accent).Al(.55f + .4f * d0), .30f * d0 + 1.3f * hot, z: -4); var pale = Vector4.Lerp(Edge(Ink), Tone.Ice, hot);
        foreach (var (y, l, at) in new[] { (m - 20, 40f, 0f) }) { var q = Still ? 1 : Mo.Seat(Age, Cue.Lock - .02f + at, .12f); if (q <= 0) continue; Line(x + sgn * (4 + (1 - q) * 40), y, x + sgn * (4 + (1 - q) * 40), y + l, 3.4f, pale.Al(q), .45f + hot, z: -5); }
    }
    /// <summary>The way out, always in the same place, brighter when the pointer is near.</summary>
    void Close()
    {
        if (!Framed && _focus.V < .02f && !AlwaysClose) return; float q = Mo.Sat((Age - .9f) / .3f); var (x, y) = CloseAt; Touches.Add(new("close", x - 14, y - 14, 28, 28)); var hot = Hover && In(x - 14, y - 14, 28, 28); var c = Tone.Ice.Al(q * (hot ? 1 : .34f + .45f * _focus.V)); Line(x - 5, y - 5, x + 5, y + 5, 1.5f, c, hot ? .4f : 0); Line(x - 5, y + 5, x + 5, y - 5, 1.5f, c, hot ? .4f : 0);
    }
    protected virtual bool AlwaysClose => false; protected virtual (float X, float Y) CloseAt => (Right ? 24 : W - 40, 22);
    protected bool In(float x, float y, float w, float h) => Mouse.X >= x && Mouse.Y >= y && Mouse.X <= x + w && Mouse.Y <= y + h;
    protected Vector4 Ink => Vector4.Lerp(Tone.Ink, new(1, .74f, .70f, 1), E.Crimson); protected Vector4 Accent => Vector4.Lerp(Tone.Cyan, Tone.Crimson, E.Crimson);

    // ---- what contents are made of ----
    protected float Show(float delay, float len = .5f) => Still ? 1 : Mo.Sat((Age - Cue.Glass + .08f - delay) / len);
    protected Block Text(string s, Role role, float size, float x, float y, float width, Vector4 c, float delay = 0, int lines = 0, float z = 0, bool center = false, bool right = false, float split = 0, float hot = 1)
    {
        var b = T.Set(s, role, size, width, lines, center, right); var q = Show(delay, .55f); if (q > 0) E.Quad(Fx.Text, x - Words.Pad, y - Words.Pad, b.TexW, b.TexH, c, new(q, .30f, split, hot), new(b.TexW, b.TexH, 0, 0), tex: b.View, z: z - (1 - Mo.Out(q)) * 30); return b;
    }
    protected void Line(float x0, float y0, float x1, float y1, float th, Vector4 c, float glow = 0, float draw = 1, float dash = 0, float taper = 0, float z = -.5f)
    { float dx = x1 - x0, dy = y1 - y0, len = MathF.Sqrt(dx * dx + dy * dy), h = th + 14; E.Put(Fx.Line, E.Shape("line", () => [new(new(0, -.5f, 0), -Vector3.UnitZ, new(0, 0)), new(new(1, -.5f, 0), -Vector3.UnitZ, new(1, 0)), new(new(0, .5f, 0), -Vector3.UnitZ, new(0, 1)), new(new(0, .5f, 0), -Vector3.UnitZ, new(0, 1)), new(new(1, -.5f, 0), -Vector3.UnitZ, new(1, 0)), new(new(1, .5f, 0), -Vector3.UnitZ, new(1, 1))]), Matrix4x4.CreateScale(len, h, 1) * Matrix4x4.CreateRotationZ(MathF.Atan2(dy, dx)) * Matrix4x4.CreateTranslation(x0, y0, z), c, new(draw, glow, dash, taper), new(len, h, th, 0)); }
    protected void Arc(float cx, float cy, float r, float th, float start, float sweep, Vector4 c, float glow = 0, float tail = 0, float ticks = 0, float z = -.5f) { var s = (r + th + 14) * 2; E.Quad(Fx.Arc, cx - s / 2, cy - s / 2, s, s, c, new(r, th, start, sweep), new(s, glow, tail, 0), new(ticks, 0, 0, 0), z: z); }
    protected void Dot(float x, float y, float r, Vector4 c, float glow = 0, float z = -1) { E.Quad(Fx.Disc, x - r - 2, y - r - 2, r * 2 + 4, r * 2 + 4, c, new(r, 0, 0, 0), new(r * 2 + 4, 0, 0, 0), z: z); if (glow > 0) E.Quad(Fx.Glow, x - r * 5, y - r * 5, r * 10, r * 10, c.Al(glow), z: z); }
    protected void Brackets(float x, float y, float w, float h, float arm, Vector4 c, float q, float z) { float o = (1 - Mo.Out(q)) * 26; x -= o; y -= o; w += o * 2; h += o * 2; c = c.Al(Mo.Sat(q * 2)); foreach (var (px, py, sx, sy) in new[] { (x, y, 1, 1), (x + w, y, -1, 1), (x, y + h, 1, -1), (x + w, y + h, -1, -1) }) { Line(px, py, px + arm * sx, py, 1.6f, c, .15f, z: z); Line(px, py, px, py + arm * sy, 1.6f, c, .15f, z: z); } }
    protected bool Button(string id, string label, float x, float y, float w, float h, float delay = 0, bool on = false, Vector4? tone = null)
    {
        var q = Show(delay, .35f); if (q <= 0) return false; var hot = Hover && In(x, y, w, h); var down = hot && Pressed == id; var c = tone ?? Accent; Touches.Add(new(id, x, y, w, h)); var k = E.Alpha; E.Alpha *= q;
        E.Quad(Fx.Glass, x, y + (1 - q) * 8, w, h, Tone.Ice, new(1, 0, .55f, 8), new(w, h, 1, 0), new(on ? .80f : hot ? .42f : .12f, on || hot ? .95f : .42f, 0, 0), z: down ? 2 : hot ? -8 : -2); if (tone is { } tn) Line(x + 1, y + h - 1.5f, x + w - 9, y + h - 1.5f, 2.2f, tn, .3f, z: -9);
        var fit = Math.Clamp((w - 10) / Math.Max(1, T.Set(label, Role.Label, 14, 600, 1).W), .78f, 1); var b = T.Set(label, Role.Label, 14 * fit, w, 1, center: true); E.Quad(Fx.Text, x - Words.Pad, y + (h - b.H) / 2 - Words.Pad + (1 - q) * 8, b.TexW, b.TexH, on || hot ? Tone.Ice : Tone.Mist, new(1, .2f, 0, 0), new(b.TexW, b.TexH, 0, 0), tex: b.View, z: hot ? -9 : -3); E.Alpha = k; return hot;
    }
    protected void Head(string s, string? right = null) { Text(s, Role.Title, 15, Right ? 50 : 24, 14, W - 120, Tone.Ice, 0, 1, z: -14); var hq = Show(0, .5f); float ha = Right ? 18 : 22; Line(ha, 40, W - 22, 40, 1, Accent.Al(.30f * hq), 0, hq); Line(ha, 40, ha + 46, 40, 2, Ink.Al(hq), .45f, hq); if (Demo) Text("Demo data", Role.Label, 13.5f, Right ? W - 120 - 20 : W - 60 - 110, 15, 110, Tone.Amber.Al(.95f), .1f, 1, right: true); else if (right != null) Text(right, Role.Label, 14, Right ? W - 180 : W - 60 - 150, 15, Right ? 160 : 150, Tone.Faint, .1f, 1, right: true); }
}
