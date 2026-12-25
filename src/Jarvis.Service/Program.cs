using System.Text.Json;
using Jarvis.Core;
using Jarvis.Core.Guardian;
using Jarvis.Core.Mind;
using Jarvis.Core.Planning;
using Jarvis.Core.Store;
using Jarvis.Core.Wire;
using Jarvis.Hands;

namespace Jarvis.Service;

public static class Program
{
    public static async Task<int> Main()
    {
        using var one = new Mutex(true, @"Local\JarvisCore-" + Peer.Name, out var mine); if (!mine) return 0;
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Info("FATAL " + e.ExceptionObject); TaskScheduler.UnobservedTaskException += (_, e) => { Log.Error("background", e.Exception); e.SetObserved(); };
        // Only the owner's own JARVIS may touch the PC's power. A trial copy runs on borrowed data or another pipe.
        Jarvis.Hands.HandsService.InputArmed = true; Jarvis.Hands.HandsService.PowerArmed = Environment.GetEnvironmentVariable("JARVIS_DATA") == null && Environment.GetEnvironmentVariable("JARVIS_PIPE") == null;
        try { var k = new Kernel(Paths.Data); if (Environment.GetEnvironmentVariable("JARVIS_NO_VOICE") == null) { var v = new Voice.Conversation(k); k.Voice = v; v.Arm(); } using var host = new Host(k); await host.Run(); return 0; } catch (Exception e) { Log.Error("start", e); return 1; }
    }
}

/// <summary>Answers the overlay and the tools, and runs the quiet background loops.</summary>
public sealed class Host : IDisposable
{
    readonly Kernel k; readonly TaskCompletionSource _quit = new(); readonly CancellationTokenSource _stop = new(); Hotkeys? _keys; bool _hidden, _greeted; DateTimeOffset _left;
    public Kernel Kernel => k;

    public Host(Kernel kernel)
    {
        k = kernel; k.Local.Suspend(null);
        if (k.Settings.Get("autonomy") == null) k.Settings.Set("autonomy", "autonomous", Origin.Owner);
        if (k.Settings.Get("voice.wake") == null) k.Settings.Set("voice.wake", "true", Origin.Owner);
        if (k.Settings.Get("voice.stay") == null) k.Settings.Set("voice.stay", "true", Origin.Owner);
        if (k.Settings.Get("migrated.voice.101") == null) { k.Settings.Set("voice.provider", "edge", Origin.Owner); k.Settings.Set("migrated.voice.101", "1", Origin.Owner); }
        k.On("hello", Hello); k.On("awake", _ => { Greet(); return Done; });
        k.On("ask", async a => await k.Assistant.Ask(a.Str("text") ?? throw new ArgumentException("Say what you need."), a.Str("via") ?? "typed", a.Bool("speak") != false));
        k.On("listen", async _ => { if (k.Voice == null) { k.Show(new("notice", [new Notice("Voice isn't running. Type with Ctrl+Alt+Space, or Ctrl+Alt+I if that one is taken.", "quiet")], null, 5)); return null; } await k.Voice.Listen(); return null; });
        k.On("dismissed", _ => { k.Voice?.Hush(); k.Keeper.Dismiss(); return Done; });
        k.On("approve", async a => Shown(await k.Assistant.Decide(a.Str("id")!, true))); k.On("decline", async a => Shown(await k.Assistant.Decide(a.Str("id")!, false)));
        k.On("panels", a => { k.Panels = (int)(a.Num("n") ?? -1); return Done; }); k.On("warm", _ => { k.Local.Warm(); return Done; }); k.On("continue", async _ => await k.Assistant.Ask("continue", "typed"));
        // The owner clicked a tab or a card in the explainer, or closed it.
        k.On("guide", a => { if (a.Bool("closed") == true) { k.Voice?.Pause(); k.Explainer.Closed(); } else if (k.Explainer.Now != null) { var at = ((int)(a.Num("tab") ?? 0), (int)(a.Num("card") ?? 0)); if (k.Voice != null) _ = k.Voice.Tour(at, "en"); else k.Explainer.Point(at.Item1, at.Item2); } return Done; });
        k.On("sharingan", a => { k.Assistant.Eye(a.Bool("on") != false); return Done; });
        k.On("stop", _ => { Emergency("a command"); return Done; }); k.On("resume", _ => { k.Guardian.Resume(Origin.Owner); return Done; });
        k.On("quit", a => { k.Pipe.Broadcast("quit"); _ = Task.Delay(250).ContinueWith(t => _quit.TrySetResult()); return Done; });
        k.On("brief", _ => { var p = k.Plan(); var b = k.Briefer.Start(p, k.Issues(p), null, null); k.Show(b.Scene); return Task.FromResult<object?>(b.Spoken); });

        // What the settings window may read and change. Changes are the owner's; models can't reach these.
        k.On("settings", _ => Task.FromResult<object?>(k.Settings.All()));
        k.On("settings.set", a => { var n = a.Str("key")!; k.Settings.Set(n, a.Str("value") ?? "", Origin.Owner); if (n == "eye") k.Pipe.Broadcast("eye", new { kind = a.Str("value") }); if (n.StartsWith("volume") || n == "mute") k.Pipe.Broadcast("volume", Volume()); k.Events.Publish("settings.changed", new { key = n }, Origin.Owner, "settings"); return Done; });
        k.On("status", _ => Task.FromResult<object?>(Status())); k.On("history", a => Task.FromResult<object?>(k.Guardian.History((int)(a.Num("limit") ?? 60)))); k.On("events", a => Task.FromResult<object?>(k.Events.Recent(a.Str("prefix") ?? "", (int)(a.Num("limit") ?? 50))));
        k.On("grants", _ => Task.FromResult<object?>(k.Guardian.Grants())); k.On("grants.set", a => { k.Guardian.SetGrant(a.Str("capability")!, a.Str("scope") ?? "*", a.Str("mode")!, Origin.Owner, a.Num("hours") is { } h ? TimeSpan.FromHours(h) : null); return Done; });
        k.On("capabilities", _ => Task.FromResult<object?>(Capabilities.All.Values)); k.On("usage", _ => Task.FromResult<object?>(k.Usage.Month()));
        k.On("memory", a => { var q = a.Str("query"); var f = string.IsNullOrWhiteSpace(q) ? k.Memory.Entities().SelectMany(e => k.Memory.About(e.Id).Select(x => (Entity: e, Fact: x))).Take(400).ToList() : k.Memory.Search(q, 60); return Task.FromResult<object?>(f.Select(x => new { x.Fact.Id, entity = x.Entity.Name, x.Entity.Kind, x.Fact.Key, x.Fact.Value, x.Fact.Certainty, x.Fact.Source, x.Fact.Updated }).ToList()); });
        k.On("memory.correct", a => { var f = k.Db.Query("SELECT entity,key FROM facts WHERE id=$id", new { id = a.Str("id") }, r => (r.Str("entity"), r.Str("key"))).First(); k.Memory.Correct(f.Item1, f.Item2, a.Str("value")!); return Done; });
        k.On("memory.forget", a => { k.Memory.Forget(a.Str("id")!, Origin.Owner); return Done; });
        k.On("settings.open", a => { var exe = Path.Combine(AppContext.BaseDirectory, "JarvisSettings.exe"); if (!File.Exists(exe)) throw new FileNotFoundException("The settings window isn't installed next to me."); var page = a.Str("page"); var psi = new System.Diagnostics.ProcessStartInfo(exe) { UseShellExecute = true }; if (!string.IsNullOrWhiteSpace(page)) psi.ArgumentList.Add(page); System.Diagnostics.Process.Start(psi)?.Dispose(); return Done; });
        k.On("secret.set", a => { var n = a.Str("name")!; if (n is not ("gemini" or "ai.nvidia" or "ai.openai" or "ai.anthropic" or "ai.openrouter" or "ai.groq" or "ai.custom" or "google.client" or "google.secret" or "github" or "cloud")) throw new ArgumentException("Unknown credential."); if (string.IsNullOrWhiteSpace(a.Str("value"))) k.Secrets.Remove(n); else k.Secrets.Set(n, a.Str("value")!.Trim()); k.Events.Publish("secret.changed", new { name = n }, Origin.Owner, "settings"); return Done; });
        k.On("secret.import", a => { var v = Environment.GetEnvironmentVariable(a.Str("variable")!, EnvironmentVariableTarget.User) ?? Environment.GetEnvironmentVariable(a.Str("variable")!); if (string.IsNullOrWhiteSpace(v)) throw new ArgumentException("That variable isn't set."); k.Secrets.Set(a.Str("name")!, v.Trim()); k.Events.Publish("secret.changed", new { name = a.Str("name") }, Origin.Owner, "settings"); return Done; });
        // Which AI thinks, and the pieces that work without the internet.
        k.On("ai", _ => Task.FromResult<object?>(new { chosen = k.Cloud.Chosen.Id, on = k.Settings.Flag("mind.cloud"), ready = k.Cortex.Available(), local = k.Local.Available, loaded = k.Local.Running, voice = k.Secrets.Has("gemini") && k.Settings.Get("voice.provider") == "gemini" ? "gemini" : k.Settings.Get("voice.provider", "edge"), providers = Provider.All.Select(p => new { p.Id, p.Name, p.KeyPage, p.Cost, key = k.Secrets.Has(p.Secret), model = k.Cloud.Model(p), ready = k.Cloud.Ready(p) }) }));
        k.On("voice.test", async _ => new { message = k.Voice is Voice.Conversation cv ? await cv.TestVoice(_stop.Token) : "Voice is disabled." });
        k.On("ai.models", async a => await k.Cloud.Models(a.Str("id") ?? "", _stop.Token)); k.On("ai.try", async a => await k.Cloud.Try(a.Str("id") ?? "", _stop.Token));
        k.On("parts", _ => Task.FromResult<object?>(k.Parts.Report())); k.On("parts.get", a => { _ = k.Parts.Get(a.Str("id") ?? ""); return Done; }); k.On("parts.stop", _ => { k.Parts.Stop(); return Done; });
        k.On("parts.remove", async a => { k.Local.Reload(); k.Voice?.Release(); await Task.Run(() => k.Parts.Remove(a.Str("id") ?? "")); return k.Parts.Report(); });
        k.On("parts.folder", a =>
        {
            var f = Path.GetFullPath(a.Str("folder") ?? throw new ArgumentException("Choose a folder.")); if (!Directory.Exists(f)) throw new ArgumentException("That folder doesn't exist."); if (Json.Element(k.Parts.Report()).Bool("busy") == true) throw new InvalidOperationException("Wait for the download to finish first.");
            k.Local.Reload(); k.Voice?.Release(); k.Settings.Set("models.folder", f, Origin.Owner); Paths.Models = f; return Task.FromResult<object?>(k.Parts.Report());
        });
        k.Parts.Finished += id => { if (id.StartsWith("mind.")) { k.Settings.Set("mind.size", id[5..], Origin.Owner); k.Local.Reload(); } if (id == "hearing" && k.Voice is Voice.Conversation cv) cv.Arm(); k.Show(new("notice", [new Notice(Parts.Standard.First(p => p.Id == id).Name + " is ready.")], null, 8)); };
        k.On("audio", async _ => await Jarvis.Voice.Devices.List());
        k.Connectors ??= new(k);
        k.On("connectors", _ => Task.FromResult<object?>(k.Connectors.Report())); k.On("connectors.sync", async _ => { await k.Connectors.SyncAll(true, _stop.Token); return k.Connectors.Report(); });
        k.On("google.signin", async _ => await k.Connectors.Google.SignIn(u => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(u) { UseShellExecute = true }), _stop.Token)); k.On("google.signout", async _ => { await k.Connectors.Google.SignOut(_stop.Token); return new { ok = true }; });
        k.On("chats.import", async a => { var f = a.Str("file")!; var (n, u, s) = await Task.Run(() => k.Chats.Import(f)); return new { added = n, updated = u, skipped = s }; }); k.On("chats", a => Task.FromResult<object?>(a.Str("query") is { Length: > 0 } q ? k.Chats.Search(q, 20).Select(x => new { x.Id, x.Source, x.Title, x.At, x.Piece }) : k.Chats.Counts())); k.On("chats.forget", a => Task.FromResult<object?>(new { ok = k.Chats.Forget(a.Str("id")!) }));
        k.On("agent.tools", _ => Task.FromResult<object?>(Tools.Agents(k).Select(t => new { name = t.Name, description = t.What, inputSchema = t.Parameters })));
        k.On("agent.call", async a => { var t = Tools.Agents(k).FirstOrDefault(x => x.Name == a.Str("name")) ?? throw new KeyNotFoundException("That isn't offered."); k.Events.Publish("agent.call", new { tool = t.Name }, Origin.Model, "mcp"); try { return new { text = await t.Run(a.GetProperty("args"), k.Guardian.Stop), failed = false }; } catch (Exception e) when (e is ArgumentException or KeyNotFoundException or InvalidOperationException) { return new { text = e.Message, failed = true }; } });
        k.On("workflows", _ => Task.FromResult<object?>(k.Workflows.All())); k.On("workflows.forget", a => Task.FromResult<object?>(new { ok = k.Workflows.Forget(a.Str("name")!) }));
        k.On("phone.pair", a => Task.FromResult<object?>(k.Connectors.Get<Phone>().Pair(a.Str("url") ?? ""))); k.On("phone.unpair", async _ => { await k.Connectors.Get<Phone>().Unpair(_stop.Token); return new { ok = true }; });
        k.On("cut.silence", async a => { var f = a.Str("file")!; return await k.Guardian.Run(new("media.process", new { file = f }, Origin.Owner, "command", "Remove silence"), $"Remove silence from a copy of {Path.GetFileName(f)}", c => Media.CutSilence(f, pause: a.Num("pause") ?? .7, c: c)); });
    }

    static Task<object?> Done => Task.FromResult<object?>(new { ok = true });
    Reply Shown(Reply r) { if (r.Scene != null) k.Show(r.Scene); else if (r.Text.Length > 0) k.Show(new("notice", [new Notice(r.Text)], null, 5)); return r; }
    object Volume() => new { @interface = k.Settings.Number("volume.interface", .7), startup = k.Settings.Number("volume.startup", .8), mute = k.Settings.Flag("mute") };

    public object Status() => new
    {
        started = k.Started, memoryMb = Environment.WorkingSet / 1048576, autonomy = k.Guardian.Mode, halted = k.Guardian.Halted, quiet = k.Attention.Mode(k.Presence).Mode, presence = k.Presence, localModel = new { k.Local.Available, k.Local.Running, k.Local.Suspended, loadMs = k.Local.LoadMs }, voice = k.Voice?.Status(),
        connectors = k.Db.Query<object>("SELECT * FROM connectors ORDER BY id", null, r => new { id = r.Str("id"), state = r.Str("state"), detail = r.StrN("detail"), synced = r.TimeN("synced") }), historyIntact = k.Guardian.VerifyLedger() == null, pending = k.Guardian.Pending(), keys = _keys?.Ready,
    };

    Task<object?> Hello(JsonElement a)
    {
        if (a.Str("role") == "shell") { Desk.Own.Add((uint)a.Num("pid")!); _hidden = false; if (k.Voice is Voice.Conversation cv && cv.State == Voice.Talk.Listening) _ = Task.Delay(200).ContinueWith(_ => { k.Mood("listening"); k.Pipe.Broadcast("mic", new { open = true }); }); }
        if (a.Str("role") == "shell") Setup(); var animate = k.Settings.Get("startup.sequence", "full"); var quiet = k.Attention.Mode(k.Presence).Mode is not (Quiet.None or Quiet.Break);
        var wake = a.Bool("first") == true && animate != "off" && !quiet && !_greeted; if (a.Bool("first") == true && !wake && a.Str("role") == "shell") _ = Task.Delay(900).ContinueWith(_ => Greet());
        return Task.FromResult<object?>(new { still = k.Settings.Flag("motion.reduced"), eye = k.Settings.Get("eye", "sharingan"), volume = new { @interface = k.Settings.Number("volume.interface", .7), startup = k.Settings.Number("volume.startup", .8) }, mute = k.Settings.Flag("mute"), wake, sharingan = k.Assistant.Mangekyo });
    }

    /// <summary>The first time, when nothing can think or speak yet, the settings window opens on its first page. Never again once it was shown.</summary>
    void Setup()
    {
        if (k.Settings.Flag("setup.shown") || k.Cortex.Available() || k.Secrets.Has("gemini") || Environment.GetEnvironmentVariable("JARVIS_NO_SETUP") != null) return; var exe = Path.Combine(AppContext.BaseDirectory, "JarvisSettings.exe"); if (!File.Exists(exe)) return;
        k.Settings.Set("setup.shown", "true", Origin.Owner); _ = Task.Delay(4500).ContinueWith(_ => { try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe, "Start") { UseShellExecute = true })?.Dispose(); } catch (Exception e) { Log.Error("setup", e); } });
    }

    /// <summary>The first thing shown after starting: the real state of the day, or an honest statement of what isn't working.</summary>
    void Greet()
    {
        if (_greeted) return; _greeted = true; if (k.Attention.Mode(k.Presence).Mode is not (Quiet.None or Quiet.Break)) return;
        // One briefing a day. A restart is not a new morning; the plan is one question away if it is wanted again.
        var today = "brief." + k.Clock.Now.LocalDateTime.ToString("yyyyMMdd"); if (Convert.ToInt32(k.Db.Scalar("SELECT COUNT(*) FROM spoken WHERE key=$today", new { today })) > 0) return;
        var p = k.Plan(); var b = k.Briefer.Start(p, k.Issues(p), null, null); k.Show(b.Scene); k.Attention.Said(today); if (k.Voice != null) _ = k.Voice.Say(b.Spoken, "en");
    }

    public void Emergency(string how) { k.Guardian.EmergencyStop(how); k.Assistant.Interrupt(); k.Pipe.Broadcast("clear"); k.Pipe.Broadcast("pointer.clear", new { now = true }); k.Pipe.Broadcast("sound", new { name = "dismiss" }); k.Show(new("notice", [new Notice("Everything is stopped. Say or type “resume” when you want me back.", "warn")], null, 12)); }

    public async Task Run(CancellationToken outside = default)
    {
        using var all = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token, outside); k.Pipe.Start(); if (Environment.GetEnvironmentVariable("JARVIS_NO_KEYS") == null) _keys = new Hotkeys((0x23, () => Emergency("Ctrl+Alt+End"))); Log.Info($"core ready, pid {Environment.ProcessId}, keys {_keys?.Ready}");
        _ = Every(TimeSpan.FromSeconds(4), Watch, all.Token); _ = Every(TimeSpan.FromSeconds(45), Think, all.Token); _ = Every(TimeSpan.FromHours(6), Care, all.Token); _ = Every(TimeSpan.FromSeconds(1), k.Reminders.Due, all.Token);
        _ = Every(TimeSpan.FromSeconds(60), () => k.Guardian.Halted || k.Attention.Mode(k.Presence).Mode is Quiet.Gaming or Quiet.Recording ? Task.CompletedTask : k.Connectors!.SyncAll(false, all.Token), all.Token);
        using var r = outside.Register(() => _quit.TrySetResult()); await _quit.Task; _stop.Cancel(); Log.Info("core stopped");
    }

    static async Task Every(TimeSpan t, Func<Task> f, CancellationToken c) { try { while (!c.IsCancellationRequested) { try { await f(); } catch (Exception e) when (e is not OperationCanceledException) { Log.Error("loop", e); } await Task.Delay(t, c); } } catch (OperationCanceledException) { } }

    string[] _words = []; DateTimeOffset _wordsAt;
    /// <summary>Notices the situation. Titles stay in memory and are not stored.</summary>
    Task Watch()
    {
        var now = k.Clock.Now; if (now - _wordsAt > TimeSpan.FromMinutes(5)) { _words = k.ProjectWords(); _wordsAt = now; }
        var p = k.Presence = k.Eyes.Look(_words, now); var mode = k.Attention.Mode(p).Mode; if (p.IdleSeconds > 600) _left = now;
        var heavy = mode is Quiet.Gaming or Quiet.Recording ? k.Attention.Mode(p).Why ?? "you asked for quiet" : p.RenderingNow && k.Settings.Flag("yield.render") ? "a render is running" : null;
        if (heavy != k.Local.Suspended) { k.Local.Suspend(heavy); k.Events.Publish("model.yielded", new { on = heavy != null, why = heavy }); }
        var hide = mode is Quiet.Recording or Quiet.Privacy; if (hide != _hidden) { _hidden = hide; k.Pipe.Broadcast("hide", new { on = hide }); }
        k.Local.Trim(TimeSpan.FromMinutes(Profile.Release(k.Settings))); return Task.CompletedTask;
    }

    /// <summary>Once in a while: is anything going wrong, is it time for something, is the owner drifting?</summary>
    async Task Think()
    {
        var p = k.Presence; if (p == null || k.Guardian.Halted) return; var now = k.Clock.Now; var r = Routine.From(k.Settings); var t = TimeOnly.FromDateTime(now.LocalDateTime); var day = now.LocalDateTime.ToString("yyyyMMdd"); var here = p.IdleSeconds < 90 && p.Now.AddSeconds(-p.IdleSeconds) > k.ActedAt.AddSeconds(1.5);
        var plan = k.Plan(); var issues = k.Issues(plan);
        if (here && t >= r.Start.AddMinutes(-12) && t < r.Start.AddMinutes(5)) k.Local.Warm(); // ready by the time work starts
        if (here && t >= r.Start.AddMinutes(-10) && t < r.Start) { var first = plan.On(now.LocalDateTime.Date).FirstOrDefault(); if (first != null) await k.Offer("prepare." + day, Severity.Attention, $"Work starts in {Phrase.Length((r.Start - t).TotalMinutes)}. First up: {first.Title}.", null, routine: true); }
        if (here && t >= r.Start && t < r.End) { var b = k.Briefer.Start(plan, issues, null, null); await k.Offer("brief." + day, Severity.Attention, b.Spoken, b.Scene, routine: true); }
        if (here && t >= r.End && t < r.End.AddHours(2)) { var done = k.Work.All(false).Where(x => x.Status == Core.Planning.Status.Done && x.Done?.LocalDateTime.Date == now.LocalDateTime.Date).ToList(); if (done.Count > 0 || plan.Outlooks.Count > 0) { var e = k.Briefer.Evening(plan, done); await k.Offer("evening." + day, Severity.Attention, e.Spoken, e.Scene, routine: true); } }
        if (!here) return;
        foreach (var i in issues.Where(i => i.Severity != Severity.Info).Take(2)) await k.Offer("issue." + i.Key, i.Severity, $"{i.What} {i.Why} {i.Recommend}", new("notice", [new Agenda([new(i.What, i.Critical is { } c && c > now ? "by " + Phrase.Day(c, now) : null, i.Recommend, i.Severity == Severity.Urgent ? "warn" : "normal")])], null, 14));
        if (k.Workflows.Habit() is { } habit) await k.Offer("habit." + string.Join("|", habit), Severity.Info, $"You often {Phrase.List(habit)} together. Say “when I say”, a phrase, and those steps, and I'll do them in one go.", null, again: TimeSpan.FromDays(30));
        if (now > k.TalkingUntil && k.Keeper.Consider(p, plan) is { } v) await Discipline(v);
    }

    async Task Discipline(Intervention v)
    {
        var text = k.Briefer.Nudge(v); k.Events.Publish("discipline." + v.Push.ToString().ToLowerInvariant(), new { task = v.Task.Task.Title, v.Why }); k.Attention.Said(v.Key); k.Sound("reveal");
        k.Show(new("notice", [new Notice(text), new Notice("Ctrl+Alt+X dismisses this for half an hour.", "quiet")], null, 16)); if (k.Voice != null) await k.Voice.Say(text, "en");
        if (v.Push != Push.Enforce) return;
        // Enforcement only does what the owner authorised in advance, never closes anything, and can be undone.
        await Task.Delay(8000); if (k.Keeper.Consider(k.Presence!, k.Plan()) == null && k.Presence!.Activity.Kind != Doing.Entertainment) return;
        var w = Desk.Front(); await k.Assistant.Act("media.pause", new { app = w == null ? "" : Desk.Name(w) }, "Pause playback", "discipline protocol", c => HandsService.Media(false, c), "en", Origin.System, undo: () => HandsService.Media(true));
        if (w != null) await k.Assistant.Act("window.manage", new { app = Desk.Name(w) }, "Minimise " + Desk.Name(w), "discipline protocol", _ => { Desk.Minimize(w.Handle); return Task.FromResult(new Outcome(true, "Minimised.", true)); }, "en", Origin.System, undo: () => { Desk.Restore(w.Handle); return Task.FromResult(new Outcome(true, "")); });
    }

    /// <summary>Housekeeping: a restorable daily backup and a bounded log.</summary>
    Task Care()
    {
        var dir = Paths.In("backups"); Directory.CreateDirectory(dir); var f = Path.Combine(dir, $"itachi-{k.Clock.Now.LocalDateTime:yyyy-MM-dd}.db"); if (!File.Exists(f)) k.Db.BackupTo(f);
        foreach (var old in new DirectoryInfo(dir).GetFiles("itachi-*.db").OrderByDescending(x => x.Name).Skip(7)) old.Delete(); k.Events.Prune(TimeSpan.FromDays(14), TimeSpan.FromDays(90)); return Task.CompletedTask;
    }

    public void Dispose() { _stop.Cancel(); _keys?.Dispose(); (k.Voice as IDisposable)?.Dispose(); k.Dispose(); }
}
