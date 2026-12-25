using System.Globalization;
using System.Text.RegularExpressions;
using Jarvis.Core;
using Jarvis.Core.Guardian;
using Jarvis.Core.Mind;
using Jarvis.Core.Planning;
using Jarvis.Hands;
using Match = Jarvis.Hands.Match;

namespace Jarvis.Service;

/// <summary>The everyday half of the assistant: windows, sound, videos, files, timers. Every effect still goes through the guardian.</summary>
public sealed partial class Assistant
{
    // ---- what "the other one", "continue" and "no, I meant…" refer to ----
    sealed record Choice(string Label, Func<CancellationToken, Task<Reply>> Do);
    List<Choice> _choices = []; int _at; DateTimeOffset _offered; (string? Name, string[] Left, string[] All)? _left; string? _cut; readonly Queue<(DateTimeOffset At, string What)> _did = new();
    void Offer(IEnumerable<Choice> c, int at = 0) { _choices = [.. c]; _at = at; _offered = k.Clock.Now; }
    void Did(string what) { lock (_did) { _did.Enqueue((k.Clock.Now, what)); while (_did.Count > 8) _did.Dequeue(); } }

    internal static readonly HashSet<string> DesktopSiteApps = new(StringComparer.OrdinalIgnoreCase) { "whatsapp", "spotify", "figma", "notion" };
    internal static readonly Dictionary<string, string> Sites = new(StringComparer.OrdinalIgnoreCase)
    {
        ["youtube"] = "https://www.youtube.com", ["youtube studio"] = "https://studio.youtube.com", ["yt studio"] = "https://studio.youtube.com", ["gmail"] = "https://mail.google.com", ["mail"] = "https://mail.google.com", ["google"] = "https://www.google.com", ["google drive"] = "https://drive.google.com", ["drive"] = "https://drive.google.com",
        ["google calendar"] = "https://calendar.google.com", ["google docs"] = "https://docs.google.com", ["google sheets"] = "https://sheets.google.com", ["google maps"] = "https://maps.google.com", ["maps"] = "https://maps.google.com", ["github"] = "https://github.com", ["chatgpt"] = "https://chatgpt.com", ["claude"] = "https://claude.ai", ["gemini"] = "https://gemini.google.com",
        ["whatsapp"] = "https://web.whatsapp.com", ["whatsapp web"] = "https://web.whatsapp.com", ["instagram"] = "https://www.instagram.com", ["twitter"] = "https://x.com", ["x"] = "https://x.com", ["facebook"] = "https://www.facebook.com", ["linkedin"] = "https://www.linkedin.com", ["reddit"] = "https://www.reddit.com", ["netflix"] = "https://www.netflix.com", ["spotify"] = "https://open.spotify.com",
        ["pinterest"] = "https://www.pinterest.com", ["canva"] = "https://www.canva.com", ["figma"] = "https://www.figma.com", ["notion"] = "https://www.notion.so", ["perplexity"] = "https://www.perplexity.ai",
        ["amazon"] = "https://www.amazon.in", ["flipkart"] = "https://www.flipkart.com", ["यूट्यूब"] = "https://www.youtube.com", ["जीमेल"] = "https://mail.google.com",
    };

    /// <summary>Handles an everyday command, or returns null when it isn't one.</summary>
    async Task<Reply?> Everyday(Intent i, string text, CancellationToken c)
    {
        var g = i.Lang; var now = k.Clock.Now; Reply Say(string en, string hl, string hi, Scene? s = null) => new(L(g, en, hl, hi), s, g);
        switch (i.Name)
        {
            case "sum": { var v = Sums.Say(double.Parse(i["value"]!, CultureInfo.InvariantCulture)); return new(v + ".", new("notice", [new Headline(v, i["shown"])], null, 14), g); }
            case "volume": return await Volume(i, text, g, c);
            case "media.pause": { var play = i["play"] != null && i["hold"] == null; return await Act("media.pause", new { play }, play ? "Resume playback" : "Pause playback", text, x => HandsService.Media(play, x), g, undo: () => HandsService.Media(!play), c: c); }
            case "media.skip":
            {
                if (i["to"] is { } raw && ParseTimestamp(raw) is { } target) { return await Act("media.pause", new { seekTo = target }, $"Jump to {raw}", text, x => HandsService.SeekTo(target, x), g, c: c); }
                if (i["n"] is { } n) { var s = (Spans.Number(n) ?? 10) * Spans.Seconds(i["unit"] ?? "seconds") * (i["back"] != null ? -1 : 1); return await Act("media.pause", new { seek = s }, $"Move {s:0} seconds", text, x => HandsService.Seek(s, x), g, undo: () => HandsService.Seek(-s), c: c); }
                var next = i["next"] != null; return await Act("media.pause", new { next }, next ? "Next track" : "Previous track", text, x => HandsService.Skip(next, x), g, undo: () => HandsService.Skip(!next), c: c);
            }
            case "youtube.favorite": { var ch = i["channel"]!; k.Settings.Set("youtube.favorite", ch, Origin.Owner); return Say($"Got it. {ch} is your favourite channel.", $"Yaad rakhunga, aapka favourite channel {ch} hai.", $"याद रखूँगा, आपका पसंदीदा चैनल {ch} है।"); }
            case "youtube": return await Video(i, text, g, c);
            case "file.open": return await OpenFile(i, text, g, c);
            case "file.find": { var (hits, cut) = await Files.Find(k, i["name"]!, text, Described.Folder(text), c); return Found(hits, cut, i["name"]!, text, g); }
            case "refer": return await Refer(i, g, c);
            case "continue":
                if (k.Guardian.Halted) { k.Guardian.Resume(Origin.Owner); if (_left == null && _cut == null) return Say("I'm working again.", "Main wapas kaam par hoon.", "मैं फिर से काम पर हूँ।"); }
                if (_left is { } l) { _left = null; return await Steps(l.Name, l.Left, l.All.Length - l.Left.Length, g, c, l.All); }
                if (_cut is { } q) { _cut = null; return await Deep(q, Router.Language(q), c); }
                if (await HandsService.Playing() is { Playing: false, Title.Length: > 0 }) return await Act("media.pause", new { play = true }, "Resume playback", text, x => HandsService.Media(true, x), g, undo: () => HandsService.Media(false), c: c);
                return Say("Nothing was left unfinished.", "Kuch bhi adhura nahi hai.", "कुछ भी अधूरा नहीं है।");
            case "scroll": return await Scroll(i, text, g, c);
            case "sharingan": return Eye(i, g);
            case "voice.gender":
            {
                var raw = (i["gender"] ?? "male").ToLowerInvariant();
                var fem = raw is "female" or "girl" or "woman" or "lady" or "ladki";
                var gender = fem ? "female" : "male";
                k.Settings.Set("voice.gender", gender, Origin.Owner);
                Voice.Conversation.ApplyGender(k.Settings, gender);
                return Say(fem ? "Switched to female voice." : "Switched to male voice.", fem ? "Female voice lagaa di hai." : "Male voice lagaa di hai.", fem ? "फीमेल आवाज़ चालू कर दी है।" : "मेल आवाज़ चालू कर दी है।");
            }
            case "rest": k.Voice?.Hush(); return new(L(g, "Okay.", "Theek hai.", "ठीक है।"), null, g, "rest");
            case "look": return await Look(g, c);
            case "pick":
            {
                // "Play the skydiving video" means the one on the page in front, if it is there. Otherwise it is a search.
                var want = i["q"]!; var w = Desk.Working(); var play = i["kind"] is not { } kind || !Regex.IsMatch(kind, "link|लिंक", RegexOptions.IgnoreCase);
                if (w != null && HandsService.Browser(w.Handle) && await Press(want, text, g, c, .7, 8, true) is { } r) return r;
                if (!play || i["verb"]?.StartsWith("open", StringComparison.OrdinalIgnoreCase) == true) return w == null ? null : new(L(g, $"I can't see a {i["kind"]} like “{want}” in {Desk.Name(w)}.", $"“{want}” jaisa kuch {Desk.Name(w)} mein nahi dikha.", $"“{want}” जैसा कुछ {Desk.Name(w)} में नहीं दिखा।"), null, g, Ok: false);
                return await Video(new("youtube", g, new() { ["q"] = want }), text, g, c);
            }
            case "keys": { var combo = Combo(i); if (combo.Length == 0) return null; var f = Desk.Working(); var app = f == null ? "" : Desk.Name(f); return Plain(await Act("input.act", new { app, keys = combo }, $"Press {combo} in {app}", text, x => k.Hands.Keys(combo, f?.Handle ?? 0, x), g, c: c)); }
            case "weather": return await Weather(i["place"], g, c);
            case "city": { var p = CultureInfo.InvariantCulture.TextInfo.ToTitleCase(i["place"]!); k.Settings.Set("city", p, Origin.Owner); return Say($"Got it, {p}.", $"Theek hai, {p}.", $"ठीक है, {p}।"); }
            case "window": return await Window(i, text, g, c);
            case "screenshot":
            {
                Directory.CreateDirectory(Files.Shots); var f = Path.Combine(Files.Shots, $"Screenshot {now.LocalDateTime:yyyy-MM-dd HHmmss}.png");
                var r = await Act("screen.save", new { file = f }, "Save a screenshot", text, async _ => { await Ocr.Save(f); return new(true, L(g, "Screenshot saved in Pictures.", "Screenshot save ho gaya.", "स्क्रीनशॉट सेव हो गया।"), new FileInfo(f).Length > 1000); }, g, c: c);
                if (r.Ok) Offer([new(Path.GetFileName(f), x => OpenPath(f, text, g, x))]); return r;
            }
            case "power": return await Power(i["op"]!.ToLowerInvariant(), text, g, c);
            case "remind": return await Remind(text, i["timer"] != null ? "timer" : i["wake"] != null ? "wake" : "note", g, c);
            case "remind.list": return await Reminders(i, text, g, c);
        }
        return null;
    }

    /// <summary>For things whose result is plain to see: silence is the best answer, unless it failed.</summary>
    static Reply Plain(Reply r) => r.Ok && r.Approval == null ? r with { Text = "", Scene = null } : r;

    static string Combo(Intent i)
    {
        if (i["act"] is { } a)
            return a.ToLowerInvariant() switch
            {
                "new tab" => "ctrl+t", "close" => "ctrl+w", "next tab" => "ctrl+tab", "previous tab" => "ctrl+shift+tab", "reopen" => "ctrl+shift+t", "go back" or "back" => "alt+left", "go forward" => "alt+right", "page" or "tab" => "f5",
                "copy" => "ctrl+c", "paste" => "ctrl+v", "select all" => "ctrl+a", "save" => "ctrl+s", "zoom in" => "ctrl+plus", "zoom out" => "ctrl+minus", var f when f.StartsWith("full") => "f11", _ => "",
            };
        var s = " " + (i["combo"] ?? "").ToLowerInvariant() + " "; foreach (var (x, y) in new[] { (" control ", " ctrl "), ("space bar", "space"), ("spacebar", "space"), ("return", "enter"), ("escape", "esc"), ("page up", "pageup"), ("page down", "pagedown"), (" arrow", ""), (" and ", " "), ("+", " ") }) s = s.Replace(x, y);
        return string.Join('+', s.Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    async Task<Reply> Volume(Intent i, string text, string g, CancellationToken c)
    {
        var (was, off) = Sound.Read(); var d = i["dir"]?.ToLowerInvariant(); var by = int.TryParse(i["by"], out var b) ? b : 10; int? to = int.TryParse(i["set"], out var s) ? s : null; bool? mute = null;
        switch (d)
        {
            case null when to == null: return new(off ? L(g, "The sound is off.", "Sound band hai.", "आवाज़ बंद है।") : L(g, $"It's at {was} percent.", $"{was} percent par hai.", $"{was} प्रतिशत पर है।"), null, g);
            case null: break;
            case "mute" or "band" or "बंद": mute = true; break;
            case "unmute": mute = false; break;
            case "full" or "फुल": to = 100; break;
            case "quiet" or "soft" or "up" or "increase" or "raise" or "louder" or "badhao" or "badha" or "zyada" or "tez": to = Math.Min(100, was + by); break;
            default: to = d.StartsWith("बढ़".Normalize()) || d.StartsWith("ते") || d.StartsWith("ज") ? Math.Min(100, was + by) : Math.Max(0, was - by); break;
        }
        return await Act("volume.set", new { to, mute }, mute == true ? "Mute the sound" : mute == false ? "Turn the sound on" : $"Set the volume to {to}", text, _ => Task.FromResult(Sound.Set(to, mute)), g, undo: () => Task.FromResult(Sound.Set(was, off)), c: c);
    }

    // ---------------------------------------------------------------- videos

    internal static double? ParseTimestamp(string raw)
    {
        var s = raw.Trim().ToLowerInvariant();
        if (Regex.Match(s, @"^(?:(?<h>\d{1,2}):)?(?<m>\d{1,2}):(?<sec>\d{2})$") is { Success: true } tc)
        {
            var h = tc.Groups["h"].Success ? double.Parse(tc.Groups["h"].Value, CultureInfo.InvariantCulture) : 0;
            var m = double.Parse(tc.Groups["m"].Value, CultureInfo.InvariantCulture);
            var sec = double.Parse(tc.Groups["sec"].Value, CultureInfo.InvariantCulture);
            return h * 3600 + m * 60 + sec;
        }
        if (Spans.Find(s) is { } span) return span.Span.TotalSeconds;
        if (Regex.Match(s, @"^(?<v>\d+(?:\.\d+)?)\s*(?<u >h|hr|hrs|hour|hours|m|min|mins|minute|minutes|s|sec|secs|second|seconds|घंटे|मिनट|सेकंड)?$".Replace(" ", "")) is { Success: true } um && double.TryParse(um.Groups["v"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var val))
        {
            var u = um.Groups["u"].Value;
            return u.StartsWith('h') || u.StartsWith("घ") ? val * 3600 : u.StartsWith('s') || u.StartsWith("स") ? val : val * 60;
        }
        return null;
    }

    async Task<Reply> Video(Intent i, string text, string g, CancellationToken c)
    {
        var q = i["q"]; var ch = i["channel"]; if (q != null && Regex.IsMatch(q, @"^(the |a |my )?(latest|newest|new) (video|upload)s?$", RegexOptions.IgnoreCase)) ch = "my favourite channel";
        if (ch != null)
        {
            if (Regex.IsMatch(ch, @"^(my |the |mera |mere |meri |मेरे |मेरा )?(favou?rite|fav|pasandida|फेवरेट|पसंदीदा)( youtube)?( channel| चैनल)?$|^(my|mera|mere) channel$", RegexOptions.IgnoreCase))
            {
                if (k.Settings.Get("youtube.favorite") is not { Length: > 0 } fav) return new(L(g, "I don't know your favourite channel yet. Say “my favourite channel is”, and its name.", "Mujhe aapka favourite channel nahi pata. Boliye “mera favourite channel … hai”.", "मुझे आपका पसंदीदा चैनल नहीं पता। बोलिए “मेरा पसंदीदा चैनल … है”।"), null, g, Ok: false);
                ch = fav;
            }
            k.Core("open", $"Finding {ch}"); List<Clip> v = [];
            try { v = await Tube.Newest(k, ch, c); } catch (Exception e) when (e is HttpRequestException or System.Xml.XmlException) { Log.Info("channel feed: " + e.Message); }
            var full = v.Where(x => !x.Short).ToList(); if (full.Count > 0 && !text.Contains("short", StringComparison.OrdinalIgnoreCase)) v = full;
            if (v.Count > 0) { Offer(v.Take(5).Select(x => new Choice(x.Title, t => PlayClip(x, text, g, t)))); return await PlayClip(v[0], text, g, c); }
            var look = "https://www.youtube.com/results?search_query=" + Uri.EscapeDataString(ch); var r = await Act("url.open", new { host = "youtube.com", q = ch }, $"Search YouTube for “{ch}”", text, x => k.Hands.Browse(look, x), g, c: c);
            return r.Ok ? new(L(g, $"I couldn't tell which channel “{ch}” is, so here's the search. Tell me its @name and I'll remember it.", $"“{ch}” kaunsa channel hai yeh pakka nahi pata, isliye search khol diya. Uska @name bata dijiye.", $"“{ch}” कौन सा चैनल है यह पक्का नहीं पता, इसलिए सर्च खोल दिया है।"), null, g, Ok: false) : r;
        }
        if (q == null) return await Deep(text, g, c);
        // "Play Valorant" is a game if a program by that name is installed.
        if (!text.Contains("youtube", StringComparison.OrdinalIgnoreCase) && (await Task.Run(HandsService.Apps, c)).Any(a => Match.Score(q, a.Name) >= .9)) return await Act("app.launch", new { app = q }, $"Open {q}", text, x => k.Hands.Open(q, x), g, c: c);
        // A video that is already on the page in front is pressed there, not searched for again.
        if (Desk.Working() is { } here && HandsService.Browser(here.Handle) && here.Title.Contains("youtube", StringComparison.OrdinalIgnoreCase) && i["q"] != null && !Regex.IsMatch(text, "youtube|यूट्यूब", RegexOptions.IgnoreCase) && await Press(q, text, g, c, .8, 0, true) is { } there) return there;
        k.Core("open", $"Looking for {q}"); var was = (await HandsService.Playing())?.Title; var page = "https://www.youtube.com/results?search_query=" + Uri.EscapeDataString(q);
        var o = await Act("url.open", new { host = "youtube.com", q }, $"Find “{q}” on YouTube", text, x => k.Hands.Browse(page, x), g, c: c); if (!o.Ok || o.Approval != null) return o;
        var f = Desk.Front(); if (f == null || !f.Title.Contains("youtube", StringComparison.OrdinalIgnoreCase)) return new(L(g, "The results are open. Tell me which one to press.", "Results khul gaye. Kaunsa chalana hai?", "नतीजे खुल गए हैं। कौन सा चलाना है?"), null, g);
        k.Core("step", "Choosing the best match"); return await Act("input.act", new { app = Desk.Name(f), press = q }, $"Play “{q}”", text, async x =>
        {
            var p = await k.Hands.PressBest(q, f.Handle, x); if (!p.Ok) return new(false, "The results are open, but I couldn't pick one safely. Which one should I press?");
            var t = await HandsService.Started(was, TimeSpan.FromSeconds(12), x); return t != null ? new(true, $"Playing {t}.", true) : new(true, "I pressed the best match, but can't confirm it's playing.", false);
        }, g, undo: () => HandsService.Media(false), c: c);
    }

    async Task<Reply> PlayClip(Clip v, string text, string g, CancellationToken c)
    {
        k.Core("step", $"Opening “{(v.Title.Length > 46 ? v.Title[..44] + "…" : v.Title)}”");
        return await Act("url.open", new { host = "youtube.com", video = v.Id }, $"Play “{v.Title}”", text, async x =>
        {
            var was = (await HandsService.Playing())?.Title; var o = await k.Hands.Browse(v.Url, x); if (!o.Ok) return o; var t = await HandsService.Started(was, TimeSpan.FromSeconds(12), x); var when = Phrase.Ago(v.At, k.Clock.Now);
            return t != null ? new(true, L(g, $"Playing “{v.Title}” by {v.Channel}, from {when}.", $"“{v.Title}” chala diya, {v.Channel} ka.", $"“{v.Title}” चला दिया, {v.Channel} का।"), true, new { playing = t })
                : new(true, L(g, $"I opened “{v.Title}” by {v.Channel}, but can't confirm it started playing.", $"“{v.Title}” khol diya, par chal raha hai ya nahi yeh confirm nahi hua.", $"“{v.Title}” खोल दिया है।"), false);
        }, g, undo: () => HandsService.Media(false), c: c);
    }

    // ---------------------------------------------------------------- files

    async Task<Reply> OpenPath(string path, string text, string g, CancellationToken c) => await Act("file.open", new { path }, $"Open {Path.GetFileName(path.TrimEnd('\\'))}", text, x => k.Hands.OpenFile(path, x), g, c: c);

    Reply Found(List<Files.Hit> found, bool cut, string name, string text, string g)
    {
        var hits = found.Select(h => h.File).ToList(); if (hits.Count == 0) return new(L(g, $"I can't find “{name}” in your usual folders{(cut ? ", though I stopped after a few seconds" : "")}.", $"“{name}” aapke folders mein nahi mila.", $"“{name}” आपके फ़ोल्डरों में नहीं मिला।"), null, g, Ok: false);
        var now = k.Clock.Now; string In(FileSystemInfo h) => Path.GetFileName(Path.GetDirectoryName(h.FullName)) ?? ""; Offer(hits.Select(h => new Choice(h.Name, x => OpenPath(h.FullName, text, g, x))));
        return new(hits.Count == 1 ? L(g, $"{hits[0].Name}, in {In(hits[0])}. Say “open it”.", $"{hits[0].Name} mil gaya. “Open it” boliye.", $"{hits[0].Name} मिल गया।") : L(g, $"{hits.Count} match. The closest is {hits[0].Name}. Say “open it”, or “the second one”.", $"{hits.Count} mile. Sabse paas: {hits[0].Name}. “Pehla wala” ya “doosra wala” boliye.", $"{hits.Count} मिले। सबसे पास: {hits[0].Name}।"),
            new("notice", [new Agenda([.. hits.Select((h, n) => new AgendaItem($"{n + 1}. {h.Name}", Phrase.Ago(h.LastWriteTime, now), In(h)))], "Found")], null, 25), g);
    }

    async Task<Reply> OpenFile(Intent i, string text, string g, CancellationToken c)
    {
        if (i["folder"] is { } folder) return Files.Folder(k, folder) is { } p ? await OpenPath(p, text, g, c) : new(L(g, $"I don't know where your {folder} folder is. You can set it in settings.", $"{folder} folder nahi mila.", $"{folder} फ़ोल्डर नहीं मिला।"), null, g, Ok: false);
        if (i["name"] is { } name)
        {
            k.Core("open", $"Looking for {name}"); var (found, cut) = await Files.Find(k, name, text, Described.Folder(text), c); if (found.Count == 0) return Found(found, cut, name, text, g);
            var hits = found.Select(h => h.File).ToList(); double S(int n) => found.Count > n ? found[n].Score : 0; var sure = hits.Count == 1 || S(0) >= .97 && S(1) < .97 || S(0) - S(1) > .1; // two equally good answers mean asking, not guessing
            if (!sure) return Found(found, cut, name, text, g); Offer(hits.Select(h => new Choice(h.Name, x => OpenPath(h.FullName, text, g, x)))); return await OpenPath(hits[0].FullName, text, g, c);
        }
        var thing = i["thing"]?.ToLowerInvariant() ?? "recording"; var today = k.Clock.Now.LocalDateTime.Date; DateTime? day = Regex.IsMatch(text, @"yesterday|\bkal\b|कल", RegexOptions.IgnoreCase) ? today.AddDays(-1) : Regex.IsMatch(text, @"\btoday|\baaj\b|आज", RegexOptions.IgnoreCase) ? today : null;
        var opt = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 3, IgnoreInaccessible = true };
        var f = await Task.Run(() => thing switch
        {
            "screenshot" => Files.Newest(Files.Shots, _ => true, day), "photo" or "picture" => Files.Newest(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), x => HandsService.Openable(x.FullName), day),
            _ when thing.StartsWith("download") => Files.Newest(Files.Downloads, x => x.Extension.ToLowerInvariant() is not (".crdownload" or ".tmp" or ".part" or ".ini"), day), _ => Media.Latest(k, day, opt),
        }, c);
        if (f.Count == 0) return new(L(g, $"There's no {thing}{(day != null ? " from that day" : "")} where I looked.", $"Koi {thing} nahi mili.", "ऐसा कुछ नहीं मिला।"), null, g, Ok: false);
        Offer(f.Select(x => new Choice(x.Name, t => OpenPath(x.FullName, text, g, t)))); return await OpenPath(f[0].FullName, text, g, c);
    }

    /// <summary>"Open the other one." It means something only while there was a choice a moment ago.</summary>
    async Task<Reply> Refer(Intent i, string g, CancellationToken c)
    {
        if (_choices.Count == 0 || k.Clock.Now - _offered > TimeSpan.FromMinutes(15)) return new(L(g, "Which one do you mean? I have no list open right now.", "Kaunsa? Abhi koi list khuli nahi hai.", "कौन सा? अभी कोई सूची खुली नहीं है।"), null, g, Ok: false);
        var s = i["n"]!.ToLowerInvariant(); int n = s switch
        {
            "first" or "1st" or "one" or "1" or "pehla" or "pehli" or "पहला" or "पहली" => 0, "second" or "2nd" or "two" or "2" or "doosra" or "doosri" or "dusra" or "dusri" or "दूसरा" or "दूसरी" => 1, "third" or "3rd" or "three" or "3" or "teesra" or "teesri" or "तीसरा" or "तीसरी" => 2,
            "fourth" or "4th" or "four" or "4" => 3, "fifth" or "5th" or "five" or "5" => 4, "last" => _choices.Count - 1, "other" or "another" or "next" or "agla" => _at + 1, "previous" => _at - 1, _ => _at,
        };
        if (n < 0 || n >= _choices.Count) return new(_choices.Count == 1 ? L(g, $"There was only one: {_choices[0].Label}.", "Ek hi tha.", "एक ही था।") : L(g, $"There are only {_choices.Count}.", $"Sirf {_choices.Count} hain.", $"सिर्फ़ {_choices.Count} हैं।"), null, g, Ok: false);
        _at = n; _offered = k.Clock.Now; return await _choices[n].Do(c);
    }

    // ---------------------------------------------------------------- windows and the PC

    async Task<Reply> Window(Intent i, string text, string g, CancellationToken c)
    {
        var op = i["op"]!.ToLowerInvariant();
        if (op == "show" || i["app"] == null) return await Act("window.manage", new { desktop = true }, "Show the desktop", text, async _ => new(await Arrange.Desktop(true), L(g, "Here's your desktop.", "Desktop.", "डेस्कटॉप।"), true), g, undo: async () => new(await Arrange.Desktop(false), ""), c: c);
        var what = i["app"]!; var here = Regex.IsMatch(what, @"^(this|it|that|app|program|application|window|this one|current( one)?|ye|yeh|ise)$", RegexOptions.IgnoreCase); var w = here ? Desk.Front() : Desk.Find(what); if (w != null && Desk.Own.Contains(w.Pid)) w = null;
        if (w == null)
        {
            if (op is "switch to" or "bring up" or "focus on" or "focus" or "to the front" or "forward") return await Act("app.launch", new { app = what }, $"Open {what}", text, x => k.Hands.Open(what, x), g, c: c);
            return new(here ? L(g, "No window of yours is in front.", "Saamne koi window nahi hai.", "सामने कोई विंडो नहीं है।") : L(g, $"{what} isn't open.", $"{what} khula nahi hai.", $"{what} खुला नहीं है।"), null, g, Ok: false);
        }
        var name = Desk.Name(w); var h = w.Handle; Task<Reply> Manage(string kind, string summary, Func<CancellationToken, Task<Outcome>> f, bool back = true) => Act("window.manage", new { app = name, op = kind }, summary, text, f, g, undo: back ? async () => new(await Desk.Restore(h), "") : null, c: c);
        if (op.Normalize() is "close" or "quit" or "exit" or "kill" or "off" or "band" or "bandh" or "बंद" or "बन्द" or "ऑफ" or "क्लोज" || op.Normalize() == "क्लोज़".Normalize() || op.Normalize() == "ऑफ़".Normalize())
            return await Act("window.close", new { app = name }, $"Close {name}", text, async x => await Desk.Close(h, x) ? new(true, L(g, $"Closed {name}.", $"{name} band kar diya.", $"{name} बंद कर दिया।"), true) : new(true, L(g, $"I asked {name} to close. It's still open, maybe asking you something.", $"{name} abhi khula hai, shayad kuch pooch raha hai.", $"{name} अभी खुला है, शायद कुछ पूछ रहा है।"), false), g, c: c);
        if (op == "hide" || op.StartsWith("mini") || op.StartsWith("मिनि")) return await Manage("minimize", $"Minimise {name}", async x => new(await Desk.Minimize(h, x), L(g, $"{name} is out of the way.", $"{name} minimise ho gaya.", $"{name} मिनिमाइज़ हो गया।"), true));
        if (op.StartsWith("maxi")) return await Manage("maximize", $"Maximise {name}", async x => new(await Arrange.Maximize(h, x), L(g, $"{name} fills the screen.", $"{name} maximise ho gaya.", $"{name} बड़ा हो गया।"), true));
        if (op is "left" or "right") return await Manage(op, $"Put {name} on the {op}", async x => { var ok = await Arrange.Half(h, op == "left", x); return new(ok, ok ? L(g, $"{name} is on the {op}.", $"{name} {op} par hai.", $"{name} {op} पर है।") : $"{name} wouldn't move.", ok); });
        if (op == "restore") return await Manage(op, $"Restore {name}", async x => new(await Desk.Restore(h, x), $"{name} is back.", true), false);
        return await Act("app.launch", new { app = name }, $"Bring {name} to the front", text, async x => { var ok = await Desk.Focus(h, x); return new(ok, ok ? L(g, $"{name} is in front.", $"{name} saamne hai.", $"{name} सामने है।") : $"Windows wouldn't let me bring {name} forward.", ok); }, g, c: c);
    }

    async Task<Reply> Power(string op, string text, string g, CancellationToken c)
    {
        if (op is "cancel" or "stop") return await Act("power.lock", new { cancel = true }, "Cancel the shutdown", text, _ => Task.FromResult(HandsService.Power("/a", L(g, "Cancelled. The PC stays on.", "Cancel kar diya. PC on rahega.", "रद्द कर दिया।")) is { Ok: true } o ? o : new Outcome(true, L(g, "No shutdown was running.", "Koi shutdown chal nahi raha tha.", "कोई शटडाउन चल नहीं रहा था।"), true)), g, c: c);
        if (op is "lock" or "लॉक") return await Act("power.lock", new { }, "Lock the PC", text, _ => Task.FromResult(HandsService.Lock()), g, c: c);
        if (op.StartsWith("log") || op == "sign out") return new(L(g, "Signing out closes everything you have open, so I leave that one to you.", "Sign out se sab band ho jayega, isliye yeh aap kijiye.", "साइन आउट से सब बंद हो जाएगा, इसलिए यह आप कीजिए।"), null, g);
        var sleep = op is "sleep" or "hibernate"; var again = op.StartsWith("re") || op.StartsWith("री"); var what = sleep ? "Put the PC to sleep" : again ? "Restart the PC" : "Shut down the PC";
        return await Act("power.off", new { op = sleep ? "sleep" : again ? "restart" : "shutdown" }, what, text, _ => Task.FromResult(sleep ? HandsService.Sleep() : HandsService.Power(again ? "/r /t 40" : "/s /t 40", again ? "Restarting in 40 seconds. Say “cancel the restart” to stop it." : "Shutting down in 40 seconds. Say “cancel the shutdown” to stop it.")), g,
            detail: sleep ? null : "You get 40 seconds to change your mind, and apps with unsaved work can still object.", c: c);
    }

    async Task<Reply> Weather(string? place, string g, CancellationToken c)
    {
        place ??= k.Settings.Get("city"); if (string.IsNullOrWhiteSpace(place)) return new(L(g, "Which city? Say “my city is”, and its name, and I'll remember.", "Kaunsa sheher? Boliye “main Pune mein rehta hoon”, main yaad rakhunga.", "कौन सा शहर? बोलिए “मैं पुणे में रहता हूँ”, मैं याद रखूँगा।"), null, g, Ok: false);
        k.Core("open", "Checking the weather"); var w = await Sky.Look(place, c); if (w == null) return new(L(g, $"I can't find a place called {place}.", $"{place} nahi mila.", $"{place} नहीं मिला।"), null, g, Ok: false);
        var t = w.Days[0]; var rain = t.Rain >= 30 ? L(g, $" {t.Rain} percent chance of rain.", $" Baarish ka {t.Rain} percent chance.", $" बारिश की {t.Rain} प्रतिशत संभावना।") : ""; var facts = new List<FactItem> { new("Feels like", $"{w.Feels:0}°"), new("Today", $"{t.Min:0}° to {t.Max:0}°, rain {t.Rain}%") };
        if (w.Days.Length > 1) facts.Add(new("Tomorrow", $"{w.Days[1].Min:0}° to {w.Days[1].Max:0}°, {Sky.Words(w.Days[1].Code)}, rain {w.Days[1].Rain}%")); facts.Add(new("Humidity", $"{w.Humidity}%"));
        return new(L(g, $"{w.Temp:0} degrees and {Sky.Words(w.Code)} in {w.Place}, up to {t.Max:0} today.{rain}", $"{w.Place} mein abhi {w.Temp:0} degree hai, aaj max {t.Max:0}.{rain}", $"{w.Place} में अभी {w.Temp:0} डिग्री है, आज अधिकतम {t.Max:0}।{rain}"),
            new("knowledge", [new Headline($"{w.Temp:0}°, {Sky.Words(w.Code)}", w.Place), new Facts([.. facts])], "Weather data by Open-Meteo.com", 16), g);
    }

    // ---------------------------------------------------------------- timers and reminders

    static string Named(Reminder r) => r.Text.Length > 0 ? r.Text : r.Kind == "wake" ? "Wake up" : "Timer";

    /// <summary>When it is for, and what it is about, from the way it was said.</summary>
    public static (DateTimeOffset At, string What, bool Relative)? When_(string text, string kind, DateTimeOffset now)
    {
        const RegexOptions O = RegexOptions.IgnoreCase; var t = Router.Strip(text); var span = Spans.Find(t); DateTimeOffset at; string rest;
        if (span is { } s) (at, rest) = (now + s.Span, s.Left);
        else if (When.Parse(t, now) is { At: { } w, HasTime: true } p) (at, rest) = (w, p.Text);
        else if (Regex.Match(t, @"\bat (\d{1,2})(?::(\d\d))?(?!\d)", O) is { Success: true } m && int.Parse(m.Groups[1].Value) is var h and < 24)
        {   // "at 7" means the next seven o'clock
            var d = now.LocalDateTime.Date.AddHours(h).AddMinutes(m.Groups[2].Success ? int.Parse(m.Groups[2].Value) : 0); if (kind != "wake" && h < 12 && d < now.LocalDateTime) d = d.AddHours(12); if (d < now.LocalDateTime) d = d.AddDays(1); (at, rest) = (new(d, TimeZoneInfo.Local.GetUtcOffset(d)), t.Remove(m.Index, m.Length));
        }
        else return null;
        rest = Regex.Replace(rest, @"^(please )?((set|start|put) )?((a|an|the|my) )?(remind me|wake me( up)?|timer|alarm|mujhe yaad dila\w*|yaad dila\w*|मुझे याद दिला\S*|याद दिला\S*)(?!\w)", "", O); rest = Regex.Replace(rest, @"(?<!\w)(mujhe |मुझे )?(yaad dila\w*|याद दिला\S*)( (dena|do|देना|दो))?(?!\w)|(?<!\w)(timer|alarm|टाइमर|अलार्म)(?!\w)|(?<!\w)(lagao|laga do|set karo|start karo|लगाओ|लगा दो)(?!\w)", " ", O);
        rest = Regex.Replace(rest, @"\s{2,}", " ").Trim(' ', ',', '.', '!', '?'); for (var was = ""; was != rest;) { was = rest; rest = Regex.Replace(rest, @"^(to|that|about|for|at|in|ki|ka|of|कि|का)(\s+|$)|\s+(for|at|in|ka|का)$", "", O).Trim(); }
        if (rest.Length < 2) rest = ""; if (rest.Length > 160) rest = rest[..160]; return (at, Title(rest), span != null);
    }

    async Task<Reply> Remind(string text, string kind, string g, CancellationToken c)
    {
        var now = k.Clock.Now; if (When_(text, kind, now) is not { } w) return kind == "note" && Regex.Match(Router.Strip(text), @"^(remind me( to| that| about)?|(mujhe )?yaad dila\w*)\s+(?<t>.+)$", RegexOptions.IgnoreCase) is { Success: true } m ? await Fast(new("task.add", g, new() { ["title"] = m.Groups["t"].Value }), text, c) : new(L(g, "For when?", "Kab ke liye?", "कब के लिए?"), null, g, Ok: false); // without a time it is a thing to do, not an alarm
        var (at, what, rel) = w; if (kind == "note" && what.Length == 0) kind = "timer";
        if (at - now > TimeSpan.FromDays(366)) return new(L(g, "That's more than a year away. Give me a nearer time.", "Yeh bahut door hai.", "यह बहुत दूर है।"), null, g, Ok: false);
        var gap = at - now; var soon = rel && gap < TimeSpan.FromHours(3); var secs = gap.TotalSeconds < 60; var size = secs ? $"{gap.TotalSeconds:0} seconds" : Phrase.Length(gap.TotalMinutes); var clock = Phrase.Clock(at) + (at.LocalDateTime.Date == now.LocalDateTime.Date ? "" : " " + Phrase.Day(at, now));
        var when = soon ? L(g, "in " + size, size + " mein", secs ? $"{gap.TotalSeconds:0} सेकंड में" : $"{Phrase.Clock(at)} पर") : L(g, "at " + clock, clock + " par", clock + " पर"); Reminder? made = null; WorkTask? task = null;
        return await Act("task.write", new { at, what, kind }, kind == "timer" ? $"Timer {when}" : $"Remind you {when}", text, _ =>
        {
            made = k.Reminders.Add(at, what, kind, g); if (kind == "note" && !soon) task = k.Work.Add(what, due: at, minutes: 30); // something for later is also work to plan around; "in 20 minutes" is only a nudge
            return Task.FromResult(new Outcome(true, kind == "timer" ? L(g, $"Timer set, {when}.", $"Timer laga diya, {when}.", $"टाइमर लगा दिया, {when}।") : kind == "wake" ? L(g, $"I'll wake you {when}. The PC has to stay on.", $"{when} utha dunga. PC on rakhna hoga.", $"{when} उठा दूँगा। पीसी चालू रखना होगा।") : L(g, $"I'll remind you {when}: {what}.", $"{when} yaad dila dunga: {what}.", $"{when} याद दिला दूँगा: {what}।"), k.Reminders.Waiting().Any(x => x.Id == made.Id)));
        }, g, undo: () => { k.Reminders.Cancel(made!.Id); if (task != null) k.Work.Set(task.Id, Status.Dropped); return Task.FromResult(new Outcome(true, "")); }, c: c);
    }

    async Task<Reply> Reminders(Intent i, string text, string g, CancellationToken c)
    {
        var now = k.Clock.Now; var w = k.Reminders.Waiting(); if (w.Count == 0) return new(L(g, "No timers or reminders are set.", "Koi timer ya reminder set nahi hai.", "कोई टाइमर या रिमाइंडर सेट नहीं है।"), null, g);
        string Left(Reminder r) => r.At - now < TimeSpan.FromHours(1) ? Phrase.Length(Math.Max(1, (r.At - now).TotalMinutes)) + " left" : Phrase.Clock(r.At) + (r.At.LocalDateTime.Date == now.LocalDateTime.Date ? "" : " " + Phrase.Day(r.At, now));
        if (i["cancel"] == null) return new(w.Count == 1 ? $"{Named(w[0])}: {Left(w[0])}." : L(g, $"{w.Count} are set. The next is {Named(w[0])}, {Left(w[0])}.", $"{w.Count} set hain. Agla: {Named(w[0])}, {Left(w[0])}.", $"{w.Count} सेट हैं। अगला: {Named(w[0])}।"), new("notice", [new Agenda([.. w.Take(6).Select(r => new AgendaItem(Named(r), Left(r), null))], "Timers and reminders")], null, 14), g);
        var timer = Regex.IsMatch(text, "timer|टाइमर", RegexOptions.IgnoreCase); var go = i["all"] != null ? w : [w.Where(r => r.Kind == "timer" == timer).DefaultIfEmpty(w[0]).First()];
        return await Act("task.write", new { cancel = go.Select(r => r.Id).ToArray() }, go.Count == 1 ? $"Cancel {Named(go[0])}" : $"Cancel {go.Count} reminders", text, _ => { var n = go.Count(r => k.Reminders.Cancel(r.Id)); return Task.FromResult(new Outcome(n > 0, go.Count == 1 ? L(g, $"Cancelled: {Named(go[0])}.", "Cancel kar diya.", "रद्द कर दिया।") : $"Cancelled {n}.", n == go.Count)); }, g,
            undo: () => { foreach (var r in go) k.Reminders.Add(r.At, r.Text, r.Kind, r.Lang); return Task.FromResult(new Outcome(true, "")); }, c: c);
    }
}
