using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Jarvis.Core;
using static Jarvis.Control.Kit;

namespace Jarvis.Control;

/// <summary>The pages that make a new copy of JARVIS usable: the first steps, the AI it thinks with, and what can run on this PC.</summary>
sealed partial class Window_
{
    static void Web(string url) => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
    static Button Link(string word, string url) => Do(word, () => { Web(url); return Task.CompletedTask; });
    /// <summary>The written guide that came with this copy.</summary>
    static void Guide(string name) { for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent) { var f = Path.Combine(d.FullName, "docs", name); if (File.Exists(f)) { Process.Start(new ProcessStartInfo("notepad.exe") { ArgumentList = { f }, UseShellExecute = false })?.Dispose(); return; } } Say?.Invoke("The guide isn't next to this copy. It is in the docs folder of the source code."); }
    static StackPanel Side(params UIElement[] e) { var p = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right }; foreach (var x in e) { if (p.Children.Count > 0 && x is FrameworkElement f) f.Margin = new(20, 0, 0, 0); if (x is FrameworkElement m) m.VerticalAlignment = VerticalAlignment.Center; p.Children.Add(x); } return p; }
    static string Gb(double n) => n >= 1e9 ? $"{n / 1e9:0.0} GB" : $"{n / 1e6:0} MB";

    // ------------------------------------------------------------------ first steps

    async Task Start()
    {
        var ai = await Call("ai"); var ready = ai.Bool("ready") == true; var voice = ai.Str("voice") == "gemini";
        Put(Text("Welcome. Three short steps and I'm ready.", 19, Mist));
        Put(Head("1.  Something to think with"));
        if (ready) Put(Row("Ready", ai.Bool("on") == true ? $"I think with {ai.GetProperty("providers").EnumerateArray().First(p => p.Str("id") == ai.Str("chosen")).Str("name")}." : "I think on this PC.", Do("Change", () => Go("AI"))));
        else Put(Row("The quickest way: a free Gemini key", "Sign in with a Google account, press Create API key, copy it and paste it here. The same key gives me my natural voice. On the free tier Google may use what you say and write to improve its products.", Link("Get a free key", "https://aistudio.google.com/apikey")),
            Row("Paste the key", "Press Enter. It is encrypted for your Windows account and never leaves this PC except to reach Google.", Secret("gemini", async () => { Say?.Invoke("Checking the key."); await Use("gemini"); await Go("Start"); Say?.Invoke("The key works. Try me: press Ctrl+Alt+V and say hello."); })),
            Row("Or another way", "ChatGPT, Claude, OpenRouter, Groq, or a server of your own.", Do("Choose another AI", () => Go("AI"))), Row("Or without the internet", "Needs a strong NVIDIA graphics card and a large download.", Do("Run it on this PC", () => Go("Offline"))));
        if (ready && !voice) Put(Row("Voice input & replies", "Replies use Edge TTS automatically. For voice commands (“Hey Jarvis”), download Offline Hearing in Offline settings, or add a free Gemini / Groq key.", Side(Do("Offline Hearing", () => Go("Offline")), Do("Voice settings", () => Go("Voice")))));
        Put(Head("2.  About you")); You_(true);
        Put(Head("3.  How to call me"), Keys("Ctrl+Alt+V", "Talk to me. Press it again to stop."), Keys("Ctrl+Alt+Space", "Type to me. If another program uses that key, it is Ctrl+Alt+I."), Keys("Ctrl+Alt+H", "Open or close the cockpit."), Keys("Ctrl+Alt+X", "Close everything and stop speaking."), Keys("Ctrl+Alt+Y  or  N", "Say yes or no when I ask for permission."), Keys("Ctrl+Alt+End", "Emergency stop, until you type “resume”."));
        Put(Row("Call me by name", "The microphone then stays open on this PC, waiting for “Jarvis” / “Hey Jarvis”.", Switch("Call me by name", On("voice.wake"), Keep("voice.wake"))), Row("Start with Windows", null, Switch("Start with Windows", Startup.On, v => { Startup.Set(v == "true"); Say?.Invoke("Saved."); return Task.CompletedTask; })));
        Put(Text("Everything here can be changed later from the Dock Settings button, Start Menu → JARVIS Settings, or by saying/typing “settings”.", 15, Mist).Gap(t: 24), Do("Done", () => { Close(); return Task.CompletedTask; }, size: 19).Gap(t: 10, b: 30));
    }
    static FrameworkElement Keys(string key, string what) => Row(key, null, Text(what, 15, Mist));

    void You_(bool brief)
    {
        Put(Row("Call you", "How I address you.", Field("Call you", V("address", "sir"), Keep("address"), 160)), Row("What you do", "One sentence, such as “a photographer who runs a small shop”. I use it to give better answers. It goes to the AI you choose.", Field("What you do", V("about", ""), Keep("about"), 340)), Row("Your city", "For the weather.", Field("Your city", V("city", ""), Keep("city"), 200)));
        if (brief) return;
        Put(Row("A little humour", "At most once a day, and never about something serious.", Switch("A little humour", V("humour", "true") == "true", Keep("humour"))), Row("Favourite YouTube channel", "For “play the latest video from my favourite channel”.", Field("Favourite channel", V("youtube.favorite", ""), Keep("youtube.favorite"), 260)));
        Put(Head("Where your files are"), Row("Folders I may search", "Separated by semicolons. Empty means Desktop, Documents, Downloads and your media folders.", Field("Folders I may search", V("files.folders", ""), Keep("files.folders"), 340)), Row("Recording folders", "Separated by semicolons. Empty means Videos.", Field("Recording folders", V("recordings.folders", ""), Keep("recordings.folders"), 340)));
    }
    Task You() { You_(false); return Task.CompletedTask; }

    // ------------------------------------------------------------------ the AI

    /// <summary>Checks the key, takes the suggested model if none was chosen, and switches this service on.</summary>
    async Task Use(string id)
    {
        var r = await Call("ai.models", new { id }); if (V("cloud.model." + id, "").Length == 0) { var best = r.Str("suggested") ?? throw new InvalidOperationException("The key works, but no suitable model is offered. Type a model name yourself."); await Call("settings.set", new { key = "cloud.model." + id, value = best }); }
        await Call("settings.set", new { key = "cloud.provider", value = id }); await Call("settings.set", new { key = "mind.cloud", value = "true" });
    }

    async Task Ai()
    {
        var ai = await Call("ai"); var on = ai.Bool("on") == true; var local = ai.Bool("local") == true; var chosen = ai.Str("chosen");
        Put(Row("Thinking right now with", on && local ? "Both are set up. If the first can't answer, the other one does." : null, Text(ai.Bool("ready") != true ? "Nothing yet" : on && ai.GetProperty("providers").EnumerateArray().Any(p => p.Str("id") == chosen && p.Bool("ready") == true) && (!local || V("mind.prefer", "local") == "cloud") ? ai.GetProperty("providers").EnumerateArray().First(p => p.Str("id") == chosen).Str("name")! : local ? "This PC" : "Nothing yet", 16, ai.Bool("ready") == true ? Good : Amber)));
        if (local) Put(Row("Ask first", null, Pick("Ask first", [("local", "This PC"), ("cloud", "Online AI")], V("mind.prefer", "local"), Keep("mind.prefer"))));
        Put(Row("Use an online AI", "Your questions then go to the service below, under your own key.", Switch("Use an online AI", on, async v => { await Keep("mind.cloud")(v); await Go("AI"); })));
        Put(Head("Service"));
        foreach (var p in ai.GetProperty("providers").EnumerateArray())
        {
            var id = p.Str("id")!; var name = p.Str("name")!; var mine = id == chosen; var key = p.Bool("key") == true; var open = _open == id || _open == null && mine;
            Put(Row(name, p.Str("cost"), Side(Text(mine && on && p.Bool("ready") == true ? "In use" : key ? "Key saved" : "", 16, mine && on ? Good : Mist), Do(open ? "Close" : "Set up", async () => { _open = open ? "" : id; await Go("AI"); })), mine ? Ice : null)); if (!open) continue;
            var inside = new StackPanel { Margin = new(28, 0, 0, 14) }; Put(inside); void In(params UIElement[] e) { foreach (var x in e) inside.Children.Add(x); }
            if (id == "custom") In(Row("Address", "For Ollama: http://localhost:11434/v1   For LM Studio: http://localhost:1234/v1", Field("Address", V("cloud.url", ""), Keep("cloud.url"), 320)));
            In(Row(id == "custom" ? "Key, if it needs one" : "Key", key ? "A key is saved. Paste a new one to replace it. Press Enter." : "Paste it and press Enter. It is encrypted for your Windows account and never shown again.", p.Str("keyPage") is { Length: > 0 } page ? Side(Secret(p.Str("id") == "gemini" ? "gemini" : "ai." + id, async () => { Say?.Invoke("Checking the key."); await Use(id); _open = id; await Go("AI"); Say?.Invoke("The key works, and this service is in use."); }), Link("Get a key", page)) : Secret("ai." + id, () => Go("AI"))));
            var list = new StackPanel(); In(Row("Model", "Press “Show models” to pick from what your key offers.", Side(Field("Model", p.Str("model") ?? "", Keep("cloud.model." + id), 260), Do("Show models", async () => { Say?.Invoke("Asking for the list."); var r = await Call("ai.models", new { id }); Say?.Invoke("The key works."); Offer(list, r.GetProperty("models").EnumerateArray().Select(m => (m.ToString(), m.ToString())).ToArray(), p.Str("model"), async v => { await Keep("cloud.model." + id)(v); _open = id; await Go("AI"); Say?.Invoke("Saved."); }); }))), list);
            var acts = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(0, 12, 0, 0) }; if (!mine || !on) acts.Children.Add(Do("Use this one", async () => { Say?.Invoke("Checking."); await Use(id); _open = id; await Go("AI"); Say?.Invoke($"{name} is in use."); }).Gap(r: 26));
            acts.Children.Add(Do("Test it", async () => { Say?.Invoke("Asking it one question."); var r = await Call("ai.try", new { id }); Say?.Invoke(r.Bool("tools") == true ? $"{r.Str("model")} answered in {r.Num("ms") / 1000:0.0} seconds and can use my tools." : $"{r.Str("model")} answers, but it didn't use a tool when asked. It can talk, but not do things. Choose another model."); }).Gap(r: 26));
            if (key) acts.Children.Add(Do("Remove the key", async () => { await Call("secret.set", new { name = id == "gemini" ? "gemini" : "ai." + id, value = "" }); _open = id; await Go("AI"); Say?.Invoke("Removed."); }, Mist)); In(acts);
        }
        Put(Head("Privacy and limits"), Row("Let the online AI see private things", "Off: mail, memory and earlier chats are kept from it, so it can't help with those. On: they are sent to the service when a question needs them. A server on this PC may always see them.", Switch("Let the online AI see private things", On("cloud.private"), Keep("cloud.private"))), Row("Most requests in a day", "I stop asking the online AI after this many. One question can take several requests.", Field("Most requests in a day", V("cloud.day", "200"), Keep("cloud.day"), 80)));
    }
    string? _open;

    // ------------------------------------------------------------------ what runs on this PC

    async Task Offline()
    {
        var r = await Call("parts"); var gpu = r.TryGetProperty("gpu", out var g) && g.ValueKind == JsonValueKind.Object ? g : default; var gb = gpu.Num("gb") ?? 0;
        Put(Text("These pieces let me work without the internet, and keep everything on this PC. Each is optional. They come from their publishers, and I check every file before using it.", 15, Mist));
        Put(Row("Graphics card", gb == 0 ? "No NVIDIA card was found, so only the offline voice will work here. Use an online AI instead." : null, Text(gb == 0 ? "None" : $"{gpu.Str("name")}, {gb:0} GB", 16, Mist)), Row("Folder", $"{r.Str("folder")}\n{Gb(r.Num("free") ?? 0)} free on that drive. Files that are already downloaded aren't moved.", Do("Change", async () => { var d = new Microsoft.Win32.OpenFolderDialog { Title = "Where should the large files go?" }; if (d.ShowDialog(this) != true) return; await Call("parts.folder", new { folder = d.FolderName }); await Go("Offline"); }))); if (r.Bool("runtime") == false) Put(Row("Microsoft Visual C++ runtime", "The offline AI and offline hearing need this free part of Windows, and it isn't on this PC. The voice works without it.", Do("Get it from Microsoft", () => { Web("https://aka.ms/vs/17/release/vc_redist.x64.exe"); return Task.CompletedTask; }))); Put(Head("Pieces"));
        var rows = new Dictionary<string, (StackPanel Right, TextBlock Note)>();
        foreach (var p in r.GetProperty("parts").EnumerateArray()) { var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right }; var note = Text("", 14.5, Mist); Put(Row(p.Str("name")!, $"{p.Str("what")} {p.Str("needs")}".Trim(), right), note); rows[p.Str("id")!] = (right, note); }
        void Fill(JsonElement now)
        {
            var busy = now.Bool("busy") == true;
            foreach (var p in now.GetProperty("parts").EnumerateArray())
            {
                var id = p.Str("id")!; var (right, note) = rows[id]; var have = p.Bool("installed") == true; var mine = p.Bool("busy") == true; var state = $"{have}{mine}{busy}"; var total = p.Num("total") ?? 0;
                note.Text = mine ? $"{p.Str("doing")}, {Gb(p.Num("got") ?? 0)} of {Gb(total)}" : p.Str("failed") ?? ""; note.Foreground = mine ? Signal : Amber; note.Visibility = note.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed; if ((string?)right.Tag == state) continue; right.Tag = state; right.Children.Clear();
                if (mine) right.Children.Add(Do("Stop", async () => await Call("parts.stop"), Mist));
                else if (have) { right.Children.Add(Text("Installed", 16, Good)); if (!busy) right.Children.Add(Do("Remove", async () => { if (_sure != id) { _sure = id; Say?.Invoke("Press Remove again to delete its files from this PC."); return; } _sure = null; Fill(await Call("parts.remove", new { id })); Say?.Invoke("Removed."); }, Mist).Gap(20)); }
                else if (!busy) right.Children.Add(Do($"Download {Gb(p.Num("left") ?? 0)}", async () => { var need = p.Num("gpuGb") ?? 0; if (gb + .6 < need && _sure != id) { _sure = id; Say?.Invoke($"This wants a card with {need:0} GB, and {(gb == 0 ? "none was found" : $"yours has {gb:0}")}. It probably won't work. Press again to download anyway."); return; } _sure = null; await Call("parts.get", new { id }); Fill(await Call("parts")); }));
            }
        }
        Fill(r); var turn = _turn; var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) }; t.Tick += async (_, _) => { if (turn != _turn || !IsLoaded) { t.Stop(); return; } try { Fill(await Call("parts")); } catch (Exception e) when (e is IOException or InvalidOperationException or TimeoutException) { t.Stop(); } }; t.Start();
        Put(Head("How it uses this PC"), Row("Use the offline AI", "Off leaves its files in place.", Switch("Use the offline AI", V("mind.local", "true") == "true", Keep("mind.local"))), Row("Size to use", "If more than one is installed.", Pick("Size to use", [("small", "Small"), ("medium", "Medium"), ("large", "Large")], V("mind.size", "large"), Keep("mind.size"))), Row("A model file of your own", "The full path of a .gguf file. Empty uses the choice above.", Field("A model file of your own", V("mind.path", ""), Keep("mind.path"), 340)));
        Put(Row("Use of this PC", "Eco returns the graphics card quickly. Performance keeps the model loaded. Games and recordings always get the graphics card back.", Pick("Use of this PC", [("eco", "Eco"), ("balanced", "Balanced"), ("performance", "Performance")], V("profile", "balanced"), Keep("profile"))), Row("Free the graphics card after", "Minutes without use. Empty follows the choice above.", Field("Free the graphics card after", V("mind.release", ""), Keep("mind.release"), 60)), Row("Pause the offline AI while rendering", null, Switch("Pause the offline AI while rendering", On("yield.render"), Keep("yield.render"))));
    }
    string? _sure;

    Task About()
    {
        Put(Row("JARVIS", "A personal assistant for Windows. Free and open source under the MIT licence.", Text(typeof(Window_).Assembly.GetName().Version!.ToString(3), 16, Mist)), Row("Your data", "Memory, tasks, keys and logs. It stays on this PC.", Do("Open the folder", () => { Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { Paths.Data }, UseShellExecute = false })?.Dispose(); return Task.CompletedTask; })), Row("Connecting accounts", "Google, GitHub, your phone.", Do("Open the guide", () => { Guide("INTEGRATIONS.md"); return Task.CompletedTask; })), Row("Security", "What I may do, and what leaves this PC.", Do("Open the guide", () => { Guide("SECURITY.md"); return Task.CompletedTask; })), Row("Licences", "The other people's work I'm built on.", Do("Open the list", () => { Guide("THIRD_PARTY_LICENSES.md"); return Task.CompletedTask; })));
        Put(Text("This is a fan-named project. It is not connected with, or approved by, the makers of any anime, film or game.", 15, Mist).Gap(t: 24)); return Task.CompletedTask;
    }
}
