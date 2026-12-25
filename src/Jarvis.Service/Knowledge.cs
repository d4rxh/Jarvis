using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Jarvis.Core;
using Jarvis.Core.Mind;

namespace Jarvis.Service;

public sealed record Article(string Title, string? Line, string Extract, string Url, string? Image, string? Credit, List<FactItem> Facts, string Lang);

/// <summary>
/// Answers "who is" and "what is" from Wikipedia and Wikidata, with the picture's author and licence taken from
/// Wikimedia Commons. Facts come from structured data; nothing here is written by a model.
/// </summary>
public static partial class Knowledge
{
    internal static string Enc(string s) => Uri.EscapeDataString(s);
    internal static async Task<JsonElement> Get(string url, CancellationToken c) => Json.Read<JsonElement>(await Web.Text(url, 6_000_000, c));
    [GeneratedRegex(@"<[^>]+>")] private static partial Regex Tags();

    public static async Task<Article?> Look(string topic, string lang, CancellationToken c = default)
    {
        var wl = lang == "hi" ? "hi" : "en";
        var find = await Get($"https://{wl}.wikipedia.org/w/api.php?action=query&list=search&srsearch={Enc(topic)}&srlimit=1&format=json", c);
        var hits = find.GetProperty("query").GetProperty("search"); if (hits.GetArrayLength() == 0) return wl == "hi" ? await Look(topic, "en", c) : null;
        var title = hits[0].Str("title")!;
        var s = await Get($"https://{wl}.wikipedia.org/api/rest_v1/page/summary/{Enc(title.Replace(' ', '_'))}", c);
        if (s.Str("type") == "disambiguation") return null;
        var facts = new List<FactItem>(); string? image = null, credit = null;
        var entity = s.Str("wikibase_item") is { } id ? Facts(id, wl, c) : Task.FromResult(new List<FactItem>());
        if (s.TryGetProperty("originalimage", out var oi) && oi.Str("source") is { } src && src.Contains("/commons/")) { try { (image, credit) = await Picture(Uri.UnescapeDataString(new Uri(src).AbsolutePath.Split('/')[^1]), c); } catch (Exception e) when (e is HttpRequestException or JsonException or KeyNotFoundException or InvalidDataException) { Log.Info("picture unavailable: " + e.Message); } }
        try { facts = await entity; } catch (Exception e) when (e is HttpRequestException or JsonException or KeyNotFoundException) { Log.Info("facts unavailable: " + e.Message); }
        return new(s.Str("title") ?? title, s.Str("description") is { } d0 && facts.Count > 0 ? System.Text.RegularExpressions.Regex.Replace(d0, @"\s*\([^)]*\d{4}[^)]*\)$", "") : s.Str("description"), s.Str("extract") ?? "", s.GetProperty("content_urls").GetProperty("desktop").Str("page") ?? "", image, credit, facts, wl);
    }

    /// <summary>Only images whose licence allows reuse are shown, always with their credit.</summary>
    static async Task<(string?, string?)> Picture(string file, CancellationToken c) { file = Regex.Replace(file, @"^\d+px-", ""); return (await Pictures([file], c)).TryGetValue(Plain(file), out var info) ? await Keep(file, info, c) : (null, null); }
    internal static string Plain(string file) => file.Replace('_', ' ');
    /// <summary>What Commons knows about several files, asked for once.</summary>
    internal static async Task<Dictionary<string, JsonElement>> Pictures(IEnumerable<string> files, CancellationToken c)
    {
        var d = new Dictionary<string, JsonElement>(); var q = await Get($"https://commons.wikimedia.org/w/api.php?action=query&titles={Enc(string.Join('|', files.Select(f => "File:" + f)))}&prop=imageinfo&iiprop=url|extmetadata&iiurlwidth=960&format=json", c);
        foreach (var p in q.GetProperty("query").GetProperty("pages").EnumerateObject()) if (p.Value.TryGetProperty("imageinfo", out var i) && i.GetArrayLength() > 0) d[Plain(p.Value.Str("title")!)[5..]] = i[0]; return d;
    }
    internal static async Task<(string?, string?)> Keep(string file, JsonElement info, CancellationToken c)
    {
        var m = info.GetProperty("extmetadata");
        string? M(string k) => m.TryGetProperty(k, out var v) ? System.Net.WebUtility.HtmlDecode(Tags().Replace(v.Str("value") ?? "", "")).Trim() : null;
        var lic = M("LicenseShortName") ?? ""; if (!Regex.IsMatch(lic, @"public domain|^pd|cc0|cc by|no restrictions", RegexOptions.IgnoreCase)) return (null, null);
        var path = Paths.In("media", Ids.Hash(file)[..24] + ".jpg"); Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (!File.Exists(path)) await File.WriteAllBytesAsync(path, await Web.Bytes(info.Str("thumburl") ?? info.Str("url")!, 8_000_000, c), c);
        var by = M("Artist"); if (by is { Length: > 44 }) by = by[..44].TrimEnd() + "…"; return (path, $"Photo: {(string.IsNullOrWhiteSpace(by) ? "unknown author" : by.ReplaceLineEndings(" "))}, {lic}, Wikimedia Commons");
    }

    static readonly (string Prop, string En, string Hi)[] Want =
    [
        ("P569", "Born", "जन्म"), ("P570", "Died", "निधन"), ("P19", "Birthplace", "जन्मस्थान"), ("P106", "Known as", "पेशा"), ("P571", "Founded", "स्थापना"), ("P112", "Founder", "संस्थापक"), ("P169", "Chief executive", "सीईओ"),
        ("P159", "Based in", "मुख्यालय"), ("P36", "Capital", "राजधानी"), ("P1082", "Population", "जनसंख्या"), ("P577", "Released", "जारी"), ("P178", "Developer", "डेवलपर"), ("P176", "Made by", "निर्माता"), ("P2044", "Height", "ऊँचाई"),
    ];

    static async Task<List<FactItem>> Facts(string id, string lang, CancellationToken c)
    {
        var e = (await Get($"https://www.wikidata.org/w/api.php?action=wbgetentities&ids={id}&props=claims&format=json", c)).GetProperty("entities").GetProperty(id).GetProperty("claims");
        var raw = new List<(string Label, List<(string? Id, string? Text)> V)>(); var ids = new HashSet<string>();
        foreach (var (p, en, hi) in Want)
        {
            if (raw.Count >= 5 || !e.TryGetProperty(p, out var claims)) continue; var vals = new List<(string?, string?)>();
            var list = claims.EnumerateArray().Where(x => x.Str("rank") != "deprecated").ToList(); var pref = list.Where(x => x.Str("rank") == "preferred").ToList(); if (pref.Count > 0) list = pref; else if (p == "P1082") list = [.. list.TakeLast(1)];
            foreach (var cl in list.Take(p is "P106" or "P112" ? 3 : 1))
            {
                if (!cl.GetProperty("mainsnak").TryGetProperty("datavalue", out var dv)) continue; var v = dv.GetProperty("value");
                switch (dv.Str("type"))
                {
                    case "wikibase-entityid": vals.Add((v.Str("id"), null)); ids.Add(v.Str("id")!); break;
                    case "time": if (When(v.Str("time")!, (int)(v.Num("precision") ?? 9), lang) is { } t) vals.Add((null, t)); break;
                    case "quantity": if (double.TryParse(v.Str("amount"), CultureInfo.InvariantCulture, out var n)) vals.Add((null, n.ToString("N0", CultureInfo.InvariantCulture) + (p == "P2044" ? " m" : ""))); break;
                }
            }
            if (vals.Count > 0) raw.Add((lang == "hi" ? hi : en, vals));
        }
        var names = new Dictionary<string, string>();
        if (ids.Count > 0) foreach (var x in (await Get($"https://www.wikidata.org/w/api.php?action=wbgetentities&ids={string.Join('|', ids.Take(40))}&props=labels&languages={lang}|en&format=json", c)).GetProperty("entities").EnumerateObject())
            if (x.Value.TryGetProperty("labels", out var l) && (l.TryGetProperty(lang, out var a) || l.TryGetProperty("en", out a))) names[x.Name] = a.Str("value")!;
        return [.. raw.Select(r => new FactItem(r.Label, string.Join(", ", r.V.Select(v => v.Text ?? (names.TryGetValue(v.Id!, out var n) ? n : null)).OfType<string>()))).Where(f => f.Value.Length > 0)];
    }

    static string? When(string t, int precision, string lang)
    {
        var m = Regex.Match(t, @"^([+-])(\d+)-(\d\d)-(\d\d)"); if (!m.Success) return null; var y = int.Parse(m.Groups[2].Value); var bc = m.Groups[1].Value == "-" ? " BC" : "";
        return precision >= 11 && y is > 0 and < 9999 && int.Parse(m.Groups[3].Value) is > 0 and var mo && int.Parse(m.Groups[4].Value) is > 0 and var d ? new DateTime(y, mo, d).ToString("d MMMM yyyy", lang == "hi" ? new CultureInfo("hi-IN") : CultureInfo.InvariantCulture) + bc : y + bc;
    }

    public static Scene Scene(Article a)
    {
        var parts = new List<Part>(); if (a.Image != null) parts.Add(new Portrait(a.Image, a.Title, a.Line, a.Credit!)); else parts.Add(new Headline(a.Title, a.Line));
        if (a.Facts.Count > 0) parts.Add(new Facts([.. a.Facts])); else parts.Add(new Notice(Sentences(a.Extract, 2, 230), "quiet"));
        return new("knowledge", [.. parts], "Wikipedia and Wikidata, CC BY-SA", 26);
    }

    /// <summary>Whole sentences only; a clipped one sounds broken when spoken.</summary>
    public static string Sentences(string text, int count, int max)
    {
        var clean = Regex.Replace(text, @"\s*\([^()]*\)", ""); var outp = ""; var n = 0;
        foreach (Match m in Regex.Matches(clean, @".+?(?:[.!?।](?=\s|$)|$)(?<!\b(?:Mr|Dr|St|Jr|Sr|vs|[A-Z])\.)", RegexOptions.Singleline)) { if (n == count || n > 0 && outp.Length + m.Length > max) break; outp += m.Value; n++; }
        return outp.Trim();
    }
}
