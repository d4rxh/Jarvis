using System.Numerics;
using Vortice.Direct2D1;
using Vortice.Mathematics;
using Windows.UI.Composition;

namespace Jarvis.Shell.Render;

/// <summary>
/// A layer of things on screen that arrive and leave together. Positions are given in design units at 100% scaling and
/// converted once, here. All movement is declared to the compositor up front; no per-frame code runs in this process.
/// </summary>
public sealed class Stage
{
    readonly Gpu _gpu; readonly Typeset _type; readonly List<IDisposable> _own = [];
    public Compositor C => _gpu.Compositor;
    public ContainerVisual Layer { get; }
    public float S { get; }
    public bool Still { get; }
    readonly CubicBezierEasingFunction _in, _out;
    float _step;

    public Stage(Gpu gpu, Typeset type, ContainerVisual parent, float scale, bool reducedMotion)
    {
        _gpu = gpu; _type = type; S = scale; Still = reducedMotion;
        Layer = C.CreateContainerVisual();
        Layer.RelativeSizeAdjustment = Vector2.One;
        parent.Children.InsertAtTop(Layer);
        _in = C.CreateCubicBezierEasingFunction(new(.16f, 1f), new(.3f, 1f));
        _out = C.CreateCubicBezierEasingFunction(new(.4f, 0f), new(1f, 1f));
    }

    public static TimeSpan Ms(double v) => TimeSpan.FromMilliseconds(v);
    public float NextDelay(float gap = 55) { var d = _step; _step += Still ? 0 : gap; return d; }
    public void Hold(float ms) => _step += Still ? 0 : ms;

    T Keep<T>(T x) where T : IDisposable { _own.Add(x); return x; }

    /// <summary>
    /// Softens the live desktop under text. The system blur brush can't take a mask, so the edges are feathered by
    /// tiles of falling opacity: the same smooth ramp as the veil, at a resolution the eye can't pick out in a blur.
    /// </summary>
    public void Haze(float x, float y, float w, float h, bool fromLeft = false, bool fromRight = false, bool fromBottom = false, bool fromTop = false)
    {
        static float Smooth(float t) { t = Math.Clamp(t, 0, 1); return t * t * (3 - 2 * t); }
        int nx = fromLeft && fromRight ? 1 : 26, ny = fromTop && fromBottom ? 1 : 16; const float e = .42f;
        var brush = Keep(C.CreateHostBackdropBrush()); var group = Keep(C.CreateContainerVisual()); group.Opacity = 0; Layer.Children.InsertAtBottom(group);
        for (int j = 0; j < ny; j++) for (int i = 0; i < nx; i++)
        {
            float u = (i + .5f) / nx, v = (j + .5f) / ny;
            var a = (fromLeft ? 1 : Smooth(u / e)) * (fromRight ? 1 : Smooth((1 - u) / e)) * (fromTop ? 1 : Smooth(v / e)) * (fromBottom ? 1 : Smooth((1 - v) / e));
            if (a < .02f) continue;
            float x0 = MathF.Round((x + w * i / nx) * S), x1 = MathF.Round((x + w * (i + 1) / nx) * S), y0 = MathF.Round((y + h * j / ny) * S), y1 = MathF.Round((y + h * (j + 1) / ny) * S);
            var t = Keep(C.CreateSpriteVisual()); t.Brush = brush; t.Offset = new(x0, y0, 0); t.Size = new(x1 - x0, y1 - y0); t.Opacity = a; group.Children.InsertAtTop(t);
        }
        To(group, 1, 420, 0);
    }

    /// <summary>Darkens the desktop behind text with a soft edge instead of a panel. Fades to nothing on every side.</summary>
    public SpriteVisual Veil(float x, float y, float w, float h, float strength = .86f, bool fromLeft = false, bool fromRight = false, bool fromBottom = false, bool fromTop = false)
    {
        int mw = 160, mh = 100;
        var mask = Keep(_gpu.Draw(mw, mh, dc =>
        {
            // A product of two smooth ramps gives an even field with no visible corners or ellipse.
            static float Smooth(float t) { t = Math.Clamp(t, 0, 1); return t * t * t * (t * (6 * t - 15) + 10); }
            var px = new uint[mw * mh];
            for (int j = 0; j < mh; j++) for (int i = 0; i < mw; i++)
            {
                float u = (i + .5f) / mw, v = (j + .5f) / mh; const float e = .34f;
                var a = (fromLeft ? 1 : Smooth(u / e)) * (fromRight ? 1 : Smooth((1 - u) / e)) * (fromTop ? 1 : Smooth(v / e)) * (fromBottom ? 1 : Smooth((1 - v) / e));
                var b = (uint)(a * 255); px[j * mw + i] = b << 24 | b << 16 | b << 8 | b;
            }
            unsafe
            {
                fixed (uint* p = px)
                    using (var bmp = dc.CreateBitmap(new SizeI(mw, mh), (nint)p, (uint)mw * 4, new BitmapProperties(new Vortice.DCommon.PixelFormat(Vortice.DXGI.Format.B8G8R8A8_UNorm, Vortice.DCommon.AlphaMode.Premultiplied))))
                        dc.DrawBitmap(bmp, 1, Vortice.Direct2D1.BitmapInterpolationMode.NearestNeighbor);
            }
        }));
        var m = Keep(C.CreateMaskBrush()); var sb = Keep(C.CreateSurfaceBrush(mask)); sb.Stretch = CompositionStretch.Fill;
        m.Mask = sb; m.Source = Keep(C.CreateColorBrush(Ink.Graphite));
        var v = Place(m, x, y, w, h); v.Opacity = 0;
        To(v, strength, 520, 0);
        return v;
    }

    public SpriteVisual Place(CompositionBrush? brush, float x, float y, float w, float h, ContainerVisual? into = null)
    {
        var v = Keep(C.CreateSpriteVisual());
        v.Brush = brush; v.Size = new(MathF.Round(w * S), MathF.Round(h * S)); v.Offset = new(MathF.Round(x * S), MathF.Round(y * S), 0);
        (into ?? Layer).Children.InsertAtTop(v);
        return v;
    }

    /// <summary>Sets text. Returns its size in design units so the caller can flow the next thing after it.</summary>
    public (SpriteVisual Visual, float W, float H) Text(string text, Face face, float x, float y, float maxWidth, Color4 color, float? size = null, int lines = 0, float? delay = null, bool center = false, bool appear = true, bool right = false)
    {
        using var l = _type.Layout(text, face, S, maxWidth * S, size, lines);
        var m = l.Metrics; const int pad = 6;
        var w = (int)MathF.Ceiling(m.WidthIncludingTrailingWhitespace) + pad * 2; var h = (int)MathF.Ceiling(lines > 0 ? Math.Min(m.Height, l.MaxHeight) : m.Height) + pad * 2;
        var surf = Keep(_gpu.Draw(w, h, dc => { using var b = dc.CreateSolidColorBrush(color); dc.DrawTextLayout(new Vector2(pad, pad), l, b, DrawTextOptions.Clip); }));
        var brush = Keep(C.CreateSurfaceBrush(surf)); brush.Stretch = CompositionStretch.None;
        var px = MathF.Round(x * S) - pad; if (center) px = MathF.Round(x * S - w / 2f); else if (right) px = MathF.Round(x * S) - w + pad;
        var v = Keep(C.CreateSpriteVisual()); v.Brush = brush; v.Size = new(w, h); v.Offset = new(px, MathF.Round(y * S) - pad, 0);
        var sh = Keep(C.CreateDropShadow()); sh.Mask = brush; sh.BlurRadius = 14 * S; sh.Color = Ink.Graphite; sh.Opacity = .7f; v.Shadow = sh;
        Layer.Children.InsertAtTop(v);
        if (appear) Arrive(v, delay ?? NextDelay());
        return (v, (w - pad * 2) / S, (h - pad * 2) / S);
    }

    public SpriteVisual Rule(float x, float y, float w, float h, Color4 c, float? delay = null, bool draw = true)
    {
        var v = Place(Keep(C.CreateColorBrush(Ink.Ui(c))), x, y, w, h); v.Size = new(MathF.Round(w * S), Math.Max(1, MathF.Round(h * S)));
        if (draw && !Still)
        {
            v.CenterPoint = Vector3.Zero; var a = C.CreateScalarKeyFrameAnimation(); a.InsertKeyFrame(0, 0); a.InsertKeyFrame(1, 1, _in); a.Duration = Ms(820); a.DelayTime = Ms(delay ?? 0); a.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;
            v.StartAnimation("Scale.X", a);
        }
        return v;
    }

    /// <summary>Settles into place: a short rise and a fade, staggered by reading order.</summary>
    public void Arrive(Visual v, float delay, float rise = 9)
    {
        v.Opacity = 0; To(v, 1, 460, delay);
        if (Still) return;
        var to = v.Offset; var a = C.CreateVector3KeyFrameAnimation(); a.InsertKeyFrame(0, to + new Vector3(0, rise * S, 0)); a.InsertKeyFrame(1, to, _in); a.Duration = Ms(680); a.DelayTime = Ms(delay); a.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;
        v.StartAnimation("Offset", a);
    }

    public void To(Visual v, float opacity, double ms, double delay)
    {
        var a = C.CreateScalarKeyFrameAnimation(); a.InsertKeyFrame(1, opacity, opacity > v.Opacity ? _in : _out); a.Duration = Ms(Still ? 120 : ms); a.DelayTime = Ms(delay);
        v.StartAnimation("Opacity", a);
    }

    /// <summary>Leaves faster than it came, then frees every surface it used.</summary>
    public void Leave(Action? then = null, double ms = 260)
    {
        var batch = C.CreateScopedBatch(CompositionBatchTypes.Animation);
        To(Layer, 0, ms, 0);
        batch.End();
        batch.Completed += (_, _) => { Free(); then?.Invoke(); };
    }

    public void Free()
    {
        try { (Layer.Parent as ContainerVisual)?.Children.Remove(Layer); } catch (ObjectDisposedException) { }
        for (int i = _own.Count - 1; i >= 0; i--) _own[i].Dispose();
        _own.Clear(); Layer.Dispose();
    }

    public CompositionSurfaceBrush Image(string file, int w, int h, float feather)
    {
        var surf = Keep(_gpu.Draw(w, h, dc =>
        {
            using var wic = new Vortice.WIC.IWICImagingFactory();
            using var dec = wic.CreateDecoderFromFileName(file); using var frame = dec.GetFrame(0); using var conv = wic.CreateFormatConverter();
            conv.Initialize(frame, Vortice.WIC.PixelFormat.Format32bppPBGRA, Vortice.WIC.BitmapDitherType.None, null, 0, Vortice.WIC.BitmapPaletteType.Custom);
            using var bmp = dc.CreateBitmapFromWicBitmap(conv);
            var s = Math.Max(w / bmp.Size.Width, h / bmp.Size.Height); var dw = bmp.Size.Width * s; var dh = bmp.Size.Height * s;
            // Faces sit in the upper part of portraits, so crop from the bottom.
            using var mask = dc.CreateLinearGradientBrush(new() { StartPoint = new(0, h * (1 - feather)), EndPoint = new(0, h) }, dc.CreateGradientStopCollection([new() { Position = 0, Color = new(1, 1, 1, 1) }, new() { Position = 1, Color = new(1, 1, 1, 0) }]));
            dc.PushLayer(new LayerParameters1 { ContentBounds = new Rect(0, 0, w, h), MaskTransform = Matrix3x2.Identity, Opacity = 1, OpacityBrush = mask, LayerOptions = LayerOptions1.None }, null!);
            dc.DrawBitmap(bmp, new Rect((w - dw) / 2, Math.Min(0, (h - dh) * .18f), dw, dh), 1, Vortice.Direct2D1.InterpolationMode.HighQualityCubic, null, null);
            dc.PopLayer();
        }));
        return Keep(C.CreateSurfaceBrush(surf));
    }

    public SpriteVisual Drawing(float x, float y, float w, float h, Action<ID2D1DeviceContext> paint, float? delay = null)
    {
        var pw = (int)MathF.Ceiling(w * S); var ph = (int)MathF.Ceiling(h * S);
        var b = Keep(C.CreateSurfaceBrush(Keep(_gpu.Draw(pw, ph, dc => { var t = dc.Transform; dc.Transform = Matrix3x2.CreateScale(S) * t; paint(dc); dc.Transform = t; }))));
        var v = Place(b, x, y, w, h); Arrive(v, delay ?? NextDelay(), 0); return v;
    }
}
