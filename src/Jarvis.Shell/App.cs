using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using Jarvis.Core;
using Jarvis.Core.Mind;
using Jarvis.Core.Wire;
using Jarvis.Shell.Interop;
using Jarvis.Shell.Render;

namespace Jarvis.Shell;

/// <summary>
/// The visible half of JARVIS. It holds no knowledge and makes no decisions: it draws what the core sends and reports
/// what was typed or pressed. Either process can restart without the other.
/// </summary>
public sealed class App : IDisposable
{
    const int KeyType = 1, KeyTalk = 2, KeyDismiss = 3, KeyYes = 4, KeyNo = 5; const uint CtrlAlt = 0x4003; // with MOD_NOREPEAT
    readonly Gpu _gpu = new(); readonly Typeset _type; readonly PipeClient _core = new(); readonly ConcurrentQueue<Action> _ui = new();
    readonly OverlayWindow _hub; bool _still; readonly Sounds _sounds = new(); Aperture _core3 = null!; Scene? _afterWake; string _step = "";
    OverlayWindow _canvas = null!; Ambient _ambient = null!; Pointer _pointer = null!; CommandLine _line = null!; Screen _screen = null!;
    SceneView? _view; readonly List<OverlayWindow> _hits = []; string? _ask; Stage? _caption; string _said = "", _heard = ""; Mood _mood = Mood.Idle; bool _hidden, _first = true;

    public App()
    {
        _type = new(_gpu.DWrite, Assets.Font);
        _still = !Native.SystemParametersInfo(0x1042, 0, out var anim, 0) || anim == 0; // follow Windows' own "animation effects" setting
        _hub = new(_gpu, "JARVIS hub", -10, -10, 1, 1, true) { OnMessage = Hub };
        Build(); _ = Task.Run(_sounds.Prepare);
        if (!Hot(KeyType, 0x20, "Ctrl+Alt+Space")) Hot(KeyType, 'I', "Ctrl+Alt+I"); // Claude's own quick entry also uses Ctrl+Alt+Space
        Hot(KeyTalk, 'V', "Ctrl+Alt+V"); Hot(KeyDismiss, 'X', "Ctrl+Alt+X");
        _core.Connected += on => Ui(() => { _ambient.Set(on ? Effective() : Mood.Paused); if (on) _ = Hello(); else { _ambient.Mic(false); _pointer.Clear(); _core3.Close(false); } });
        _core.Event += (n, d) => Ui(() => Event(n, d));
        _ = _core.Stay(StartCore);
    }

    bool Hot(int id, uint vk, string name) { if (Native.RegisterHotKey(_hub.Handle, id, CtrlAlt, vk)) { Log.Info($"hotkey {name}"); return true; } Log.Info($"hotkey {name} is taken by another application"); return false; }
    void Ui(Action a) { _ui.Enqueue(a); Native.PostMessage(_hub.Handle, Native.WM_APP, 0, 0); }
    Mood Effective() => _hidden ? Mood.Hidden : _mood;

    void Build()
    {
        _screen = Screen.Primary; _canvas = new(_gpu, "JARVIS", _screen.X, _screen.Y, _screen.W, _screen.H, true);
        _core3 = new(_gpu, _sounds, _canvas.Root, _screen.Scale, _still); _core3.Reached += Reached;
        _ambient = new(_gpu, _screen, _still); _pointer = new(_gpu, _type, _screen, _still); _line = new(_gpu, _type, _screen, _still);
        _line.Sent += t => { _mood = Mood.Thinking; _ambient.Set(Effective()); _ = Ask(t); }; _line.Closed += () => _ambient.Set(Effective());
    }

    static void StartCore()
    {
        var exe = Path.Combine(AppContext.BaseDirectory, "JarvisCore.exe");
        if (!File.Exists(exe) || Environment.GetEnvironmentVariable("JARVIS_NO_SPAWN") != null) return;
        try { Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = AppContext.BaseDirectory }); Log.Info("started the core"); } catch (Exception e) { Log.Error("start core", e); }
    }

    async Task Hello()
    {
        try { var r = await _core.Call("hello", new { role = "shell", pid = Environment.ProcessId, first = _first, windows = new[] { (long)_canvas.Handle, _ambient.Handle, _pointer.Handle, _line.Handle } }); _first = false; Ui(() => { 
            if (r.Bool("still") == true && !_still) { _still = true; Rebuild(); }
            _sounds.Interface = (float)(r.Num("volume.interface") ?? .7); _sounds.Startup = (float)(r.Num("volume.startup") ?? .8); _sounds.Muted = r.Bool("mute") == true;
            // The core has answered, so its services are up: the awakening may begin, and not before.
            if (r.Bool("wake") == true && !_hidden) { _canvas.Show(); _ambient.Set(Mood.Hidden); _core3.Wake(new(_screen.W / _screen.Scale / 2, _screen.H / _screen.Scale * .44f), 460, new(_screen.W / _screen.Scale / 2, 15)); _ = Send("awake"); }
        }); }
        catch (Exception e) { Log.Error("hello", e); }
    }

    async Task Ask(string text)
    {
        try { await _core.Call("ask", new { text, via = "typed" }, 300_000); }
        catch (Exception e) { Ui(() => { _mood = Mood.Idle; _ambient.Set(Effective()); Show(new("notice", [new Notice(e is IOException ? "My core isn't running, so I can't act on that yet." : e.Message, "warn")], null, 6)); }); }
    }

    void Reached(string what)
    {
        if (what == "ready") _ready = true;
        if (what == "ready" && _afterWake is { } s) { _afterWake = null; Show(s); }
        if (what == "gone") { _step = ""; if (_mood != Mood.Hidden && !_line.Open) _ambient.Set(Effective()); Rest(); }
    }

    /// <summary>Follows what the core reports. Nothing here starts a state by itself.</summary>
    void Optics(string state, string? step)
    {
        if (_hidden || _core3.State == Optic.Waking && state != "cut") return;
        var cx = _screen.W / _screen.Scale / 2; var was = _step; _step = step ?? _step;
        switch (state)
        {
            case "open": Clear(); _canvas.Show(); _core3.Open(new(cx, 112), 170); break;
            case "deep": Clear(); _canvas.Show(); _core3.Deepen(new(cx, 150), 250); break;
            case "close": _step = ""; _core3.Close(); EndCaption(true); return;
            case "cut": _step = ""; _core3.Cut(); return;
        }
        if (_step != was && _step.Length > 0) Caption(false, _step, false);
    }

    void Rebuild() { Clear(); _core3.Dispose(); _line.Dispose(); _pointer.Dispose(); _ambient.Dispose(); _canvas.Dispose(); Build(); _ambient.Set(Effective()); }

    nint? Hub(uint m, nint w, nint l)
    {
        switch (m)
        {
            case Native.WM_APP: while (_ui.TryDequeue(out var a)) { try { a(); } catch (Exception e) { Log.Error("event", e); } } return 0;
            case Native.WM_HOTKEY:
                switch ((int)w)
                {
                    case KeyType: if (_line.Open) _line.Close(); else { Clear(); _ambient.Set(Mood.Hidden); _line.Show("Enter to ask    Esc to close"); } break;
                    case KeyTalk: _ = Send("listen"); break;
                    case KeyDismiss: Clear(); _afterWake = null; _core3.Cut(); EndCaption(true); _sounds.Play("dismiss"); _ = Send("dismissed"); break;
                    case KeyYes: Decide("approve"); break;
                    case KeyNo: Decide("decline"); break;
                }
                return 0;
            case Native.WM_TIMER: Native.KillTimer(_hub.Handle, w); if (w == 1) Clear(); else if (w == 2) EndCaption(); return 0;
            case Native.WM_DISPLAYCHANGE: Rebuild(); return 0;
        }
        return null;
    }

    async Task Send(string method, object? args = null) { try { await _core.Call(method, args); } catch (Exception e) { Log.Error(method, e); } }
    void Decide(string what) { if (_ask is not { } id) return; Clear(); _ = Send(what, new { id, by = "screen" }); }

    void Event(string name, JsonElement d)
    {
        switch (name)
        {
            case "scene": Show(d.GetProperty("scene").Deserialize<Scene>(Json.Options)!); break;
            case "clear": Clear(); break;
            case "core": Optics(d.Str("state") ?? "", d.Str("step")); break;
            case "sound": if (!_hidden) _sounds.Play(d.Str("name") ?? "tick"); break;
            case "volume": _sounds.Interface = (float)(d.Num("interface") ?? _sounds.Interface); _sounds.Startup = (float)(d.Num("startup") ?? _sounds.Startup); _sounds.Muted = d.Bool("mute") ?? _sounds.Muted; break;
            case "mood": _mood = Enum.TryParse<Mood>(d.Str("mood"), true, out var m) ? m : Mood.Idle; if (!_line.Open) _ambient.Set(Effective()); if (_mood == Mood.Idle) Native.SetTimer(_hub.Handle, 2, 1800, 0); break;
            case "level": { var v = (float)(d.Num("v") ?? 0); _ambient.Level(v); _core3.Level(v); break; }
            case "mic": _ambient.Mic(d.Bool("open") == true); break;
            case "caption": Caption(d.Str("who") == "owner", d.Str("text") ?? "", d.Bool("more") == true); break;
            case "hide": _hidden = d.Bool("on") == true; if (_hidden) { Clear(); _afterWake = null; _core3.Cut(); _sounds.Stop(); EndCaption(true); _pointer.Clear(); _line.Close(); } _ambient.Set(Effective()); break;
            case "pointer.move": _pointer.Move((float)d.Num("x")!, (float)d.Num("y")!, (int?)d.Num("ms")); break;
            case "pointer.press": _pointer.Press(); break;
            case "pointer.mark": _pointer.Mark(d.Str("kind") ?? "box", (float)d.Num("x")!, (float)d.Num("y")!, (float)d.Num("w")!, (float)d.Num("h")!, d.Str("label")); break;
            case "pointer.clear": _pointer.Clear(d.Bool("marks") == true); break;
            case "quit": Native.PostQuitMessage(0); break;
        }
    }

    void Show(Scene raw)
    {
        if (_hidden) return; if (raw.Parts.OfType<Guide>().FirstOrDefault() is { } g) raw = raw with { Parts = g.Plain() };
        if (_core3.State == Optic.Waking && !_ready) { _afterWake = raw; return; }
        if (_core3.State is not (Optic.Gone or Optic.Waking)) _core3.Close();
        Scene scene; try { scene = raw.Checked(Path.Combine(Paths.Data, "media")); } catch (ArgumentException e) { Log.Error("scene refused", e); return; }
        Clear(false); EndCaption(true);
        _view = new(_gpu, _type, _canvas.Root, _screen.Scale, _screen.W / _screen.Scale, _screen.H / _screen.Scale, scene, _still); _canvas.Show(); _ambient.Raise();
        foreach (var h in _view.Hots) _hits.Add(Press(h));
        if (scene.Parts.OfType<Ask>().FirstOrDefault() is { } ask) { _ask = ask.ApprovalId; Hot(KeyYes, 'Y', "Ctrl+Alt+Y"); Hot(KeyNo, 'N', "Ctrl+Alt+N"); _ambient.Set(Mood.Attention); }
        Native.SetTimer(_hub.Handle, 1, (uint)(_ask != null ? Math.Max(60, scene.Seconds) : scene.Seconds) * 1000, 0);
    }

    OverlayWindow Press(Hot h)
    {
        var s = _screen.Scale; var w = new OverlayWindow(_gpu, "JARVIS choice", _screen.X + (int)(h.X * s), _screen.Y + (int)(h.Y * s), (int)(h.W * s), (int)(h.H * s), false);
        // Windows hit-tests what is drawn, so the region carries an all but invisible fill.
        var c = _gpu.Compositor; var fill = c.CreateSpriteVisual(); fill.RelativeSizeAdjustment = System.Numerics.Vector2.One; fill.Brush = c.CreateColorBrush(Windows.UI.Color.FromArgb(2, 255, 255, 255)); w.Root.Children.InsertAtTop(fill);
        var rule = c.CreateSpriteVisual(); rule.Brush = c.CreateColorBrush(Ink.Ui(Ink.Ice)); rule.Size = new(h.W * s * .56f, Math.Max(1, 2 * s)); rule.Offset = new(h.W * s * .22f, 38 * s, 0); rule.Opacity = 0; w.Root.Children.InsertAtTop(rule);
        w.OnMessage = (m, _, _) =>
        {
            switch (m)
            {
                case Native.WM_SETCURSOR: Native.SetCursor(Native.LoadCursor(0, 32649)); return 1;
                case Native.WM_MOUSEMOVE: if (rule.Opacity == 0) { rule.Opacity = 1; Native.TrackLeave(w.Handle); } return 0;
                case Native.WM_MOUSELEAVE: rule.Opacity = 0; return 0;
                case Native.WM_LBUTTONUP: Decide(h.Id.Split(':')[0]); return 0;
            }
            return null;
        };
        w.Show(); return w;
    }

    void Clear(bool hide = true)
    {
        Native.KillTimer(_hub.Handle, 1); var v = _view; _view = null;
        foreach (var h in _hits) h.Dispose(); _hits.Clear();
        if (_ask != null) { _ask = null; Native.UnregisterHotKey(_hub.Handle, KeyYes); Native.UnregisterHotKey(_hub.Handle, KeyNo); if (!_line.Open) _ambient.Set(Effective()); }
        v?.Stage.Leave(hide ? Rest : null, hide ? 260 : 140);
    }
    bool _ready;
    void Rest() { if (_view == null && _caption == null && _core3.State == Optic.Gone) _canvas.Hide(); }

    /// <summary>What is being said, near the line, while it is being said. Yours above and quieter; JARVIS's below.</summary>
    void Caption(bool owner, string text, bool more)
    {
        if (_hidden || _line.Open) return;
        if (owner) { _heard = more ? _heard + text : text; _said = ""; } else _said = more ? _said + text : text;
        if (_view != null) return; // a scene already shows the substance; words would compete with it
        static string Tail(string s, int n) { s = s.Trim(); if (s.Length <= n) return s; var c = s.IndexOf(' ', s.Length - n); return "…" + s[(c < 0 ? s.Length - n : c + 1)..]; }
        var old = _caption; var cx = _screen.W / _screen.Scale / 2; var st = _caption = new(_gpu, _type, _canvas.Root, _screen.Scale, true); float y = _core3.State switch { Optic.Deep or Optic.Deepening => 292, Optic.Gone => 52, _ => 214 };
        if (y < 60) st.Veil(cx - 500, y - 142, 1000, 270, .80f, fromTop: true); else st.Veil(cx - 420, y - 64, 840, 170, .74f);
        if (_heard.Trim().Length > 0) y += st.Text(Tail(_heard, 120), Face.Body, cx, y, 640, Ink.Mist, 17, 2, center: true).H + 8;
        if (_said.Trim().Length > 0) st.Text(Tail(_said, 170), Face.Title, cx, y, 680, Ink.Ice, 21, 3, center: true);
        old?.Leave(ms: 90); _canvas.Show(); _ambient.Raise(); Native.SetTimer(_hub.Handle, 2, 9000, 0);
    }
    void EndCaption(bool now = false) { Native.KillTimer(_hub.Handle, 2); if (!now && _step.Length > 0) return; if (!now && _mood is Mood.Speaking or Mood.Listening && _view == null) return; var c = _caption; _caption = null; _said = _heard = ""; c?.Leave(Rest); }

    public static int Run(string[] args)
    {
        using var one = new Mutex(true, @"Local\JarvisShell-" + Peer.Name, out var mine); if (!mine) return 0;
        using var app = new App();
        while (true)
        {
            // With nothing to animate the process sleeps inside GetMessage and uses no CPU at all.
            if (app._core3.State == Optic.Gone) { if (Native.GetMessage(out var m, 0, 0, 0) <= 0) return 0; Native.TranslateMessage(ref m); Native.DispatchMessage(ref m); continue; }
            while (Native.PeekMessage(out var p, 0, 0, 0, 1)) { if (p.Message == 0x12) return 0; Native.TranslateMessage(ref p); Native.DispatchMessage(ref p); }
            app._core3.Frame();
        }
    }

    public void Dispose() { _core3.Dispose(); _sounds.Dispose(); _core.Dispose(); _line.Dispose(); _pointer.Dispose(); _ambient.Dispose(); _canvas.Dispose(); _hub.Dispose(); _gpu.Dispose(); }
}
