using System.Numerics;
using System.Runtime.InteropServices;
using Jarvis.Shell.Interop;
using Jarvis.Shell.Render;
using Vortice.D3DCompiler;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;
using Windows.UI.Composition;

namespace Jarvis.Spatial;

[StructLayout(LayoutKind.Sequential)] public struct Vtx(Vector3 p, Vector3 n, Vector2 t) { public Vector3 P = p, N = n; public Vector2 T = t; }
public sealed class Mesh(ID3D11Buffer b, int n) : IDisposable { public ID3D11Buffer Buffer => b; public int Count => n; public void Dispose() => b.Dispose(); }
public enum Fx { Metal, Glass, Text, Image, Line, Arc, Glow, Disc, Iris, Flare, Voice, Shade, Meter, Holo, Visor }

/// <summary>
/// The renderer. One transparent full-screen surface holds real 3D geometry; whatever isn't drawn is simply the desktop.
/// All calls happen on the render thread, so a slow frame can never make the window stop answering Windows.
/// </summary>
public sealed unsafe class Engine : IDisposable
{
    [StructLayout(LayoutKind.Sequential)] struct FrameK { public Matrix4x4 Vp; public Vector4 Scr, Mood; }
    [StructLayout(LayoutKind.Sequential)] struct ObjK { public Matrix4x4 World; public Vector4 Col, A, B, C; }
    const float Eye = 1900;
    public readonly ID3D11Device D; readonly ID3D11DeviceContext _c; public int W { get; } public int H { get; }
    readonly ID3D11VertexShader _vs, _full; readonly ID3D11PixelShader[] _ps; readonly ID3D11PixelShader _bright, _down, _up, _final; readonly ID3D11InputLayout _il; readonly ID3D11Buffer _fk, _ok, _hk;
    readonly ID3D11BlendState _over, _add, _none; readonly ID3D11DepthStencilState _solid, _behind, _free; readonly ID3D11RasterizerState _rs; readonly ID3D11SamplerState _lin;
    readonly ID3D11Texture2D _ms, _hdr, _zt; readonly ID3D11RenderTargetView _msv, _hdrv; readonly ID3D11DepthStencilView _z; readonly ID3D11ShaderResourceView _hdrs;
    readonly (ID3D11Texture2D T, ID3D11RenderTargetView R, ID3D11ShaderResourceView S, int W, int H)[] _mip; public IDXGISwapChain1 Chain { get; } readonly ID3D11RenderTargetView _out;
    readonly Mesh _quad; readonly Dictionary<string, Mesh> _mesh = []; Fx _last = (Fx)(-1);
    /// <summary>JARVIS's own eye, in gold, in place of the Sharingan in red.</summary>
    public bool Original;
    public float Time, Crimson, Sweep = 9, Bloom = .85f; public readonly float[] Levels = new float[96]; public Matrix4x4 World = Matrix4x4.Identity; public float Alpha = 1;

    public Engine(int w, int h)
    {
        W = w; H = h; D3D11.D3D11CreateDevice(null, DriverType.Hardware, DeviceCreationFlags.BgraSupport, [FeatureLevel.Level_11_1, FeatureLevel.Level_11_0], out ID3D11Device? d).CheckError(); D = d!; _c = D.ImmediateContext;
        using (var mt = D.QueryInterface<ID3D11Multithread>()) mt.SetMultithreadProtected(true);
        using var r = new StreamReader(typeof(Engine).Assembly.GetManifestResourceStream("Fx.hlsl")!); var src = r.ReadToEnd(); ReadOnlyMemory<byte> Comp(string e, string p) => Compiler.Compile(src, e, "Fx.hlsl", p, ShaderFlags.OptimizationLevel3);
        var code = Comp("vs", "vs_5_0"); _vs = D.CreateVertexShader(code.Span); _il = D.CreateInputLayout([new("POSITION", 0, Format.R32G32B32_Float, 0, 0), new("NORMAL", 0, Format.R32G32B32_Float, 12, 0), new("TEXCOORD", 0, Format.R32G32_Float, 24, 0)], code.Span);
        _full = D.CreateVertexShader(Comp("vs_full", "vs_5_0").Span); ID3D11PixelShader Ps(string e) => D.CreatePixelShader(Comp(e, "ps_5_0").Span);
        _ps = [.. Enum.GetNames<Fx>().Select(n => Ps("ps_" + n.ToLowerInvariant()))]; _bright = Ps("ps_bright"); _down = Ps("ps_down"); _up = Ps("ps_up"); _final = Ps("ps_final");
        _fk = Cb(sizeof(FrameK)); _ok = Cb(sizeof(ObjK)); _hk = Cb(96 * 4);
        _over = D.CreateBlendState(new BlendDescription(Blend.One, Blend.InverseSourceAlpha, Blend.One, Blend.InverseSourceAlpha)); _add = D.CreateBlendState(new BlendDescription(Blend.One, Blend.One, Blend.One, Blend.One)); _none = D.CreateBlendState(BlendDescription.Opaque);
        _solid = D.CreateDepthStencilState(new DepthStencilDescription(true, DepthWriteMask.All, ComparisonFunction.LessEqual)); _behind = D.CreateDepthStencilState(new DepthStencilDescription(true, DepthWriteMask.Zero, ComparisonFunction.LessEqual)); _free = D.CreateDepthStencilState(new DepthStencilDescription(false, DepthWriteMask.Zero, ComparisonFunction.Always));
        _rs = D.CreateRasterizerState(new RasterizerDescription(CullMode.None, FillMode.Solid) { MultisampleEnable = true, DepthClipEnable = false }); _lin = D.CreateSamplerState(new SamplerDescription(Filter.Anisotropic, TextureAddressMode.Clamp, TextureAddressMode.Clamp, TextureAddressMode.Clamp, 0, 8, ComparisonFunction.Never, 0, float.MaxValue));
        ID3D11Texture2D Tex(int tw, int th, Format f, int samples, BindFlags b) => D.CreateTexture2D(new Texture2DDescription(f, (uint)tw, (uint)th, 1, 1, b, ResourceUsage.Default, CpuAccessFlags.None, (uint)samples));
        _ms = Tex(w, h, Format.R16G16B16A16_Float, 4, BindFlags.RenderTarget); _msv = D.CreateRenderTargetView(_ms); _zt = Tex(w, h, Format.D32_Float, 4, BindFlags.DepthStencil); _z = D.CreateDepthStencilView(_zt);
        _hdr = Tex(w, h, Format.R16G16B16A16_Float, 1, BindFlags.RenderTarget | BindFlags.ShaderResource); _hdrv = D.CreateRenderTargetView(_hdr); _hdrs = D.CreateShaderResourceView(_hdr);
        _mip = [.. Enumerable.Range(1, 5).Select(i => { var t = Tex(w >> i, h >> i, Format.R11G11B10_Float, 1, BindFlags.RenderTarget | BindFlags.ShaderResource); return (t, D.CreateRenderTargetView(t), D.CreateShaderResourceView(t), w >> i, h >> i); })];
        using var dev = D.QueryInterface<IDXGIDevice>(); using var ad = dev.GetAdapter(); using var f = ad.GetParent<IDXGIFactory2>();
        Chain = f.CreateSwapChainForComposition(D, new SwapChainDescription1 { Width = (uint)w, Height = (uint)h, Format = Format.B8G8R8A8_UNorm, SampleDescription = new(1, 0), BufferUsage = Usage.RenderTargetOutput, BufferCount = 2, SwapEffect = SwapEffect.FlipSequential, AlphaMode = Vortice.DXGI.AlphaMode.Premultiplied, Scaling = Scaling.Stretch });
        using (var b = Chain.GetBuffer<ID3D11Texture2D>(0)) _out = D.CreateRenderTargetView(b);
        _quad = Upload([new(new(0, 0, 0), -Vector3.UnitZ, new(0, 0)), new(new(1, 0, 0), -Vector3.UnitZ, new(1, 0)), new(new(0, 1, 0), -Vector3.UnitZ, new(0, 1)), new(new(0, 1, 0), -Vector3.UnitZ, new(0, 1)), new(new(1, 0, 0), -Vector3.UnitZ, new(1, 0)), new(new(1, 1, 0), -Vector3.UnitZ, new(1, 1))]);
    }
    ID3D11Buffer Cb(int n) => D.CreateBuffer(new BufferDescription((uint)((n + 15) / 16 * 16), BindFlags.ConstantBuffer));
    public Mesh Upload(Vtx[] v) => new(D.CreateBuffer<Vtx>(v, BindFlags.VertexBuffer), v.Length);
    public Mesh Shape(string key, Func<Vtx[]> make) { if (!_mesh.TryGetValue(key, out var m)) _mesh[key] = m = Upload(make()); return m; }

    /// <summary>Hands the picture to Windows' own compositor. Called once, on the window's thread.</summary>
    public SpriteVisual Attach(Gpu gpu, ContainerVisual root)
    {
        var p = CompInterop.SurfaceForSwapChain(gpu.Compositor, Chain.NativePointer); var s = WinRT.MarshalInterface<ICompositionSurface>.FromAbi(p); Marshal.Release(p);
        var b = gpu.Compositor.CreateSurfaceBrush(s); b.Stretch = CompositionStretch.None; var v = gpu.Compositor.CreateSpriteVisual(); v.Brush = b; v.Size = new(W, H); root.Children.InsertAtTop(v); return v;
    }

    /// <summary>Where a point in space lands on the screen.</summary>
    public Vector2 Project(Vector3 p) { var k = Eye / (Eye + p.Z); return new(W * .5f + (p.X - W * .5f) * k, H * .5f + (p.Y - H * .5f) * k); }

    public void Begin()
    {
        float cx = W * .5f, cy = H * .5f; const float z0 = 1300, sc = 6.2e-4f;
        // Pixels at z = 0 map to themselves; w grows with depth, which is all perspective is.
        var vp = new Matrix4x4(1 / cx, 0, 0, 0, 0, -1 / cy, 0, 0, 0, 0, sc, 1 / Eye, -1, 1, sc * z0, 1); var k = new FrameK { Vp = vp, Scr = new(W, H, Time, 1), Mood = new(Crimson, Sweep, Original ? 1 : 0, Eye) };
        _c.UpdateSubresource(in k, _fk); fixed (float* l = Levels) _c.UpdateSubresource(_hk, 0, null, (nint)l, 0, 0);
        _c.ClearRenderTargetView(_msv, new Color4(0, 0, 0, 0)); Layer(); _c.OMSetRenderTargets(_msv, _z); _c.RSSetViewport(0, 0, W, H); _c.RSSetState(_rs); _c.IASetPrimitiveTopology(PrimitiveTopology.TriangleList); _c.IASetInputLayout(_il);
        _c.VSSetShader(_vs); _c.VSSetConstantBuffer(0, _fk); _c.VSSetConstantBuffer(1, _ok); _c.PSSetConstantBuffer(0, _fk); _c.PSSetConstantBuffer(1, _ok); _c.PSSetConstantBuffer(2, _hk); _c.PSSetSampler(0, _lin); _last = (Fx)(-1); World = Matrix4x4.Identity; Alpha = 1;
    }
    /// <summary>Starts a new object in front of what has been drawn so far.</summary>
    public void Layer() => _c.ClearDepthStencilView(_z, DepthStencilClearFlags.Depth, 1, 0);

    public void Put(Fx fx, Mesh m, Matrix4x4 local, Vector4 col, Vector4 a = default, Vector4 b = default, Vector4 c = default, ID3D11ShaderResourceView? tex = null)
    {
        col.W *= Alpha; if (col.W <= .002f) return; if (Original && fx != Fx.Iris && col.X > col.Z) col.Y += (Math.Max(col.Y, col.X * .64f) - col.Y) * Mo.Sat(Crimson); var o = new ObjK { World = local * World, Col = col, A = a, B = b, C = c }; _c.UpdateSubresource(in o, _ok);
        if (fx != _last) { _c.PSSetShader(_ps[(int)fx]); _c.OMSetBlendState(fx is Fx.Glow or Fx.Flare ? _add : _over); _c.OMSetDepthStencilState(fx == Fx.Metal ? _solid : _behind); _last = fx; }
        if (tex != null) _c.PSSetShaderResource(0, tex); _c.IASetVertexBuffer(0, m.Buffer, (uint)sizeof(Vtx)); _c.Draw((uint)m.Count, 0);
    }
    public void Quad(Fx fx, float x, float y, float w, float h, Vector4 col, Vector4 a = default, Vector4 b = default, Vector4 c = default, ID3D11ShaderResourceView? tex = null, float z = 0) => Put(fx, _quad, Matrix4x4.CreateScale(w, h, 1) * Matrix4x4.CreateTranslation(x, y, z), col, a, b, c, tex);

    public void End(uint sync)
    {
        _c.ResolveSubresource(_hdr, 0, _ms, 0, Format.R16G16B16A16_Float); _c.IASetInputLayout(null); _c.VSSetShader(_full); _c.OMSetDepthStencilState(_free); _c.RSSetState(null); _last = (Fx)(-1);
        void Pass(ID3D11PixelShader ps, ID3D11RenderTargetView to, int w, int h, ID3D11ShaderResourceView from, Vector4 a, Vector4 b, ID3D11BlendState s) { var o = new ObjK { A = a, B = b }; _c.UpdateSubresource(in o, _ok); _c.PSSetShaderResource(0, (ID3D11ShaderResourceView)null!); _c.OMSetRenderTargets(to); _c.RSSetViewport(0, 0, w, h); _c.OMSetBlendState(s); _c.PSSetShader(ps); _c.PSSetShaderResource(0, from); _c.Draw(3, 0); }
        if (Bloom > 0)
        {
            Pass(_bright, _mip[0].R, _mip[0].W, _mip[0].H, _hdrs, default, default, _none);
            for (int i = 1; i < _mip.Length; i++) Pass(_down, _mip[i].R, _mip[i].W, _mip[i].H, _mip[i - 1].S, default, new(1f / _mip[i - 1].W, 1f / _mip[i - 1].H, 0, 0), _none);
            for (int i = _mip.Length - 1; i > 0; i--) Pass(_up, _mip[i - 1].R, _mip[i - 1].W, _mip[i - 1].H, _mip[i].S, new(.62f, 0, 0, 0), new(1f / _mip[i].W, 1f / _mip[i].H, 0, 0), _add);
        }
        _c.PSSetShaderResource(1, (ID3D11ShaderResourceView)null!); _c.OMSetRenderTargets(_out); _c.PSSetShaderResource(1, _mip[0].S); Pass(_final, _out, W, H, _hdrs, new(Bloom * .55f, 0, 0, 0), default, _none);
        _c.PSSetShaderResource(0, (ID3D11ShaderResourceView)null!); _c.PSSetShaderResource(1, (ID3D11ShaderResourceView)null!); if (Snap is { } f) { Snap = null; Save(f); } Chain.Present(sync, PresentFlags.None);
    }
    /// <summary>Writes the next finished frame, with its transparency, as raw BGRA. For tests that must not appear on the owner's screen.</summary>
    public string? Snap;
    unsafe void Save(string file)
    {
        using var b = Chain.GetBuffer<ID3D11Texture2D>(0); var d = b.Description; d.Usage = ResourceUsage.Staging; d.BindFlags = BindFlags.None; d.CPUAccessFlags = CpuAccessFlags.Read; d.MiscFlags = ResourceOptionFlags.None; using var t = D.CreateTexture2D(d); _c.CopyResource(t, b); _c.Map(t, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None, out var m);
        using (var o = File.Create(file + ".part")) for (int y = 0; y < H; y++) o.Write(new ReadOnlySpan<byte>((byte*)m.DataPointer + y * m.RowPitch, W * 4)); _c.Unmap(t, 0); File.Move(file + ".part", file, true);
    }
    public void Mips(ID3D11ShaderResourceView v) => _c.GenerateMips(v);
    public void Dispose() { foreach (var m in _mesh.Values) m.Dispose(); _out.Dispose(); Chain.Dispose(); foreach (var m in _mip) { m.S.Dispose(); m.R.Dispose(); m.T.Dispose(); } _hdrs.Dispose(); _hdrv.Dispose(); _hdr.Dispose(); _z.Dispose(); _zt.Dispose(); _msv.Dispose(); _ms.Dispose(); _c.ClearState(); _c.Dispose(); D.Dispose(); }
}

/// <summary>Machined parts, built from profiles with a real bevel, because the bevel is what catches the light.</summary>
public static class Forge
{
    static void Quad(List<Vtx> o, Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 na, Vector3 nb, Vector3 nc, Vector3 nd, Vector2 t) { Vtx A = new(a, na, t), B = new(b, nb, t with { X = t.X + .02f }), C = new(c, nc, t), E = new(d, nd, t); o.AddRange([A, B, C, C, B, E]); }

    /// <summary>A segment of a ring, in degrees, clockwise from twelve.</summary>
    public static Vtx[] Arc(float r0, float r1, float z0, float z1, float a0, float a1, float bevel)
    {
        var o = new List<Vtx>(); int n = Math.Max(2, (int)MathF.Ceiling((a1 - a0) / 2.2f)); float k = bevel;
        (Vector2 P, Vector2 N)[] prof = [(new(r0, z0 + k), new(-1, 0)), (new(r0 + k, z0), new(0, -1)), (new(r1 - k, z0), new(0, -1)), (new(r1, z0 + k), new(1, 0)), (new(r1, z1 - k), new(1, 0)), (new(r1 - k, z1), new(0, 1)), (new(r0 + k, z1), new(0, 1)), (new(r0, z1 - k), new(-1, 0))];
        Vector3 At(float r, float z, float a) { var t = a * MathF.PI / 180; return new(MathF.Sin(t) * r, -MathF.Cos(t) * r, z); }
        for (int i = 0; i < n; i++)
        {
            float a = a0 + (a1 - a0) * i / n, b = a0 + (a1 - a0) * (i + 1) / n;
            for (int j = 0; j < 8; j++) { var (p, pn) = prof[j]; var (q, qn) = prof[(j + 1) % 8]; var same = pn == qn; var mid = Vector2.Normalize(pn + qn); var n0 = same ? pn : mid; Vector3 N(float ang) { var d = At(n0.X, 0, ang); return new(d.X, d.Y, n0.Y); } Quad(o, At(p.X, p.Y, a), At(p.X, p.Y, b), At(q.X, q.Y, a), At(q.X, q.Y, b), N(a), N(b), N(a), N(b), new(a / 60, j)); }
        }
        if (a1 - a0 < 359.9f) foreach (var (ang, s) in new[] { (a0, -1f), (a1, 1f) }) { var t = ang * MathF.PI / 180; var nn = new Vector3(MathF.Cos(t), MathF.Sin(t), 0) * s; for (int j = 1; j < 7; j++) foreach (var q in new[] { prof[0].P, prof[j].P, prof[j + 1].P }) o.Add(new(At(q.X, q.Y, ang), nn, default)); }
        return [.. o];
    }

    /// <summary>A flat part cut to a convex outline (clockwise on screen), with a broken edge, front face at z = 0.</summary>
    public static Vtx[] Plate(Vector2[] p, float d, float bevel)
    {
        var o = new List<Vtx>(); int n = p.Length; var inn = new Vector2[n]; var nr = new Vector2[n]; for (int i = 0; i < n; i++) { var e = Vector2.Normalize(p[(i + 1) % n] - p[i]); nr[i] = new(e.Y, -e.X); }
        for (int i = 0; i < n; i++) { var a = nr[(i + n - 1) % n]; var b = nr[i]; inn[i] = p[i] - (a + b) / Math.Max(.35f, 1 + Vector2.Dot(a, b)) * bevel; }
        for (int i = 1; i < n - 1; i++) foreach (var q in new[] { inn[0], inn[i], inn[i + 1] }) o.Add(new(new(q, 0), -Vector3.UnitZ, default));
        for (int i = 0; i < n; i++) { var j = (i + 1) % n; var side = new Vector3(nr[i], 0); var m = Vector3.Normalize(side - Vector3.UnitZ); Quad(o, new(inn[i], 0), new(inn[j], 0), new(p[i], bevel), new(p[j], bevel), m, m, m, m, default); Quad(o, new(p[i], bevel), new(p[j], bevel), new(p[i], d), new(p[j], d), side, side, side, side, default); }
        return [.. o];
    }

    /// <summary>A unit box standing on y = 0 and rising to y = -1, each face with its own 0..1 coordinates so its edges can be lit.</summary>
    public static Vtx[] Cube()
    {
        var o = new List<Vtx>(); void F(Vector3 a, Vector3 u, Vector3 v, Vector3 n) { Vtx A = new(a, n, new(0, 0)), B = new(a + u, n, new(1, 0)), C = new(a + v, n, new(0, 1)), D = new(a + u + v, n, new(1, 1)); o.AddRange([A, B, C, C, B, D]); }
        Vector3 X = Vector3.UnitX, Y = -Vector3.UnitY, Z = Vector3.UnitZ; F(new(-.5f, 0, .5f), X, Y, Z); F(new(-.5f, 0, -.5f), Z, Y, -X); F(new(.5f, 0, -.5f), Z, Y, X); F(new(-.5f, 0, -.5f), X, Y, -Z); F(new(-.5f, -1, -.5f), X, Z, Y); return [.. o];
    }
    /// <summary>A heavy frame: a cross-section carried along the line where it meets the view (inner) and out past the edge of the screen (outer). Every facet is flat, so each takes the light its own way.</summary>
    public static Vtx[] Rim(Vector2[] inner, Vector2[] outer, (float T, float Z)[] cut)
    {
        var o = new List<Vtx>(); int n = inner.Length, m = cut.Length - 1; Vector3 P(int i, int j) { var q = Vector2.Lerp(inner[i], outer[i], cut[j].T); return new(q, cut[j].Z); }
        Vector3 Face(int i, int j) { if (i < 0 || i + 1 >= n) return default; Vector3 a = P(i, j), b = P(i + 1, j), c = P(i, j + 1), d = P(i + 1, j + 1); var v = Vector3.Cross(b - a, c - a) + Vector3.Cross(d - b, c - b); if (v.Length() < 1e-4f) return default; v = Vector3.Normalize(v); return v.Z > 0 ? -v : v; }
        Vector3 At(int i, int j) { var v = Face(i - 1, j) + Face(i, j); return v.Length() < 1e-3f ? -Vector3.UnitZ : Vector3.Normalize(v); }           // smooth along the frame, crisp across it, so highlights run along the metal
        for (int i = 0; i + 1 < n; i++) for (int j = 0; j < m; j++) Quad(o, P(i, j), P(i + 1, j), P(i, j + 1), P(i + 1, j + 1), At(i, j), At(i + 1, j), At(i, j), At(i + 1, j), new(i, j));
        return [.. o];
    }
    public static Vtx[] Floor() { var n = -Vector3.UnitY; Vtx A = new(new(-.5f, 0, -.5f), n, new(0, 0)), B = new(new(.5f, 0, -.5f), n, new(1, 0)), C = new(new(-.5f, 0, .5f), n, new(0, 1)), D = new(new(.5f, 0, .5f), n, new(1, 1)); return [A, B, C, C, B, D]; }

    /// <summary>A block with every edge broken. Centred on x and y, front face at z = 0.</summary>
    public static Vtx[] Block(float w, float h, float d, float bevel)
    {
        var o = new List<Vtx>(); float x = w / 2, y = h / 2, k = bevel; Vector3[] f = [new(-x + k, -y + k, 0), new(x - k, -y + k, 0), new(x - k, y - k, 0), new(-x + k, y - k, 0)], s = [new(-x, -y, k), new(x, -y, k), new(x, y, k), new(-x, y, k)], e = [new(-x, -y, d), new(x, -y, d), new(x, y, d), new(-x, y, d)]; Vector3[] side = [new(0, -1, 0), new(1, 0, 0), new(0, 1, 0), new(-1, 0, 0)];
        var t = new Vector2(0, 0); Quad(o, f[0], f[1], f[3], f[2], -Vector3.UnitZ, -Vector3.UnitZ, -Vector3.UnitZ, -Vector3.UnitZ, t);
        for (int i = 0; i < 4; i++) { var j = (i + 1) % 4; var n = Vector3.Normalize(side[i] - Vector3.UnitZ); Quad(o, f[i], f[j], s[i], s[j], n, n, n, n, t); Quad(o, s[i], s[j], e[i], e[j], side[i], side[i], side[i], side[i], t); }
        return [.. o];
    }
}
