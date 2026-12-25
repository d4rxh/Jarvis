using System.Globalization;
using System.Numerics;
using Jarvis.Core.Mind;
using Vortice.Direct2D1;
using Vortice.Mathematics;

namespace Jarvis.Shell.Render;

/// <summary>A place on screen that can be pressed, in design units.</summary>
public sealed record Hot(string Id, float X, float Y, float W, float H);

/// <summary>Composes a scene. Each mode has one layout; parts only ever appear where their meaning belongs.</summary>
public sealed class SceneView
{
    const float M = 96; // outer margin
    public Stage Stage { get; }
    public List<Hot> Hots { get; } = [];
    public Scene Scene { get; }
    readonly float _w, _h;

    public SceneView(Gpu gpu, Typeset type, Windows.UI.Composition.ContainerVisual root, float scale, float w, float h, Scene scene, bool still)
    {
        Scene = scene; _w = w; _h = h; Stage = new(gpu, type, root, scale, still);
        switch (scene.Mode)
        {
            case "mission": Mission(); break;
            case "knowledge": case "research": Knowledge(); break;
            default: Note(); break;
        }
    }

    T? Find<T>() where T : Part => Scene.Parts.OfType<T>().FirstOrDefault();

    /// <summary>The day, drawn as one line. Work hangs from the moment it starts; the present is the only coloured mark.</summary>
    void Mission()
    {
        var s = Stage; var head = Find<Headline>(); var agenda = Find<Agenda>(); var line = Find<Timeline>(); var now = DateTimeOffset.Now;
        float lineY = _h * .565f, x = M, right = _w - M;
        s.Haze(0, 0, _w, _h, true, true, true, true); s.Veil(0, 0, _w, _h, .74f, true, true, true, true);

        var (_, _, hh) = s.Text(head?.Text ?? "", Face.Display, x - 3, lineY - 190, _w * .6f, Ink.Ice, 66);
        if (head?.Sub != null) s.Text(head.Sub, Face.Title, x, lineY - 190 + hh + 6, 600, Ink.Mist, 20);
        s.Text(now.LocalDateTime.ToString("h:mm", CultureInfo.InvariantCulture), Face.Numeral, right, lineY - 190, 400, Ink.Ice, 66, right: true);
        s.Text(now.LocalDateTime.ToString("tt", CultureInfo.InvariantCulture).ToLowerInvariant(), Face.Title, right, lineY - 190 + hh + 6, 80, Ink.Mist, 20, right: true);

        s.Hold(120);
        s.Rule(x, lineY, right - x, 1, Ink.Fade(Ink.Ice, .34f), 180);
        float At(DateTimeOffset t) => line == null ? x : x + (right - x) * (float)Math.Clamp((t - line.From) / (line.To - line.From), 0, 1);

        if (line != null)
        {
            for (var h = new DateTimeOffset(line.From.LocalDateTime.Date.AddHours(line.From.LocalDateTime.Hour + 1), line.From.Offset); h < line.To; h = h.AddHours(1))
            {
                var hx = At(h); if (hx - At(now) < 70 && hx > At(now) - 30 || right - hx < 40) continue;
                s.Arrive(s.Rule(hx, lineY - 5, 1, 5, Ink.Fade(Ink.Ice, .34f), draw: false), 500, 0);
                s.Text(h.LocalDateTime.ToString("%h", CultureInfo.InvariantCulture), Face.Numeral, hx, lineY - 28, 40, Ink.Faint, 13, delay: 520, center: true);
            }
            foreach (var m in line.Marks) // the length of the work, as weight on the line
            { var a = At(m.At) + 2; var b = At(m.Until ?? m.At.AddMinutes(10)) - 2; if (b > a) s.Rule(a, lineY - 1, b - a, 3, Ink.Fade(m.Tone == "warn" ? Ink.Amber : Ink.Ice, .82f), 420); }
            var nx = At(now); s.Arrive(s.Rule(nx - 1, lineY - 13, 2, 26, Ink.Signal, draw: false), 640, 0);
            s.Text("now", Face.Label, nx + 9, lineY - 27, 60, Ink.Signal, 13, delay: 660);
        }

        if (agenda != null)
        {
            var n = agenda.Items.Length; var gap = 48f; var cols = Math.Max(3, n); var cw = (right - x - gap * (cols - 1)) / cols;
            for (int i = 0; i < n; i++)
            {
                var it = agenda.Items[i]; var cx = x + i * (cw + gap); var d = 420 + i * 90f; var y = lineY + 40; var tone = it.Tone == "warn" ? Ink.Amber : Ink.Ice;
                if (it.When != null) { s.Text(it.When, Face.Numeral, cx, y, cw, it.Tone == "warn" ? Ink.Amber : Ink.Mist, 15, 1, d); y += 27; }
                var (_, _, th) = s.Text(it.Title, Face.Title, cx, y, cw, Ink.Ice, 21, 3, d + 40); y += th + 8;
                if (it.Note != null) s.Text(it.Note, Face.Body, cx, y, cw, Ink.Mist, 16, 3, d + 80);
            }
        }
        else if (Find<Notice>() is { } note) s.Text(note.Text, Face.Title, x, lineY + 40, 640, Ink.Mist, 21);
    }

    /// <summary>A quiet column on the right. The picture dissolves into the desktop; facts read as a short list.</summary>
    void Knowledge()
    {
        var s = Stage; float cw = 400, x = _w - M - cw; var portrait = Find<Portrait>(); var y = portrait != null ? _h * .12f : _h * .22f;
        var parts = Scene.Parts.Where(p => p is not Portrait).ToList();
        s.Haze(x - 330, 0, cw + M + 330, _h, fromRight: true, fromTop: true, fromBottom: true); s.Veil(x - 330, 0, cw + M + 330, _h, .80f, fromRight: true, fromTop: true, fromBottom: true);
        if (portrait != null)
        {
            const float ih = 400; var img = s.Place(s.Image(portrait.Image, (int)(cw * s.S), (int)(ih * s.S), .42f), x, y, cw, ih); s.Arrive(img, s.NextDelay(), 0);
            y += ih - 66;
            y += s.Text(portrait.Name, Face.Display, x - 2, y, cw + 60, Ink.Ice, 42, 2).H + 4;
            if (portrait.Line != null) y += s.Text(portrait.Line, Face.Title, x, y, cw, Ink.Mist, 18, 3).H;
            y += 22;
        }
        foreach (var p in parts) y = Flow(p, x, y, cw) + 22;
        var credit = string.Join("   ", new[] { Scene.Source, portrait?.Credit }.Where(c => !string.IsNullOrEmpty(c)));
        if (credit.Length > 0) s.Text(credit, Face.Label, x, Math.Min(y + 4, _h - 60), cw, Ink.Faint, 12.5f, 2);
    }

    float Flow(Part p, float x, float y, float cw)
    {
        var s = Stage;
        switch (p)
        {
            case Headline h:
                y += s.Text(h.Text, Face.Display, x - 2, y, cw + 40, Ink.Ice, h.Text.Length > 28 ? 32 : 42, 3).H + 4;
                return h.Sub == null ? y : y + s.Text(h.Sub, Face.Body, x, y, cw, Ink.Mist, 17, 6).H;
            case Facts f:
                foreach (var i in f.Items)
                {
                    var d = s.NextDelay(70);
                    s.Text(i.Label, Face.Label, x, y + 2, 116, Ink.Faint, 14, 2, d);
                    y += Math.Max(24, s.Text(i.Value, Face.Body, x + 128, y, cw - 128, Ink.Ice, 17, 3, d).H) + 9;
                }
                return y - 9;
            case Agenda a:
                if (a.Heading != null) y += s.Text(a.Heading, Face.Label, x, y, cw, Ink.Faint, 14).H + 8;
                foreach (var i in a.Items)
                {
                    var d = s.NextDelay(70); var wx = i.When != null ? 96f : 0;
                    if (i.When != null) s.Text(i.When, Face.Numeral, x, y + 1, 90, i.Tone == "warn" ? Ink.Amber : Ink.Mist, 14, 2, d);
                    y += s.Text(i.Title, Face.Title, x + wx, y, cw - wx, Ink.Tone(i.Tone == "warn" ? "normal" : i.Tone), 18, 4, d).H;
                    if (i.Note != null) y += s.Text(i.Note, Face.Body, x + wx, y + 2, cw - wx, Ink.Mist, 15.5f, 3, d + 30).H + 2;
                    y += 15;
                }
                return y - 15;
            case Comparison c:
            {
                var n = c.Columns.Length; var fw = cw * .30f; var vw = (cw - fw) / (n - 1);
                float X(int k) => k == 0 ? x : x + fw + (k - 1) * vw + 8; float W(int k) => (k == 0 ? fw : vw) - 10;
                var top = c.Columns.Select((t, k) => k == 0 ? 0 : s.Text(t, Face.Title, X(k), y, W(k), Ink.Ice, 18, 2).H).Max(); y += top + 8;
                s.Rule(x, y, cw, 1, Ink.Fade(Ink.Ice, .28f), s.NextDelay()); y += 10;
                foreach (var r in c.Rows) { var d = s.NextDelay(60); y += r.Select((t, k) => s.Text(t, k == 0 ? Face.Label : Face.Body, X(k), y + (k == 0 ? 2 : 0), W(k), k == 0 ? Ink.Faint : Ink.Ice, k == 0 ? 14 : 16.5f, 2, d).H).Max() + 9; }
                return y;
            }
            case Chart c:
            {
                y += s.Text(c.Title, Face.Title, x, y, cw, Ink.Ice, 18, 2).H + 12; const float ch = 128;
                var lo = Math.Min(0, c.Points.Min(q => q.Value)); var hi = c.Points.Max(q => q.Value); if (hi <= lo) hi = lo + 1; var best = Array.FindIndex(c.Points, q => q.Value == c.Points.Max(z => z.Value));
                float Px(int i) => 2 + (cw - 4) * i / (c.Points.Length - 1); float Py(double v) => (float)(ch - 4 - (ch - 12) * (v - lo) / (hi - lo));
                s.Rule(x, y + ch, cw, 1, Ink.Fade(Ink.Ice, .28f), s.NextDelay());
                s.Drawing(x, y, cw, ch, dc =>
                {
                    using var ink = dc.CreateSolidColorBrush(Ink.Ice); using var hot = dc.CreateSolidColorBrush(Ink.Signal);
                    for (int i = 1; i < c.Points.Length; i++) dc.DrawLine(new(Px(i - 1), Py(c.Points[i - 1].Value)), new(Px(i), Py(c.Points[i].Value)), ink, 1.6f);
                    dc.FillEllipse(new Ellipse(new(Px(best), Py(c.Points[best].Value)), 3.5f, 3.5f), hot);
                });
                var peak = Short(c.Points[best].Value) + (c.Unit ?? ""); var bx = Math.Clamp(x + Px(best), x + 30, x + cw - 30);
                s.Text(peak, Face.Numeral, bx, y - 18, 120, Ink.Signal, 14, center: true);
                y += ch + 8; s.Text(c.Points[0].Label, Face.Label, x, y, 120, Ink.Faint, 13); s.Text(c.Points[^1].Label, Face.Label, x + cw, y, 120, Ink.Faint, 13, right: true);
                return y + 18;
            }
            case Progress g:
                y += s.Text(g.Label, Face.Body, x, y, cw, Ink.Ice, 17, 2).H + 10;
                s.Rule(x, y, cw, 1, Ink.Fade(Ink.Ice, .3f), 0); s.Rule(x, y - 1, Math.Max(2, cw * (float)g.Fraction), 3, g.Fraction >= 1 ? Ink.Good : Ink.Ice, 100);
                return y + 6;
            case Notice n: return y + s.Text(n.Text, Face.Title, x, y, cw, Ink.Tone(n.Tone), 19, 20).H;
            default: return y;
        }
    }

    static string Short(double v) => Math.Abs(v) >= 1e6 ? (v / 1e6).ToString("0.#", CultureInfo.InvariantCulture) + "M" : Math.Abs(v) >= 1e4 ? (v / 1e3).ToString("0.#", CultureInfo.InvariantCulture) + "K" : v.ToString("#,0.#", CultureInfo.InvariantCulture);

    /// <summary>A sentence below the line at the top of the screen. The least JARVIS can say.</summary>
    void Note()
    {
        var s = Stage; var cx = _w / 2; float y = 54; const float cw = 620;
        var est = Scene.Parts.Sum(p => p switch { Headline h => 46 + (h.Sub?.Length ?? 0) / 62f * 26 + (h.Sub != null ? 26 : 0), Notice n => 30 + n.Text.Length / 58f * 27, Ask a => 110 + (a.Detail?.Length ?? 0) / 62f * 24, Agenda a => 20 + a.Items.Sum(i => 42 + (i.Note != null ? 26 : 0)), Progress => 46, _ => 130 });
        s.Haze(cx - cw * .82f, -60, cw * 1.64f, est + 220, fromTop: true); s.Veil(cx - cw * .82f, -90, cw * 1.64f, est + 250, .80f, fromTop: true);
        foreach (var p in Scene.Parts)
        {
            if (p is Ask a)
            {
                y += s.Text(a.Text, Face.Title, cx, y, cw, Ink.Ice, 21, 3, center: true).H + 6;
                if (a.Detail != null) y += s.Text(a.Detail, Face.Body, cx, y, cw, Ink.Mist, 16, 6, center: true).H + 4;
                y += 16;
                var yes = s.Text("Approve", Face.Title, cx - 70, y, 160, Ink.Signal, 19, center: true); var no = s.Text("Not now", Face.Title, cx + 70, y, 160, Ink.Ice, 19, center: true);
                s.Text("Ctrl+Alt+Y", Face.Label, cx - 70, y + 27, 160, Ink.Faint, 12.5f, center: true); s.Text("Ctrl+Alt+N", Face.Label, cx + 70, y + 27, 160, Ink.Faint, 12.5f, center: true);
                Hots.Add(new("approve:" + a.ApprovalId, cx - 136, y - 10, 130, 62)); Hots.Add(new("decline:" + a.ApprovalId, cx + 6, y - 10, 130, 62));
                y += 60; continue;
            }
            if (p is Notice n) { y += s.Text(n.Text, Face.Title, cx, y, cw, Ink.Tone(n.Tone), 21, 5, center: true).H + 14; continue; }
            if (p is Headline h) { y += s.Text(h.Text, Face.Display, cx, y, cw + 100, Ink.Ice, 38, 2, center: true).H + 4; if (h.Sub != null) y += s.Text(h.Sub, Face.Title, cx, y, cw, Ink.Mist, 19, 5, center: true).H; y += 14; continue; }
            y = Flow(p, cx - 200, y, 400) + 16;
        }
    }
}
