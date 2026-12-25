using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Jarvis.Core;
using Jarvis.Core.Mind;

namespace Jarvis.Service;

/// <summary>
/// Gathers a topic for the explainer window: the encyclopedia's own facts and sentences, and photographs whose licence
/// allows reuse, each with its author. Nothing is written by a model and nothing is filled in when it is missing.
/// </summary>
public static partial class Topic
{
    public sealed record Found(Guide Guide, string Source, string Url, List<(string File, string Line)> Files, string Asked);

    public static async Task<Found?> Look(string topic, CancellationToken c = default)
    {
        topic = topic.Trim(); if (topic.Length == 0) return null; var lang = topic.Any(x => x is >= 'ऀ' and <= 'ॿ') ? "hi" : "en"; var root = $"https://{lang}.wikipedia.org/w/api.php?format=json&formatversion=2";
        var hits = (await Knowledge.Get($"{root}&action=query&list=search&srsearch={Knowledge.Enc(topic)}&srlimit=4", c)).GetProperty("query").GetProperty("search").EnumerateArray().Select(x => x.Str("title")!).ToList(); if (hits.Count == 0) return null;
        var title = hits.FirstOrDefault(h => Missing(topic, h).Count == 0) ?? hits[0];
        var p = (await Knowledge.Get($"{root}&action=parse&page={Knowledge.Enc(title)}&prop=text&redirects=1&disableeditsection=1&disabletoc=1", c)).GetProperty("parse");
        return Build(topic, p.Str("title") ?? title, p.Str("text") ?? "", lang);
    }

    static List<string> Pieces(string s) => [.. Regex.Matches(s.Normalize().ToLowerInvariant(), @"\d+|[\p{L}\p{M}]+").Select(m => m.Value)];
    static readonly HashSet<string> Small = ["the", "a", "an", "of", "and", "in", "on", "for", "nvidia", "amd", "intel", "apple", "samsung", "about"];
    /// <summary>The words of the topic the title lacks. For "RTX 5060" and "GeForce RTX 50 series" that is "5060": the article covers a family, and only what it says about that member may be shown.</summary>
    static List<string> Missing(string topic, string title) { var t = Pieces(title); return [.. Pieces(topic).Where(w => !Small.Contains(w) && !t.Any(x => x == w || x.Length > 3 && w.Length > 3 && (x.StartsWith(w) || w.StartsWith(x))))]; }

    public static Found? Build(string topic, string title, string html, string lang = "en")
    {
        html = Tidy(html); var missing = Missing(topic, title); var key = missing.Any(m => m.Any(char.IsDigit)) ? string.Join(' ', missing) : null; var box = Tables(html).FirstOrDefault(t => t.Class.Contains("infobox")); var flow = Sections(html);
        var hi = lang == "hi"; var tabs = new List<GuideTab>(); string? line = null;
        if (key == null)
        {
            var first = flow.FirstOrDefault(s => s.Level == 0)?.Paragraphs ?? []; var cards = new List<GuideCard>(); if (first.Count > 0) { var x = first[0]; for (string was = ""; was != x;) x = Regex.Replace(was = x, @"\s*\([^()]*\)", ""); cards.Add(new("", Whole(x, 2, 250))); } line = null;
            if (box != null) cards.AddRange(Box(box.Html).Take(5)); else if (first.Count > 1) cards.AddRange(first.Skip(1).Take(2).Select(x => new GuideCard("", Whole(x, 2, 230))));
            if (cards.Count > 0) tabs.Add(new(hi ? "परिचय" : "Overview", [.. cards.Take(6)]));
            foreach (var (name, cs) in Chapters(flow)) { if (tabs.Count == 6) break; tabs.Add(new(name, cs)); }
        }
        else
        {
            line = $"Part of {title}"; var rows = Tables(html).Where(t => t.Class.Contains("wikitable")).Select(t => Column(Grid(t.Html), key)).Where(r => r.Count >= 5).MaxBy(r => r.Count) ?? [];
            if (rows.Count > 0)
            {
                tabs.Add(new("Overview", [.. rows.Where(r => r.Group.Length == 0).Concat(rows.Where(r => r.Group.Length > 0)).Take(6).Select(r => new GuideCard(r.Group.Length > 0 ? $"{r.Group}: {r.Label}" : r.Label, r.Value))]));
                var shown = tabs[0].Cards.Select(x => x.Label).ToHashSet(); var rest = rows.Where(r => !shown.Contains(r.Group.Length > 0 ? $"{r.Group}: {r.Label}" : r.Label)).ToList(); var specs = rest.GroupBy(r => r.Group.Length > 0 ? r.Group : r.Label).Select(g => new GuideCard(g.Key, string.Join(", ", g.Select(r => r.Group.Length > 0 ? $"{r.Label}: {r.Value}" : r.Value)))).Where(x => x.Text.Length <= 400).ToList();
                if (specs.Count > 0) tabs.Add(new("Specifications", [.. specs.Take(6)]));
            }
            // A whole section about it, then single paragraphs that name it. "5060 Ti" is a different product from "5060".
            bool Names(string s) => Regex.IsMatch(s, $@"(?<![\w\p{{M}}]){Regex.Escape(key)}(?![\w\p{{M}}])(?!\s*(?:ti|super|xt|pro|max|ultra|plus|laptop|mobile)\b)", RegexOptions.IgnoreCase); var own = flow.Where(s => s.Level > 0 && Names(s.Name)).ToList();
            foreach (var s in own) { var cs = Plain(s.Paragraphs); var name = s.Parent.Length > 0 && (s.Name.Length > 22 || Pieces(s.Name).All(w => Pieces(topic).Contains(w))) ? s.Parent : s.Name; if (cs.Length > 0 && tabs.Count < 5 && tabs.All(t => t.Name != name)) tabs.Add(new(name, cs)); }
            var also = flow.Except(own).SelectMany(s => s.Paragraphs.Where(Names).Take(1).Select(x => (s.Name, Text: Around(x, Names)))).Where(x => x.Text.Length > 30).Take(5).Select(x => new GuideCard(x.Name, x.Text)).ToArray(); if (also.Length > 0) tabs.Add(new("Also said", also));
            if (flow.FirstOrDefault(s => s.Level == 0)?.Paragraphs is { Count: > 0 } intro) tabs.Add(new("The family", Plain(intro)));
            if (rows.Count == 0 && own.Count == 0 && also.Length == 0) { key = null; return Build(title, title, html, lang) is { } whole ? whole with { Asked = topic } : null; } // it says nothing about that one, so it is titled for what it is
        }
        if (tabs.Count == 0) return null; var files = Files(html).Where(f => key == null || Pieces(f.File + " " + f.Line).Contains(Pieces(key)[0])).Take(5).ToList();
        return new(new(key == null ? title : Nice(topic), line, [], [.. tabs]), hi ? "विकिपीडिया, CC BY-SA" : $"Text: Wikipedia, “{title}”, CC BY-SA", $"https://{lang}.wikipedia.org/wiki/{Uri.EscapeDataString(title.Replace(' ', '_'))}", files, topic);
    }
    /// <summary>Whole sentences, and never half of a quotation.</summary>
    static string Whole(string text, int count, int max) { var t = Knowledge.Sentences(text, count, max); return count > 1 && (t.Count(x => x == '"') % 2 == 1 || t.Count(x => x == '“') != t.Count(x => x == '”')) ? Whole(text, count - 1, max) : t; }
    static string Nice(string s) => Regex.Replace(s, @"\b(rtx|gtx|rx|gpu|cpu|usb|ssd|ai)\b", m => m.Value.ToUpperInvariant(), RegexOptions.IgnoreCase) is var t && t.Length > 0 ? char.ToUpper(t[0]) + t[1..] : s;

    // ---- reading the page ----

    static string Tidy(string h)
    {
        h = Regex.Replace(h, @"<!--.*?-->|<style\b.*?</style>|<script\b.*?</script>|<sup[^>]*class=""[^""]*(?:reference|noprint)[^""]*"".*?</sup>|<span[^>]*visibility:\s*hidden[^>]*>.*?</span>|<math\b.*?</math>", "", RegexOptions.Singleline | RegexOptions.IgnoreCase);
        return Regex.Replace(h, @"<sup[^>]*>\s*(\d)\s*</sup>", m => m.Groups[1].Value switch { "2" => "²", "3" => "³", var x => "^" + x });
    }
    static string Plain(string h) => Regex.Replace(Regex.Replace(WebUtility.HtmlDecode(Regex.Replace(Regex.Replace(h, @"<br\s*/?>|</li>|</div>", ", ", RegexOptions.IgnoreCase), "<[^>]+>", "")), @"\[[^\]]{1,14}\]|\(\d{4}-\d\d-\d\d\)\s*", ""), @"[\s\u00a0\u200b]+", " ") is var t ? Regex.Replace(t, @"(?:\s*,\s*){2,}", ", ").Replace(" ,", ",").Replace(";,", ";").Trim(' ', ',', ';') : "";
    /// <summary>A heading, where a line break is only a place to wrap.</summary>
    static string Title(string h) => Plain(Regex.Replace(Regex.Replace(h, @"(?<=\w)-\s*<br\s*/?>\s*(?=[a-z])", "", RegexOptions.IgnoreCase), @"<br\s*/?>", " ", RegexOptions.IgnoreCase));

    sealed record Table(string Class, string Html, int At);
    static List<Table> Tables(string h)
    {
        var l = new List<Table>(); var open = new Stack<(int At, string Class)>();
        foreach (Match m in Regex.Matches(h, @"<table\b([^>]*)>|</table>", RegexOptions.IgnoreCase)) { if (m.Value[1] != '/') open.Push((m.Index, Regex.Match(m.Value, @"class=""([^""]*)""").Groups[1].Value)); else if (open.Count > 0) { var (at, k) = open.Pop(); l.Add(new(k, h[at..(m.Index + m.Length)], at)); } }
        return [.. l.OrderBy(t => t.At)];
    }
    static List<GuideCard> Box(string h)
    {
        var l = new List<GuideCard>(); foreach (Match r in Regex.Matches(h, @"<tr\b[^>]*>(.*?)</tr>", RegexOptions.Singleline))
        {
            var th = Regex.Match(r.Value, @"<th\b[^>]*>(.*?)</th>", RegexOptions.Singleline); var td = Regex.Match(r.Value, @"<td\b[^>]*>(.*?)</td>", RegexOptions.Singleline); if (!th.Success || !td.Success) continue; var a = Plain(th.Groups[1].Value); var b = Plain(td.Groups[1].Value);
            if (a.Length is > 1 and <= 40 && b.Length is > 1 and <= 170 && !Regex.IsMatch(a, @"website|signature|coordinates|pronunciation|codename|model number|part of a series|article|वेबसाइट|हस्ताक्षर|निर्देशांक", RegexOptions.IgnoreCase)) l.Add(new(a, b));
        }
        return l;
    }

    /// <summary>A table with its joined cells repeated in every place they cover.</summary>
    static List<List<(string Text, bool Head, int Id)>> Grid(string h)
    {
        var rows = new List<List<(string, bool, int)>>(); var hang = new Dictionary<int, (string T, bool H, int Id, int Left)>(); var id = 0;
        foreach (Match r in Regex.Matches(h, @"<tr\b[^>]*>(.*?)</tr>", RegexOptions.Singleline))
        {
            var row = new List<(string, bool, int)>(); void Hang() { while (hang.TryGetValue(row.Count, out var x)) { var at = row.Count; row.Add((x.T, x.H, x.Id)); if (x.Left <= 1) hang.Remove(at); else hang[at] = x with { Left = x.Left - 1 }; } }
            foreach (Match d in Regex.Matches(r.Groups[1].Value, @"<(t[hd])\b([^>]*)>(.*?)</\1>", RegexOptions.Singleline))
            {
                Hang(); int N(string a) => int.TryParse(Regex.Match(d.Groups[2].Value, a + @"=""?(\d+)").Groups[1].Value, out var n) ? Math.Clamp(n, 1, 60) : 1; var head = d.Groups[1].Value == "th"; var t = head ? Title(d.Groups[3].Value) : Plain(d.Groups[3].Value); id++; var down = N("rowspan");
                for (int i = N("colspan"); i > 0; i--) { if (down > 1) hang[row.Count] = (t, head, id, down - 1); row.Add((t, head, id)); if (i > 1 && hang.TryGetValue(row.Count, out var over) && over.Id != id) break; }
            }
            Hang(); if (row.Count > 0) rows.Add(row);
        }
        return rows;
    }
    /// <summary>What a table says about one member of a family, read down its own column.</summary>
    static List<(string Group, string Label, string Value)> Column(List<List<(string Text, bool Head, int Id)>> g, string key)
    {
        var want = Pieces(key); for (int r = 0; r < Math.Min(3, g.Count); r++) for (int c = 1; c < g[r].Count; c++)
        {
            if (!g[r][c].Head) continue; var have = Pieces(g[r][c].Text); if (!want.All(have.Contains) || have.Any(w => !want.Contains(w) && w is "ti" or "super" or "pro" or "max" or "plus" or "ultra" or "laptop" or "mobile" or "xt") && !want.Any(w => w is "ti" or "super" or "pro" or "max" or "plus" or "ultra") || have.Count(w => w.Any(char.IsDigit)) > want.Count(w => w.Any(char.IsDigit))) continue;
            var l = new List<(string, string, string)>(); foreach (var row in g.Skip(r + 1))
            {
                if (row.Count <= c || row[c].Head || row[c].Text.Length is 0 or > 160 || Regex.IsMatch(row[c].Text, @"^(?:n/?a|[-–—?]|tba|tbd)$", RegexOptions.IgnoreCase)) continue; var names = row.TakeWhile(x => x.Head).DistinctBy(x => x.Id).Select(x => x.Text).Where(x => x.Length > 0).ToList(); if (names.Count == 0) continue;
                var v = Regex.Replace(row[c].Text, @"^\s*0(?=\d)", ""); var n = names[^1]; if (n.Contains("(USD)") && char.IsDigit(v[0])) (n, v) = (n.Replace("(USD)", "").Trim(), "$" + v); l.Add((names.Count > 1 ? names[0] : "", n, v));
            }
            return l;
        }
        return [];
    }

    sealed record Section(int Level, string Name, string Parent, List<string> Paragraphs);
    static List<Section> Sections(string h)
    {
        foreach (var t in Tables(h).AsEnumerable().Reverse().ToList()) if (t.At + t.Html.Length <= h.Length && h.AsSpan(t.At).StartsWith(t.Html)) h = h.Remove(t.At, t.Html.Length);
        h = Regex.Replace(h, @"<figure\b.*?</figure>|<(div|ul)[^>]*class=""[^""]*(?:hatnote|navbox|thumb|shortdescription|gallery|reflist)[^""]*"".*?</\1>", "", RegexOptions.Singleline);
        var l = new List<Section> { new(0, "", "", []) }; var parent = "";
        foreach (Match m in Regex.Matches(h, @"<h([2-4])\b[^>]*>(.*?)</h\1>|<p\b[^>]*>(.*?)</p>", RegexOptions.Singleline))
            if (m.Groups[1].Success) { var lv = int.Parse(m.Groups[1].Value); var n = Plain(m.Groups[2].Value); if (lv == 2) parent = n; l.Add(new(lv, n, lv == 2 ? "" : parent, [])); } else if (Plain(m.Groups[3].Value) is { Length: > 40 } x) l[^1].Paragraphs.Add(x);
        return l;
    }
    static readonly Regex Dull = new(@"^(?:see also|references?|notes?|external links|further reading|bibliography|sources|citations?|general sources|gallery|in popular culture|footnotes|works cited|इन्हें भी देखें|सन्दर्भ|संदर्भ|बाहरी कड़ियाँ|टिप्पणी.*)$", RegexOptions.IgnoreCase);
    /// <summary>The article's own main headings as tabs, the fullest first pick but in the article's order; its smaller headings become the cards.</summary>
    static IEnumerable<(string, GuideCard[])> Chapters(List<Section> flow)
    {
        var all = flow.Where(s => s.Level == 2 && !Dull.IsMatch(s.Name)).Select((s, n) =>
        {
            var subs = flow.Where(x => x.Level == 3 && x.Parent == s.Name && x.Paragraphs.Count > 0).Select(x => new GuideCard(x.Name, Whole(x.Paragraphs[0], 2, 230))).Where(x => x.Text.Length is > 30 and <= 256).ToList(); var cards = subs.Count >= 2 ? [.. subs.Take(5)] : Plain(s.Paragraphs.Count > 0 ? s.Paragraphs : [.. flow.Where(x => x.Parent == s.Name).SelectMany(x => x.Paragraphs)]);
            return (N: n, s.Name, Cards: cards, Size: flow.Where(x => x == s || x.Parent == s.Name).Sum(x => x.Paragraphs.Sum(p => p.Length)));
        }).Where(x => x.Cards.Length > 0).ToList();
        return all.OrderByDescending(x => x.Size).Take(5).OrderBy(x => x.N).Select(x => (x.Name, x.Cards));
    }
    static GuideCard[] Plain(List<string> paragraphs) => [.. paragraphs.Select(p => new GuideCard("", Whole(p, 2, 240))).Where(x => x.Text.Length is > 30 and <= 256).Take(4)];
    static string Around(string paragraph, Func<string, bool> names) => Regex.Matches(paragraph, @".+?[.!?](?=\s+[A-Z“""]|$)", RegexOptions.Singleline).Select(m => m.Value.Trim()).Where(names).Take(2) is var s ? string.Join(" ", s) is var t && t.Length > 250 ? Whole(t, 1, 250) : t : "";

    /// <summary>Photographs used in the article that are kept on Commons, with the article's own captions.</summary>
    static List<(string File, string Line)> Files(string h)
    {
        var l = new List<(string, string)>(); foreach (Match m in Regex.Matches(h, @"<figure\b.*?</figure>|<td[^>]*infobox-image.*?</td>", RegexOptions.Singleline))
        {
            var img = Regex.Match(m.Value, @"<img[^>]*src=""(?:https?:)?//[^""]*/commons/(?:thumb/)?\w/\w\w/([^/""?]+)", RegexOptions.IgnoreCase); if (!img.Success) continue; var f = Uri.UnescapeDataString(img.Groups[1].Value); var w = Regex.Match(m.Value, @"data-file-width=""(\d+)"""); if (!Regex.IsMatch(f, @"\.(jpe?g|png|webp)$", RegexOptions.IgnoreCase) || w.Success && int.Parse(w.Groups[1].Value) < 500 || l.Any(x => x.Item1 == f)) continue;
            var cap = Plain(Regex.Match(m.Value, @"<figcaption[^>]*>(.*?)</figcaption>|infobox-caption[^>]*>(.*?)</div>", RegexOptions.Singleline) is { Success: true } q ? q.Groups[1].Value + q.Groups[2].Value : ""); l.Add((f, cap.Length > 0 ? cap : Named(f)));
        }
        return l;
    }
    static string Named(string file) => Regex.Replace(Regex.Replace(Regex.Replace(file, @"\.\w{3,4}$", ""), @"[-–— ]*\d\d[.:]\d\d[.:]\d\d(?:[.:]\d+)?$", ""), @"[_\s]+", " ").Trim();

    // ---- pictures ----

    /// <summary>Up to four photographs. The article's own come first; the rest are found through Openverse, and only those whose name carries every word asked for.</summary>
    public static async Task<GuidePicture[]> Pictures(Found f, CancellationToken c = default)
    {
        async Task<GuidePicture?> Try(string file, JsonElement info, string line) { try { return await Knowledge.Keep(file, info, c) is ({ } p, { } by) ? new(p, line, by) : null; } catch (Exception e) when (e is HttpRequestException or JsonException or KeyNotFoundException or InvalidDataException or IOException or InvalidOperationException) { Log.Info("picture unavailable: " + e.Message); return null; } }
        // Two at a time: the picture servers turn away a program that asks for everything at once.
        async Task<List<GuidePicture>> Some(IEnumerable<(string File, string Line)> l) { var all = l.ToList(); var done = new List<GuidePicture>(); if (all.Count == 0) return done; var about = await Knowledge.Pictures(all.Select(x => x.File), c); foreach (var two in all.Where(x => about.ContainsKey(Knowledge.Plain(x.File))).Chunk(2)) done.AddRange((await Task.WhenAll(two.Select(x => Try(x.File, about[Knowledge.Plain(x.File)], x.Line)))).OfType<GuidePicture>()); return done; }
        var got = new List<GuidePicture>(); try { got = await Some(f.Files.Take(5)); } catch (Exception e) when (e is HttpRequestException or JsonException or KeyNotFoundException) { Log.Info("pictures unavailable: " + e.Message); } if (got.Count >= 4) return [.. got.Take(4)];
        try
        {
            var want = Pieces(f.Guide.Title).Where(w => !Small.Contains(w)).ToList(); var by = new Dictionary<string, int>(); var more = new List<(string File, string Line)>();
            foreach (var r in (await Knowledge.Get($"https://api.openverse.org/v1/images/?q={Knowledge.Enc(f.Guide.Title)}&license_type=commercial&source=wikimedia&page_size=20", c)).GetProperty("results").EnumerateArray())
            {
                var t = r.Str("title") ?? ""; var u = r.Str("url") ?? ""; if (!u.StartsWith("https://upload.wikimedia.org/") || !want.All(Pieces(t).Contains) || r.Num("width") is < 500 || !Regex.IsMatch(u, @"\.(jpe?g|png|webp)$", RegexOptions.IgnoreCase)) continue; var who = r.Str("creator") ?? ""; if (by.GetValueOrDefault(who) >= 2) continue; by[who] = by.GetValueOrDefault(who) + 1;
                var name = Uri.UnescapeDataString(u.Split('/')[^1]); if (f.Files.All(x => x.File.Replace(' ', '_') != name) && more.All(x => x.Line != Named(t))) more.Add((name, Named(t)));
            }
            got.AddRange(await Some(more.Take(5 - got.Count)));
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or KeyNotFoundException or TaskCanceledException && !c.IsCancellationRequested) { Log.Info("more pictures unavailable: " + e.Message); }
        return [.. got.Take(4)];
    }
}
