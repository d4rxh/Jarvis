using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using Jarvis.Shell;
using Jarvis.Shell.Interop;
using Jarvis.Shell.Render;

namespace Jarvis.Spatial;

/// <summary>
/// Typing to JARVIS. A strip of glass by the eye carries what you write. It takes the keyboard only when you ask for it, gives
/// it back on Enter, Escape or a click elsewhere, and what you typed is never written to disk by the screen.
/// </summary>
public sealed partial class App
{
    [DllImport("user32.dll")] static extern bool OpenClipboard(nint h); [DllImport("user32.dll")] static extern bool CloseClipboard(); [DllImport("user32.dll")] static extern nint GetClipboardData(uint f);
    [DllImport("kernel32.dll")] static extern nint GlobalLock(nint h); [DllImport("kernel32.dll")] static extern bool GlobalUnlock(nint h);

    // ---- belongs to the render thread ----
    const float BarW = 640, BarPad = 24; const int BarLines = 4; bool _typing; string _typed = ""; int _typedAt; Spring _bar = new(0, 13, 1); int _told = -2; string _typeKey = "Ctrl+Alt+Space";
    // ---- belongs to the window thread ----
    OverlayWindow? _line; bool _lineOpen; string _text = ""; int _at, _hist; nint _before; readonly List<string> _past = [];

    /// <summary>Where the strip stands: under the dial in the cockpit, above the eye otherwise.</summary>
    (float X, float Y) BarAt => _hud ? (HudFront.X - BarW / 2, HudFront.Y + Cockpit.Size(HudFront.R) * 262 + 26) : (_w / 2f - BarW / 2, Front.Y - Front.R * 1.9f - 78);
    float BarH => 34 + (_typed.Length == 0 ? 28 : _t.Set(_typed, Role.Title, 20, BarW - 2 * BarPad, BarLines).H);

    void TypeLine()
    {
        if (_typing) { Ui(() => CloseLine(true)); return; } if (_hidden) return;
        if (_online) _ = Send("warm"); // the model is on a slow disk: start loading it while the owner is still typing
        _typing = true; _typed = ""; _typedAt = 0; _bar.To = 1; if (_still) _bar.Jump(1); if (_capTill > 0 || _eye.State == State.Ambient) { _cap.To = 0; _heard = _said = _step = ""; _capTill = 0; } _s.Play("cursor", .7f); Home(); if (_unseen) return; var (x, y) = BarAt; Ui(() => OpenLine((int)x, (int)y));
    }
    void TypeDone() { _typing = false; _bar.To = 0; if (_still) _bar.Jump(0); Home(); }

    /// <summary>Sends a request exactly as if it had been said, and shows it as yours.</summary>
    void Request(string text)
    {
        _heard = text; _said = _online ? "" : "My core isn't running, so I can't do that yet."; _step = ""; _cap.To = 1; _capAge = 0; _capTill = (float)_now + (_online ? 30 : 8); _preview = false; Home(); if (!_online) { _s.Play("warning"); return; }
        _ = Task.Run(async () => { try { await _core.Call("ask", new { text, via = "typed" }); } catch (Exception e) { Log.Error("ask", e); Draw(() => { _said = "That didn't reach my core. Please try again."; _capTill = (float)_now + 8; _cap.To = 1; Home(); }); } });
    }

    void Bar()
    {
        if (_bar.V < .01f) return; var (x, y) = BarAt; float q = Mo.Out(_bar.V), h = BarH, tx = x + BarPad, ty = y + 16; _e.Layer();
        _e.Quad(Fx.Glass, x, y, BarW, h, Tone.Ice.Al(_bar.V), new(q, 2, .94f, 14), new(BarW, h, 1, 1 - _bar.V));
        _e.Put(Fx.Line, _e.Shape("line", Unit), Matrix4x4.CreateScale(BarW * q, 18, 1) * Matrix4x4.CreateTranslation(x + BarW * (1 - q) / 2, y + h, -3), Accent.Al(_bar.V), new(1, .45f, 0, 0), new(BarW, 18, 2.4f, 0));
        var b = _typed.Length == 0 ? _t.Set("Type what you need. Enter sends it, Esc closes.", Role.Body, 17, BarW - 2 * BarPad, 1) : _t.Set(_typed, Role.Title, 20, BarW - 2 * BarPad, BarLines);
        _e.Quad(Fx.Text, tx - Words.Pad, ty - Words.Pad, b.TexW, b.TexH, (_typed.Length == 0 ? Tone.Faint : Tone.Ice).Al(_bar.V), new(1, .45f, 0, 0), new(b.TexW, b.TexH, 0, 0), tex: b.View, z: -2);
        // The caret doesn't blink: a blinking one would redraw the screen all the time.
        var (cx, cy) = _typed.Length == 0 ? (-3f, 0f) : _t.Caret(_typed, _typedAt, Role.Title, 20, BarW - 2 * BarPad); if (cy < h - 40) _e.Put(Fx.Line, _e.Shape("line", Unit), Matrix4x4.CreateScale(24, 12, 1) * Matrix4x4.CreateRotationZ(MathF.PI / 2) * Matrix4x4.CreateTranslation(tx + cx + 1, ty + cy + 1, -4), Accent.Al(_bar.V), new(1, .6f, 0, 0), new(24, 12, 2, 0));
    }

    /// <summary>Tells the core how many of JARVIS's own windows could be closed, so "close that window" reaches your app when there are none.</summary>
    void TellPanels() { var n = _panels.Count(p => p.Leaving < 0 && p is not Review && p.Id != "dock" && !(_hud && Fixed(p.Id))); if (n == _told || !_online) return; _told = n; _ = Send("panels", new { n }); }

    /// <summary>Real work, step by step, as the core reports it.</summary>
    void TaskNow(string title, string[] items, int at, string state)
    {
        if (_hidden || items.Length == 0) return; _demoSteps = 0; _mark = null; var over = state != "working"; var same = Of("steps") is Steps { Leaving: < 0, Demo: false } o && o.Title == title && o.Items.SequenceEqual(items);
        if (same) { var s = (Steps)Of("steps")!; if (at > s.At && !over) _s.Play("tick"); s.At = at; s.State = state; s.Until = over ? _now + (state == "done" ? 6 : 14) : double.MaxValue; }
        else Open(new Steps(_e, _t) { Title = title, Items = items, At = at, State = state }, over ? state == "done" ? 6 : 14 : 0);
    }

    // ---- the window thread: a small window that holds the keyboard while you type ----
    void OpenLine(int x, int y)
    {
        if (_lineOpen) return;
        if (_line == null) { _line = new(_gpu, "JARVIS: type a request", x, y, (int)BarW, 64, false, true) { OnMessage = Typed }; var f = _gpu.Compositor.CreateSpriteVisual(); f.RelativeSizeAdjustment = Vector2.One; f.Brush = _gpu.Compositor.CreateColorBrush(Windows.UI.Color.FromArgb(2, 255, 255, 255)); _line.Root.Children.InsertAtTop(f); } else _line.Move(x, y, (int)BarW, 64);
        _text = ""; _at = 0; _hist = _past.Count; _before = Native.GetForegroundWindow(); _line.Show(true);
        if (!Native.SetForegroundWindow(_line.Handle) || Native.GetForegroundWindow() != _line.Handle)
        { var a = Native.GetWindowThreadProcessId(_before, out _); var b = Native.GetWindowThreadProcessId(_line.Handle, out _); Native.AttachThreadInput(a, b, true); Native.SetForegroundWindow(_line.Handle); Native.AttachThreadInput(a, b, false); }
        Native.SetFocus(_line.Handle); _lineOpen = true;
    }
    void CloseLine(bool giveBack)
    {
        if (_lineOpen) { _lineOpen = false; _text = ""; var mine = Native.GetForegroundWindow() == _line!.Handle; if (giveBack && _before != 0 && mine) Native.SetForegroundWindow(_before); _line.Hide(); } Draw(TypeDone);
    }
    void Changed() { var (t, a) = (_text, _at); Draw(() => { _typed = t; _typedAt = a; }); }
    void Put(string s) { s = new string([.. s.Where(c => !char.IsControl(c))]); if (s.Length == 0 || _text.Length + s.Length > 1000) return; _text = _text.Insert(_at, s); _at += s.Length; Changed(); }
    string Clip() { if (!OpenClipboard(_line!.Handle)) return ""; try { var h = GetClipboardData(13); if (h == 0) return ""; var p = GlobalLock(h); try { return (Marshal.PtrToStringUni(p) ?? "").ReplaceLineEndings(" "); } finally { GlobalUnlock(h); } } finally { CloseClipboard(); } }
    static int Before(string s) { int i = 0, n = 0; while (i < s.Length) { n = StringInfo.GetNextTextElementLength(s, i); i += n; } return Math.Max(1, n); }

    nint? Typed(uint m, nint w, nint l)
    {
        if (!_lineOpen) return null; var ctrl = Native.GetKeyState(0x11) < 0;
        switch (m)
        {
            case Native.WM_KILLFOCUS: CloseLine(false); return 0;
            case Native.WM_CHAR when w >= 32 && w != 127: Put(((char)w).ToString()); return 0;
            case Native.WM_KEYDOWN:
                switch ((int)w)
                {
                    case 0x1B: CloseLine(true); return 0;
                    case 0x0D: { var t = _text.Trim(); CloseLine(true); if (t.Length > 0) { _past.Remove(t); _past.Add(t); if (_past.Count > 30) _past.RemoveAt(0); Draw(() => Request(t)); } return 0; }
                    case 0x08 when _at > 0: { var n = ctrl ? _at - (_text[.._at].TrimEnd().LastIndexOf(' ') + 1) : Before(_text[.._at]); _text = _text.Remove(_at - n, n); _at -= n; Changed(); return 0; }
                    case 0x2E when _at < _text.Length: _text = _text.Remove(_at, StringInfo.GetNextTextElementLength(_text, _at)); Changed(); return 0;
                    case 0x25 when _at > 0: _at -= Before(_text[.._at]); Changed(); return 0;
                    case 0x27 when _at < _text.Length: _at += StringInfo.GetNextTextElementLength(_text, _at); Changed(); return 0;
                    case 0x24: _at = 0; Changed(); return 0;
                    case 0x23: _at = _text.Length; Changed(); return 0;
                    case 0x26 when _hist > 0: _text = _past[--_hist]; _at = _text.Length; Changed(); return 0;
                    case 0x28 when _hist < _past.Count: _text = ++_hist == _past.Count ? "" : _past[_hist]; _at = _text.Length; Changed(); return 0;
                    case 0x56 when ctrl: Put(Clip()); return 0;
                }
                break;
        }
        return null;
    }
}
