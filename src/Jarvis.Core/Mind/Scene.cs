using System.Text.Json.Serialization;

namespace Jarvis.Core.Mind;

/// <summary>
/// The only vocabulary anything — including a language model — can use to put something on screen. Plain typed data
/// with hard limits: no markup, no scripts, no arbitrary URLs.
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(Headline), "headline")] [JsonDerivedType(typeof(Facts), "facts")] [JsonDerivedType(typeof(Portrait), "portrait")] [JsonDerivedType(typeof(Agenda), "agenda")]
[JsonDerivedType(typeof(Timeline), "timeline")] [JsonDerivedType(typeof(Comparison), "comparison")] [JsonDerivedType(typeof(Chart), "chart")] [JsonDerivedType(typeof(Progress), "progress")]
[JsonDerivedType(typeof(Notice), "notice")] [JsonDerivedType(typeof(Ask), "ask")] [JsonDerivedType(typeof(Guide), "guide")]
public abstract record Part;
public sealed record Headline(string Text, string? Sub = null) : Part;
public sealed record FactItem(string Label, string Value);
public sealed record Facts(FactItem[] Items) : Part;
/// <param name="Image">Path inside JARVIS's own media cache; never a remote address.</param>
public sealed record Portrait(string Image, string Name, string? Line, string Credit) : Part;
public sealed record AgendaItem(string Title, string? When, string? Note, string Tone = "normal");
public sealed record Agenda(AgendaItem[] Items, string? Heading = null) : Part;
public sealed record Mark(DateTimeOffset At, DateTimeOffset? Until, string Label, string Tone = "normal");
public sealed record Timeline(DateTimeOffset From, DateTimeOffset To, Mark[] Marks) : Part;
public sealed record Comparison(string[] Columns, string[][] Rows) : Part;
public sealed record ChartPoint(string Label, double Value);
public sealed record Chart(string Title, ChartPoint[] Points, string? Unit = null) : Part;
public sealed record Progress(string Label, double Fraction) : Part;
public sealed record Notice(string Text, string Tone = "normal") : Part;
public sealed record Ask(string ApprovalId, string Text, string? Detail = null) : Part;
/// <summary>A topic explained in pictures and short facts, sorted under tabs. Tab and Card say where JARVIS's pointer rests; -1 is nowhere.</summary>
public sealed record Guide(string Title, string? Line, GuidePicture[] Pictures, GuideTab[] Tabs, int Tab = 0, int Card = -1) : Part
{
    /// <summary>The open tab in the plain parts every screen can draw, for the first look, which has no explainer window.</summary>
    public Part[] Plain()
    {
        var l = new List<Part> { new Headline(Title, Line) }; var cards = Tabs.Length == 0 ? [] : Tabs[Math.Clamp(Tab, 0, Tabs.Length - 1)].Cards; if (Pictures.Length > 0) l.Add(new Portrait(Pictures[0].Image, Pictures[0].Line, null, Pictures[0].Credit));
        var facts = cards.Where(c => c.Label.Length > 0 && c.Text.Length <= 80).Select(c => new FactItem(c.Label, c.Text)).ToArray(); if (facts.Length > 0) l.Add(new Facts(facts)); foreach (var c in cards.Where(c => c.Label.Length == 0 || c.Text.Length > 80).Take(2)) l.Add(new Notice(c.Text)); return [.. l];
    }
}
/// <param name="Image">Path inside JARVIS's own media cache; never a remote address.</param>
public sealed record GuidePicture(string Image, string Line, string Credit);
public sealed record GuideTab(string Name, GuideCard[] Cards);
/// <param name="Label">What it is about; empty for a plain sentence.</param>
public sealed record GuideCard(string Label, string Text);

public sealed record Scene(string Mode, Part[] Parts, string? Source = null, int Seconds = 12)
{
    static readonly string[] Modes = ["mission", "knowledge", "conversation", "execution", "focus", "research", "notice"];
    static readonly string[] Tones = ["normal", "warn", "good", "quiet"];
    static string Cut(string? s, int n) { s = new string([.. (s ?? "").Where(c => !char.IsControl(c) || c == '\n')]).Trim(); return s.Length <= n ? s : s[..(n - 1)].TrimEnd() + "…"; }
    static string Tone(string t) => Tones.Contains(t) ? t : "normal";

    /// <summary>Returns a scene that is safe to draw, or throws with the reason. Called on every scene, whoever made it.</summary>
    public Scene Checked(string mediaRoot)
    {
        if (!Modes.Contains(Mode)) throw new ArgumentException($"Unknown mode “{Mode}”.");
        if (Parts.Length is 0 or > 6) throw new ArgumentException("A scene needs one to six parts.");
        var root = Path.GetFullPath(mediaRoot) + Path.DirectorySeparatorChar;
        string Own(string image) => Path.GetFullPath(image).StartsWith(root, StringComparison.OrdinalIgnoreCase) && File.Exists(image) ? Path.GetFullPath(image) : throw new ArgumentException("Images must come from JARVIS's media cache.");
        Part Check(Part p) => p switch
        {
            Guide g => g.Tabs.Length > 0 && g.Tabs.All(t => t.Cards.Length > 0) ? new Guide(Cut(g.Title, 60), g.Line == null ? null : Cut(g.Line, 130), [.. g.Pictures.Take(4).Select(i => new GuidePicture(Own(i.Image), Cut(i.Line, 70), Cut(i.Credit, 90)))], [.. g.Tabs.Take(6).Select(t => new GuideTab(Cut(t.Name, 22), [.. t.Cards.Take(6).Select(c => new GuideCard(Cut(c.Label, 40), Cut(c.Text, 260)))]))], Math.Clamp(g.Tab, 0, Math.Min(6, g.Tabs.Length) - 1), g.Card) : throw new ArgumentException("A guide needs tabs with something in them."),
            Headline h => new Headline(Cut(h.Text, 120), h.Sub == null ? null : Cut(h.Sub, 200)),
            Facts f => new Facts([.. f.Items.Take(6).Select(i => new FactItem(Cut(i.Label, 28), Cut(i.Value, 80)))]),
            Portrait i => Path.GetFullPath(i.Image).StartsWith(root, StringComparison.OrdinalIgnoreCase) && File.Exists(i.Image) ? new Portrait(Path.GetFullPath(i.Image), Cut(i.Name, 60), i.Line == null ? null : Cut(i.Line, 120), Cut(i.Credit, 90)) : throw new ArgumentException("Images must come from JARVIS's media cache."),
            Agenda a => new Agenda([.. a.Items.Take(5).Select(i => new AgendaItem(Cut(i.Title, 150), i.When == null ? null : Cut(i.When, 24), i.Note == null ? null : Cut(i.Note, 110), Tone(i.Tone)))], a.Heading == null ? null : Cut(a.Heading, 40)),
            Timeline t => t.To > t.From ? t with { Marks = [.. t.Marks.Take(8).Select(m => m with { Label = Cut(m.Label, 40), Tone = Tone(m.Tone) })] } : throw new ArgumentException("A timeline must end after it starts."),
            Comparison c => c.Columns.Length is >= 2 and <= 4 && c.Rows.All(r => r.Length == c.Columns.Length) ? new Comparison([.. c.Columns.Select(x => Cut(x, 28))], [.. c.Rows.Take(7).Select(r => r.Select(x => Cut(x, 40)).ToArray())]) : throw new ArgumentException("Every comparison row needs one value per column."),
            Chart c => c.Points.Length is >= 2 and <= 60 && c.Points.All(x => double.IsFinite(x.Value)) ? new Chart(Cut(c.Title, 60), [.. c.Points.Select(x => new ChartPoint(Cut(x.Label, 14), x.Value))], c.Unit == null ? null : Cut(c.Unit, 8)) : throw new ArgumentException("A chart needs 2 to 60 real values."),
            Progress g => new Progress(Cut(g.Label, 70), Math.Clamp(g.Fraction, 0, 1)),
            Notice n => new Notice(Cut(n.Text, 900), Tone(n.Tone)),
            Ask a => new Ask(a.ApprovalId, Cut(a.Text, 160), a.Detail == null ? null : Cut(a.Detail, 400)),
            _ => throw new ArgumentException("Unknown part."),
        };
        return this with { Parts = [.. Parts.Select(Check)], Source = Source == null ? null : Cut(Source, 90), Seconds = Math.Clamp(Seconds, 2, 600) };
    }
}

public sealed record Reply(string Text, Scene? Scene = null, string Lang = "en", string Intent = "", bool Deep = false, string? Approval = null, double Ms = 0, bool Ok = true);
