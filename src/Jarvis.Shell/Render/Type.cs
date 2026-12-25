using System.Numerics;
using Vortice.Direct2D1;
using Vortice.DirectWrite;
using Vortice.Mathematics;
using FontStyle = Vortice.DirectWrite.FontStyle;

namespace Jarvis.Shell.Render;

/// <summary>One family, Anek, for Latin and Devanagari alike. Width does the work that size and boldness do elsewhere.</summary>
public enum Face { Display, Title, Body, Label, Numeral }

public static class Ink
{
    public static readonly Color4 Ice = new(.945f, .965f, .975f, 1);
    public static readonly Color4 Mist = new(.945f, .965f, .975f, .68f);
    public static readonly Color4 Faint = new(.945f, .965f, .975f, .42f);
    public static readonly Color4 Signal = new(.50f, .86f, .93f, 1);   // the present moment, listening
    public static readonly Color4 Amber = new(.96f, .72f, .36f, 1);    // needs you
    public static readonly Color4 Good = new(.55f, .84f, .66f, 1);     // done
    public static readonly Windows.UI.Color Graphite = Windows.UI.Color.FromArgb(255, 11, 13, 15);
    public static Color4 Tone(string t) => t switch { "warn" => Amber, "good" => Good, "quiet" => Mist, _ => Ice };
    public static Color4 Fade(Color4 c, float a) => new(c.R, c.G, c.B, c.A * a);
    public static Windows.UI.Color Ui(Color4 c) => Windows.UI.Color.FromArgb((byte)(c.A * 255), (byte)(c.R * 255), (byte)(c.G * 255), (byte)(c.B * 255));
}

public sealed class Typeset : IDisposable
{
    readonly IDWriteFactory5 _dw;
    readonly IDWriteFontCollection1 _fonts;
    readonly Dictionary<(Face, float), IDWriteTextFormat> _cache = [];
    public string Family { get; }

    public Typeset(IDWriteFactory5 dw, string fontFile)
    {
        _dw = dw;
        using var b = dw.CreateFontSetBuilder();
        using var f = dw.CreateFontFileReference(fontFile);
        b.AddFontFile(f);
        using var set = b.CreateFontSet();
        _fonts = dw.CreateFontCollectionFromFontSet(set);
        using var fam = _fonts.GetFontFamily(0);
        Family = fam.FamilyNames.GetString(0);
        Log.Info($"type: {Family}, {fam.FontCount} faces");
    }

    static (FontWeight, FontStretch, float Size, float Line, float Track) Spec(Face f) => f switch
    {
        Face.Display => (FontWeight.Light, FontStretch.SemiExpanded, 60, 1.08f, -.012f),
        Face.Title => (FontWeight.Medium, FontStretch.Normal, 21, 1.28f, 0),
        Face.Label => (FontWeight.Medium, FontStretch.SemiExpanded, 13.5f, 1.3f, .01f),
        Face.Numeral => (FontWeight.Normal, FontStretch.Expanded, 17, 1.2f, .005f),
        _ => (FontWeight.Normal, FontStretch.Normal, 16.5f, 1.38f, .002f),
    };

    public IDWriteTextLayout Layout(string text, Face face, float scale, float maxWidth, float? size = null, int maxLines = 0)
    {
        var (w, st, sz, line, track) = Spec(face);
        sz = (size ?? sz) * scale;
        if (!_cache.TryGetValue((face, sz), out var fmt))
        {
            fmt = _dw.CreateTextFormat(Family, _fonts, w, FontStyle.Normal, st, sz, "en-us");
            fmt.SetLineSpacing(LineSpacingMethod.Uniform, sz * line, sz * (line * .5f + .33f));
            _cache[(face, sz)] = fmt;
        }
        var l = _dw.CreateTextLayout(text, fmt, maxWidth, maxLines > 0 ? sz * line * maxLines + 1 : 4000);
        l.WordWrapping = WordWrapping.Wrap;
        if (maxLines > 0)
        {
            using var dots = _dw.CreateEllipsisTrimmingSign(fmt);
            l.SetTrimming(new Trimming { Granularity = TrimmingGranularity.Word }, dots);
        }
        if (track != 0) using (var l1 = l.QueryInterface<IDWriteTextLayout1>()) l1.SetCharacterSpacing(0, track * sz, 0, new TextRange(0, (uint)text.Length));
        return l;
    }

    public void Dispose() { foreach (var f in _cache.Values) f.Dispose(); _fonts.Dispose(); }
}
