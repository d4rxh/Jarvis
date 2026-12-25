using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using Jarvis.Core.Sound;
using Jarvis.Shell.Interop;
using Vortice.D3DCompiler;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Windows.UI.Composition;

namespace Jarvis.Shell.Render;

public enum Optic { Gone, Waking, Opening, Standard, Deepening, Deep, Closing }

/// <summary>
/// JARVIS's optical core. It renders only while on screen; when it is gone its swap chain is released. It is told what
/// the system is doing and has no way to pretend.
/// </summary>
public sealed class Aperture : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    struct K { public float Res, Time, Aper, Deep; public Vector4 SegA; public float SegB, Lit, Level, Fade, Pulse, Spin, Work, Pad; }

    public const int Design = 560;
    readonly Gpu _gpu; readonly Sounds _sounds; readonly int _px; readonly float _s; readonly bool _still; readonly ContainerVisual _root;
    readonly ID3D11VertexShader _vs; readonly ID3D11PixelShader _ps; readonly ID3D11Buffer _cb;
    IDXGISwapChain1? _chain; ID3D11RenderTargetView? _rtv; SpriteVisual? _v; CompositionSurfaceBrush? _brush;
    Sounds.Clock _clock = new(null); double _spin, _last; float _level, _lit, _deepAtClose; Vector2 _rest; readonly HashSet<string> _sent = [];

    public Optic State { get; private set; } = Optic.Gone;
    /// <summary>"ready" when the awakening may hand over, "deep" at the culmination, "gone" when nothing is left.</summary>
    public event Action<string>? Reached;
    public List<double> Frames { get; } = [];
    /// <summary>True while a one-off moment is playing and every display refresh matters.</summary>
    public bool Busy => State is Optic.Waking or Optic.Opening or Optic.Deepening or Optic.Closing;

    public Aperture(Gpu gpu, Sounds sounds, ContainerVisual root, float scale, bool still)
    {
        _gpu = gpu; _sounds = sounds; _root = root; _s = scale; _still = still; _px = (int)(Design * scale);
        using var r = new StreamReader(typeof(Aperture).Assembly.GetManifestResourceStream("Aperture.hlsl")!); var src = r.ReadToEnd();
        _vs = gpu.D3D.CreateVertexShader(Compiler.Compile(src, "vs", "Aperture.hlsl", "vs_5_0").Span);
        _ps = gpu.D3D.CreatePixelShader(Compiler.Compile(src, "ps", "Aperture.hlsl", "ps_5_0").Span);
        _cb = gpu.D3D.CreateBuffer(new BufferDescription((uint)Marshal.SizeOf<K>(), BindFlags.ConstantBuffer));
    }

    void Begin()
    {
        if (_chain != null) return;
        using var dev = _gpu.D3D.QueryInterface<IDXGIDevice>(); using var ad = dev.GetAdapter(); using var f = ad.GetParent<IDXGIFactory2>();
        _chain = f.CreateSwapChainForComposition(_gpu.D3D, new SwapChainDescription1
        {
            Width = (uint)_px, Height = (uint)_px, Format = Format.B8G8R8A8_UNorm, SampleDescription = new(1, 0), BufferUsage = Usage.RenderTargetOutput,
            BufferCount = 2, SwapEffect = SwapEffect.FlipSequential, AlphaMode = Vortice.DXGI.AlphaMode.Premultiplied, Scaling = Scaling.Stretch,
        });
        using (var b = _chain.GetBuffer<ID3D11Texture2D>(0)) _rtv = _gpu.D3D.CreateRenderTargetView(b);
        var p = CompInterop.SurfaceForSwapChain(_gpu.Compositor, _chain.NativePointer);
        var surf = WinRT.MarshalInterface<ICompositionSurface>.FromAbi(p); Marshal.Release(p);
        _brush = _gpu.Compositor.CreateSurfaceBrush(surf); _brush.Stretch = CompositionStretch.Fill;
        _v = _gpu.Compositor.CreateSpriteVisual(); _v.Brush = _brush; _v.Size = new(_px, _px); _v.AnchorPoint = new(.5f, .5f); _root.Children.InsertAtTop(_v);
        Frames.Clear(); _last = 0;
    }

    void End()
    {
        State = Optic.Gone;
        if (_v != null) { _root.Children.Remove(_v); _v.Dispose(); _v = null; }
        _brush?.Dispose(); _brush = null; _rtv?.Dispose(); _rtv = null; _chain?.Dispose(); _chain = null;
        _gpu.D3D.ImmediateContext.ClearState(); _gpu.D3D.ImmediateContext.Flush();
        Reached?.Invoke("gone");
    }

    void Put(Vector2 at, float size, double ms)
    {
        if (_v == null) return;
        var c = _gpu.Compositor; var to = new Vector3(at * _s, 0); var k = size / Design;
        if (ms <= 0 || _still) { _v.StopAnimation("Offset"); _v.StopAnimation("Scale"); _v.Offset = to; _v.Scale = new(k, k, 1); return; }
        var e = c.CreateCubicBezierEasingFunction(new(.6f, 0), new(.1f, 1));
        var a = c.CreateVector3KeyFrameAnimation(); a.InsertKeyFrame(1, to, e); a.Duration = Stage.Ms(ms); _v.StartAnimation("Offset", a);
        var b = c.CreateVector3KeyFrameAnimation(); b.InsertKeyFrame(1, new(k, k, 1), e); b.Duration = Stage.Ms(ms); _v.StartAnimation("Scale", b);
    }

    void Enter(Optic s, string? sound) { State = s; _sent.Clear(); _clock = sound == null ? new(null) : _sounds.Play(sound); }

    /// <summary>The awakening. It ends by folding into the ambient line at <paramref name="rest"/>.</summary>
    public void Wake(Vector2 at, float size, Vector2 rest)
    {
        if (_still) { Reached?.Invoke("ready"); return; }
        Begin(); Put(at, size, 0); _rest = rest; _lit = 0; Enter(Optic.Waking, "wake");
    }

    /// <summary>Routine multi-step work has really begun.</summary>
    public void Open(Vector2 at, float size)
    {
        if (State is not (Optic.Gone or Optic.Closing)) return;
        Begin(); Put(at, size, 0); _lit = 0; Enter(_still ? Optic.Standard : Optic.Opening, "open");
    }

    /// <summary>The deep model has really been engaged.</summary>
    public void Deepen(Vector2 at, float size)
    {
        if (State is Optic.Deep or Optic.Deepening) return;
        var fresh = _chain == null; Begin(); Put(at, size, fresh ? 0 : 700); _lit = 1; Enter(_still ? Optic.Deep : Optic.Deepening, "deepen");
    }

    public void Close(bool sound = true)
    {
        if (State is Optic.Gone or Optic.Closing) return;
        if (_still) { End(); return; }
        _deepAtClose = State == Optic.Deep ? 1 : State == Optic.Deepening ? (float)Ease(_clock.Now / Cues.Deepen.End) : 0;
        Enter(Optic.Closing, sound ? "close" : null);
    }

    /// <summary>Immediate removal: the owner dismissed it, or a recording started.</summary>
    public void Cut() { if (State != Optic.Gone) { _sounds.Stop(); End(); } }
    public void Level(float v) => _level = v;

    static double Ease(double t) { t = Math.Clamp(t, 0, 1); return t * t * t * (t * (6 * t - 15) + 10); }
    static double Snap(double t) { t = Math.Clamp(t, 0, 1); return 1 - Math.Pow(1 - t, 3.2); } // fast approach, then held: the part has seated
    void Fire(string n) { if (_sent.Add(n)) Reached?.Invoke(n); }

    /// <summary>Renders one frame. Present waits for the display's own refresh.</summary>
    public void Frame()
    {
        if (_chain == null) return;
        var now = Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency; var dt = _last == 0 ? .01 : Math.Min(.1, now - _last);
        if (_last > 0 && Frames.Count < 6000) Frames.Add((now - _last) * 1000); _last = now;
        var t = _clock.Now; float aper = .30f, deep = 0, lit = 1, pulse = 0, work = .5f, fade = 1; Span<float> seg = [1, 1, 1, 1, 1]; double turn = .10;
        switch (State)
        {
            case Optic.Waking:
            {
                for (int i = 0; i < 5; i++) seg[i] = (float)Snap((t - (Cues.Wake.Lock[i] - Cues.Wake.Travel)) / Cues.Wake.Travel);
                var lit0 = t >= Cues.Wake.Ignite; lit = lit0 ? 1 : 0; pulse = lit0 ? (float)Math.Exp(-(t - Cues.Wake.Ignite) / .22) : 0; turn = lit0 ? .25 : 0;
                aper = (float)(.86 - .85 * Ease((t - Cues.Wake.LeavesIn) / (Cues.Wake.LeavesShut - Cues.Wake.LeavesIn)) + .29 * Snap((t - Cues.Wake.Ignite) / .5));
                if (t > Cues.Wake.Ready) Fire("ready");
                if (t > Cues.Wake.Reduce) { if (_sent.Add("reduce")) Put(_rest, 40, 600); fade = (float)(1 - Ease((t - Cues.Wake.Reduce) / (Cues.Wake.End - Cues.Wake.Reduce))); }
                if (t > Cues.Wake.End) { End(); return; }
                break;
            }
            case Optic.Opening:
            {
                var lit0 = t >= Cues.Open.Ignite; var q = (float)Snap(t / Cues.Open.Seat); for (int i = 0; i < 5; i++) seg[i] = q;
                aper = (float)(.86 - .85 * Ease(t / Cues.Open.Seat) + .29 * Snap((t - Cues.Open.Ignite) / .3)); lit = lit0 ? 1 : 0; pulse = lit0 ? .5f * (float)Math.Exp(-(t - Cues.Open.Ignite) / .12) : 0;
                if (t > Cues.Open.End) Enter(Optic.Standard, null);
                break;
            }
            case Optic.Deepening:
            {
                var u = Ease((t - Cues.Deepen.Part) / (Cues.Deepen.Peak - Cues.Deepen.Part)); deep = (float)u; work = 1;
                aper = (float)(.30 - .12 * Ease(t / Cues.Deepen.Part) * (1 - u) + .17 * u);
                pulse = t < Cues.Deepen.Peak ? .25f * (float)Ease(t / Cues.Deepen.Peak) : (float)Math.Exp(-(t - Cues.Deepen.Peak) / .28);
                turn = .1 + 2.6 * Math.Sin(Math.PI * Math.Clamp((t - Cues.Deepen.Charge) / Cues.Deepen.End, 0, 1));
                if (t > Cues.Deepen.Peak) Fire("deep");
                if (t > Cues.Deepen.End) Enter(Optic.Deep, null);
                break;
            }
            case Optic.Deep: deep = 1; aper = .47f; turn = .22; work = .75f + .25f * (float)Math.Sin(t * 1.6); break;
            case Optic.Closing:
            {
                var u = Ease(t / Cues.Close.Shut); deep = _deepAtClose * (float)(1 - u); aper = (float)((.30 + .17 * _deepAtClose) * (1 - u) + .01); lit = (float)(1 - Ease((t - .12) / .2));
                var q = (float)(1 - Ease((t - Cues.Close.Release) / .3)); for (int i = 0; i < 5; i++) seg[i] = q; fade = (float)(1 - Ease((t - Cues.Close.Release) / .34));
                if (t > Cues.Close.End) { End(); return; }
                break;
            }
        }
        _lit += (lit - _lit) * (float)Math.Min(1, dt * 30); if (!_still) _spin += dt * turn;
        var k = new K { Res = _px, Time = (float)t, Aper = aper, Deep = deep, SegA = new(seg[0], seg[1], seg[2], seg[3]), SegB = seg[4], Lit = _lit, Level = _level, Fade = fade, Pulse = pulse, Spin = (float)_spin, Work = work };
        var dc = _gpu.D3D.ImmediateContext; dc.UpdateSubresource(in k, _cb);
        dc.OMSetRenderTargets(_rtv!); dc.RSSetViewport(0, 0, _px, _px); dc.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        dc.VSSetShader(_vs); dc.PSSetShader(_ps); dc.PSSetConstantBuffer(0, _cb);
        dc.ClearRenderTargetView(_rtv!, new Vortice.Mathematics.Color4(0, 0, 0, 0)); dc.Draw(3, 0);
        _chain.Present(Busy ? 1u : 2u, PresentFlags.None); // half rate while it merely waits
    }

    public void Dispose() { if (_chain != null) End(); _cb.Dispose(); _vs.Dispose(); _ps.Dispose(); }
}
