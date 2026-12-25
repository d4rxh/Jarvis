using System.Globalization;
using System.Numerics;
using Jarvis.Core.Mind;

namespace Jarvis.Spatial;

/// <summary>The day on its true scale. Marks sit at their real time on the rail side; leaders carry each one to its words.</summary>
public sealed class Today(Engine e, Words w) : Panel(e, w)
{
    public override string Id => "today"; public override string Name => "Today"; public AgendaItem[] Items = []; public Timeline? Line_; public string Heading = "Today"; readonly List<(float Y, float H)> _rows = []; float X0 => Line_ != null ? 104 : Right ? 28 : 34;
    static string Hour(DateTimeOffset t) => t.LocalDateTime.ToString("h tt", CultureInfo.InvariantCulture).ToLowerInvariant();
    public override void Build()
    {
        W = 440; _rows.Clear(); float y = 60; for (int i = 0; i < Items.Length; i++) { var h = T.Set(Items[i].Title, i == 0 ? Role.Title : Role.Title, i == 0 ? 24 : 17.5f, W - X0 - 34, 3).H + 4; if (Items[i].When != null) h += 23; if (Items[i].Note != null) h += T.Set(Items[i].Note!, Role.Body, 15, W - X0 - 34, 2).H + 3; _rows.Add((y, h)); y += h + (i == 0 ? 30 : 22); }
        H = Math.Max(Line_ != null ? 330 : 170, y + 18);
    }
    protected override void Paint()
    {
        Head(Heading.ToUpperInvariant(), DateTime.Now.ToString("ddd d MMM", CultureInfo.InvariantCulture)); float top = 72, bot = H - 34; var ys = new float?[Items.Length];
        if (Line_ is { } l)
        {
            var span = (l.To - l.From).TotalHours; float At(DateTimeOffset t) => top + (bot - top) * (float)Math.Clamp((t - l.From).TotalHours / span, 0, 1); var q = Show(.05f, .7f); Line(66, top, 66, bot, 1, Tone.Ice.Al(.30f), draw: q);
            var first = new DateTimeOffset(l.From.Year, l.From.Month, l.From.Day, l.From.Hour, 0, 0, l.From.Offset); if (first < l.From) first = first.AddHours(1); int step = span > 9 ? 2 : 1, n = 0;
            for (var h = first; h <= l.To; h = h.AddHours(step), n++) { var hy = At(h); Line(60, hy, 66, hy, 1, Tone.Ice.Al(.55f * Show(.1f + n * .03f, .2f))); Text(Hour(h), Role.Label, 12.5f, 12, hy - 8, 43, Tone.Faint, .1f + n * .03f, 1, right: true, hot: 0); }
            var now = DateTimeOffset.Now; if (now >= l.From && now <= l.To) { var ny = At(now); var s = Show(.5f, .3f); Line(54, ny, 74, ny, 2, Accent.Al(s), .9f); Dot(66, ny, 4, Accent.Al(s), .5f); }
            for (int i = 0; i < Items.Length; i++)
            {
                var m = l.Marks.FirstOrDefault(m => Items[i].Title.Contains(m.Label.TrimEnd('…'), StringComparison.OrdinalIgnoreCase) || m.Label.Contains(Items[i].Title, StringComparison.OrdinalIgnoreCase)) ?? (l.Marks.Length == Items.Length ? l.Marks[i] : null); if (m == null) continue;
                var c = Items[i].Tone == "warn" ? Tone.Amber : i == 0 ? Accent : Tone.Ice; float a = At(m.At), b = m.Until is { } u ? At(u) : a + 4, d = Show(.35f + i * .10f, .35f); if (b - a < 4) b = a + 4; Line(66, a, 66, b, 4, c.Al(d * (i == 0 ? 1 : .75f)), i == 0 ? .5f : .1f, d, z: -2);
                float ry = _rows[i].Y + 13, mid = Math.Clamp(ry, a + 2, b - 2), ex = 84; var lead = Show(.45f + i * .10f, .3f); Line(69, mid, ex, ry, 1.1f, c.Al(.55f), 0, Mo.Sat(lead * 2)); Line(ex, ry, X0 - 7, ry, 1.1f, c.Al(.55f), 0, Mo.Sat(lead * 2 - 1));
            }
        }
        for (int i = 0; i < Items.Length; i++)
        {
            var it = Items[i]; float y = _rows[i].Y, d = .40f + i * .11f, z = i == 0 ? -22 : 0, wd = W - X0 - 34; var tone = it.Tone == "warn" ? Tone.Amber : it.Tone == "good" ? Tone.Good : i == 0 ? Ink : Tone.Mist;
            if (it.When != null) { Text(it.When, Role.Numeral, 15.5f, X0, y, wd, tone, d, 1, z); y += 23; }
            y += Text(it.Title, Role.Title, i == 0 ? 24 : 17.5f, X0, y, wd, Tone.Ice, d + .05f, 3, z).H + 4; if (it.Note != null) Text(it.Note, Role.Body, 15, X0, y, wd, Tone.Mist, d + .10f, 2, z);
        }
    }
}

/// <summary>A person, place or thing. The picture stands in front of the glass and breaks its outline.</summary>
public sealed class Knowledge(Engine e, Words w) : Panel(e, w)
{
    public override string Id => "knowledge"; public override string Name => "Knowledge"; public string Title = "", Line_ = "", Body = ""; public string? Image, Credit; public FactItem[] Facts = []; float _y0; const float PH = 316;
    public override void Build()
    {
        W = 424; _y0 = Image != null ? PH - 46 : 54; var y = _y0 + T.Set(Title, Role.Display, Size, W - 60, 2).H + 6; if (Line_.Length > 0) y += T.Set(Line_, Role.Title, 16.5f, W - 70, 2).H + 14; foreach (var f in Facts) y += Math.Max(24, T.Set(f.Value, Role.Body, 16, W - 178, 2).H + 5); if (Body.Length > 0) y += T.Set(Body, Role.Body, 16, W - 70, 8).H + 16; H = y + 58;
    }
    float Size => Title.Length > 22 ? 28 : Title.Length > 15 ? 34 : 40;
    protected override float Thin => .80f;
    protected override void Paint()
    {
        float x = Right ? 26 : 34; var q = Show(0, .8f);
        if (Image != null && T.Picture(Image, 392, (int)PH) is { } pic)
        {
            float px = Right ? -18 : W - 392 + 18, py = -26; E.Quad(Fx.Image, px, py, 392, PH, Tone.Ice, new(q, .34f, 1, 14), new(392, PH, 24, 0), tex: pic, z: -46); var c = Tone.Ice.Al(.9f); Brackets(px - 9, py - 9, 392 + 18, PH - 30, 20, c, Show(.25f, .4f), -62);
            if (Demo) Text("Demo data", Role.Label, 13.5f, px + 20, py + 8, 120, Tone.Amber, .4f, 1, -64);
        }
        else Head(Source?.StartsWith("Weather") == true ? "Weather" : "Knowledge");
        var y = _y0; y += Text(Title, Role.Display, Size, x, y, W - 60, Tone.Ice, .30f, 2, Image != null ? -70 : -16).H + 6; if (Line_.Length > 0) y += Text(Line_, Role.Title, 16.5f, x, y, W - 70, Ink, .42f, 2, -30).H + 14;
        for (int i = 0; i < Facts.Length; i++) { var d = .50f + i * .07f; Text(Facts[i].Label, Role.Label, 14, x, y + 1, 104, Tone.Faint, d, 2); var b = Text(Facts[i].Value, Role.Body, 16, x + 112, y, W - 178, Tone.Ice, d + .04f, 2); y += Math.Max(24, b.H + 5); }
        if (Body.Length > 0) { y += 6; y += Text(Body, Role.Body, 16, x, y, W - 70, Tone.Ice.Al(.92f), .62f, 8).H + 10; }
        Text(string.Join(".  ", new[] { Source, Image != null ? Credit : null }.Where(s => !string.IsNullOrWhiteSpace(s))), Role.Body, 12.5f, x, H - 44, W - 60, Tone.Faint, .9f, 2);
    }
}

/// <summary>
/// A topic explained: photographs standing in front of the glass, its facts below them under tabs, and one card lit at a
/// time, the one JARVIS is talking about and its pointer rests on.
/// </summary>
public sealed class GuidePanel(Engine e, Words w) : Panel(e, w)
{
    public override string Id => "guide"; public override string Name => "Explainer"; public Guide G = new("", null, [], []); public int Tab, Card = -1; public float Room = 1000; public bool Talking;
    const float Edge_ = 30, Gap = 12; float _ph, _y0, _tabs, _cards, _since = -9; Spring _tall = new(0, 11, 1), _lit = new(0, 12, .9f); readonly List<(float X, float Y, float W, float H)> _at = [];
    GuideCard[] Cards => G.Tabs.Length > Tab ? G.Tabs[Tab].Cards : [];
    protected override bool Live => Age - _since < 1.4f || !_lit.Still || !_tall.Still; protected override float Thin => .72f; protected override (float X, float Y) CloseAt => (Right ? 24 : W - 34, 24);

    /// <summary>The height of its fullest tab; the window is placed for that one, so it can grow without leaving the screen.</summary>
    public float Most { get; private set; }
    /// <summary>Facts stand two abreast; sentences get the whole width.</summary>
    float Lay(GuideCard[] cards, List<(float X, float Y, float W, float H)>? to)
    {
        float y = 0, full = W - 2 * Edge_, half = (full - Gap) / 2; for (int i = 0; i < cards.Length;)
        {
            var two = Short(cards[i]) && i + 1 < cards.Length && Short(cards[i + 1]); float h = Tall(cards[i], two ? half : full); if (two) h = Math.Max(h, Tall(cards[i + 1], half));
            to?.Add((Edge_, y, two ? half : full, h)); if (two) to?.Add((Edge_ + half + Gap, y, half, h)); y += h + 10; i += two ? 2 : 1;
        }
        return y;
    }
    static bool Short(GuideCard c) => c.Label.Length > 0 && c.Text.Length <= 64;
    float Tall(GuideCard c, float w) => Short(c) ? 25 + T.Set(c.Text, Role.Title, 18.5f, w - 46, 2).H + 20 : (c.Label.Length > 0 ? 25 : 0) + T.Set(c.Text, Role.Body, 16, w - 60, 5).H + 20;

    public override void Build()
    {
        W = 820; Tab = Math.Clamp(Tab, 0, Math.Max(0, G.Tabs.Length - 1)); var most = G.Tabs.Length == 0 ? 0 : G.Tabs.Max(t => Lay(t.Cards, null)); float head = T.Set(G.Title, Role.Display, 36, W - 90, 1).H + (G.Line != null ? 27 : 0), rest = head + 12 + 42 + most + 48;
        _ph = G.Pictures.Length == 0 ? 0 : Math.Clamp(Room - rest - 100, 120, 226); _y0 = G.Pictures.Length == 0 ? 26 : _ph + 74; _tabs = _y0 + head + 12; _cards = _tabs + 42; _at.Clear(); H = _cards + Lay(Cards, _at) + 40; Most = _cards + most + 40; if (_tall.V < 1) _tall.Jump(H); else _tall.To = H;
    }
    /// <summary>The middle of what is being talked about, for the pointer. It stands at the side, so it never covers the words.</summary>
    public (float X, float Y)? Spot() => Card >= 0 && Card < _at.Count ? (_at[Card].X + _at[Card].W - 24, _cards + _at[Card].Y + _at[Card].H * .42f) : G.Pictures.Length > 0 ? (W / 2, _ph * .55f) : (W - 120, _y0 + 18);
    public void Go(int tab, int card) { tab = Math.Clamp(tab, 0, Math.Max(0, G.Tabs.Length - 1)); if (tab != Tab) { Tab = tab; _since = Age; } Card = card; _at.Clear(); H = _cards + Lay(Cards, _at) + 40; _tall.To = H; _lit.Jump(0); _lit.To = 1; }

    protected override void Paint()
    {
        _lit.Step(.01f); _tall.Step(.01f); H = _tall.Still ? _tall.To : _tall.V; float swap = _since < 0 ? 0 : _since - Cue.Glass + .08f;
        int n = G.Pictures.Length; if (n > 0)
        {
            float w = n == 1 ? 520 : (W - 2 * Edge_ - (n - 1) * Gap) / n, x0 = n == 1 ? (W - 520) / 2 : Edge_; for (int i = 0; i < n; i++)
            {
                var p = G.Pictures[i]; float x = x0 + i * (w + Gap), py = -22; var q = Show(.05f + i * .10f, .7f); if (q <= 0 || T.Picture(p.Image, (int)w, (int)_ph, .4f) is not { } pic) continue; var z = -44 - (i % 2) * 8;
                E.Quad(Fx.Image, x, py + (1 - Mo.Out(q)) * 18, w, _ph, Tone.Ice, new(q, .30f, 1, 14), new(w, _ph, 18, 0), tex: pic, z: z); Brackets(x - 5, py - 5, w + 10, _ph + 10, 16, Accent.Al(Card < 0 && Talking ? 1 : .6f), Show(.25f + i * .1f, .4f), z - 12);
                var cap = Text(p.Line, Role.Label, 12.5f, x, py + _ph + 9, w, Tone.Mist, .35f + i * .1f, 2); Text(p.Credit, Role.Body, 11, x, py + _ph + 11 + cap.H, w, Tone.Faint, .4f + i * .1f, 2);
            }
        }
        float y = _y0; y += Text(G.Title, Role.Display, 36, Edge_, y, W - 90, Tone.Ice, .15f, 1, -26).H; if (G.Line != null) Text(G.Line, Role.Title, 16, Edge_, y + 2, W - 90, Ink, .25f, 1, -16);
        float tx = Edge_, all = G.Tabs.Sum(t => T.Set(t.Name, Role.Label, 14, 400, 1).W + 30) + (G.Tabs.Length - 1) * 6, sq = Math.Min(1, (W - 2 * Edge_) / Math.Max(1, all));
        for (int i = 0; i < G.Tabs.Length; i++) { var tw = (T.Set(G.Tabs[i].Name, Role.Label, 14, 400, 1).W + 30) * sq; Button($"tab.{i}", G.Tabs[i].Name, tx, _tabs, tw, 31, .3f + i * .04f, i == Tab); tx += tw + 6 * sq; }
        for (int i = 0; i < Cards.Length && i < _at.Count; i++)
        {
            var c = Cards[i]; var (cx, cy, cw, ch) = _at[i]; cy += _cards; var d = swap + (_since < 0 ? .42f : 0) + i * .06f; var q = Show(d, .4f); if (q <= 0) continue; var now = i == Card && Talking; var l = now ? _lit.V : 0; var hot = Hover && In(cx, cy, cw, ch); Touches.Add(new($"card.{i}", cx, cy, cw, ch)); var z = -4 - 16 * l;
            E.Quad(Fx.Glass, cx, cy + (1 - Mo.Out(q)) * 10, cw, ch, Tone.Ice, new(Mo.Out(q), 0, .62f, 11), new(cw, ch, 1, 0), new(.08f + .38f * l + (hot ? .14f : 0), .34f + .61f * l, 0, 0), z: z); if (l > 0) Line(cx + 2, cy + 7, cx + 2, cy + ch - 7, 3, Accent.Al(l), .7f * l, l, z: z - 3);
            float yy = cy + 10; if (c.Label.Length > 0) { Text(c.Label, Role.Label, 13.5f, cx + 16, yy, cw - 60, now ? Ink : Tone.Faint, d + .03f, 1, z - 1); yy += 23; }
            if (Short(c)) Text(c.Text, Role.Title, 18.5f, cx + 16, yy, cw - 46, Tone.Ice, d + .06f, 2, z - 1); else Text(c.Text, Role.Body, 16, cx + 16, yy, cw - 60, Tone.Ice.Al(now ? 1 : .88f), d + .06f, 5, z - 1);
        }
        if (Source != null) Text(Source, Role.Body, 12, Edge_, H - 30, W - 60, Tone.Faint, .8f, 1);
    }
}

/// <summary>A longer answer, set for reading from a distance.</summary>
public sealed class Answer(Engine e, Words w) : Panel(e, w)
{
    public override string Id => "answer"; public override string Name => "Answer"; public string Title = "", Body = ""; public string Tone_ = "normal";
    public override void Build() { W = 480; H = 48 + (Title.Length > 0 ? T.Set(Title, Role.Title, 23, W - 74, 4).H + 12 : 0) + (Body.Length > 0 ? T.Set(Body, Role.Body, 17, W - 74, 24).H + 8 : 0) + (Source != null ? 40 : 24); }
    protected override void Paint()
    {
        Head("Answer"); float x = Right ? 28 : 34, y = 48; if (Title.Length > 0) y += Text(Title, Role.Title, 23, x, y, W - 74, Tone_ == "warn" ? Tone.Amber : Tone.Ice, .1f, 4, -18).H + 12; if (Body.Length > 0) Text(Body, Role.Body, 17, x, y, W - 74, Tone.Ice.Al(.93f), .25f, 24, hot: .5f); if (Source != null) Text(Source, Role.Body, 12.5f, x, H - 32, W - 60, Tone.Faint, .6f, 1);
    }
}

/// <summary>Something that needs a yes. It can be answered by voice, by key, or here.</summary>
public sealed class Approval(Engine e, Words w) : Panel(e, w)
{
    public override string Id => "approval"; public override string Name => "Approval"; public string Ask = "", Detail = "", Key = "";
    public override void Build() { W = 460; H = 54 + T.Set(Ask, Role.Title, 22, W - 74, 4).H + 10 + (Detail.Length > 0 ? T.Set(Detail, Role.Body, 16, W - 74, 8).H + 14 : 0) + 74; }
    protected override void Paint() { Head("Needs your approval"); float x = Right ? 28 : 34, y = 50; y += Text(Ask, Role.Title, 22, x, y, W - 74, Tone.Ice, .1f, 4, -18).H + 10; if (Detail.Length > 0) Text(Detail, Role.Body, 16, x, y, W - 74, Tone.Mist, .2f, 8); Button("approve", "Approve", x, H - 62, 130, 38, .4f, true, Tone.Good); Button("decline", "Decline", x + 142, H - 62, 130, 38, .45f); Text("or say yes or no", Role.Body, 14, x + 288, H - 53, 130, Tone.Faint, .5f, 1); }
}

/// <summary>What JARVIS is doing on the computer, one honest step at a time.</summary>
public sealed class Steps(Engine e, Words w) : Panel(e, w)
{
    public override string Id => "steps"; public override string Name => "Computer task"; public string Title = ""; public string[] Items = []; public int At; public string State = "working"; protected override bool Live => At < Items.Length && State == "working";
    public override void Build() { W = 372; H = 62 + T.Set(Title, Role.Title, 20, W - 70, 2).H + 14 + Items.Length * 34 + 14; }
    protected override void Paint()
    {
        bool halt = State is "failed" or "stopped"; Head(State switch { "done" => "Done", "failed" => "Stopped at a problem", "stopped" => "Stopped", _ => Demo ? "Computer task" : "Working on it" }); float x = Right ? 28 : 34, y = 46; y += Text(Title, Role.Title, 20, x, y, W - 70, Tone.Ice, .1f, 2, -16).H + 22;
        for (int i = 0; i < Items.Length; i++, y += 34)
        {
            var q = Show(.2f + i * .07f, .3f); float cx = x + 9; bool done = i < At, now = i == At; if (i > 0) Line(cx, y - 23, cx, y - 9, 1.2f, (i <= At ? Tone.Good : Tone.Ice.Al(.35f)).Al(q));
            if (done) { Dot(cx, y, 5, Tone.Good.Al(q)); } else if (now && halt) { Arc(cx, y, 7, 2, 0, 1, Tone.Amber.Al(q), .4f); Dot(cx, y, 2.6f, Tone.Amber.Al(q)); } else if (now) { Arc(cx, y, 7, 2, (A * .9f) % 1, .62f, Accent.Al(q), .5f, 1); Dot(cx, y, 2.4f, Tone.Ice.Al(q)); } else Arc(cx, y, 6, 1.2f, 0, 1, Tone.Ice.Al(.4f * q));
            Text(Items[i], Role.Body, 16.5f, x + 32, y - 12, W - 100, now ? halt ? Tone.Amber : Tone.Ice : done ? Tone.Mist : Tone.Faint, .22f + i * .07f, 1);
        }
    }
}

/// <summary>Real readings from this PC, as three concentric scales. There is no panel; the instrument is the window.</summary>
public sealed class Instrument(Engine e, Words w) : Panel(e, w)
{
    public override string Id => "system"; public override string Name => "System"; public Spring Cpu = new(0, 4, 1), Ram = new(0, 4, 1), Gpu = new(0, 4, 1); public string RamText = "", GpuText = "", Heat = ""; protected override bool Live => !(Cpu.Still && Ram.Still && Gpu.Still); protected override bool AlwaysClose => true; protected override (float X, float Y) CloseAt => (W - 18, 28);
    public override void Build() { W = 372; H = 208; Framed = false; }
    protected override void Paint()
    {
        Cpu.Step(.01f); Ram.Step(.01f); Gpu.Step(.01f); float cx = Right ? W - 104 : 104, cy = 104; var q = Show(-.4f, .5f); E.Quad(Fx.Disc, cx - 104, cy - 104, 208, 208, Vector4.Lerp(new(.022f, .150f, .335f, 1), new(.235f, .020f, .038f, 1), E.Crimson * .92f).Al(Dense * q), new(102, 0, 0, 0), new(208, 0, 0, 0), z: 14); Arc(cx, cy, 101, 1.8f, 0, Mo.Out(q), Accent.Al(q), .30f); Arc(cx, cy, 96, 4, .55f, .40f, Ink.Al(.55f * q), ticks: 100);
        (string N, Spring V, string X, float R)[] a = [("Processor", Cpu, $"{Cpu.V * 100:0}%", 86), ("Graphics", Gpu, $"{Gpu.V * 100:0}%", 70), ("Memory", Ram, $"{Ram.V * 100:0}%", 54)]; float tx = Right ? 0 : 222;
        E.Quad(Fx.Glass, tx - (Right ? 0 : 12), 12, 162, 184, Tone.Ice, new(Show(-.2f, .4f), Right ? 1 : 0, Dense, 20), new(162, 184, .5f, 0), z: 16);
        for (int i = 0; i < 3; i++)
        {
            var (n, v, x, r) = a[i]; var c = v.V > .88f ? Tone.Amber : i == 0 ? Ink : Tone.Ice.Al(i == 1 ? .95f : .70f); var d = Show(i * .1f, .7f); Arc(cx, cy, r, 1, -.375f, .75f, Tone.Ice.Al(.28f * d), ticks: i == 0 ? 80 : 0); Arc(cx, cy, r, 5, -.375f, .75f * Math.Max(.004f, v.V * Mo.Out(d)), c.Al(d), .35f);
            float y = 24 + i * 56, lx = tx + (Right ? 14 : 8); Text(n, Role.Label, 13.5f, lx, y, 130, Tone.Mist, .1f + i * .08f, 1); Text(x, Role.Numeral, 25, lx, y + 16, 130, c with { W = 1 }, .15f + i * .08f, 1, -10, hot: 0);
        }
        Text(Heat, Role.Numeral, 22, cx - 50, cy - 18, 100, Tone.Ice, .3f, 1, -14, center: true, hot: 0); Text("GPU heat", Role.Label, 12, cx - 50, cy + 10, 100, Tone.Faint, .35f, 1, -14, center: true);
    }
}

/// <summary>Where an answer came from: sources at different distances, each joined to the claim it supports or failed to.</summary>
public sealed class Research(Engine e, Words w) : Panel(e, w)
{
    public override string Id => "research"; public override string Name => "Research"; public string Question = "", Finding = ""; public (string Name, string Says, bool Holds)[] From = []; protected override bool AlwaysClose => true; float _fy; protected override (float X, float Y) CloseAt => (W - 42, _fy + 23);
    public override void Build() { W = 690; H = 96 * From.Length + 34; Framed = false; }
    protected override void Paint()
    {
        float fx = 322, fw = 350, fh = 92 + T.Set(Finding, Role.Title, 19, fw - 56, 7).H + 22, fy = _fy = Math.Max(6, (H - fh) / 2);
        for (int i = 0; i < From.Length; i++)
        {
            var (n, s, ok) = From[i]; float y = 12 + i * 96, x = i % 2 == 0 ? 0 : 22, z = new[] { 40f, -10, 60, 10 }[i % 4], d = i * .12f, q = Show(d - .4f, .45f); var c = ok ? Ink : Tone.Amber; E.Quad(Fx.Glass, x, y, 248, 80, Tone.Ice, new(Mo.Out(q), 0, Dense, 14), new(248, 80, .85f, 1 - q), z: z); Line(x - 4, y, x - 4, y + 80, 1.8f, c.Al(q), .3f, q, z: z - 4); Line(x - 8, y + 28, x - 8, y + 52, 3.6f, c.Al(q), .3f, z: z - 4);
            Text(n, Role.Label, 14, x + 14, y + 8, 222, c, d, 1, z - 2); Text(s, Role.Body, 14.5f, x + 14, y + 29, 222, ok ? Tone.Ice : Tone.Mist, d + .05f, 2, z - 2);
            var l = Show(.35f + d, .35f); float my = y + 40, ty = fy + fh / 2 + (i - (From.Length - 1) / 2f) * 16; Line(x + 248, my, 286, my, 1.3f, c.Al(.8f), .12f, Mo.Sat(l * 3), ok ? 0 : 8, z: 0); Line(286, my, 304, ty, 1.3f, c.Al(.8f), .12f, Mo.Sat(l * 3 - 1), ok ? 0 : 8, z: 0); Line(304, ty, ok ? fx : fx - 10, ty, 1.3f, c.Al(.8f), .12f, Mo.Sat(l * 3 - 2), ok ? 0 : 8, z: 0); if (!ok && l >= 1) { Line(fx - 14, ty - 4, fx - 6, ty + 4, 1.6f, c); Line(fx - 14, ty + 4, fx - 6, ty - 4, 1.6f, c); }
        }
        var f = Show(.45f, .5f); E.Quad(Fx.Glass, fx, fy, fw, fh, Tone.Ice, new(Mo.Out(f), 0, Math.Min(.94f, Dense + .05f), 24), new(fw, fh, .8f, 1 - f), z: -34); Line(fx - 6, fy, fx - 6, fy + fh, 1.8f, Accent.Al(f), .4f, f, z: -41); Line(fx - 10, fy + fh / 2 - 22, fx - 10, fy + fh / 2 + 22, 4, Ink.Al(f), .35f, z: -41);
        Text(Question, Role.Label, 14.5f, fx + 22, fy + 14, fw - (Demo ? 176 : 70), Tone.Mist, .6f, 2, -36); if (Demo) Text("Demo data", Role.Label, 13.5f, fx + fw - 172, fy + 14, 110, Tone.Amber, .65f, 1, -36, right: true); Text(Finding, Role.Title, 19, fx + 22, fy + 58, fw - 56, Tone.Ice, .7f, 7, -44);
        int good = From.Count(x => x.Holds); Text($"{good} of {From.Length} sources agree", Role.Body, 14, fx + 22, fy + fh - 32, fw - 50, Tone.Good, .85f, 1, -36);
    }
}

/// <summary>The reviewer's controls. Part of this prototype only.</summary>
public sealed class Review(Engine e, Words w, Func<string, bool> on) : Panel(e, w)
{
    public override string Id => "review"; public override string Name => "Controls"; public string[] Sounds = []; public string Playing = "";
    (string Group, (string Id, string Label)[] B, int Cols)[] Groups => [
        ("Show a window", [("show.today", "Today"), ("show.knowledge", "Knowledge"), ("show.steps", "Task"), ("show.research", "Research"), ("show.system", "System"), ("clear", "Close all")], 6),
        ("Preview its states", [("boot", "Startup"), ("listen", "Listening"), ("speak", "Speaking"), ("work", "Working"), ("deep", E.Original ? "Deep focus" : "Sharingan")], 5),
        ("Typography", [("type.0", "A  Futuristic"), ("type.1", "B  Cinematic"), ("type.2", "C  Optical")], 3),
        ("Sounds", [.. Sounds.Select(s => ("sound." + s, s switch { "advanced" => E.Original ? "Deep focus" : "Sharingan", "shift" => "Deepen", _ => char.ToUpper(s[0]) + s[1..] }))], 6),
        ("Voice and motion", [("wake", "Hear “Jarvis”"), ("still", "Less motion"), ("dim", "Dark visor"), ("mute", "Mute"), ("exit", "Close")], 5)];
    public override void Build() { W = 560; float y = 46; foreach (var g in Groups) y += 22 + (int)Math.Ceiling(g.B.Length / (double)g.Cols) * 36 + 8; H = y + 12; }
    protected override void Paint()
    {
        Head("Controls"); float y = 46, x = 22, n = 0; foreach (var g in Groups)
        {
            Text(g.Group, Role.Label, 13, x, y, 240, Tone.Faint, .05f + n * .05f, 1); y += 22; float gap = 6, bw = (W - 44 - gap * (g.Cols - 1)) / g.Cols; for (int i = 0; i < g.B.Length; i++) Button(g.B[i].Id, g.B[i].Label, x + i % g.Cols * (bw + gap), y + i / g.Cols * 36, bw, 30, .08f + n * .05f + i * .015f, on(g.B[i].Id)); y += (int)Math.Ceiling(g.B.Length / (double)g.Cols) * 36 + 8; n++;
        }
    }
}
