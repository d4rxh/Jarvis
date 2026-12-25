using System.Runtime.InteropServices;
using Jarvis.Shell.Interop;
using Jarvis.Shell.Render;
using Vortice.Direct2D1;
using Windows.UI.Composition;

namespace Jarvis.Shell;

/// <summary>
/// Typing to JARVIS. The ambient line lengthens and carries what you write; there is no box. It takes focus only when
/// summoned, gives it back on Escape, Enter or a click elsewhere, and never keeps what was typed after closing.
/// </summary>
public sealed class CommandLine : IDisposable
{
    const float W = 860, H = 170, Tx = 110, Tw = W - 2 * Tx, Ty = 34;
    readonly Gpu _gpu; readonly Typeset _type; readonly OverlayWindow _win; readonly float _s; readonly bool _still; readonly List<string> _past = [];
    Stage? _stage; string _text = ""; int _at, _hist; nint _before; SpriteVisual? _ink, _caret; CompositionDrawingSurface? _surf;
    public event Action<string>? Sent; public event Action? Closed;
    public bool Open { get; private set; }
    public nint Handle => _win.Handle;
    [DllImport("user32.dll")] static extern bool OpenClipboard(nint h); [DllImport("user32.dll")] static extern bool CloseClipboard(); [DllImport("user32.dll")] static extern nint GetClipboardData(uint f);
    [DllImport("kernel32.dll")] static extern nint GlobalLock(nint h); [DllImport("kernel32.dll")] static extern bool GlobalUnlock(nint h);

    public CommandLine(Gpu gpu, Typeset type, Screen d, bool still)
    {
        _gpu = gpu; _type = type; _s = d.Scale; _still = still; int w = (int)(W * _s);
        _win = new(gpu, "JARVIS: type a request", d.X + (d.W - w) / 2, d.Y, w, (int)(H * _s), false, true) { OnMessage = On };
    }

    public void Show(string hint)
    {
        if (Open) return;
        Open = true; _text = ""; _at = 0; _hist = _past.Count; _before = Native.GetForegroundWindow();
        _stage = new(_gpu, _type, _win.Root, _s, _still); var s = _stage;
        s.Haze(0, -70, W, H + 50, fromTop: true); s.Veil(0, -90, W, H + 80, .86f, fromTop: true);
        var r = s.Rule(Tx, 14, Tw, 2, Ink.Ice); if (!_still) { r.CenterPoint = new(r.Size.X / 2, 0, 0); }
        s.Text(hint, Face.Label, W / 2, 92, Tw, Ink.Faint, 13.5f, 1, 220, center: true);
        _ink = null; _caret = s.Rule(Tx, Ty + 4, 1.6f, 26, Ink.Signal, draw: false);
        if (!_still) { var a = _gpu.Compositor.CreateScalarKeyFrameAnimation(); var e = _gpu.Compositor.CreateStepEasingFunction(1); a.InsertKeyFrame(0, 1); a.InsertKeyFrame(.5f, 1); a.InsertKeyFrame(.51f, 0, e); a.InsertKeyFrame(1, 0); a.Duration = Stage.Ms(1060); a.IterationBehavior = AnimationIterationBehavior.Forever; _caret.StartAnimation("Opacity", a); }
        Draw(); _win.Show(true);
        // Foreground rights come from the hotkey press itself; attaching covers windows that resist.
        if (!Native.SetForegroundWindow(_win.Handle))
        { var a = Native.GetWindowThreadProcessId(_before, out _); var b = Native.GetWindowThreadProcessId(_win.Handle, out _); Native.AttachThreadInput(a, b, true); Native.SetForegroundWindow(_win.Handle); Native.AttachThreadInput(a, b, false); }
        Native.SetFocus(_win.Handle);
    }

    public void Close(bool giveBack = true)
    {
        if (!Open) return;
        Open = false; _text = ""; var st = _stage; _stage = null; _ink = null; _caret = null; var sf = _surf; _surf = null;
        st?.Leave(() => { sf?.Dispose(); if (!Open) _win.Hide(); }, 160);
        if (giveBack && _before != 0 && Native.GetForegroundWindow() == _win.Handle) Native.SetForegroundWindow(_before);
        Closed?.Invoke();
    }

    void Draw()
    {
        if (_stage == null) return;
        using var l = _type.Layout(_text.Length == 0 ? " " : _text, Face.Title, _s, 100000, 23); l.WordWrapping = Vortice.DirectWrite.WordWrapping.NoWrap;
        l.HitTestTextPosition((uint)Math.Min(_at, Math.Max(0, _text.Length)), false, out var cx, out _, out _); if (_text.Length == 0) cx = 0;
        var tw = l.Metrics.WidthIncludingTrailingWhitespace; var max = Tw * _s; var shift = tw <= max ? 0 : Math.Clamp(cx - max * .75f, 0, tw - max);
        var left = tw <= max ? Tx * _s + (max - tw) / 2 : Tx * _s;
        int pw = (int)max + 8, ph = (int)(44 * _s); var old = _surf;
        _surf = _gpu.Draw(pw, ph, dc => { using var b = dc.CreateSolidColorBrush(Ink.Ice); if (_text.Length > 0) dc.DrawTextLayout(new(-shift, 2), l, b, DrawTextOptions.Clip); });
        var br = _gpu.Compositor.CreateSurfaceBrush(_surf); br.Stretch = CompositionStretch.None; br.HorizontalAlignmentRatio = 0; br.VerticalAlignmentRatio = 0;
        if (_ink == null) _ink = _stage.Place(br, Tx, Ty, 10, 10); else _ink.Brush = br;
        _ink.Size = new(pw, ph); _ink.Offset = new(MathF.Round(left), MathF.Round(Ty * _s), 0); old?.Dispose();
        _caret!.Offset = new(MathF.Round(left + cx - shift), MathF.Round((Ty + 5) * _s), 0);
    }

    void Put(string s) { s = new string([.. s.Where(c => !char.IsControl(c))]); if (_text.Length + s.Length > 2000) return; _text = _text.Insert(_at, s); _at += s.Length; Draw(); }
    string Clip() { if (!OpenClipboard(_win.Handle)) return ""; try { var h = GetClipboardData(13); if (h == 0) return ""; var p = GlobalLock(h); try { return (Marshal.PtrToStringUni(p) ?? "").ReplaceLineEndings(" "); } finally { GlobalUnlock(h); } } finally { CloseClipboard(); } }

    nint? On(uint m, nint w, nint l)
    {
        if (!Open) return null;
        var ctrl = Native.GetKeyState(0x11) < 0;
        switch (m)
        {
            case Native.WM_KILLFOCUS: Close(false); return 0;
            case Native.WM_CHAR when w >= 32 && w != 127: Put(((char)w).ToString()); return 0;
            case Native.WM_KEYDOWN:
                switch ((int)w)
                {
                    case 0x1B: Close(); return 0;
                    case 0x0D: { var t = _text.Trim(); Close(); if (t.Length > 0) { _past.Remove(t); _past.Add(t); if (_past.Count > 30) _past.RemoveAt(0); Sent?.Invoke(t); } return 0; }
                    case 0x08 when _at > 0: { var n = ctrl ? _at - (_text[.._at].TrimEnd().LastIndexOf(' ') + 1) : System.Globalization.StringInfo.GetNextTextElementLength(_text[.._at]) == _at ? _at : Last(_text[.._at]); _text = _text.Remove(_at - n, n); _at -= n; Draw(); return 0; }
                    case 0x2E when _at < _text.Length: _text = _text.Remove(_at, System.Globalization.StringInfo.GetNextTextElementLength(_text, _at)); Draw(); return 0;
                    case 0x25 when _at > 0: _at -= Last(_text[.._at]); Draw(); return 0;
                    case 0x27 when _at < _text.Length: _at += System.Globalization.StringInfo.GetNextTextElementLength(_text, _at); Draw(); return 0;
                    case 0x24: _at = 0; Draw(); return 0;
                    case 0x23: _at = _text.Length; Draw(); return 0;
                    case 0x26 when _hist > 0: _text = _past[--_hist]; _at = _text.Length; Draw(); return 0;
                    case 0x28 when _hist < _past.Count: _text = ++_hist == _past.Count ? "" : _past[_hist]; _at = _text.Length; Draw(); return 0;
                    case 0x56 when ctrl: Put(Clip()); return 0;
                }
                break;
        }
        return null;
    }

    static int Last(string s) { int i = 0, n = 0; while (i < s.Length) { n = System.Globalization.StringInfo.GetNextTextElementLength(s, i); i += n; } return Math.Max(1, n); }
    public void Dispose() => _win.Dispose();
}
