using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Pipes;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Jarvis.Core;
using Jarvis.Core.Mind;
using Jarvis.Core.Wire;
using Jarvis.Shell;
using Jarvis.Shell.Interop;
using Jarvis.Shell.Render;

namespace Jarvis.Spatial;

/// <summary>
/// The V2 prototype. The window thread only answers Windows; everything visible belongs to the render thread. They talk
/// through two queues, so neither can stall the other.
/// </summary>
public sealed partial class App : IDisposable
{
    [DllImport("user32")] static extern nint SetCapture(nint h);
    [DllImport("user32")] static extern bool ReleaseCapture();
    [DllImport("user32")] static extern bool SystemParametersInfoW(uint a, uint p, ref RECT r, uint f);

    readonly Gpu _gpu = new(); readonly OverlayWindow _hub, _canvas; readonly ConcurrentQueue<Action> _ui = new(), _draw = new(); readonly AutoResetEvent _wake = new(false);
    readonly Thread _thread; readonly PipeClient _core = new(); volatile bool _stop; readonly RECT _work; readonly int _w, _h; readonly bool _live; volatile bool _unseen, _rest;
    long _uiBeat = Stopwatch.GetTimestamp(), _drawBeat = Stopwatch.GetTimestamp(); readonly Dictionary<string, OverlayWindow> _touch = [];

    // ---- everything below belongs to the render thread ----
    Engine _e = null!; Words _t = null!; Score _s = null!; Oculus _eye = null!;
    readonly List<Panel> _panels = []; readonly Dictionary<string, Vector2> _kept = []; readonly List<double> _frames = [];
    bool _still, _hidden, _mic, _wakeOn, _online, _greeted, _levelDemo, _preview; double _now, _demoAt, _speakTill, _exitAt, _askBy; int _demoSteps;
    string _heard = "", _said = "", _step = ""; float _capAge, _capTill, _levelTo, _histT; Spring _cap = new(0, 9, 1), _micDot = new(0, 9, 1);
    Scene? _waiting; (float, float, float, float)[] _rects = []; string[] _rectIds = [];

    public App(string[] args)
    {
        var s = Screen.Primary; _w = s.W; _h = s.H; _work = new RECT { Right = _w, Bottom = _h }; SystemParametersInfoW(0x30, 0, ref _work, 0);
        _live = !args.Contains("--alone"); _still = !Native.SystemParametersInfo(0x1042, 0, out var anim, 0) || anim == 0;
        _hub = new(_gpu, "JARVIS hub", -10, -10, 1, 1, true) { OnMessage = Hub }; _canvas = new(_gpu, "JARVIS", s.X, s.Y, _w, _h, true);
        using var ready = new ManualResetEventSlim();
        _thread = new Thread(() =>
        {
            try
            {
                _e = new(_w, _h); _t = new(_e, Path.Combine(Assets.Root, "fonts")); _s = new() { Muted = args.Contains("--mute") }; _eye = new(_e) { Still = _still }; _eye.Reached += Reached; _pit = new(_e, _t);
                Home(true); Load(); ready.Set(); Loop();
            }
            catch (Exception e) { Log.Error("render thread", e); ready.Set(); Native.PostMessage(_hub.Handle, Native.WM_APP + 1, 0, 0); }
        }) { IsBackground = true, Name = "render", Priority = ThreadPriority.AboveNormal };
        _thread.Start(); ready.Wait(); if (_eye == null) throw new InvalidOperationException("The graphics device could not be started.");
        _e.Attach(_gpu, _canvas.Root); _unseen = args.Contains("--unseen"); _rest = args.Contains("--rest"); if (!_unseen) _canvas.Show(); Native.SetTimer(_hub.Handle, 1, 1000, 0);
        if (!_unseen) foreach (var (id, vk, name) in Keys) Log.Info($"Ctrl+Alt+{name} {(Native.RegisterHotKey(_hub.Handle, id, 0x4003, vk) ? "registered" : "is taken by another application")}");
        if (!_unseen) TypeHotkey();
        _core.Connected += on => Draw(() => { _online = on; if (on) _ = Hello(); else { _mic = false; _eye.Set(State.Ambient); _held = false; _eye.Relax(); Home(); } });
        _core.Event += (n, d) => { var c = d.ValueKind == JsonValueKind.Undefined ? d : d.Clone(); Draw(() => Event(n, c)); };
        _ = Task.Run(Commands); _ = Task.Run(Senses); if (_live) _ = _core.Stay(StartCore);
        Draw(() => { if (args.Contains("--quiet-start")) { _greeted = true; _eye.Boot(null); _eye.Skip(); } else Boot(); });
    }

    static readonly (int Id, uint Vk, string Name)[] Keys = [(1, 'V', "V"), (2, 'X', "X"), (3, 'P', "P"), (4, 'Y', "Y"), (5, 'N', "N"), (6, 'H', "H")];
    void TypeHotkey() { if (Native.RegisterHotKey(_hub.Handle, 7, 0x4003, 0x20)) Log.Info("Ctrl+Alt+Space registered"); else if (Native.RegisterHotKey(_hub.Handle, 8, 0x4003, 'I')) { Draw(() => _typeKey = "Ctrl+Alt+I"); Log.Info("Ctrl+Alt+Space is taken by another application, so typing is on Ctrl+Alt+I"); } else { Draw(() => _typeKey = "Type"); Log.Info("no key is free for typing"); } }
    void Ui(Action a) { _ui.Enqueue(a); Native.PostMessage(_hub.Handle, Native.WM_APP, 0, 0); }
    void Draw(Action a) { _draw.Enqueue(a); _wake.Set(); }

    static string Place => Path.Combine(Paths.Data, "spatial.json");
    void Load() { try { if (File.Exists(Place)) foreach (var p in JsonDocument.Parse(File.ReadAllText(Place)).RootElement.EnumerateObject()) _kept[p.Name] = new(p.Value[0].GetSingle(), p.Value[1].GetSingle()); } catch (Exception e) { Log.Error("positions", e); } }
    Task _disk = Task.CompletedTask;
    /// <summary>Anything that touches a drive goes through here, in order, so a drive that stalls never stops the picture.</summary>
    void Disk(string what, Action a) => _disk = _disk.ContinueWith(_ => { try { a(); } catch (Exception e) { Log.Error(what, e); } }, TaskScheduler.Default);
    void Save() { var s = JsonSerializer.Serialize(_kept.ToDictionary(k => k.Key, k => new[] { k.Value.X, k.Value.Y })); Disk("positions", () => { Directory.CreateDirectory(Paths.Data); File.WriteAllText(Place, s); }); }

    static void StartCore()
    {
        var exe = Path.Combine(AppContext.BaseDirectory, "JarvisCore.exe"); if (!File.Exists(exe)) exe = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "app", "JarvisCore.exe")); if (!File.Exists(exe) || Environment.GetEnvironmentVariable("JARVIS_NO_SPAWN") != null) return;
        try { Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(exe) }); Log.Info("started the core"); } catch (Exception e) { Log.Error("start core", e); }
    }

    async Task Hello()
    {
        try
        {
            var r = await _core.Call("hello", new { role = "shell", pid = Environment.ProcessId, first = false, windows = new[] { (long)_canvas.Handle } }); var set = await _core.Call("settings");
            Draw(() => { if (r.Bool("mute") == true) _s.Muted = true; _wakeOn = Flag(set, "voice.wake"); _e.Original = r.Str("eye") == "original"; if (r.Bool("sharingan") == true && !_held) { _held = true; _heldAt = _now - 60; _eye.Deepen(null); Home(); } _told = -2; TellPanels(); _ = Links(); Log.Info($"core connected, wake word {(_wakeOn ? "on" : "off")}"); });
        }
        catch (Exception e) { Log.Error("hello", e); }
    }
    static bool Flag(JsonElement s, string key)
    {
        if (s.ValueKind == JsonValueKind.Object) return s.TryGetProperty(key, out var v) && v.ToString().ToLowerInvariant() is "true" or "1" or "on";
        if (s.ValueKind == JsonValueKind.Array) foreach (var x in s.EnumerateArray()) if (x.Str("key") == key) return x.Str("value") is "true" or "1" or "on";
        return false;
    }
    async Task Send(string m, object? a = null) { try { await _core.Call(m, a); } catch (Exception e) { Log.Error(m, e); } }

    // ---- the same actions as the buttons, for tests and shortcuts, from this Windows account only ----
    static readonly string Control = (Environment.GetEnvironmentVariable("JARVIS_SPATIAL") ?? "JarvisSpatial") + "-control";
    async Task Commands()
    {
        while (!_stop)
            try
            {
                using var p = new NamedPipeServerStream(Control, PipeDirection.InOut, 4, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly); await p.WaitForConnectionAsync();
                using var r = new StreamReader(p, leaveOpen: true); using var w = new StreamWriter(p, leaveOpen: true) { AutoFlush = true };
                while (await r.ReadLineAsync() is { } l)
                {
                    var done = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
                    Draw(() => { try { done.SetResult(l == "report" ? Report() : Act("command", l)); } catch (Exception e) { done.SetResult(e.Message); } }); await w.WriteLineAsync(await done.Task);
                }
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException) { }
    }
    static int Tell(string[] lines)
    {
        using var p = new NamedPipeClientStream(".", Control, PipeDirection.InOut, PipeOptions.CurrentUserOnly); p.Connect(1500);
        using var r = new StreamReader(p, leaveOpen: true); using var w = new StreamWriter(p, leaveOpen: true) { AutoFlush = true };
        foreach (var l in lines) { w.WriteLine(l); Console.WriteLine(r.ReadLine()); } return 0;
    }

    async Task Senses()
    {
        var v = new Vitals(); int n = 0;
        while (!_stop)
        {
            await Task.Delay(450); n++; var rects = _rects; var ids = _rectIds;
            try
            {
                if (!_unseen && rects.Length > 0 && rects.Length == ids.Length) { var l = Backdrop.Read(rects, _w, _h); Draw(() => { for (int i = 0; i < ids.Length; i++) if (Of(ids[i]) is { } p) p.Luma = Mo.Sat((l[i] - .18f) / .55f); }); }
                if (_hud && n % 2 == 0)
                {
                    v.Fill(_read); if (!_unseen) { var l = Backdrop.Read([(60, 60, _w - 120, _work.Bottom - 120)], _w, _h)[0]; Draw(() => { if (!_pit.Dim) _pit.Luma = Mo.Sat((l - .18f) / .55f); }); } else Draw(() => { });
                }
                else if (n % 3 == 0 && ids.Contains("system")) { var x = v.Read(); Draw(() => { if (Of("system") is Instrument p) { p.Cpu.To = x.Cpu; p.Ram.To = x.Ram; p.Gpu.To = x.Gpu; p.Heat = x.Heat; } }); }
            }
            catch (Exception e) { Log.Error("senses", e); }
        }
    }

    // ---- the loop ----
    void Loop()
    {
        var last = Stopwatch.GetTimestamp(); bool slept = true;
        while (!_stop)
        {
            Volatile.Write(ref _drawBeat, Stopwatch.GetTimestamp()); while (_draw.TryDequeue(out var a)) { try { a(); } catch (Exception e) { Log.Error("event", e); } }
            var t = Stopwatch.GetTimestamp(); var gap = (t - last) / (double)Stopwatch.Frequency; last = t; if (!slept && _frames.Count < 60000) _frames.Add(gap * 1000);
            var dt = slept ? .010f : (float)Math.Min(gap, .05); _now += slept ? gap : dt; // timers follow real time across a rest; motion does not jump
            var moving = Step(dt);
            if (_hidden) { _e.Begin(); _e.End(1); slept = true; _wake.WaitOne(1000); continue; }
            Picture(); _e.End(1);
            // Nothing is redrawn while nothing changes; the last picture simply stays.
            if (!moving && _draw.IsEmpty) { slept = true; _wake.WaitOne(_askBy > 0 || _panels.Any(p => p.Until < double.MaxValue) || _capTill > 0 ? 250 : 5000); } else slept = false;
        }
    }

    bool Step(float dt)
    {
        _e.Time = (float)(_now % 1000); var m = _eye.Step(dt);
        if (_eye.State is State.Listening or State.Speaking)
        {
            if (_levelDemo) _levelTo = (float)Math.Max(0, .42 + .40 * Math.Sin(_now * 9.1) * Math.Sin(_now * 2.3 + 1) + .22 * Math.Sin(_now * 23)) * (Math.Sin(_now * 1.7) > -.75 ? 1 : .05f); else _levelTo *= MathF.Exp(-dt * 5);
            _eye.Level += (_levelTo - _eye.Level) * Math.Min(1, dt * 22); _histT += dt; while (_histT > .022f) { _histT -= .022f; Array.Copy(_e.Levels, 0, _e.Levels, 1, 95); _e.Levels[0] = _eye.Level; } m = true;
        }
        else if (_eye.Level > 0) { _eye.Level = 0; Array.Clear(_e.Levels); }
        for (int i = _panels.Count - 1; i >= 0; i--)
        {
            var p = _panels[i]; m |= p.Step(dt); if (_now > p.Until && !p.Hover && !p.Held && !p.Kept && p.Leaving < 0) { p.Dismiss(); m = true; }
            if (p.Gone) { _panels.RemoveAt(i); Untouch(p.Id); Rects(); Home(); m = true; }
        }
        _bar.Step(dt); m |= !_bar.Still; StepHud(dt); m |= !_pit.In.Still; if (!_unseen && _gaze == null && (_eye.Hud || _eye.State != State.Ambient || _eye.Deep && !_eye.Parked) && Native.GetCursorPos(out var cur)) _eye.Look((cur.X - _eye.X.V) / 620f, (cur.Y - _eye.Y.V) / 420f);
        _cap.Step(dt); _micDot.To = _mic ? 1 : 0; _micDot.Step(dt); _capAge += dt; m |= !_cap.Still || !_micDot.Still || _cap.To > 0 && _capAge < 1.2f;
        if (_capTill > 0 && _now > _capTill) { _capTill = 0; _cap.To = 0; Home(); m = true; }
        if (_speakTill > 0 && _now > _speakTill) { _speakTill = 0; _levelDemo = false; _eye.Set(State.Ambient); _cap.To = 0; Home(); m = true; }
        if (_askBy > 0 && (_online || _now > _askBy)) { _askBy = 0; m = true; if (_online) Demo("today"); else { _said = "The core didn't start, so nothing here is live."; _step = ""; _cap.To = 1; _capAge = 0; _capTill = (float)_now + 10; _s.Play("warning"); Home(); } }
        if (_exitAt > 0) { m = true; if (_now > _exitAt) { _exitAt = double.MaxValue; Ui(() => Native.PostQuitMessage(0)); } }
        return m | StepTask(dt);
    }

    void Picture()
    {
        _e.Begin(); _pit.Render(); var (gx, gy) = _eye.Gaze; _pit.Dial(_eye.X.V, _eye.Y.V, _eye.R.V, gx, gy, _eye.Turn); foreach (var p in _panels) p.Draw(); _eye.Draw(); Captions(); Bar(); Pointer(); if (_preview && _eye.State != State.Ambient) { var b = _t.Set("Preview", Role.Label, 14, 200, 1); float r = _eye.R.V, py = _hud ? _eye.Y.V + Cockpit.Size(r) * 238 - 13 : _eye.Y.V - r * (_eye.Deep ? 1.42f : 1.75f) - 22; _e.Layer(); _e.Quad(Fx.Glass, _eye.X.V - b.W / 2 - 12, py - 4, b.W + 24, b.H + 8, Tone.Ice, new(1, 0, .88f, 8), new(b.W + 24, b.H + 8, 1, 0)); _e.Quad(Fx.Text, _eye.X.V - b.W / 2 - Words.Pad, py - Words.Pad, b.TexW, b.TexH, Tone.Amber, new(1, .4f, 0, 0), new(b.TexW, b.TexH, 0, 0), tex: b.View, z: -1); }
        if (_micDot.V > .01f) { float r = _eye.R.V, x = _eye.X.V + r * 1.3f + 8, y = _eye.Y.V + (r < 40 ? 0 : r * 1.05f); _e.Layer(); _e.Quad(Fx.Disc, x - 10, y - 10, 20, 20, Tone.Black.Al(.9f * _micDot.V), new(7.5f, 0, 0, 0), new(20, 0, 0, 0)); _e.Quad(Fx.Disc, x - 7, y - 7, 14, 14, (_eye.State == State.Ambient ? Tone.Ice : Accent).Al(_micDot.V), new(4, 0, 0, 0), new(14, 0, 0, 0)); }
    }
    Vector4 Accent => Vector4.Lerp(Tone.Cyan, Tone.Crimson, _e.Crimson);

    /// <summary>What is being said, either side of the eye: yours on the left, JARVIS's on the right, each on its own strip of glass.</summary>
    void Captions()
    {
        if (_cap.V < .01f) return; float r = _eye.R.V * 1.9f, y = _eye.Y.V;
        if (_hud)
        {   // in the cockpit both lines stand under the dial
            float cy = _eye.Y.V + Cockpit.Size(_eye.R.V) * 262 + 26 + (_bar.V > .01f ? (BarH + 12) * Mo.Out(_bar.V) : 0); void Under(string s, Vector4 c, Role role, float size)
            {
                if (s.Length == 0) return; if (s.Length > 260) s = "…" + s[(s.IndexOf(' ', s.Length - 256) + 1)..]; var b = _t.Set(s, role, size, 600, 4, center: true); float w = (b.Lines > 1 ? 600 : _t.Set(s, role, size, 600, 4).W) + 52, h = b.H + 20, x = _eye.X.V - w / 2; _e.Layer(); _e.Quad(Fx.Glass, x, cy, w, h, Tone.Ice.Al(_cap.V), new(Mo.Out(_cap.V), 2, .90f, 14), new(w, h, 1, 1 - _cap.V));
                _e.Quad(Fx.Text, _eye.X.V - 300 - Words.Pad, cy + 10 - Words.Pad, b.TexW, b.TexH, c.Al(_cap.V), new(Mo.Sat(_capAge / .4f + .3f), .5f, 0, .4f), new(b.TexW, b.TexH, 0, 0), tex: b.View, z: -2); cy += h + 8;
            }
            Under(_heard, Tone.Mist, Role.Body, 17); Under(_said.Length > 0 ? _said : _step, Tone.Ice, Role.Title, 19); return;
        }
        float rise = 0; void Side(string s, bool left, Vector4 c, Role role, float size)
        {
            if (s.Length == 0) return; if (s.Length > 190) s = "…" + s[(s.IndexOf(' ', s.Length - 186) + 1)..];
            var b = _t.Set(s, role, size, 390, 5); float w = (b.Lines > 1 ? 390 : b.W) + 44, h = b.H + 26, x = left ? _eye.X.V - r - w : _eye.X.V + r; var q = Mo.Out(_cap.V);
            // with a window already standing on the left, both lines go to the right, one above the other
            if (left && _panels.Any(p => p.Leaving < 0 && p.X.V + p.W > x - 8 && p.X.V < x + w && p.Y.V + p.H > y - h / 2 && p.Y.V < y + h / 2)) { left = false; x = _eye.X.V + r; rise = h + 8; y -= _said.Length > 0 || _step.Length > 0 ? h / 2 + 4 : 0; } else if (rise > 0) y = _eye.Y.V + h / 2 + 4;
            _e.Layer(); _e.Quad(Fx.Glass, x, y - h / 2, w, h, Tone.Ice.Al(_cap.V), new(q, left ? 1 : 0, .88f, 16), new(w, h, .85f, 1 - _cap.V));
            _e.Put(Fx.Line, _e.Shape("line", Unit), Matrix4x4.CreateScale(h, 17, 1) * Matrix4x4.CreateRotationZ(MathF.PI / 2) * Matrix4x4.CreateTranslation(left ? x + w + 5 : x - 5, y - h / 2, -3), Accent.Al(_cap.V), new(q, .4f, 0, 0), new(h, 17, 2.4f, 0));
            _e.Quad(Fx.Text, x + 22 - Words.Pad, y - h / 2 + 13 - Words.Pad, b.TexW, b.TexH, c.Al(_cap.V), new(left ? 1 : Mo.Sat(_capAge / .5f), .5f, 0, left ? 0 : .6f), new(b.TexW, b.TexH, 0, 0), tex: b.View, z: -2);
        }
        Side(_heard, true, Tone.Mist, Role.Body, 17); Side(_said.Length > 0 ? _said : _step, false, Tone.Ice, Role.Title, 18);
    }

    // ---- where things live ----
    float Bottom => _work.Bottom - 12;
    (float X, float Y, float R) Rest => (_work.Right - 62, Bottom - 42, 25); (float X, float Y, float R) Front => _eye.Changing ? (_w / 2f, Bottom - 330, 205) : _eye.Deep ? (_w / 2f, Bottom - 190, 112) : (_w / 2f, Bottom - 118, 72);
    void Home(bool jump = false)
    {
        if (_eye.Booting) return; var big = _hud || _typing || _eye.State != State.Ambient || _eye.Deep && !Resting || _capTill > 0; var (x, y, r) = _hud ? HudFront : big ? Front : Rest; if (!big) { _gaze = null; _eye.Look(0, 0); }
        if (jump) { _eye.X.Jump(x); _eye.Y.Jump(y); _eye.R.Jump(r); } else { _eye.X.To = x; _eye.Y.To = y; _eye.R.To = r; }
        if (_hud) return; var look = big ? _panels.LastOrDefault(p => p.Leaving < 0 && p is not Review) : null; _eye.Look(look == null ? 0 : (look.X.To + look.W / 2 - x) / 700, look == null ? 0 : (look.Y.To + look.H / 2 - y) / 700);
    }
    Vector2 Slot(Panel p)
    {
        if (p.Id == "dock") return new((_w - p.W) / 2, Bottom - p.H - 40); if (_kept.TryGetValue(Key(p.Id), out var k)) return new(Math.Clamp(k.X, 12, _w - p.W - 12), Math.Clamp(k.Y, 12, Math.Max(12, Bottom - p.H)));
        if (_hud && Fixed(p.Id)) return new(RightSide.Contains(p.Id) ? _w - 54 - p.W : 54, 88); if (_hud) return new(Math.Max(430, _w - 54 - 440 - 34 - p.W), Math.Clamp(Bottom * .455f - p.H / 2, 136, Math.Max(136, Bottom - 146 - p.H)));
        float l = 54, rr = _w - p.W - 54, b = Bottom - 24 - p.H, mid = (_w - p.W) / 2;
        Vector2[] w = p switch
        {
            Today => [new(l, 84), new(rr, 84)], GuidePanel gp => [new(mid, Math.Max(54, (Bottom - gp.Most) / 2 + 10))], Knowledge => [new(rr, 92), new(l, 92)], Answer or Approval => [new(rr, 110), new(l, 110), new(mid, 90)], Steps => [new(l, b), new(rr, b), new(l, 96)],
            Instrument => [new(mid, 56), new(rr, 64), new(l, 64)], Research => [new(mid, 84), new(l, b), new(rr, b)], _ => [new(l, b), new(rr, b), new(l, 90)],
        };
        bool Free(Vector2 a) => a.Y >= 8 && _panels.All(o => o == p || o.Leaving >= 0 || a.X + p.W + 10 < o.X.To || o.X.To + o.W + 10 < a.X || a.Y + p.H + 6 < o.Y.To || o.Y.To + o.H + 6 < a.Y);
        foreach (var a in w) if (Free(a)) return a;
        for (float y = 70; y + p.H < Bottom; y += 40) foreach (var x in new[] { l, rr, mid }) if (Free(new(x, y))) return new(x, y);
        return w[0];
    }
    Panel Open(Panel p, double seconds = 0)
    {
        if (_hud && Fixed(p.Id)) seconds = 0; else if (_hud && Reading is { } before && before.Id != p.Id) before.Dismiss();          // one thing to read at a time
        p.Still = _still; p.Build();
        if (Of(p.Id) is { Leaving: >= 0 } gone) _panels.Remove(gone);          // one on its way out has given up its place
        if (Of(p.Id) is { } old)
        {   // the same window with new contents: it stays where it is and only the words change
            _panels.Remove(old); p.X.Jump(old.X.V); p.Y.Jump(old.Y.V); p.X.To = old.X.To; p.Y.To = old.Y.To; p.Right = old.Right; p.Hover = old.Hover; p.Kept = old.Kept; p.Held = old.Held; p.Pressed = old.Pressed; p.Mouse = old.Mouse; p.Build(); p.Yaw = old.Yaw; p.Age = Cue.Glass;
        }
        else
        {
            var a = Slot(p); p.X.Jump(a.X); p.Y.Jump(a.Y); p.Right = p.Framed ? a.X + p.W / 2 > _w / 2f : false; p.Build(); p.Yaw = p.Framed ? 0f : 0; p.Age = 0; p.Clock = _still ? null : _s.Play("panel", _eye.Booting ? .6f : .85f);
        }
        p.Origin = new(_eye.X.V, _eye.Y.V); p.Acted = (id, b) => Act(id, b); p.Until = seconds > 0 ? _now + seconds : double.MaxValue; _panels.Add(p); Touch(p); Rects(); Flow(); Home(); return p;
    }
    Panel? Of(string id) => _panels.FirstOrDefault(p => p.Id == id);
    void Rects() { var l = _panels.Where(p => p.Leaving < 0).ToArray(); _rectIds = [.. l.Select(p => p.Id)]; _rects = [.. l.Select(p => p.Bounds)]; TellPanels(); }
    void CloseAll(bool review = true) { var any = false; foreach (var p in _panels) if (p.Leaving < 0 && (review || p is not Review) && !(_hud && Fixed(p.Id))) { if (p is GuidePanel) Unguide(); p.Dismiss(); any = true; } if (any) _s.Play("dismiss"); _mark = null; _cursor = _cursorTo = null; _demoSteps = 0; Rects(); }

    // ---- touch: only JARVIS's own windows take the mouse; the rest of the screen belongs to your apps ----
    void Touch(Panel p)
    {
        if (_unseen) return;
        var id = p.Id; int x = (int)p.X.To, y = (int)p.Y.To, w = (int)p.W, h = (int)p.H;
        Ui(() =>
        {
            if (_touch.TryGetValue(id, out var o)) { o.Move(x, y, w, h); return; }
            var t = _touch[id] = new OverlayWindow(_gpu, "JARVIS " + id, x, y, w, h, false); var c = _gpu.Compositor; var f = c.CreateSpriteVisual(); f.RelativeSizeAdjustment = Vector2.One; f.Brush = c.CreateColorBrush(Windows.UI.Color.FromArgb(2, 255, 255, 255)); t.Root.Children.InsertAtTop(f);
            POINT grab = default; bool held = false, hover = false;
            t.OnMessage = (m, wp, lp) =>
            {
                int mx = (short)(lp & 0xFFFF), my = (short)(lp >> 16 & 0xFFFF);
                switch (m)
                {
                    case Native.WM_SETCURSOR: Native.SetCursor(Native.LoadCursor(0, held ? 32646 : 32512)); return 1;
                    case Native.WM_MOUSEMOVE:
                        if (!hover) { hover = true; Native.TrackLeave(t.Handle); }
                        if (held) { Native.GetCursorPos(out var q); var d = new Vector2(q.X - grab.X, q.Y - grab.Y); grab = q; Draw(() => Drag(id, d)); } else Draw(() => Over(id, mx, my)); return 0;
                    case Native.WM_MOUSELEAVE: hover = false; if (!held) Draw(() => Over(id, -1, -1)); return 0;
                    case Native.WM_LBUTTONDOWN: Native.GetCursorPos(out grab); held = true; SetCapture(t.Handle); Draw(() => Down(id, mx, my)); return 0;
                    case Native.WM_LBUTTONUP: held = false; ReleaseCapture(); { var at = Stopwatch.GetTimestamp(); Draw(() => Up(id, mx, my, Late(at))); } return 0;
                }
                return null;
            };
            t.Show();
        });
    }
    void Untouch(string id) => Ui(() => { if (_touch.Remove(id, out var t)) t.Dispose(); });
    static string? Hit(Panel p, float x, float y) => p.Touches.LastOrDefault(t => x >= t.X && y >= t.Y && x <= t.X + t.W && y <= t.Y + t.H)?.Id;
    void Over(string id, int x, int y) { if (Of(id) is not { } p) return; p.Hover = x >= 0; p.Mouse = new(x, y); }
    void Down(string id, int x, int y) { if (Of(id) is not { } p) return; p.Mouse = new(x, y); p.Pressed = Hit(p, x, y); if (p.Pressed == null && id != "dock") { p.Held = true; _panels.Remove(p); _panels.Add(p); _s.Play("cursor", .5f); } }
    void Drag(string id, Vector2 d)
    {
        if (Of(id) is not { Held: true } p) return; p.X.Jump(Math.Clamp(p.X.V + d.X, -p.W * .5f, _w - p.W * .5f)); p.Y.Jump(Math.Clamp(p.Y.V + d.Y, 0, _h - 60)); p.Kept = true;
        int x = (int)p.X.V, y = (int)p.Y.V, w = (int)p.W, h = (int)p.H; Ui(() => { if (_touch.TryGetValue(id, out var t)) t.Move(x, y, w, h); });
    }
    /// <summary>A press that waited more than a second was made at a picture that no longer moved. Acting on it now would undo or repeat things.</summary>
    static bool Late(long at) => Stopwatch.GetElapsedTime(at).TotalSeconds > 1;
    void Up(string id, int x, int y, bool late)
    {
        if (Of(id) is not { } p) return; var was = p.Pressed; p.Pressed = null;
        if (p.Held) { p.Held = false; if (p.Kept) { p.Yaw = p.Framed ? 0f : 0; _kept[Key(id)] = new(p.X.V, p.Y.V); Save(); } Rects(); return; }
        if (!late && was != null && was == Hit(p, x, y)) { _s.Play("cursor"); Act(id, was); }
    }

    string Report()
    {
        var f = _frames.ToArray(); _frames.Clear(); Array.Sort(f); var at = string.Join(" ", _panels.Select(p => $"{p.Id}@{p.X.V:0},{p.Y.V:0},{p.W:0}x{p.H:0}")); var mem = $"working set {Environment.WorkingSet / 1048576} MB, processor time {Process.GetCurrentProcess().TotalProcessorTime.TotalMilliseconds:0} ms";
        return f.Length < 5 ? $"frames {f.Length}; {at}; {mem}" : $"frames {f.Length}; median {f[f.Length / 2]:0.00} ms; p95 {f[(int)(f.Length * .95)]:0.00}; p99 {f[(int)(f.Length * .99)]:0.00}; max {f[^1]:0.00}; over 12 ms {f.Count(x => x > 12)}; {at}; {mem}";
    }

    nint? Hub(uint m, nint w, nint l)
    {
        switch (m)
        {
            case Native.WM_APP: while (_ui.TryDequeue(out var a)) { try { a(); } catch (Exception e) { Log.Error("window", e); } } return 0;
            case Native.WM_APP + 1: Native.PostQuitMessage(1); return 0;
            case Native.WM_HOTKEY: { var what = (int)w switch { 1 => "talk", 2 => "clear.all", 3 => "review", 4 => "approve", 5 => "decline", 6 => "hud", 7 or 8 => "type", _ => "stop" }; var at = Stopwatch.GetTimestamp(); Draw(() => { if (what == "stop" || !Late(at)) Act("keys", what); }); return 0; }
            case Native.WM_TIMER:
            {   // the old overlay once froze without leaving a trace; this one would say which half stopped
                var t = Stopwatch.GetTimestamp(); var gap = (t - _uiBeat) / (double)Stopwatch.Frequency; _uiBeat = t; if (gap > 3) Log.Info($"window thread was silent for {gap:0.0} s");
                var dg = (t - Volatile.Read(ref _drawBeat)) / (double)Stopwatch.Frequency; if (dg > 8) Log.Info($"render thread has been silent for {dg:0.0} s"); return 0;
            }
        }
        return null;
    }

    public static int Run(string[] args)
    {
        var orders = args.Where(a => !a.StartsWith('-')).ToArray();
        if (orders.Length > 0) { if (Mutex.TryOpenExisting(@"Local\" + Control, out var it)) { it.Dispose(); return Tell(orders); } Console.WriteLine("JARVIS isn't running."); return 2; }   // a command never claims the name, or it could keep the program itself from starting
        using var one = new Mutex(true, @"Local\" + Control, out var mine); if (!mine) return Tell(["hud.on"]);
        using var app = new App(args); Program.StayLoaded(); while (Native.GetMessage(out var m, 0, 0, 0) > 0) { Native.TranslateMessage(ref m); Native.DispatchMessage(ref m); } return 0;
    }
    public void Dispose() { _stop = true; _wake.Set(); _thread.Join(1500); _core.Dispose(); foreach (var t in _touch.Values) t.Dispose(); _line?.Dispose(); _canvas.Dispose(); _hub.Dispose(); _s?.Dispose(); }
}

public static class Program
{
    [DllImport("kernel32")] static extern bool AttachConsole(int pid);
    [DllImport("kernel32", SetLastError = true)] static extern bool SetProcessWorkingSetSizeEx(nint p, nint min, nint max, uint flags); [DllImport("kernel32")] static extern nint GetCurrentProcess();
    /// <summary>Asks Windows to keep what is already loaded in memory, so drawing doesn't have to fetch code back from a slow or busy drive.</summary>
    public static void StayLoaded() { const nint mb = 1 << 20; if (!SetProcessWorkingSetSizeEx(GetCurrentProcess(), 220 * mb, 900 * mb, 1 | 8)) Log.Info("Windows may unload parts of the program: " + Marshal.GetLastWin32Error()); }
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Any(a => !a.StartsWith('-'))) AttachConsole(-1);
        try { return App.Run(args); } catch (TimeoutException) when (args.Any(a => !a.StartsWith('-'))) { Console.WriteLine("The prototype isn't answering yet."); return 3; } catch (Exception e) { Log.Error("fatal", e); return 1; } finally { Log.Finish(); }
    }
}
