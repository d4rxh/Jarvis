using System.Numerics;
using Jarvis.Shell;
using Vortice.Direct2D1;
using Vortice.Direct3D11;
using Vortice.DirectWrite;
using Vortice.DXGI;
using Vortice.Mathematics;
using FontStyle = Vortice.DirectWrite.FontStyle;

namespace Jarvis.Spatial;

/// <summary>What a piece of text is for. Each typographic direction answers these five questions its own way.</summary>
public enum Role { Display, Title, Body, Label, Numeral, Icon }
public enum Type { Futuristic, Cinematic, Optical }
public sealed record Block(ID3D11ShaderResourceView View, ID3D11Texture2D Texture, float W, float H, float TexW, float TexH, int Lines);

/// <summary>Sets words into textures at twice the size they appear, so they stay crisp on a plane that leans.</summary>
public sealed class Words : IDisposable
{
    public const float Pad = 14, Super = 2;
    readonly Engine _e; readonly IDWriteFactory5 _dw; readonly ID2D1Factory1 _f; readonly ID2D1Device _dev; readonly ID2D1DeviceContext _dc; readonly IDWriteFontCollection1 _fonts; readonly string _ox, _anek, _icons; readonly Dictionary<string, Block> _cache = []; readonly Dictionary<string, (ID3D11ShaderResourceView, float)> _pics = [];
    public Type Type { get; set; } = Type.Futuristic;

    // Windows 10 has no Fluent icons. Its own set uses the same numbers for all but one of ours.
    const string Fluent = "Segoe Fluent Icons", Old = "Segoe MDL2 Assets";

    public Words(Engine e, string fonts)
    {
        _e = e; _dw = DWrite.DWriteCreateFactory<IDWriteFactory5>(); _f = D2D1.D2D1CreateFactory<ID2D1Factory1>(Vortice.Direct2D1.FactoryType.MultiThreaded); using var dx = e.D.QueryInterface<IDXGIDevice>(); _dev = _f.CreateDevice(dx); _dc = _dev.CreateDeviceContext();
        using var b = _dw.CreateFontSetBuilder(); foreach (var n in new[] { "Oxanium.ttf", "Anek.ttf" }) using (var file = _dw.CreateFontFileReference(Path.Combine(fonts, n))) b.AddFontFile(file); using var set = b.CreateFontSet(); _fonts = _dw.CreateFontCollectionFromFontSet(set);
        var names = Enumerable.Range(0, (int)_fonts.FontFamilyCount).Select(i => { using var f = _fonts.GetFontFamily((uint)i); return f.FamilyNames.GetString(0); }).ToArray(); _ox = names.First(n => n.Contains("Oxanium")); _anek = names.First(n => n.Contains("Anek")); using var system = _dw.GetSystemFontCollection(false); _icons = Environment.GetEnvironmentVariable("JARVIS_ICONS") != "old" && system.FindFamilyName(Fluent, out _) ? Fluent : Old; Log.Info($"type: {string.Join(", ", names)}, {_icons}");
    }

    (string? Family, FontWeight W, FontStretch S, float Track, float Line, bool Caps) Spec(Role r) => r == Role.Icon ? (_icons, FontWeight.Normal, FontStretch.Normal, 0, 1, false) : (Type, r) switch
    {
        (Type.Futuristic, Role.Display) => (_ox, FontWeight.Medium, FontStretch.Normal, -.005f, 1.10f, false), (Type.Futuristic, Role.Title) => (_ox, FontWeight.SemiBold, FontStretch.Normal, .002f, 1.25f, false), (Type.Futuristic, Role.Label) => (_ox, FontWeight.Medium, FontStretch.Normal, .02f, 1.3f, false), (Type.Futuristic, Role.Numeral) => (_ox, FontWeight.Medium, FontStretch.Normal, 0, 1.2f, false),
        (Type.Cinematic, Role.Display) => ("Bahnschrift", FontWeight.Light, FontStretch.SemiCondensed, .015f, 1.06f, true), (Type.Cinematic, Role.Title) => ("Bahnschrift", FontWeight.SemiBold, FontStretch.SemiCondensed, .008f, 1.24f, false), (Type.Cinematic, Role.Label) => ("Bahnschrift", FontWeight.SemiBold, FontStretch.Normal, .03f, 1.3f, false), (Type.Cinematic, Role.Numeral) => ("Bahnschrift", FontWeight.Light, FontStretch.SemiCondensed, .01f, 1.2f, false),
        (Type.Optical, Role.Display) => (_ox, FontWeight.ExtraLight, FontStretch.Normal, .035f, 1.12f, false), (Type.Optical, Role.Title) => (_ox, FontWeight.Normal, FontStretch.Normal, .012f, 1.28f, false), (Type.Optical, Role.Label) => (_ox, FontWeight.Bold, FontStretch.Normal, .05f, 1.3f, false), (Type.Optical, Role.Numeral) => (_ox, FontWeight.ExtraLight, FontStretch.Normal, .03f, 1.2f, false), (Type.Optical, _) => (_ox, FontWeight.Normal, FontStretch.Normal, .004f, 1.42f, false),
        _ => (_anek, FontWeight.Normal, FontStretch.Normal, .004f, 1.38f, false),
    };

    /// <summary>Numbers inside <paramref name="hot"/> brackets of the text are not special; colour is applied when drawing.</summary>
    public Block Set(string text, Role role, float size, float width = 900, int lines = 0, bool center = false, bool right = false)
    {
        var key = $"{(int)Type}|{(int)role}|{size}|{width}|{lines}|{center}{right}|{text}"; if (_cache.TryGetValue(key, out var hit)) return hit;
        if (_cache.Count > 500) { foreach (var x in _cache.Values) { x.View.Dispose(); x.Texture.Dispose(); } _cache.Clear(); }
        var (l, sz, line) = Lay(text, role, size, width, lines, center, right); using var _ = l;
        var m = l.Metrics; float tw = center || right ? width * Super : m.WidthIncludingTrailingWhitespace, th = lines > 0 ? Math.Min(m.Height, l.MaxHeight) : m.Height; int pw = (int)MathF.Ceiling(tw + Pad * 2 * Super), ph = (int)MathF.Ceiling(th + Pad * 2 * Super);
        var (t, v) = Canvas(pw, ph, dc => { using var ink = dc.CreateSolidColorBrush(new Color4(1, 1, 1, 1)); dc.DrawTextLayout(new Vector2(Pad * Super), l, ink, DrawTextOptions.Clip); });
        return _cache[key] = new(v, t, tw / Super, th / Super, pw / Super, ph / Super, (int)m.LineCount);
    }

    (IDWriteTextLayout, float Size, float Line) Lay(string text, Role role, float size, float width, int lines, bool center, bool right)
    {
        var (fam, w, st, track, line, caps) = Spec(role); if (role == Role.Icon && _icons == Old) text = text.Replace('\uEEA0', '\uE7F1'); if (caps) text = text.ToUpperInvariant(); var sz = size * Super;
        using var fmt = _dw.CreateTextFormat(fam!, fam == "Bahnschrift" || role == Role.Icon ? null : _fonts, w, FontStyle.Normal, st, sz, "en-us"); fmt.SetLineSpacing(LineSpacingMethod.Uniform, sz * line, sz * (line * .5f + .32f));
        var l = _dw.CreateTextLayout(text.Length == 0 ? " " : text, fmt, width * Super, lines > 0 ? sz * line * lines + 1 : 8000); l.WordWrapping = WordWrapping.Wrap; if (center) l.TextAlignment = TextAlignment.Center; else if (right) l.TextAlignment = TextAlignment.Trailing;
        if (lines > 0) { using var dots = _dw.CreateEllipsisTrimmingSign(fmt); l.SetTrimming(new Trimming { Granularity = TrimmingGranularity.Word }, dots); }
        if (role != Role.Icon && track != 0) using (var l1 = l.QueryInterface<IDWriteTextLayout1>()) l1.SetCharacterSpacing(0, track * sz, 0, new TextRange(0, (uint)text.Length));
        // Hindi goes to Anek, whatever the direction: neither display face has Devanagari, and Windows' own choice would not match.
        for (int i = 0; i < text.Length;) { if (text[i] is < '\u0900' or > '\u097F') { i++; continue; } int j = i; while (j < text.Length && (text[j] is >= '\u0900' and <= '\u097F' or ' ' or '\u200D' or '\u200C')) j++; var rg = new TextRange((uint)i, (uint)(j - i)); l.SetFontFamilyName(_anek, rg); l.SetFontCollection(_fonts, rg); l.SetFontWeight(w < FontWeight.Normal ? FontWeight.Light : w, rg); i = j; }
        return (l, sz, line);
    }

    /// <summary>Where the caret stands before the character at <paramref name="at"/>, in the same block <see cref="Set"/> would draw.</summary>
    public (float X, float Y) Caret(string text, int at, Role role, float size, float width)
    {
        var (l, _, _) = Lay(text, role, size, width, 0, false, false); using (l) { l.HitTestTextPosition((uint)Math.Clamp(at, 0, text.Length), false, out var x, out var y, out _); return (x / Super, y / Super); }
    }

    (ID3D11Texture2D, ID3D11ShaderResourceView) Canvas(int w, int h, Action<ID2D1DeviceContext> paint)
    {
        var t = _e.D.CreateTexture2D(new Texture2DDescription(Format.B8G8R8A8_UNorm, (uint)w, (uint)h, 1, 0, BindFlags.RenderTarget | BindFlags.ShaderResource, miscFlags: ResourceOptionFlags.GenerateMips)); var v = _e.D.CreateShaderResourceView(t);
        using (var one = _e.D.CreateTexture2D(new Texture2DDescription(Format.B8G8R8A8_UNorm, (uint)w, (uint)h, 1, 1, BindFlags.RenderTarget)))
        {
            using (var s = one.QueryInterface<IDXGISurface>()) using (var bmp = _dc.CreateBitmapFromDxgiSurface(s, new BitmapProperties1(new Vortice.DCommon.PixelFormat(Format.B8G8R8A8_UNorm, Vortice.DCommon.AlphaMode.Premultiplied), 96, 96, BitmapOptions.Target | BitmapOptions.CannotDraw)))
            { _dc.Target = bmp; _dc.BeginDraw(); _dc.Clear(new Color4(0, 0, 0, 0)); _dc.TextAntialiasMode = Vortice.Direct2D1.TextAntialiasMode.Grayscale; paint(_dc); _dc.EndDraw().CheckError(); _dc.Target = null; }
            _e.D.ImmediateContext.CopySubresourceRegion(t, 0, 0, 0, 0, one, 0);
        }
        _e.Mips(v); return (t, v);
    }

    /// <summary>A picture cropped to fill the given shape. Faces sit high in portraits, so the crop favours the top.</summary>
    public ID3D11ShaderResourceView? Picture(string file, int w, int h, float focus = .16f)
    {
        var key = $"{file}|{w}|{h}"; if (_pics.TryGetValue(key, out var p)) return p.Item1;
        try
        {
            using var wic = new Vortice.WIC.IWICImagingFactory(); using var dec = wic.CreateDecoderFromFileName(file); using var frame = dec.GetFrame(0); using var conv = wic.CreateFormatConverter(); conv.Initialize(frame, Vortice.WIC.PixelFormat.Format32bppPBGRA, Vortice.WIC.BitmapDitherType.None, null, 0, Vortice.WIC.BitmapPaletteType.Custom);
            var (_, v) = Canvas(w * 2, h * 2, dc => { using var bmp = dc.CreateBitmapFromWicBitmap(conv); var s = Math.Max(w * 2 / bmp.Size.Width, h * 2 / bmp.Size.Height); float dw = bmp.Size.Width * s, dh = bmp.Size.Height * s; dc.DrawBitmap(bmp, new Rect((w * 2 - dw) / 2, (h * 2 - dh) * focus, dw, dh), 1, Vortice.Direct2D1.InterpolationMode.HighQualityCubic, null, null); });
            _pics[key] = (v, 0); return v;
        }
        catch (Exception e) { Log.Error("picture", e); return null; }
    }
    public void Dispose() { foreach (var b in _cache.Values) { b.View.Dispose(); b.Texture.Dispose(); } foreach (var p in _pics.Values) p.Item1.Dispose(); _fonts.Dispose(); _dc.Dispose(); _dev.Dispose(); _f.Dispose(); _dw.Dispose(); }
}
