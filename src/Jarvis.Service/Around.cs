using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Jarvis.Core;
using Jarvis.Core.Guardian;
using Jarvis.Core.Mind;
using Jarvis.Hands;
using Match = Jarvis.Hands.Match;

namespace Jarvis.Service;

public sealed record Clip(string Id, string Title, string Channel, DateTimeOffset At, bool Short) { public string Url => "https://www.youtube.com/watch?v=" + Id; }

/// <summary>Finds a channel's newest uploads through the feed YouTube publishes for every channel. No key, no account, nothing scraped from results.</summary>
public static partial class Tube
{
    sealed record Known(string Id, string Title);
    [GeneratedRegex(@"feeds/videos\.xml\?channel_id=(UC[\w-]{20,24})")] private static partial Regex Feed();
    [GeneratedRegex(@"<meta property=""og:title"" content=""([^""]*)""")] private static partial Regex Name();

    /// <summary>Reads a feed. Titles are text from strangers: shown and spoken, never acted on.</summary>
    public static List<Clip> Parse(string xml)
    {
        var d = System.Xml.Linq.XDocument.Parse(xml); System.Xml.Linq.XNamespace a = "http://www.w3.org/2005/Atom", y = "http://www.youtube.com/xml/schemas/2015"; var ch = d.Root!.Element(a + "title")?.Value ?? "";
        return [.. d.Root.Elements(a + "entry").Select(e => new Clip(e.Element(y + "videoId")!.Value, e.Element(a + "title")!.Value, ch, DateTimeOffset.Parse(e.Element(a + "published")!.Value, CultureInfo.InvariantCulture), e.Elements(a + "link").Any(l => l.Attribute("href")?.Value.Contains("/shorts/") == true))).Where(c => Regex.IsMatch(c.Id, @"^[\w-]{11}$")).OrderByDescending(c => c.At)];
    }

    /// <summary>The channel someone means, or null when that can't be told for sure. A resolved name is remembered.</summary>
    static async Task<Known?> Channel(Kernel k, string said, CancellationToken c)
    {
        var key = Match.Norm(said); if (key.Length < 2) return null; var all = k.Settings.Get("youtube.channels") is { Length: > 2 } j ? Json.Read<Dictionary<string, Known>>(j) : []; if (all.TryGetValue(key, out var hit)) return hit;
        var handle = said.StartsWith('@') ? said[1..] : key.Replace(" ", ""); if (!Regex.IsMatch(handle, @"^[A-Za-z0-9._-]{3,30}$")) return null;
        string page; try { page = await Web.Text("https://www.youtube.com/@" + handle, 5_000_000, c); } catch (HttpRequestException) { return null; }
        if (Feed().Match(page) is not { Success: true } f) return null; var title = WebUtility.HtmlDecode(Name().Match(page).Groups[1].Value); var found = new Known(f.Groups[1].Value, title.Length > 0 ? title : said);
        all[key] = found; k.Settings.Set("youtube.channels", Json.Write(all), Origin.Owner); return found;
    }

    public static async Task<List<Clip>> Newest(Kernel k, string channel, CancellationToken c) => await Channel(k, channel, c) is { } x ? Parse(await Web.Text("https://www.youtube.com/feeds/videos.xml?channel_id=" + x.Id, 1_000_000, c)) : [];
}

/// <summary>Weather from Open-Meteo, which needs no key or account. Only the name of the place is sent.</summary>
public static class Sky
{
    public static string Words(int code) => code switch { 0 => "clear", 1 => "mostly clear", 2 => "partly cloudy", 3 => "overcast", 45 or 48 => "foggy", >= 51 and <= 57 => "drizzling", >= 61 and <= 67 => "raining", >= 71 and <= 77 => "snowing", >= 80 and <= 82 => "showery", >= 85 and <= 86 => "snow showers", >= 95 => "stormy", _ => "changeable" };
    public sealed record Now(string Place, double Temp, double Feels, int Humidity, int Code, (double Max, double Min, int Rain, int Code)[] Days);
    public static async Task<Now?> Look(string place, CancellationToken c)
    {
        var g = Json.Read<JsonElement>(await Web.Text("https://geocoding-api.open-meteo.com/v1/search?count=1&name=" + Uri.EscapeDataString(place), 200_000, c)); if (!g.TryGetProperty("results", out var r) || r.GetArrayLength() == 0) return null; var p = r[0];
        var d = Json.Read<JsonElement>(await Web.Text(string.Create(CultureInfo.InvariantCulture, $"https://api.open-meteo.com/v1/forecast?latitude={p.Num("latitude")}&longitude={p.Num("longitude")}&current=temperature_2m,apparent_temperature,relative_humidity_2m,weather_code&daily=weather_code,temperature_2m_max,temperature_2m_min,precipitation_probability_max&timezone=auto&forecast_days=3"), 200_000, c));
        var n = d.GetProperty("current"); var y = d.GetProperty("daily"); double[] A(string s) => [.. y.GetProperty(s).EnumerateArray().Select(x => x.ValueKind == JsonValueKind.Number ? x.GetDouble() : 0)]; double[] hi = A("temperature_2m_max"), lo = A("temperature_2m_min"), rain = A("precipitation_probability_max"), w = A("weather_code");
        return new(p.Str("name") ?? place, n.Num("temperature_2m") ?? 0, n.Num("apparent_temperature") ?? 0, (int)(n.Num("relative_humidity_2m") ?? 0), (int)(n.Num("weather_code") ?? 0), [.. hi.Select((_, i) => (hi[i], lo[i], (int)rain[i], (int)w[i]))]);
    }
}

/// <summary>Finds the owner's files by name, in the folders people keep things in. Nothing is indexed.</summary>
public static class Files
{
    static string Known(Environment.SpecialFolder f) => Environment.GetFolderPath(f);
    public static string Downloads => Path.Combine(Known(Environment.SpecialFolder.UserProfile), "Downloads");
    public static string Shots => Path.Combine(Known(Environment.SpecialFolder.MyPictures), "Screenshots");
    public static IEnumerable<string> Roots(Kernel k) => (k.Settings.Get("files.folders") is { Length: > 0 } s ? s.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) : [Known(Environment.SpecialFolder.DesktopDirectory), Known(Environment.SpecialFolder.MyDocuments), Downloads, Known(Environment.SpecialFolder.MyVideos), Known(Environment.SpecialFolder.MyPictures), Known(Environment.SpecialFolder.MyMusic)]).Concat(Media.Folders(k)).Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase);
    public static string? Folder(Kernel k, string name) => name.ToLowerInvariant().TrimEnd('s') switch { "download" => Downloads, "document" => Known(Environment.SpecialFolder.MyDocuments), "desktop" => Known(Environment.SpecialFolder.DesktopDirectory), "screenshot" => Shots, "picture" or "photo" => Known(Environment.SpecialFolder.MyPictures), "video" => Known(Environment.SpecialFolder.MyVideos), "music" => Known(Environment.SpecialFolder.MyMusic), "recording" => Media.Folders(k).FirstOrDefault(), _ => null } is { } p && Directory.Exists(p) ? p : null;

    static readonly EnumerationOptions Deep = new() { RecurseSubdirectories = true, MaxRecursionDepth = 6, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System };
    static bool Noise(string p) => p.Contains(@"\node_modules\") || p.Contains(@"\.git\") || p.Contains(@"\bin\") || p.Contains(@"\obj\") || p.Contains(@"\__pycache__\");
    /// <param name="Page">Its name said little, but the words are on its first page.</param>
    public sealed record Hit(FileSystemInfo File, double Score, bool Page = false);

    /// <summary>
    /// The best matches for a description, closest first and newest first among equals. When no name fits a PDF, the first
    /// page of the newest few is read on this PC, because a file saved from a chat is often called only "DOC-2026…".
    /// Nothing read is kept or sent. It stops after a few seconds rather than keep someone waiting.
    /// </summary>
    public static async Task<(List<Hit> Hits, bool Cut)> Find(Kernel k, string said, string? kind = null, string? folder = null, CancellationToken c = default, int seconds = 5)
    {
        var w = System.Diagnostics.Stopwatch.StartNew(); var cut = false; var types = Described.Kind(kind ?? "") ?? Described.Kind(said); var named = folder ?? Described.Folder(said); var only = named == null ? null : Folder(k, named); var roots = only != null ? [only] : Roots(k).ToList();
        var hits = new List<Hit>(); var pdfs = new List<FileInfo>();
        await Task.Run(() =>
        {
            foreach (var r in roots)
            {
                foreach (var f in new DirectoryInfo(r).EnumerateFileSystemInfos("*", Deep))
                {
                    if (w.Elapsed.TotalSeconds > seconds || c.IsCancellationRequested) { cut = true; break; } if (types != null && (f is DirectoryInfo || !types.Contains(f.Extension.ToLowerInvariant())) || Noise(f.FullName)) continue; var stem = Path.GetFileNameWithoutExtension(f.Name);
                    var s = Math.Max(Math.Max(Match.Score(said, stem), Match.Score(said, f.Name)) is var m && m >= .74 ? m : 0, Described.Fits(said, stem) is var d && d >= .6 ? .60 + .36 * (d - .6) / .4 : 0); if (s > 0) hits.Add(new(f, s)); if (f is FileInfo p && p.Extension.Equals(".pdf", StringComparison.OrdinalIgnoreCase)) pdfs.Add(p);
                }
                if (cut) break;
            }
        }, c);
        if (hits.All(h => h.Score < .74) && (types == null ? pdfs.Count > 0 && Regex.IsMatch(said, @"paper|exam|invoice|bill|notes?|पेपर|बिल", RegexOptions.IgnoreCase) : types[0] == ".pdf"))
        {
            w.Restart(); foreach (var p in pdfs.DistinctBy(p => p.FullName).Where(p => p.Length < 60_000_000).OrderByDescending(p => p.LastWriteTime).Take(25))
            {
                if (w.Elapsed.TotalSeconds > 7 || c.IsCancellationRequested) break; var text = await Ocr.FirstPage(p.FullName, c); var s = text.Length < 10 ? 0 : Described.Fits(said, Path.GetFileNameWithoutExtension(p.Name) + " " + text);
                if (s >= .7) { hits.RemoveAll(h => h.File.FullName == p.FullName); hits.Add(new(p, .60 + .34 * (s - .6) / .4, true)); }
            }
        }
        return ([.. hits.DistinctBy(x => x.File.FullName).OrderByDescending(x => Math.Round(x.Score, 1)).ThenByDescending(x => x.File.LastWriteTime).Take(8)], cut);
    }

    /// <summary>What to offer when nothing fits: the newest files of that kind in that place.</summary>
    public static List<FileInfo> Recent(Kernel k, string said, string? kind, string? folder)
    {
        var types = Described.Kind(kind ?? "") ?? Described.Kind(said); var named = folder ?? Described.Folder(said); var roots = Roots(k).ToList(); return Newest(named != null && Folder(k, named) is { } f ? f : roots.FirstOrDefault(r => r.Equals(Downloads, StringComparison.OrdinalIgnoreCase)) ?? roots.FirstOrDefault() ?? "", x => types == null || types.Contains(x.Extension.ToLowerInvariant()), take: 10);
    }
    public static List<FileInfo> Newest(string folder, Func<FileInfo, bool> keep, DateTime? day = null, int take = 5) => !Directory.Exists(folder) ? [] : [.. new DirectoryInfo(folder).EnumerateFiles("*", new EnumerationOptions { IgnoreInaccessible = true }).Where(f => keep(f) && (day == null || f.LastWriteTime.Date == day)).OrderByDescending(f => f.LastWriteTime).Take(take)];
}
