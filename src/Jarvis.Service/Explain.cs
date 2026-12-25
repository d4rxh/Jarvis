using Jarvis.Core;
using Jarvis.Core.Mind;

namespace Jarvis.Service;

/// <summary>
/// The explainer: a topic opened in JARVIS's own window, with pictures on top and facts under tabs, while JARVIS talks
/// through it and its pointer rests on the thing being spoken about. This part holds what is open and where the tour
/// stands; the voice decides how to say it.
/// </summary>
public sealed class Explainer(Kernel k)
{
    readonly Lock _gate = new(); Topic.Found? _f; Guide? _g; int _tab, _card = -1; readonly Dictionary<string, (Topic.Found F, GuidePicture[] P)> _kept = [];
    public Guide? Now { get { lock (_gate) return _g; } } public string Source => _f?.Source ?? ""; public string Url => _f?.Url ?? "";
    /// <summary>Where the pointer rests: a card of a tab, or -1 for the pictures.</summary>
    public (int Tab, int Card) At { get { lock (_gate) return (_tab, _card); } }

    /// <summary>Opens the window with the words as soon as they are here; the pictures follow a moment later.</summary>
    public async Task<Guide?> Show(string topic, CancellationToken c = default)
    {
        var name = topic.Trim().ToLowerInvariant(); (Topic.Found F, GuidePicture[] P) kept; lock (_gate) _kept.TryGetValue(name, out kept); var f = kept.F ?? await Topic.Look(topic, c); if (f == null) return null;
        var g = f.Guide with { Pictures = kept.P ?? [] }; lock (_gate) { _f = f; _g = g; _tab = 0; _card = -1; } k.Sound("reveal"); Draw();
        if (kept.P == null) _ = Task.Run(async () =>
        {
            try { var p = await Topic.Pictures(f, k.Guardian.Stop); lock (_gate) { if (_kept.Count > 20) _kept.Clear(); if (p.Length > 0) _kept[name] = (f, p); if (_f != f || _g == null) return; _g = _g with { Pictures = p }; } if (p.Length > 0) Draw(); }
            catch (Exception e) when (e is not OperationCanceledException) { Log.Error("explainer pictures", e); } catch (OperationCanceledException) { }
        });
        return g;
    }
    void Draw() { Guide? g; int t, c; lock (_gate) (g, t, c) = (_g, _tab, _card); if (g != null) k.Show(new("knowledge", [g with { Tab = t, Card = c }], Source, 600)); }

    public void Point(int tab, int card) { lock (_gate) { if (_g == null || tab < 0 || tab >= _g.Tabs.Length || card >= _g.Tabs[tab].Cards.Length) return; (_tab, _card) = (tab, card); } k.Pipe.Broadcast("guide.at", new { tab, card }); }
    /// <summary>The talk is over or paused: the pointer goes, the window stays.</summary>
    public void Rest() { if (Now != null) k.Pipe.Broadcast("guide.rest", new { }); }
    public void Closed() { lock (_gate) { _g = null; _f = null; } }

    /// <summary>The stop after this one, or null at the end.</summary>
    public (int Tab, int Card)? Next((int Tab, int Card) at) { var g = Now; if (g == null || at.Tab >= g.Tabs.Length) return null; return at.Card + 1 < g.Tabs[at.Tab].Cards.Length ? (at.Tab, at.Card + 1) : at.Tab + 1 < g.Tabs.Length ? (at.Tab + 1, 0) : null; }
    public GuideCard? Card((int Tab, int Card) at) => Now is { } g && at.Tab < g.Tabs.Length && at.Card >= 0 && at.Card < g.Tabs[at.Tab].Cards.Length ? g.Tabs[at.Tab].Cards[at.Card] : null;

    /// <summary>Which place in the open window a sentence asks for: the next tab, a tab by name, or going on. Null if it asks for none.</summary>
    public (int Tab, int Card)? Wanted(string said)
    {
        var g = Now; if (g == null) return null; var at = At; said = Router.Strip(said).TrimEnd('.', '!', '?', '।').ToLowerInvariant(); const string tab = @"(tab|page|section|topic|टैब|पेज|सेक्शन)";
        if (Rx($@"^(open |show |go to |switch to |move to )?(me )?(the )?next {tab}( please)?$|^(agla|agle|अगला|अगले|नेक्स्ट) {tab}( (pe|par|पे|पर|में))?( (ja|jao|kholo|khol|dikhao|dikha|जा|जाओ|खोलो|खोल|दिखा|दिखाओ)( do| de| दो| दे)?)?$")) return ((at.Tab + 1) % g.Tabs.Length, 0);
        if (Rx($@"^(open |show |go to |switch to |move to |go )?(me )?(the )?(previous|last|back) ?{tab}?$|^(pichla|pichhla|पिछला|पिछले) {tab}( .{{1,12}})?$")) return ((at.Tab + g.Tabs.Length - 1) % g.Tabs.Length, 0);
        if (Rx(@"^(continue|carry on|go on|keep going|resume|aage (batao|bata|bolo)|jaari rakho|आगे (बताओ|बता|बोलो|बढ़ो)|जारी रखो|कंटिन्यू( करो| कर)?)$")) return Next(at) ?? (0, 0);
        if (System.Text.RegularExpressions.Regex.Match(said, $@"^(?:open|show|go to|switch to|tell me about|explain)(?: me)?(?: the)? (?<n>.+?)(?: {tab})?$|^(?<n>.+?) {tab}( (pe|par|पे|पर))?( .{{1,14}})?$|^(?<n>.+?) (dikhao|kholo|batao|दिखाओ|खोलो|बताओ)$") is { Success: true } m)
        { var best = g.Tabs.Select((t, n) => (n, s: Onscreen.Fits(m.Groups["n"].Value, t.Name))).MaxBy(x => x.s); if (best.s >= .85) return (best.n, 0); }
        return null; bool Rx(string p) => System.Text.RegularExpressions.Regex.IsMatch(said, p);
    }
}
