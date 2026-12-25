using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using Jarvis.Core;
using Jarvis.Core.Wire;
using static Jarvis.Control.Kit;

namespace Jarvis.Control;

static class Program
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern nint FindWindow(string? cls, string title);
    [DllImport("user32.dll")] static extern bool ShowWindow(nint h, int cmd);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(nint h);

    [STAThread]
    static void Main(string[] a)
    {
        using var one = new Mutex(true, @"Local\JarvisSettings-" + Peer.Name, out var mine);
        if (!mine) { var h = FindWindow(null, "JARVIS settings"); if (h != 0) { ShowWindow(h, 9); SetForegroundWindow(h); } return; }
        var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose }; app.Run(new Window_(a.FirstOrDefault() ?? "AI"));
    }
}

/// <summary>Everything the owner can inspect or change. It runs only while open and holds nothing itself.</summary>
sealed partial class Window_ : Window
{
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(nint h, int a, ref int v, int n);
    readonly PipeClient _core = new(); readonly StackPanel _page = new() { HorizontalAlignment = HorizontalAlignment.Left }; readonly StackPanel _nav = new(); readonly TextBlock _say = Text("", 15, Mist); readonly ScrollViewer _scroll; string _at = ""; int _turn;
    readonly (string Name, Func<Task> Draw)[] _pages; Dictionary<string, string> _set = [];

    public Window_(string first)
    {
        Title = "JARVIS settings"; Width = 1160; Height = 800; MinWidth = 860; MinHeight = 480; WindowStartupLocation = WindowStartupLocation.CenterScreen; Background = Ground; FontFamily = Anek; UseLayoutRounding = true; TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);
        _pages = [("Start", Start), ("You", You), ("AI", Ai), ("Offline", Offline), ("Voice", Voice), ("Connections", Connections), ("Permissions", Permissions), ("Memory", Memory_), ("Day", Day), ("Behaviour", Behaviour), ("History", History), ("Usage", Usage), ("About", About)];
        foreach (var (n, _) in _pages) { var b = Do(n, () => Go(n), Faint, 18); b.Margin = new(0, 0, 0, 7); _nav.Children.Add(b); }
        _scroll = new() { Content = _page, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false }; _scroll.Resources.Add(typeof(System.Windows.Controls.Primitives.ScrollBar), Thin); _scroll.SizeChanged += (_, e) => _page.Width = Math.Min(860, Math.Max(400, e.NewSize.Width - 40));
        var g = new Grid { Margin = new(48, 36, 32, 22) }; g.ColumnDefinitions.Add(new() { Width = new(168) }); g.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) }); g.RowDefinitions.Add(new() { Height = new(1, GridUnitType.Star) }); g.RowDefinitions.Add(new() { Height = GridLength.Auto });
        g.Children.Add(_nav); Grid.SetColumn(_scroll, 1); g.Children.Add(_scroll); Grid.SetRow(_say, 1); Grid.SetColumn(_say, 1); _say.Margin = new(0, 12, 0, 0); _say.MinHeight = 24; AutomationProperties.SetLiveSetting(_say, AutomationLiveSetting.Polite); g.Children.Add(_say); Content = g;
        Say = s => Dispatcher.Invoke(() => { _say.Text = s; }); SourceInitialized += (_, _) => { var h = new WindowInteropHelper(this).Handle; int on = 1, ground = 0x110F0D; DwmSetWindowAttribute(h, 20, ref on, 4); DwmSetWindowAttribute(h, 35, ref ground, 4); DwmSetWindowAttribute(h, 34, ref ground, 4); };
        Loaded += async (_, _) => { Activate(); Topmost = true; _ = Dispatcher.BeginInvoke(() => Topmost = false); try { await _core.Connect(4000); await Go(_pages.Any(p => p.Name == first) ? first : "AI"); } catch (Exception e) when (e is TimeoutException or IOException) { _page.Children.Add(Text("JARVIS isn't running. Start it, then open this window again.", 20).Gap(t: 60)); } }; Closed += (_, _) => _core.Dispose();
    }

    async Task Go(string name)
    {
        var n = ++_turn; _at = name; foreach (var b in _nav.Children.OfType<Button>()) ((TextBlock)b.Content).Foreground = AutomationProperties.GetName(b) == name ? Ice : Faint;
        _set = (await Call("settings")).Deserialize<Dictionary<string, string>>() ?? []; if (n != _turn) return; _page.Children.Clear(); _say.Text = ""; _scroll.ScrollToTop(); await _pages.First(p => p.Name == name).Draw();
    }
    Task<JsonElement> Call(string m, object? a = null) => _core.Call(m, a ?? new { }, 600_000);
    Func<string, Task> Keep(string key) => async v => { await Call("settings.set", new { key, value = v }); _set[key] = v; Say?.Invoke("Saved."); };
    string V(string k, string d) => _set.GetValueOrDefault(k) is { Length: > 0 } v ? v : d; bool On(string k) => V(k, "false") is "true" or "1" or "on";
    void Put(params UIElement[] e) { foreach (var x in e) _page.Children.Add(x); }
    static string When(JsonElement e, string n) => DateTimeOffset.TryParse(e.Str(n), out var t) ? t.LocalDateTime.Date == DateTime.Today ? t.LocalDateTime.ToString("h:mm tt") : t.LocalDateTime.ToString("d MMM, h:mm tt") : "never";

    async Task Connections()
    {
        var list = await Call("connectors"); var google = list.EnumerateArray().Any(c => c.Str("id") is "gmail" or "calendar" && c.Str("state") is not "setup");
        foreach (var c in list.EnumerateArray())
        {
            var st = c.Str("state"); var (word, ink) = st switch { "connected" => ("Connected", Good), "broken" => ("Not working", Amber), "waiting" => ("Not checked yet", Mist), "limited" => ("Limited", Mist), "unsupported" => ("Not available", Faint), _ => ("Not connected", Faint) };
            var does = string.Join("; ", c.GetProperty("abilities").EnumerateArray().Select(a => a.Str("what"))); Put(Row(c.Str("name")!, $"{(does.Length > 0 ? char.ToUpper(does[0]) + does[1..] + ". " : "")}{c.Str("detail")}{(c.Str("synced") != null ? $" Last checked {When(c, "synced")}." : "")}", Text(word, 16, ink)));
        }
        Put(Head("Google"), Text("Create a desktop OAuth client in your own Google Cloud project, then paste its ID and secret. It takes about ten minutes, once, and is free. Values are encrypted for your Windows account and never shown again.", 15, Mist), Do("Open the guide", () => { Guide("INTEGRATIONS.md"); return Task.CompletedTask; }).Gap(t: 6));
        Put(Row("Client ID", "Press Enter to save.", Secret("google.client")), Row("Client secret", null, Secret("google.secret")), Row("Allow reply drafts in Gmail", "Adds permission to write drafts. JARVIS has no way to send mail.", Switch("Allow reply drafts in Gmail", On("google.drafts"), Keep("google.drafts"))), Row("Keep a sponsorship sheet", "One spreadsheet that JARVIS creates. It can't see your others.", Switch("Keep a sponsorship sheet", On("sheets.sponsorships"), Keep("sheets.sponsorships"))));
        Put(Do("Sign in to Google", async () => { Say?.Invoke("Finish signing in in your browser."); await Call("google.signin"); await Go("Connections"); }).Gap(t: 14), Do("Sign out and withdraw permission", async () => { await Call("google.signout"); await Go("Connections"); }, Mist).Gap(t: 4));
        Put(Head("GitHub"), Row("GitHub token", "A fine-grained token with read-only access is enough.", Secret("github")));
        var code = new StackPanel(); Put(Head("Phone"), Text("Your phone page runs on your own free Cloudflare account, which only ever holds encrypted text. The guide has the steps.", 15, Mist), Row("Address of your node", "Enter it to make new keys and a pairing code. A phone paired earlier stops working.", Field("Address of your node", V("phone.url", ""), async u => { if (u.Length == 0) { await Call("phone.unpair"); await Go("Connections"); return; } var r = await Call("phone.pair", new { url = u }); ShowPairing(code, r); }, 340)), code);
        Put(Do("Check everything now", async () => { Say?.Invoke("Checking."); await Call("connectors.sync"); await Go("Connections"); }).Gap(t: 22));
        Put(Head("Other assistants on this PC"), Row("Let them use JARVIS", "Claude Desktop or Claude Code can then read your plan and memory, and add tasks. Nothing else. What they read goes to their provider. The steps are in the guide.", Switch("Let other assistants use JARVIS", On("mcp"), Keep("mcp"))));
        var chats = await Call("chats"); Put(Head("Earlier conversations"), Text(chats.GetArrayLength() == 0 ? "Nothing has been imported. Use the export file from ChatGPT, Claude or Google Takeout." : string.Join("   ", chats.EnumerateArray().Select(c => $"{c.Str("source")}: {c.Num("conversations")}")), 15, Mist), Do("Import an export file", async () => { var d = new Microsoft.Win32.OpenFileDialog { Filter = "Exports|*.zip;*.json" }; if (d.ShowDialog(this) != true) return; var r = await Call("chats.import", new { file = d.FileName }); await Go("Connections"); Say?.Invoke($"{r.Num("added")} added, {r.Num("updated")} updated."); }).Gap(t: 8));
    }
    /// <summary>The code is the key. It is drawn here, on this screen, and kept nowhere else.</summary>
    static void ShowPairing(StackPanel at, JsonElement r)
    {
        using var g = new QRCoder.QRCodeGenerator(); using var d = g.CreateQrCode(r.Str("link")!, QRCoder.QRCodeGenerator.ECCLevel.M); var png = new QRCoder.PngByteQRCode(d).GetGraphic(8); var i = new System.Windows.Media.Imaging.BitmapImage(); i.BeginInit(); i.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad; i.StreamSource = new MemoryStream(png); i.EndInit();
        FrameworkElement Copy(string n, string v) => Row(n, v, Do("Copy", () => { Clipboard.SetText(v); Say?.Invoke("Copied."); return Task.CompletedTask; })); at.Children.Clear(); at.Children.Add(Text("Set these two values on the node, then scan the code with your phone. Don't let anyone else photograph it.", 15, Mist).Gap(t: 12)); at.Children.Add(Copy("PC_HASH", r.Str("pcHash")!)); at.Children.Add(Copy("PHONE_HASH", r.Str("phoneHash")!)); at.Children.Add(new Image { Source = i, Width = 230, Height = 230, HorizontalAlignment = HorizontalAlignment.Left, Margin = new(0, 18, 0, 0) });
    }
    FrameworkElement Secret(string n, Func<Task>? then = null) => Field(n, "", async v => { await Call("secret.set", new { name = n, value = v }); Say?.Invoke("Saved and encrypted."); if (then != null) await then(); }, 260, true);

    async Task Permissions()
    {
        Put(Row("How much I may do alone", "Observer suggests and never acts. Balanced does what can be undone and asks for the rest. Autonomous also clicks and types in apps you have allowed.", Pick("Autonomy", [("observer", "Observer"), ("balanced", "Balanced"), ("autonomous", "Autonomous")], V("autonomy", "balanced"), Keep("autonomy"))));
        var caps = await Call("capabilities"); var grants = (await Call("grants")).EnumerateArray().ToList();
        foreach (var (risk, head, about) in new[] { ("reversible", "Can be undone", ""), ("consequential", "Changes something outside", ""), ("irreversible", "Can't be undone", "These always ask, whatever is set above.") })
        {
            Put(Head(head)); if (about.Length > 0) Put(Text(about, 15, Mist)); foreach (var c in caps.EnumerateArray().Where(c => c.Str("risk") == risk && c.Bool("ownerOnly") != true))
            {
                var id = c.Str("id")!; var g = grants.FirstOrDefault(x => x.Str("capability") == id && x.Str("scope") == "*"); var now = g.ValueKind == JsonValueKind.Object ? g.Str("mode")! : "ask"; var what = c.Str("what")!; (string, string)[] of = risk == "irreversible" ? [("ask", "Ask"), ("never", "Never")] : [("ask", "Usual"), ("always", "Always"), ("never", "Never")];
                Put(Row(char.ToUpper(what[0]) + what[1..], null, Pick(what, of, now, async v => { await Call("grants.set", new { capability = id, mode = v }); Say?.Invoke("Saved."); })));
            }
        }
        var narrow = grants.Where(g => g.Str("scope") != "*").ToList(); if (narrow.Count > 0) { Put(Head("Allowed for one app or site")); foreach (var g in narrow) Put(Row($"{g.Str("capability")}, {g.Str("scope")}", g.Str("mode"), Do("Remove", async () => { await Call("grants.set", new { capability = g.Str("capability"), scope = g.Str("scope"), mode = "ask" }); await Go("Permissions"); }, Mist))); }
    }

    async Task Memory_()
    {
        var found = new StackPanel(); async Task Find(string q)
        {
            var r = await Call("memory", new { query = q }); found.Children.Clear(); if (r.GetArrayLength() == 0) found.Children.Add(Text(q.Length == 0 ? "Nothing is remembered yet. Tell JARVIS “remember that…”." : "Nothing matches.", 17, Mist).Gap(t: 24)); string last = "";
            foreach (var f in r.EnumerateArray())
            {
                if (f.Str("entity") != last) { last = f.Str("entity")!; found.Children.Add(Head(char.ToUpper(last[0]) + last[1..])); } var id = f.Str("id")!; var row = new StackPanel { Orientation = Orientation.Horizontal }; row.Children.Add(Field(f.Str("key")!, f.Str("value")!, async v => { await Call("memory.correct", new { id, value = v }); await Find(q); }, 340)); row.Children.Add(Do("Forget", async () => { await Call("memory.forget", new { id }); await Find(q); }, Mist).Gap(18));
                found.Children.Add(Row(f.Str("key")!, $"{char.ToUpper(f.Str("certainty")![0])}{f.Str("certainty")![1..]}. {(f.Str("source") is "you told me" or "owner" ? "You told me" : "From " + f.Str("source"))}, {When(f, "updated")}", row));
            }
        }
        var box = (TextBox)Field("Search memory", "", Find, 420); box.TextAlignment = TextAlignment.Left; box.HorizontalAlignment = HorizontalAlignment.Left; Put(Text("Search what I remember, change it, or make me forget it. Press Enter.", 15, Mist), box, found); await Find("");
    }

    async Task Voice()
    {
        var sound = await Call("audio"); var status = await Call("status"); status.TryGetProperty("voice", out var stt); (string, string)[] Of(string n) => [("", "Windows' own choice"), .. sound.GetProperty(n).EnumerateArray().Select(d => (d.Str("id")!, d.Str("name")!))];
        FrameworkElement Device(string title, string list, string key) { var at = new StackPanel(); var all = Of(list); var now = V(key, ""); return Stack(Row(title, null, Side(Text(all.FirstOrDefault(d => d.Item1 == now) is { Item2: { } w } ? w : "Not plugged in", 16, Mist), Do("Change", () => { Offer(at, all, now, async v => { await Keep(key)(v); await Go("Voice"); Say?.Invoke("Saved. It is used the next time you talk to me."); }); return Task.CompletedTask; }))), at); }
        var sttMode = stt.ValueKind == JsonValueKind.Object ? stt.Str("recogniser") : null;
        if (stt.ValueKind == JsonValueKind.Object) Put(Row("Speaking & hearing through", stt.Str("fallback") ?? $"Hearing: {sttMode ?? "built-in"} | Voice: {stt.Str("provider") switch { "gemini-live" => "Gemini Live", "edge-tts" => "Edge TTS", _ => "This PC" }}", Side(Text(stt.Str("provider") switch { "gemini-live" => "Gemini Live", "edge-tts" => "Edge TTS", _ => "This PC" }, 16, Good), Do("Test Mic & Voice", async () => { Say?.Invoke("Testing microphone and voice..."); var res = await Call("voice.test"); Say?.Invoke(res.Str("message") ?? "Checked."); await Go("Voice"); }))));
        Put(Row("Groq key (recommended for fast hearing)", "Optional & free: boosts English, Hinglish and Hindi speech recognition (~200 ms) without using Gemini. Without a key, built-in offline Whisper runs on your CPU.", Side(Secret("ai.groq", () => Go("Voice")), Link("Get free Groq key", "https://console.groq.com/keys"))));
        Put(Device("Microphone", "microphones", "voice.microphone"), Device("Speakers", "speakers", "voice.speakers"), Row("I use headphones", "Then you can always interrupt me by speaking.", Switch("I use headphones", On("voice.headphones"), Keep("voice.headphones"))));
        Put(Row("Voice service", "Built-in runs Whisper speech recognition + Edge TTS neural voices (no Gemini needed). Local uses Kokoro/Windows offline only. Gemini Live is optional.", Pick("Voice service", [("edge", "Built-in (Whisper + Edge TTS)"), ("local", "Offline only (This PC)"), ("gemini", "Gemini Live (Experimental)")], V("voice.provider", "edge"), async p => { await Keep("voice.provider")(p); await Go("Voice"); })), Row("Voice persona", "Switches English & Hindi Edge, offline and Gemini voices between Male (Jarvis) and Female (Sonia / Swara).", Pick("Voice persona", [("male", "Male (Jarvis)"), ("female", "Female (Sonia / Swara)")], V("voice.gender", "male"), async g => { await Keep("voice.gender")(g); await Go("Voice"); })), Row("Stay awake until Sleep Jarvis", "On: JARVIS stays visible in front and listening until you say “Sleep Jarvis”. Off: returns to standby corner after answering.", Switch("Stay awake", On("voice.stay"), Keep("voice.stay"))), Row("Wake word (“Hey Jarvis”)", "Listens for “Jarvis” / “Hey Jarvis” on this PC.", Switch("Wake word", On("voice.wake"), Keep("voice.wake"))), Row("Speak answers aloud", null, Pick("Speak answers aloud", [("false", "Yes"), ("true", "No")], On("voice.silent") ? "true" : "false", Keep("voice.silent"))));
        Put(Row("Edge English voice", "Used by Edge TTS for English and Hinglish replies.", Pick("Edge English voice", [("en-GB-RyanNeural", "Ryan (Male, British)"), ("en-GB-SoniaNeural", "Sonia (Female, British)"), ("en-IN-NeerjaNeural", "Neerja (Female, Indian)"), ("en-US-AvaMultilingualNeural", "Ava (Female, Multilingual)"), ("en-US-EmmaMultilingualNeural", "Emma (Female, Multilingual)"), ("en-GB-ThomasNeural", "Thomas (Male, British)"), ("en-IN-PrabhatNeural", "Prabhat (Male, Indian)"), ("en-US-AndrewMultilingualNeural", "Andrew (Male, Multilingual)")], V("voice.edge.en", "en-GB-RyanNeural"), Keep("voice.edge.en"))), Row("Edge Hindi voice", "Used by Edge TTS for Hindi (Devanagari) replies.", Pick("Edge Hindi voice", [("hi-IN-MadhurNeural", "Madhur (Male)"), ("hi-IN-SwaraNeural", "Swara (Female)")], V("voice.edge.hi", "hi-IN-MadhurNeural"), Keep("voice.edge.hi"))));
        Put(Row("English voice on this PC", "Needs the offline voice.", Pick("English voice", [("26", "George"), ("27", "Lewis"), ("24", "Daniel"), ("16", "Michael"), ("21", "Emma"), ("3", "Heart")], V("voice.local.en", "26"), Keep("voice.local.en"))), Row("Hindi voice on this PC", null, Pick("Hindi voice", [("33", "Omega"), ("34", "Psi"), ("31", "Alpha"), ("32", "Beta")], V("voice.local.hi", "33"), Keep("voice.local.hi"))), Row("Gemini voice", "The name of one of Google's prebuilt voices.", Field("Gemini voice", V("voice.gemini", "Charon"), Keep("voice.gemini"), 160)));
        Put(Row("Speed of the voice on this PC", "1 is normal.", Field("Speed", V("voice.speed", "1"), Keep("voice.speed"), 60)), Row("Wait for you to finish", "Seconds of silence that end your turn. Raise it if I cut you off.", Field("Wait", V("voice.pause", "0.55"), Keep("voice.pause"), 60)), Row("Keep listening after I answer", "Seconds.", Field("Keep listening", V("voice.followup", "8"), Keep("voice.followup"), 60)), Row("Words I should know", "Names I tend to mishear, separated by commas.", Field("Words I should know", V("voice.words", ""), Keep("voice.words"), 340)), Row("Pronunciations", "Word=how it sounds, separated by commas.", Field("Pronunciations", V("voice.say", ""), Keep("voice.say"), 340)), Head("Sound"), Row("Voice", "0 to 1", Field("Voice volume", V("volume.voice", "0.9"), Keep("volume.voice"), 80)), Row("Interface", null, Field("Interface volume", V("volume.interface", "0.7"), Keep("volume.interface"), 80)), Row("Start-up", null, Field("Start-up volume", V("volume.startup", "0.8"), Keep("volume.startup"), 80)), Row("Mute everything", null, Switch("Mute everything", On("mute"), Keep("mute"))));
    }

    Task Day()
    {
        Put(Row("Home from", "Personal time begins.", Field("Home from", V("routine.home", "13:00"), Keep("routine.home"), 90)), Row("Work starts", "The briefing comes at this time, and a note ten minutes earlier.", Field("Work starts", V("routine.start", "15:00"), Keep("routine.start"), 90)), Row("Work ends", "Nothing is planned after this.", Field("Work ends", V("routine.end", "21:00"), Keep("routine.end"), 90)), Row("Upload every", "Days between videos.", Field("Upload every", V("cadence.days", "3"), Keep("cadence.days"), 60)), Row("Topics for ideas", "Separated by commas.", Field("Topics", V("creator.topics", ""), Keep("creator.topics"), 340)));
        Put(Head("Discipline"), Row("When entertainment runs into work time", "Gentle mentions it once. Contextual speaks only when a deadline is at risk. Enforced may also pause and minimise the apps you list.", Pick("Discipline", [("disabled", "Off"), ("gentle", "Gentle"), ("contextual", "Contextual"), ("enforced", "Enforced")], V("discipline", "gentle"), Keep("discipline"))), Row("Apps it may pause", "Only used by Enforced. Nothing is ever closed.", Field("Apps it may pause", V("discipline.apps", ""), Keep("discipline.apps"), 340))); return Task.CompletedTask;
    }

    async Task Behaviour()
    {
        Put(Row("Start-up sequence", null, Pick("Start-up sequence", [("full", "Full"), ("off", "Off")], V("startup.sequence", "full"), Keep("startup.sequence"))), Row("The eye when I think deeply", "The Sharingan is red. The original is JARVIS's own design, in gold.", Pick("The eye when I think deeply", [("sharingan", "Sharingan"), ("original", "Original")], V("eye", "sharingan"), Keep("eye"))), Row("Less motion", "Replaces movement with fades. Windows' own setting is followed too.", Switch("Less motion", On("motion.reduced"), Keep("motion.reduced"))), Row("Start with Windows", null, Switch("Start with Windows", Startup.On, v => { Startup.Set(v == "true"); Say?.Invoke("Saved."); return Task.CompletedTask; })));
        var list = await Call("workflows"); Put(Head("Your phrases")); if (list.GetArrayLength() == 0) Put(Text("None yet. Try “when I say film time, open OBS, then do not disturb”.", 17, Mist).Gap(t: 12));
        foreach (var w in list.EnumerateArray()) { var n = w.Str("name")!; Put(Row(n, string.Join(", then ", w.GetProperty("steps").EnumerateArray().Select(x => x.ToString())), Do("Forget", async () => { await Call("workflows.forget", new { name = n }); await Go("Behaviour"); }))); }
    }

    async Task History()
    {
        var s = await Call("status"); Put(Text(s.Bool("historyIntact") == true ? "Every action is listed here, and the record hasn't been altered." : "This record has been altered outside JARVIS.", 15, s.Bool("historyIntact") == true ? Mist : Amber)); var h = await Call("history", new { limit = 80 }); if (h.GetArrayLength() == 0) Put(Text("No actions yet.", 17, Mist).Gap(t: 24));
        foreach (var e in h.EnumerateArray().GroupBy(e => e.Str("action")).Select(g => g.OrderByDescending(x => x.Num("seq")).First())) { var ph = e.Str("phase")!; Put(Row(e.Str("objective") is { Length: > 0 } o ? o : e.Str("capability")!, $"{When(e, "at")}, asked by {(e.Str("origin") switch { "owner" => "you", "model" => "the model", "system" => "JARVIS", var x => x })}", Text(ph == "done-unverified" ? "Not confirmed" : char.ToUpper(ph[0]) + ph[1..], 16, ph is "verified" ? Good : ph is "denied" or "failed" or "stopped" ? Amber : Mist))); }
    }

    async Task Usage()
    {
        Put(Text("What was sent this month. I can't see what a service charges; its own page shows that. The daily limit is under AI.", 15, Mist)); var u = await Call("usage"); if (u.GetArrayLength() == 0) Put(Text("Nothing has been used this month.", 17, Mist).Gap(t: 24));
        foreach (var x in u.EnumerateArray()) Put(Row(x.Str("provider")!, $"{x.Num("requests"):N0} requests{(x.Num("unitsIn") > 0 ? $", {x.Num("unitsIn"):N0} in and {x.Num("unitsOut"):N0} out" : "")}", Text(x.Str("provider") == "local" ? "On this PC" : "Online", 16, Mist)));
        var s = await Call("status"); Put(Head("Right now"), Row("Memory used by the core", null, Text($"{s.Num("memoryMb"):0} MB", 16, Mist)), Row("Local model", s.GetProperty("localModel").Str("suspended") is { } w ? $"Paused because {w}." : null, Text(s.GetProperty("localModel").Bool("running") == true ? "Loaded" : "Asleep", 16, Mist)));
    }
}

/// <summary>A shortcut in the owner's own Startup folder: visible in Task Manager, removable by hand.</summary>
static class Startup
{
    static string Link => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), "JARVIS.lnk");
    public static bool On => File.Exists(Link);
    public static void Set(bool on)
    {
        if (!on) { File.Delete(Link); return; }
        dynamic sh = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!; var l = sh.CreateShortcut(Link); var look = Path.Combine(AppContext.BaseDirectory, "JarvisSpatial.exe"); if (!File.Exists(look)) look = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "v2", "JarvisSpatial.exe")); var now = File.Exists(look);
        l.TargetPath = now ? look : Path.Combine(AppContext.BaseDirectory, "Jarvis.exe"); if (now) l.Arguments = "--quiet-start --rest"; l.WorkingDirectory = Path.GetDirectoryName((string)l.TargetPath); l.Save(); // at sign-in only the small eye appears, never the whole cockpit
    }
}
